using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MintMic.Core;

/// <summary>What a profile consists of outside this PC: names and numbers. No recordings, device ids, paths, shortcuts or apps.</summary>
/// <param name="Mic">The model it was made with, as text. Only for reading and searching.</param>
public sealed record SharedProfile(string Name, string Creator, string Description, string Mic, Mode Mode, Sound Sound);

/// <summary>A .mintmic file that isn't one. The message is meant for people.</summary>
public sealed class ProfileFileException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Reads and writes .mintmic files: versioned JSON. Every file is treated as if a stranger wrote it. A file is
/// either exactly right or refused: size, version, every field present, no field twice, none unknown, every number
/// in its safe range, no hidden characters in the text. Nothing in it is ever used as a path, a link or a command.
/// </summary>
public static class ProfileFile
{
    public const string Extension = ".mintmic", Format = "mintmic-profile";
    /// <summary>
    /// 1 is what every MintMic can read. 2 adds echo reduction, the finish, effects and the artist modes, and is only
    /// written for sounds that use them.
    /// </summary>
    public const int Version = 2, FirstVersion = 1, MaxBytes = 32 * 1024;
    public const int MaxCreator = 40, MaxDescription = 500, MaxMic = 60;

    sealed record Body<T>(string Format, int Version, string Name, string Creator, string Description, string Mic, Mode Mode, T Sound) where T : SoundBody;

    record SoundBody(double LevelDb, HighPassStage HighPass, HumStage Hum, NoiseStage Noise, GateStage Gate, EqStage Eq, double Warmth, double Clarity,
        DeEsserStage DeEsser, CompressorStage Compressor, double VolumeDb, LimiterStage Limiter);

    sealed record SoundBody2(double LevelDb, HighPassStage HighPass, HumStage Hum, NoiseStage Noise, GateStage Gate, EqStage Eq, double Warmth, double Clarity,
        DeEsserStage DeEsser, CompressorStage Compressor, double VolumeDb, LimiterStage Limiter, EchoStage Echo, FinishStage Finish, EffectsStage Effects)
        : SoundBody(LevelDb, HighPass, Hum, Noise, Gate, Eq, Warmth, Clarity, DeEsser, Compressor, VolumeDb, Limiter);

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        MaxDepth = 8,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // so names stay readable; this is a file, not a web page
    };

    // ---------------------------------------------------------------- writing

    public static byte[] Write(SharedProfile p)
    {
        var s = p.Sound.Clean();
        byte[] Body<T>(int version, T sound) where T : SoundBody => JsonSerializer.SerializeToUtf8Bytes(new Body<T>(Format, version, Clean(p.Name, Profile.MaxName), Clean(p.Creator, MaxCreator),
            Clean(p.Description, MaxDescription, lines: true), Clean(p.Mic, MaxMic), p.Mode, sound), Json);
        // What's off changes nothing, so its numbers aren't worth keeping older versions out for.
        return ModeTarget.IsArtist(p.Mode) || s.Echo.On || s.Finish.On || s.Effects.On
            ? Body(Version, new SoundBody2(s.LevelDb, s.HighPass, s.Hum, s.Noise, s.Gate, s.Eq, s.Warmth, s.Clarity, s.DeEsser, s.Compressor, s.VolumeDb, s.Limiter, s.Echo, s.Finish, s.Effects))
            : Body(FirstVersion, new SoundBody(s.LevelDb, s.HighPass, s.Hum, s.Noise, s.Gate, s.Eq, s.Warmth, s.Clarity, s.DeEsser, s.Compressor, s.VolumeDb, s.Limiter));
    }

    /// <summary>A file name for it that is safe everywhere.</summary>
    public static string FileName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var t = new string(Clean(name, Profile.MaxName).Select(c => bad.Contains(c) ? '-' : c).ToArray()).Trim(' ', '.');
        // CON, NUL and the like are devices, whatever comes after the dot.
        bool device = t.Length is 3 or 4 && (t.ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL"
                      || t.Length == 4 && char.IsDigit(t[3]) && t[..3].ToUpperInvariant() is "COM" or "LPT");
        return (t.Length == 0 || device ? "Profile " + t : t).Trim() + Extension;
    }

    // ---------------------------------------------------------------- reading

    /// <exception cref="ProfileFileException">It can't be read or isn't a valid profile.</exception>
    public static SharedProfile ReadFile(string path)
    {
        byte[] data;
        try
        {
            using var f = File.OpenRead(path);
            // Read by count, not by the size it claims: some files have none.
            data = new byte[MaxBytes + 1];
            int n = f.ReadAtLeast(data, data.Length, throwOnEndOfStream: false);
            data = data[..n];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new ProfileFileException("The file can't be opened.", ex);
        }
        return Read(data);
    }

    /// <exception cref="ProfileFileException">It isn't a valid profile.</exception>
    public static SharedProfile Read(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxBytes) throw new ProfileFileException("This file is too big to be a MintMic profile.");
        if (data.StartsWith("\uFEFF"u8)) data = data[3..];
        Body<SoundBody> b;
        try
        {
            var bytes = data.ToArray();
            int version = 0;
            using (var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 }))
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var f) || f.ValueKind != JsonValueKind.String || f.GetString() != Format)
                    throw new ProfileFileException("This isn't a MintMic profile.");
                if (root.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.Number) v.TryGetInt32(out version);
                if (version > Version)
                    throw new ProfileFileException("This profile was made with a newer MintMic. Update MintMic to use it.");
            }
            // Each version has exactly its own fields.
            if (version == Version)
            {
                var two = JsonSerializer.Deserialize<Body<SoundBody2>>(bytes, Json) ?? throw new JsonException();
                b = new(two.Format, two.Version, two.Name, two.Creator, two.Description, two.Mic, two.Mode, two.Sound);
            }
            else b = JsonSerializer.Deserialize<Body<SoundBody>>(bytes, Json) ?? throw new JsonException();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException or FormatException)
        {
            throw new ProfileFileException("This profile is damaged, or something was added to it that doesn't belong there.", ex);
        }
        // A generic field isn't covered by the null check above.
        if (b.Sound is null || b.Version is not (FirstVersion or Version) || b.Version == FirstVersion && ModeTarget.IsArtist(b.Mode)) throw new ProfileFileException("This profile is damaged, or something was added to it that doesn't belong there.");

        if (b.Name != Clean(b.Name, Profile.MaxName) || b.Name.Length == 0 || b.Creator != Clean(b.Creator, MaxCreator)
            || b.Mic != Clean(b.Mic, MaxMic) || b.Description != Clean(b.Description, MaxDescription, lines: true))
            throw new ProfileFileException("The text in this profile is too long or has hidden characters in it.");

        var s = b.Sound;
        if (s.Eq.Points.Any(p => p is null)) throw new ProfileFileException("This profile is damaged, or something was added to it that doesn't belong there.");
        var sound = new Sound
        {
            LevelDb = s.LevelDb, HighPass = s.HighPass, Hum = s.Hum, Noise = s.Noise, Gate = s.Gate, Eq = s.Eq, Warmth = s.Warmth, Clarity = s.Clarity,
            DeEsser = s.DeEsser, Compressor = s.Compressor, VolumeDb = s.VolumeDb, Limiter = s.Limiter,
        };
        if (s is SoundBody2 more) sound = sound with { Echo = more.Echo, Finish = more.Finish, Effects = more.Effects };
        // Clean is the one place that knows every safe range. Whatever it would change was out of range.
        if (sound.Clean() != sound || !Enum.IsDefined(b.Mode)) throw new ProfileFileException("This profile has settings outside the safe range.");
        return new SharedProfile(b.Name, b.Creator, b.Description, b.Mic, b.Mode, sound);
    }

    // ---------------------------------------------------------------- text

    /// <summary>
    /// Text without anything invisible: control characters, direction overrides, zero-width characters and broken
    /// pairs. Those can make a name read as something else than it is.
    /// </summary>
    public static string Clean(string text, int max, bool lines = false)
    {
        var sb = new StringBuilder(Math.Min(text.Length, max));
        foreach (var r in (lines ? text.Replace("\r\n", "\n") : text).EnumerateRunes())
        {
            bool newline = lines && r.Value == '\n';
            if (!newline && Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                    or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
                || r == Rune.ReplacementChar) continue;
            if (sb.Length + r.Utf16SequenceLength > max) break;
            sb.Append(r.ToString());
        }
        return sb.ToString().Trim();
    }
}
