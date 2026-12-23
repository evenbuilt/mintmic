using System.Globalization;
using System.IO;
using System.Text;
using MintMic.Analysis;
using MintMic.Core;

namespace MintMic.Apo;

/// <summary>One mic's processing chain as Equalizer APO will run it.</summary>
/// <param name="Before">MintMic's own stages that come before the EQ: echo reduction and the gate.</param>
/// <param name="After">MintMic's own stages that come last: de-esser, finish, compressor, effects, volume, limiter.</param>
public sealed record MicChain(
    string EndpointId,
    string Name,
    IReadOnlyList<EqBand> Bands,
    double PreampDb,
    RnNoise.Settings? Noise,
    VoicePlugin.Settings? Before = null,
    VoicePlugin.Settings? After = null)
{
    /// <summary>Runs in the studio engine, the one with the bigger noise removal. Equalizer APO doesn't have it.</summary>
    public bool Studio { get; init; }
    /// <summary>With studio noise removal: how far noise is pulled down at most, in dB. Null uses <see cref="Noise"/>.</summary>
    public double? StudioNoiseDb { get; init; }

    /// <param name="extras">What this PC runs on top. Null for the core only.</param>
    public static MicChain For(string endpointId, string name, Sound sound, Mode mode, bool noiseAvailable, Extras? extras = null) => new(endpointId, name,
        sound.AllBands, sound.LevelDb,
        sound.Noise.On && noiseAvailable ? RnNoise.For(sound.Noise.Strength, ModeTarget.For(mode)) : null,
        new VoicePlugin.Settings(Gate: sound.Gate, Echo: extras is { EchoReduction: true } ? sound.Echo : null),
        new VoicePlugin.Settings(DeEsser: sound.DeEsser, Compressor: sound.Compressor, VolumeDb: sound.VolumeDb, Limiter: sound.Limiter,
            Finish: sound.Finish, Effects: sound.Effects) { TargetDb = ModeTarget.For(mode).TargetSpeechDb, Style = ModeTarget.For(mode).Style })
    {
        // Never in Gaming: there every bit of the processor and every millisecond belongs to the game.
        Studio = extras is { StudioNoise: true } && mode != Mode.Gaming,
        StudioNoiseDb = extras is { StudioNoise: true } && mode != Mode.Gaming && sound.Noise.On && noiseAvailable
            ? sound.Noise.Strength switch { NoiseLevel.Low => 12, NoiseLevel.Medium => 24, _ => 100 } : null,
    };

    public bool NeedsVoice => Before is { DoesNothing: false } || After is { DoesNothing: false };

    /// <summary>How much later the voice comes out.</summary>
    public double LatencyMs => (Noise is null ? 0 : RnNoise.LatencyMs(Noise)) + (After?.Limiter is { On: true } ? VoicePlugin.LimiterMs : 0);
}

/// <summary>Full paths of the plugins, once they're in place. Null for one that isn't needed.</summary>
public sealed record PluginPaths(string? Noise = null, string? Voice = null)
{
    /// <summary>Puts in place whatever these chains need.</summary>
    /// <exception cref="ApoWriteException">The folder can't be written.</exception>
    public static PluginPaths Install(string apoConfigPath, IEnumerable<MicChain> chains)
    {
        var all = chains.ToList();
        try
        {
            return new PluginPaths(
                all.Any(c => c.Noise is not null) ? RnNoise.Install(apoConfigPath) : null,
                all.Any(c => c.NeedsVoice) ? VoicePlugin.Install(apoConfigPath) : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new ApoWriteException("Couldn't set up MintMic's sound in Equalizer APO's folder.", ex);
        }
    }
}

/// <summary>What to write for a mic right now.</summary>
public enum ChainUse
{
    /// <summary>The tuned chain.</summary>
    Active,
    /// <summary>Nothing, so the mic is heard as it is (the "before" take, or switched off).</summary>
    Bypass,
    /// <summary>Only a -30 dB preamp, to check Equalizer APO is really running on the mic.</summary>
    Probe,
}

/// <summary>
/// Renders mintmic.txt: one section per mic, each opened by a Device line naming the
/// mic's endpoint GUID so it can never touch speakers, headphones or other mics.
/// Syntax follows Equalizer APO's parsers (BiQuadFilterFactory, PreampFilterFactory,
/// VSTPluginFilterFactory, DeviceFilterFactory).
/// </summary>
public static class MintMicFile
{
    public const string FileName = "mintmic.txt";
    public const double ProbeDb = -30;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Render(IEnumerable<(MicChain Chain, ChainUse Use)> mics, PluginPaths plugins)
    {
        var sb = new StringBuilder();
        sb.Append("# MintMic voice settings. This file is written by the MintMic app and\r\n");
        sb.Append("# replaced whenever you change something there; edits here won't stick.\r\n");
        sb.Append("# To take MintMic out, use Remove everything in the app.\r\n");

        foreach (var (chain, use) in mics)
        {
            if (use == ChainUse.Bypass) continue;
            sb.Append("\r\n# ").Append(OneLine(chain.Name)).Append("\r\n");
            sb.Append("Device: ").Append(ApoInfo.EndpointGuid(chain.EndpointId)).Append("\r\n");

            if (use == ChainUse.Probe)
            {
                sb.Append("Preamp: ").Append(Db(ProbeDb)).Append("\r\n");
                continue;
            }

            // Clean-up first (rumble and hum) so noise removal hears a cleaner signal,
            // then noise removal and the gate, then tone and level, then the stages that need a steady level.
            foreach (var b in chain.Bands.Where(b => b.Kind == FilterKind.HighPass))
                sb.Append(FilterLine(b)).Append("\r\n");
            foreach (var b in chain.Bands.Where(IsNotch))
                sb.Append(FilterLine(b)).Append("\r\n");

            if (chain.Noise is { } n) Plugin(sb, plugins.Noise, RnNoise.Chunk(n));
            if (chain.Before is { DoesNothing: false } before) Plugin(sb, plugins.Voice, VoicePlugin.Chunk(before));

            foreach (var b in chain.Bands.Where(b => b.Kind != FilterKind.HighPass && !IsNotch(b)))
                sb.Append(FilterLine(b)).Append("\r\n");

            sb.Append("Preamp: ").Append(Db(chain.PreampDb)).Append("\r\n");
            if (chain.After is { DoesNothing: false } after) Plugin(sb, plugins.Voice, VoicePlugin.Chunk(after));
        }
        return sb.ToString();
    }

    static void Plugin(StringBuilder sb, string? path, byte[] settings)
    {
        if (path is null) return;
        sb.Append("VSTPlugin: Library \"").Append(path).Append("\" ChunkData \"")
          .Append(Convert.ToBase64String(settings)).Append("\"\r\n");
    }

    static bool IsNotch(EqBand b) => b.Purpose == Tuner.HumPurpose;

    /// <summary>
    /// One filter line. Shelves use LSC/HSC so Fc is the shelf midpoint (plain LS/HS with a
    /// Q switches Equalizer APO to corner-frequency mode). Frequencies never carry more
    /// than one decimal: Equalizer APO reads "1.500" as 1500 (Room EQ Wizard thousands).
    /// </summary>
    public static string FilterLine(EqBand b) => b.Kind switch
    {
        FilterKind.HighPass => $"Filter: ON HP Fc {Hz(b.FreqHz)} Hz Q {Q(b.Q)}",
        FilterKind.LowShelf => $"Filter: ON LSC Fc {Hz(b.FreqHz)} Hz Gain {Db(b.GainDb)} Q {Q(b.Q)}",
        FilterKind.HighShelf => $"Filter: ON HSC Fc {Hz(b.FreqHz)} Hz Gain {Db(b.GainDb)} Q {Q(b.Q)}",
        _ => $"Filter: ON PK Fc {Hz(b.FreqHz)} Hz Gain {Db(b.GainDb)} Q {Q(b.Q)}",
    };

    static string Hz(double v) => Math.Round(v, 1).ToString("0.#", Inv);
    static string Q(double v) => Math.Round(v, 3).ToString("0.0##", Inv);
    static string Db(double v) => Math.Round(v, 1).ToString("0.0", Inv) + " dB";

    static string OneLine(string s)
    {
        var t = new string(s.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return t.Length == 0 ? "Microphone" : t;
    }
}
