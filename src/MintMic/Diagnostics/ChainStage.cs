using MintMic.Analysis;
using MintMic.Apo;
using MintMic.Core;

namespace MintMic.Diagnostics;

/// <summary>One state to record the mic in. A null chain means MintMic writes nothing at all for it.</summary>
public sealed record ChainStage(string Key, string Title, MicChain? Chain)
{
    /// <summary>
    /// App off, app on but doing nothing, each stage of the mic's own sound by itself, then the whole chain.
    /// Clean-up stages the sound doesn't use are still included, with the values MintMic would give them.
    /// </summary>
    public static IReadOnlyList<ChainStage> For(string micId, MicSettings mic, Extras? extras = null)
    {
        var sound = mic.SoundFor(mic.Mode) ?? throw new InvalidOperationException("Tune the mic first.");
        var full = mic.Chain(micId, extras)!;
        var nothing = new MicChain(micId, mic.Name, Array.Empty<EqBand>(), 0, null);

        var list = new List<ChainStage>
        {
            new("off", "App off", null),
            new("bypass", "App on, everything bypassed", nothing),
            new("highpass", "High-pass only", nothing with { Bands = new[] { sound.Switch(StageKind.HighPass, true).HighPassBand! } }),
            new("hum", "Hum removal only", nothing with { Bands = sound.Switch(StageKind.Hum, true).HumBands.ToList() }),
        };
        if (mic.NoiseAvailable)
            list.Add(new("noise", $"Noise removal only ({sound.Noise.Strength})", nothing with
            {
                Noise = RnNoise.For(sound.Noise.Strength, ModeTarget.For(mic.Mode)), Studio = full.Studio, StudioNoiseDb = full.StudioNoiseDb,
            }));
        list.Add(new("tone", "Tone EQ only", nothing with { Bands = sound.ToneBands.ToList() }));
        list.Add(new("gain", $"Level only ({full.PreampDb:+0.#;-0.#;0} dB)", nothing with { PreampDb = full.PreampDb }));
        if (full.NeedsVoice)
            list.Add(new("voice", "MintMic's own stages only", nothing with { Before = full.Before, After = full.After }));
        list.Add(new("full", "Your full chain", full));
        return list;
    }
}
