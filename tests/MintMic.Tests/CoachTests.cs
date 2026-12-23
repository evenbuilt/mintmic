using MintMic.Analysis;
using MintMic.Core;
using static MintMic.Tests.Synth;

namespace MintMic.Tests;

/// <summary>What the mic coach hears in a room, and when it speaks up.</summary>
public class CoachTests
{
    /// <summary>The same words in a room that rings this long.</summary>
    static float[] InRoom(float[] dry, double seconds, double wet = 0.6)
    {
        var rng = new Random(5);
        // Many echoes at random moments, dying away at the room's speed.
        var taps = Enumerable.Range(0, 400).Select(_ => rng.NextDouble() * seconds)
            .Select(t => (At: (int)((0.004 + t) * Fs), Gain: (float)((rng.Next(2) * 2 - 1) * wet * Math.Pow(10, -3 * t / seconds) * 0.25))).ToArray();
        var y = (float[])dry.Clone();
        foreach (var (at, gain) in taps)
            for (int i = at; i < y.Length; i++) y[i] += dry[i - at] * gain;
        return y;
    }

    /// <summary>Words with pauses between them, as people talk. A room can only be heard once a word has ended.</summary>
    static float[] Words(int seed)
    {
        var y = Voice(12, -25, seed);
        for (int i = 0; i < y.Length; i++)
        {
            double t = i / (double)Fs % 1.2;
            y[i] *= (float)Math.Clamp(Math.Min(t, 0.7 - t) / 0.04, 0, 1);
        }
        return y;
    }

    static Measurements Measure(float[] speech, double noiseDb = -70) => Analyzer.Analyze(Pink(4, noiseDb), Mix(speech, Pink(speech.Length / (double)Fs, noiseDb)), Fs);

    [Fact]
    public void A_ringing_room_is_told_from_a_dry_one()
    {
        foreach (var seed in new[] { 1, 2, 3 })
        {
            var voice = Words(seed);
            var dry = Measure(voice);
            var ringing = Measure(InRoom(voice, 1.0));
            Assert.True(dry.EchoMs is null or < Sound.EchoFromMs, $"dry {dry.EchoMs}");
            Assert.True(ringing.EchoMs >= Coach.EchoMs, $"seed {seed}: dry {dry.EchoMs}, ringing {ringing.EchoMs}");
            Assert.False(Sound.FromTuning(dry, Mode.Podcast).Echo.On);
            Assert.True(Sound.FromTuning(ringing, Mode.Podcast).Echo.On);
        }
    }

    [Fact]
    public void Says_one_useful_thing_or_nothing()
    {
        var good = new Measurements { SnrDb = 40, EchoMs = 200 };
        Assert.Null(Coach.For(good));
        Assert.Null(Coach.For(good with { EchoMs = null }));
        Assert.Contains("echoes", Coach.For(good with { EchoMs = 800 })!.Title);
        Assert.Contains("closer", Coach.For(good with { SnrDb = 18, EchoMs = 800 })!.Title);
        Assert.Contains("closer", Coach.For(good with { SnrDb = 12 })!.Title);
        Assert.Contains("loud", Coach.For(good with { SnrDb = 12, SteadyNoise = true })!.Title);
        Assert.Contains("Echo reduction", Coach.For(good with { EchoMs = 800 }, removesEcho: true)!.Text);
    }
}
