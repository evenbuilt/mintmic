using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;
using MintMic.Analysis;
using MintMic.Apo;

namespace MintMic.Core;

/// <summary>A global shortcut, stored as WPF key and modifier names.</summary>
public sealed record Hotkey(ModifierKeys Modifiers, Key Key)
{
    public static Hotkey Default { get; } = new(ModifierKeys.Control | ModifierKeys.Alt, Key.M);

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(KeyName(Key));
        return string.Join(" + ", parts);
    }

    static string KeyName(Key k) => k switch
    {
        >= Key.D0 and <= Key.D9 => ((int)(k - Key.D0)).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => "Num " + (int)(k - Key.NumPad0),
        Key.OemTilde => "`",
        Key.OemMinus => "-",
        Key.OemPlus => "=",
        Key.Oem4 => "[",
        Key.Oem6 => "]",
        Key.Oem5 => "\\",
        Key.Oem1 => ";",
        Key.Oem7 => "'",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.Oem2 => "/",
        Key.Pause => "Pause",
        Key.Scroll => "Scroll Lock",
        _ => k.ToString(),
    };
}

/// <summary>The sound of one mode on one mic.</summary>
public sealed class ModeSettings
{
    /// <summary>What the user has made of it. Null means exactly as tuned.</summary>
    public Sound? Sound { get; set; }

    /// <summary>The saved profile this sound started from. Null means the tuning itself.</summary>
    public string? ProfileId { get; set; }

    // Version 1 kept only these three. They are read once and folded into Sound.
    [JsonInclude] internal double? Warmth { get; set; }
    [JsonInclude] internal double? Clarity { get; set; }
    [JsonInclude] internal NoiseLevel? Noise { get; set; }
}

/// <summary>A sound saved under a name.</summary>
public sealed class Profile
{
    public const int MaxName = 40;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public Mode Mode { get; set; }
    public Sound? Sound { get; set; }

    public string Creator { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>The model of the mic it was made with, as text.</summary>
    public string Mic { get; set; } = "";
    /// <summary>It came from a file or the community, so it was made for someone else's voice.</summary>
    public bool FromOthers { get; set; }

    // These three are about this PC and never leave it.
    public bool Favorite { get; set; }
    public Hotkey? Hotkey { get; set; }
    /// <summary>The program that switches to this profile when it opens, such as "game.exe".</summary>
    public string? App { get; set; }

    public SharedProfile Share() => new(Name, Creator, Description, Mic, Mode, Sound!);

    public static Profile From(SharedProfile p) => new()
    {
        Name = p.Name, Creator = p.Creator, Description = p.Description, Mic = p.Mic, Mode = p.Mode, Sound = p.Sound, FromOthers = true,
    };
}

/// <summary>Everything MintMic keeps about one mic. Numbers only, never audio.</summary>
public sealed class MicSettings
{
    public string Name { get; set; } = "";
    public Mode Mode { get; set; } = Mode.Gaming;
    public bool Enabled { get; set; } = true;
    public Measurements? Measurements { get; set; }
    public DateTimeOffset? TunedAt { get; set; }
    public Dictionary<Mode, ModeSettings> Modes { get; set; } = new();

    [JsonIgnore] public bool IsTuned => Measurements is not null;

    public ModeSettings For(Mode mode)
    {
        if (!Modes.TryGetValue(mode, out var s)) Modes[mode] = s = new ModeSettings();
        return s;
    }

    /// <summary>The tuning for a mode (the current one by default), recomputed from the stored measurements.</summary>
    public TuneResult? Result(Mode? mode = null) => Measurements is null ? null : Tuner.Tune(Measurements, mode ?? Mode);

    readonly Dictionary<Mode, (Measurements From, Sound Sound)> _tuned = new();

    /// <summary>The sound the tuning asks for, before any changes. Null until the mic is tuned.</summary>
    public Sound? Tuned(Mode mode)
    {
        if (Measurements is null) return null;
        if (_tuned.TryGetValue(mode, out var t) && ReferenceEquals(t.From, Measurements)) return t.Sound;
        var sound = Core.Sound.FromTuning(Measurements, mode);
        _tuned[mode] = (Measurements, sound);
        return sound;
    }

    /// <summary>The sound in use for a mode, changes included. Null until the mic is tuned.</summary>
    public Sound? SoundFor(Mode mode) => Measurements is null ? null : For(mode).Sound ?? Tuned(mode);

    /// <summary>Noise removal only works at 48 kHz.</summary>
    [JsonIgnore] public bool NoiseAvailable => Measurements?.SampleRate == RnNoise.RequiredSampleRate;

    public MicChain? Chain(string id, Extras? extras = null) => SoundFor(Mode) is { } s ? MicChain.For(id, Name, s, Mode, NoiseAvailable, extras) : null;
}

/// <summary>
/// What someone wants on top of the core, chosen in the installer and changed in Settings. The core is the tuning, the
/// studio finish and ordinary noise removal, and is made to stay light.
/// </summary>
public sealed record Extras
{
    /// <summary>Advice about distance, echo and noise while tuning. Costs nothing afterwards, so it's part of the core.</summary>
    public bool MicCoach { get; init; } = true;
    public bool EchoReduction { get; init; }
    public bool StudioNoise { get; init; }
    /// <summary>Singing and Rap, and the effects.</summary>
    public bool ArtistModes { get; init; }

    public static Extras Full { get; } = new() { EchoReduction = true, StudioNoise = true, ArtistModes = true };

    /// <summary>The modes to offer. One that is in use is always there.</summary>
    public IEnumerable<Mode> Modes(Mode? inUse = null) => Enum.GetValues<Mode>().Where(m => ArtistModes || !ModeTarget.IsArtist(m) || m == inUse);

    /// <summary>The stages to show. One that this sound uses is always there.</summary>
    public bool Shows(StageKind stage, Sound? sound) => stage switch
    {
        StageKind.Echo => EchoReduction,
        StageKind.Effects => ArtistModes || sound?.Effects.On == true,
        _ => true,
    };
}

public enum Theme { Dark, Light }

public sealed class AppSettings
{
    public const int CurrentVersion = 2;

    // Files from before versions were checked say 1.
    public int Version { get; set; } = CurrentVersion;
    public bool StartWithWindows { get; set; } = true;
    /// <summary>Null means the user cleared it; written out as null so it doesn't come back as the default.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public Hotkey? MuteHotkey { get; set; } = Hotkey.Default;
    public string? CurrentMicId { get; set; }
    public Dictionary<string, MicSettings> Mics { get; set; } = new();
    public List<Profile> Profiles { get; set; } = new();
    /// <summary>The window's last size, and whether it was maximized.</summary>
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    /// <summary>The Sound page opens the way it was left.</summary>
    public bool AdvancedSound { get; set; }
    public Theme Theme { get; set; }
    /// <summary>MintMic's own engine and the virtual mic do the work, not Equalizer APO. Once on it stays on.</summary>
    public bool UseEngine { get; set; }
    /// <summary>The page that shows how to pick the virtual mic in other apps has been seen.</summary>
    public bool SawConnect { get; set; }
    /// <summary>Windows' default mic and output from before the virtual mic, to put back later.</summary>
    public DefaultsBefore? DefaultsBefore { get; set; }
    /// <summary>The name new profiles are signed with.</summary>
    public string Creator { get; set; } = "";
    public Extras Extras { get; set; } = new();
    /// <summary>Ask once a day whether there's a newer MintMic. Installing it is always the person's own click.</summary>
    public bool LookForUpdates { get; set; } = true;
    public DateTimeOffset? UpdatesLookedAt { get; set; }
    /// <summary>The last version the tray told about. Once is enough.</summary>
    public string? UpdateTold { get; set; }

    [JsonIgnore] public MicSettings? Current => CurrentMicId is not null && Mics.TryGetValue(CurrentMicId, out var m) ? m : null;

    public MicSettings Mic(string id, string name)
    {
        if (!Mics.TryGetValue(id, out var m)) Mics[id] = m = new MicSettings { Name = name };
        else if (!string.IsNullOrEmpty(name)) m.Name = name;
        return m;
    }
}

/// <summary>Loads and saves settings.json in %AppData%\MintMic, atomically.</summary>
public sealed class SettingsStore
{
    public static string DefaultDir { get; } =
#if DEBUG
        // Lets a dev build run against a throwaway folder instead of the real settings.
        Environment.GetEnvironmentVariable("MINTMIC_SETTINGS_DIR") is { Length: > 0 } devDir ? devDir :
#endif
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MintMic");

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals, // NaN bands above Nyquist
    };

#if DEBUG
    /// <summary>A dev run with its own folder: it must not touch the real settings, startup entry or old app.</summary>
    public static bool IsDevRun { get; } = Environment.GetEnvironmentVariable("MINTMIC_SETTINGS_DIR") is { Length: > 0 };
#endif

    public string Dir { get; }

    /// <summary>False for a throwaway folder, as in tests. Those never change anything of Windows' own.</summary>
    public bool IsReal => string.Equals(Path.GetFullPath(Dir), Path.GetFullPath(DefaultDir), StringComparison.OrdinalIgnoreCase)
#if DEBUG
        && !IsDevRun
#endif
        ;

    /// <summary>Changes the "start with Windows" entry, for the real settings only.</summary>
    public bool SetStartup(bool on) => !IsReal || StartupEntry.Set(on);
    public string FilePath => Path.Combine(Dir, "settings.json");
    public string BackupDir => Path.Combine(Dir, "backup");

    /// <summary>MintMic's own copies of its plugins, for hearing a profile before it's used.</summary>
    public string PreviewDir => Path.Combine(Dir, "preview");

    /// <summary>The sound engine's program.</summary>
    public string EngineDir => Path.Combine(Dir, "engine");

    /// <summary>settings.json, the copies kept of it (older versions and unreadable ones) and the community sign-in.</summary>
    public IReadOnlyList<string> OwnFiles() => Directory.Exists(Dir)
        ? Directory.GetFiles(Dir, "settings*.json*").Concat(Directory.GetFiles(Dir, "account.dat*")).ToArray() : Array.Empty<string>();

    /// <summary>The community sign-in, encrypted by Windows for this user. Only there after sharing something.</summary>
    public string AccountPath => Path.Combine(Dir, "account.dat");

    public SettingsStore(string? dir = null) => Dir = dir ?? DefaultDir;

    /// <summary>Reads settings. A missing or unreadable file gives defaults (the broken one is kept aside).</summary>
    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new AppSettings();
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
            if (settings.Version < AppSettings.CurrentVersion) Upgrade(settings);
            Check(settings);
            return settings;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try { File.Copy(FilePath, FilePath + ".unreadable", overwrite: true); } catch { }
            return new AppSettings();
        }
    }

    /// <summary>Version 1 had three sliders per mode instead of a whole sound. The old file is kept next to the new one.</summary>
    void Upgrade(AppSettings settings)
    {
        try { File.Copy(FilePath, Path.Combine(Dir, $"settings.v{settings.Version}.json"), overwrite: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        foreach (var mic in settings.Mics.Values)
        foreach (var (mode, m) in mic.Modes)
        {
            if (mic.Tuned(mode) is { } tuned && (m.Warmth ?? 0, m.Clarity ?? 0, m.Noise) != (0, 0, null))
                m.Sound = tuned with
                {
                    Warmth = m.Warmth ?? 0,
                    Clarity = m.Clarity ?? 0,
                    Noise = m.Noise switch
                    {
                        null => tuned.Noise,
                        NoiseLevel.Off => tuned.Noise with { On = false },
                        { } level => new(true, level),
                    },
                };
            m.Warmth = m.Clarity = null;
            m.Noise = null;
        }
        settings.Version = AppSettings.CurrentVersion;
    }

    /// <summary>The file may have been edited by hand: a sound that makes no sense goes back to the tuning.</summary>
    static void Check(AppSettings settings)
    {
        static Sound? Safe(Sound? s)
        {
            try { return s?.Clean(); }
            catch (NullReferenceException) { return null; }
        }
        settings.Extras ??= new();
        settings.Profiles.RemoveAll(p => p is null || (p.Sound = Safe(p.Sound)) is null || string.IsNullOrWhiteSpace(p.Name));
        foreach (var p in settings.Profiles)
        {
            (p.Creator, p.Description, p.Mic) = (p.Creator ?? "", p.Description ?? "", p.Mic ?? "");
            p.App = Native.RunningApps.Clean(p.App);
        }
        foreach (var m in settings.Mics.Values.SelectMany(mic => mic.Modes.Values))
        {
            m.Sound = Safe(m.Sound);
            if (m.ProfileId is { } id && settings.Profiles.All(p => p.Id != id)) m.ProfileId = null;
        }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Dir);
        var tmp = FilePath + ".tmp";
        var json = JsonSerializer.Serialize(settings, Json);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.WriteAllText(tmp, json);
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null, ignoreMetadataErrors: true);
                else File.Move(tmp, FilePath);
                return;
            }
            // Backup and antivirus programs look into files right after they change, for a few milliseconds.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 5) { Thread.Sleep(30); }
        }
    }
}
