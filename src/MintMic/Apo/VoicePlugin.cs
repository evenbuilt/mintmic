using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using MintMic.Core;

namespace MintMic.Apo;

/// <summary>
/// MintMic's own stages that Equalizer APO has no filters for: echo reduction, gate, de-esser, finish, compressor,
/// effects, volume and limiter (native\mintmic-voice). It runs twice: echo and gate before the EQ, the rest after it.
/// </summary>
public static class VoicePlugin
{
    const string ResourceName = "MintMic.Plugins.mintmic_voice.dll";

    /// <summary>What one copy of the plugin does. Anything left null is off.</summary>
    public sealed record Settings(GateStage? Gate = null, DeEsserStage? DeEsser = null, CompressorStage? Compressor = null,
        double VolumeDb = 0, LimiterStage? Limiter = null, EchoStage? Echo = null, FinishStage? Finish = null, EffectsStage? Effects = null)
    {
        /// <summary>The level the finish keeps the voice at, and what kind of voice it is.</summary>
        public double TargetDb { get; init; } = -20;
        public VoiceStyle Style { get; init; }

        public bool DoesNothing => Gate is not { On: true } && DeEsser is not { On: true } && Compressor is not { On: true }
                                   && Limiter is not { On: true } && Math.Abs(VolumeDb) < 0.05
                                   && Echo is not { On: true } && Finish is not { On: true } && Effects is not { On: true };
    }

    /// <summary>How far the limiter looks ahead.</summary>
    public const double LimiterMs = 1.5;

    static readonly Lazy<string> Sha256 = new(() =>
    {
        using var s = PluginFiles.Resource(ResourceName);
        return Convert.ToHexString(SHA256.HashData(s));
    });

    /// <summary>Named after its content, so an update never has to replace a file the audio service holds open.</summary>
    public static string DllName => $"mintmic-voice-{Sha256.Value[..8].ToLowerInvariant()}.dll";

    public static string Install(string apoConfigPath) =>
        PluginFiles.Install(apoConfigPath, ResourceName, DllName, Sha256.Value);

    /// <summary>
    /// Whether some process has the plugin loaded right now. While a mic that uses it is recording, that is Windows'
    /// audio service, so "no" means Windows isn't running MintMic's sound at all. Null when it can't be told.
    /// Only ask when the config hasn't just changed: for an instant this keeps others from opening the file.
    /// </summary>
    public static bool? IsLoaded(string apoConfigPath)
    {
        const int SharingViolation = unchecked((int)0x80070020), UserMapped = unchecked((int)0x800704C8);
        try
        {
            using var f = new FileStream(Path.Combine(PluginFiles.Dir(apoConfigPath), DllName), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            return false;
        }
        catch (IOException ex) when (ex.HResult is SharingViolation or UserMapped) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Deletes versions from earlier updates. One that is still in use goes next time.</summary>
    public static void DropOld(string apoConfigPath)
    {
        var dir = PluginFiles.Dir(apoConfigPath);
        if (!Directory.Exists(dir)) return;
        foreach (var f in Directory.GetFiles(dir, "mintmic-voice-*.dll").Where(f => !Path.GetFileName(f).Equals(DllName, StringComparison.OrdinalIgnoreCase)))
            try { File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The settings block params.rs reads: "MMV2", then twenty-five little-endian floats in its order.</summary>
    public static byte[] Chunk(Settings s)
    {
        var g = s.Gate ?? new(false, -50, 200);
        var d = s.DeEsser ?? new(false, 50, 6500);
        var c = s.Compressor ?? new(false, -24, 3, 10, 150, 0);
        var l = s.Limiter ?? new(false, -1);
        var e = s.Echo ?? Sound.NoEcho;
        var f = s.Finish ?? Sound.NoFinish;
        var x = s.Effects is { On: true } on ? on : new EffectsStage(false, 0, 0, 300, 0);
        var values = new[]
        {
            g.On ? 1 : 0, g.ThresholdDb, g.ReleaseMs,
            d.On ? 1 : 0, d.Amount / 100, d.Hz,
            c.On ? 1 : 0, c.ThresholdDb, c.Ratio, c.AttackMs, c.ReleaseMs, c.MakeupDb,
            s.VolumeDb,
            l.On ? 1 : 0, l.CeilingDb,
            e.On ? 1 : 0, e.Amount / 100,
            f.On ? 1 : 0, f.Amount / 100, s.TargetDb, (int)s.Style,
            x.Reverb / 100, x.Delay / 100, x.DelayMs, x.Double / 100,
        };
        var data = new byte[4 + values.Length * 4];
        "MMV2"u8.CopyTo(data);
        for (int i = 0; i < values.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(4 + i * 4), (float)values[i]);
        return data;
    }
}
