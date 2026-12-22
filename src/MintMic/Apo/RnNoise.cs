using System.IO;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using MintMic.Core;

namespace MintMic.Apo;

/// <summary>
/// RNNoise noise suppression (werman/noise-suppression-for-voice v1.22, GPLv3),
/// run by Equalizer APO as a VST2 plugin.
///
/// Facts this relies on, from the plugin's source (RnNoiseAudioProcessor.cpp,
/// RnNoiseCommonPlugin.cpp) and README:
///  - Parameters: vad_threshold 0–1, vad_grace_period 0–500 (10 ms units, min 20 enforced),
///    vad_retroactive_grace_period 0–10 (10 ms units, adds latency), mix 0–1.
///  - Below the VAD threshold (after the grace period) the output is silenced; 0 never gates.
///  - It's a JUCE plugin with program chunks, so Equalizer APO only applies ChunkData
///    (named parameters are ignored). The chunk is JUCE's copyXmlToBinary of the state tree.
///  - It works only at 48 kHz.
/// </summary>
public static class RnNoise
{
    public const int RequiredSampleRate = 48000;
    // Versioned so a newer build never has to replace a DLL the audio service has loaded.
    public const string DllName = "rnnoise_mono-v1.22.dll";
    const string ResourceName = "MintMic.Plugins.rnnoise_mono.dll";
    const string LicenseResource = "MintMic.Plugins.RNNOISE-LICENSE.txt";

    /// <summary>SHA-256 of the bundled v1.22 VST2 mono DLL.</summary>
    public const string DllSha256 = "02A4717D1D1B5140A7B1ED4D64D2FBED4AF8838249F6777DB5DF183511928CB6";

    public sealed record Settings(double VadThreshold, int GracePeriod, int RetroactiveGrace, double Mix);

    /// <summary>What each level means. Low only cleans; Medium and High also gate silence.</summary>
    public static Settings? For(NoiseLevel level, ModeTarget mode) => level switch
    {
        NoiseLevel.Low => new(0.0, 20, 0, 0.75),
        NoiseLevel.Medium => new(0.6, 30, mode.RetroGraceUnits, 1.0),
        NoiseLevel.High => new(mode.Mode == Mode.Gaming ? 0.9 : 0.85, 20, mode.RetroGraceUnits, 1.0),
        _ => null,
    };

    /// <summary>Latency the plugin adds, in milliseconds (fixed 30 ms plus retroactive grace).</summary>
    public static int LatencyMs(Settings s) => 30 + 10 * Math.Clamp(s.RetroactiveGrace, 0, 10);

    /// <summary>
    /// The plugin state as JUCE writes it (AudioProcessor::copyXmlToBinary): little-endian
    /// magic 0x21324356, the UTF-8 length of the XML, the XML, and a terminating zero.
    /// </summary>
    public static byte[] Chunk(Settings s)
    {
        var inv = CultureInfo.InvariantCulture;
        string xml =
            "<RNNoise>" +
            $"<PARAM id=\"vad_threshold\" value=\"{Math.Clamp(s.VadThreshold, 0, 1).ToString("0.###", inv)}\"/>" +
            $"<PARAM id=\"vad_grace_period\" value=\"{Math.Clamp(s.GracePeriod, 0, 500)}\"/>" +
            $"<PARAM id=\"vad_retroactive_grace_period\" value=\"{Math.Clamp(s.RetroactiveGrace, 0, 10)}\"/>" +
            $"<PARAM id=\"mix\" value=\"{Math.Clamp(s.Mix, 0, 1).ToString("0.###", inv)}\"/>" +
            "</RNNoise>";
        var text = Encoding.UTF8.GetBytes(xml);
        var data = new byte[8 + text.Length + 1];
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(0), 0x21324356);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), text.Length);
        text.CopyTo(data, 8);
        return data;
    }

    /// <summary>Puts the plugin and its license next to Equalizer APO's config. Returns the DLL's full path.</summary>
    public static string Install(string apoConfigPath)
    {
        var dll = PluginFiles.Install(apoConfigPath, ResourceName, DllName, DllSha256);
        var license = Path.Combine(PluginFiles.Dir(apoConfigPath), "RNNOISE-LICENSE.txt");
        if (!File.Exists(license))
        {
            using var src = PluginFiles.Resource(LicenseResource);
            using var dst = File.Create(license);
            src.CopyTo(dst);
        }
        return dll;
    }
}
