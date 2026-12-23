using System.Globalization;
using System.Text;
using MintMic.Analysis;
using MintMic.Apo;

namespace MintMic.Engine;

/// <summary>A sound in the words the engine reads (Settings::parse in native\mintmic-engine\src\chain.rs).</summary>
public static class EngineSound
{
    /// <summary>The mic itself, untouched.</summary>
    public const string Off = "off";

    public static string For(MicChain chain)
    {
        var s = new StringBuilder("on");
        // The same order as everywhere: rumble and hum before noise removal, tone after it.
        foreach (var b in chain.Bands) s.Append(Cleans(b) ? " clean=" : " tone=").Append(Band(b));
        if (chain is { Studio: true, StudioNoiseDb: { } limit }) s.Append(" deep=").Append(Num(limit));
        else if (chain.Noise is { } n)
            // The engine hears a word 10 ms before it plays it, so it needs no extra delay to keep its start.
            s.Append(" noise=").Append(Num(n.VadThreshold)).Append(':').Append(n.GracePeriod).Append(':').Append(Num(n.Mix));
        if (chain.Before is { DoesNothing: false } before) s.Append(" gate=").Append(Convert.ToHexString(VoicePlugin.Chunk(before)));
        s.Append(" gain=").Append(Num(chain.PreampDb));
        if (chain.After is { DoesNothing: false } after) s.Append(" voice=").Append(Convert.ToHexString(VoicePlugin.Chunk(after)));
        return s.ToString();
    }

    static bool Cleans(EqBand b) => b.Kind == FilterKind.HighPass || b.Purpose == Tuner.HumPurpose;

    static string Band(EqBand b) => (b.Kind switch
    {
        FilterKind.HighPass => "hp",
        FilterKind.LowShelf => "ls",
        FilterKind.HighShelf => "hs",
        _ => "pk",
    }) + $":{Num(b.FreqHz)}:{Num(b.GainDb)}:{Num(b.Q)}";

    static string Num(double v) => (double.IsFinite(v) ? v : 0).ToString("0.####", CultureInfo.InvariantCulture);
}
