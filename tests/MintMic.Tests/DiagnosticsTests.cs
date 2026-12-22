using MintMic.Analysis;
using MintMic.Apo;
using MintMic.Audio.Dsp;
using MintMic.Core;
using MintMic.Diagnostics;

namespace MintMic.Tests;

/// <summary>The buzz hunt itself has to be trustworthy: known faults go in, the right answer comes out.</summary>
public class SignalCheckTests
{
    const int Fs = Synth.Fs;
    static float[] Tone(double hz, double db, double seconds = 6) =>
        Enumerable.Range(0, (int)(seconds * Fs)).Select(i => (float)(Math.Pow(10, db / 20) * Math.Sin(2 * Math.PI * hz * i / Fs))).ToArray();

    [Fact]
    public void Room_noise_has_no_tones_clicks_or_gaps()
    {
        for (int seed = 1; seed <= 6; seed++)
        {
            var r = SignalCheck.Analyze(Synth.Pink(6, -55, seed), Fs);
            Assert.Empty(r.Tones);
            Assert.Equal(0, r.Clicks);
            Assert.Equal(0, r.Gaps);
            Assert.InRange(r.RmsDb, -56, -54);
        }
    }

    [Theory]
    [InlineData(60)]
    [InlineData(50)]
    [InlineData(1000)]
    public void Finds_a_buzz_and_names_its_family(double hz)
    {
        var x = Synth.Mix(Synth.Pink(6, -60), Tone(hz, -62), Tone(hz * 2, -66), Tone(hz * 3, -70));
        var r = SignalCheck.Analyze(x, Fs);
        Assert.NotEmpty(r.Families);
        Assert.Equal(hz, r.Families[0].BaseHz);
        Assert.InRange(r.Families[0].LevelDb, -67, -62); // a sine at -62 dBFS peak is -65 dB RMS
    }

    [Fact]
    public void Counts_clicks_and_gaps()
    {
        var x = Synth.Pink(6, -55);
        foreach (var at in new[] { 1.0, 2.5, 4.0 }) x[(int)(at * Fs)] += 0.2f;
        Assert.Equal(3, SignalCheck.CountClicks(x, Fs));

        var y = Synth.Pink(6, -55);
        foreach (var at in new[] { 1.0, 3.0 }) Array.Clear(y, (int)(at * Fs), 480);
        Assert.Equal(2, SignalCheck.CountGaps(y, Fs));
    }
}

public class VoiceCutTests
{
    [Fact]
    public void Counts_cuts_in_speech_but_not_a_gate_closing_in_a_pause()
    {
        const int fs = Synth.Fs;
        // Steady "voice" for 2 s, a 1 s pause, then 2 s more, over quiet room noise.
        var voice = Enumerable.Range(0, fs * 5).Select(i => i / fs == 2 ? 0f : (float)(0.05 * Math.Sin(2 * Math.PI * 200 * i / fs))).ToArray();
        var raw = Synth.Mix(voice, Synth.Pink(5, -60));
        var gated = raw.ToArray();
        Array.Clear(gated, fs * 2 + fs / 5, fs / 2); // in the pause: fine
        Assert.Equal(0, SignalCheck.VoiceCuts(raw, gated, fs));
        Array.Clear(gated, fs, fs / 20);             // 50 ms out of a word
        Array.Clear(gated, fs * 4, fs / 20);
        Assert.Equal(2, SignalCheck.VoiceCuts(raw, gated, fs));
    }
}

public class VerdictTests
{
    const int Fs = Synth.Fs;
    static float[] Room(int seed = 1) => Synth.Pink(5, -58, seed);
    static float[] Buzz(double hz, double db) => Synth.Mix(Synth.Hum(5, hz, db));

    static StageNumbers Stage(string key, float[] quiet, float[]? raw = null, float[]? speech = null, int drops = 0) =>
        new(key, key, SignalCheck.Analyze(quiet, Fs), SignalCheck.Analyze(raw ?? Room(9), Fs), speech is null ? null : SignalCheck.Analyze(speech, Fs), drops);

    [Fact]
    public void Muted_mic_is_not_mistaken_for_a_clean_one() =>
        Assert.Equal(Cause.MicSilent, Verdict.For(new[] { Stage("off", new float[Fs * 5]), Stage("full", new float[Fs * 5]) }).Cause);

    [Fact]
    public void Blames_the_single_stage_that_creates_a_tone()
    {
        var bad = Synth.Mix(Room(2), Buzz(100, -55));
        var v = Verdict.For(new[] { Stage("off", Room()), Stage("gain", Room(3)), Stage("noise", bad), Stage("full", bad) });
        Assert.Equal(Cause.StageAdds, v.Cause);
        Assert.StartsWith("noise ", v.Detail);
    }

    [Fact]
    public void Hum_in_the_mic_is_reported_as_already_there_with_what_to_check()
    {
        var hum = Synth.Mix(Room(), Buzz(60, -55));
        var v = Verdict.For(new[] { Stage("off", hum, hum), Stage("full", Synth.Gain(hum, 12), hum) });
        Assert.Equal(Cause.AlreadyThere, v.Cause);
        Assert.Contains("60 Hz", v.Detail);
        Assert.Contains("12 dB louder", v.Detail);
        Assert.Equal(4, v.Notes.Count); // gain, cable, USB port, power
    }

    [Fact]
    public void A_tone_that_starts_in_the_room_mid_run_does_not_blame_a_stage()
    {
        var during = Synth.Mix(Room(2), Buzz(60, -55));
        var v = Verdict.For(new[] { Stage("off", Room()), Stage("gain", during, raw: during), Stage("full", Room(3)) });
        Assert.NotEqual(Cause.StageAdds, v.Cause);
    }

    [Fact]
    public void Plain_boost_without_a_tone_is_called_what_it_is()
    {
        var v = Verdict.For(new[] { Stage("off", Room()), Stage("gain", Synth.Gain(Room(2), 13)), Stage("full", Synth.Gain(Room(3), 11)) });
        Assert.Equal(Cause.NoiseRaised, v.Cause);
        Assert.StartsWith("No steady tone, but gain", v.Detail);
    }

    [Fact]
    public void Lost_audio_is_reported() =>
        Assert.Equal(Cause.Dropouts, Verdict.For(new[] { Stage("off", Room(), drops: 4), Stage("full", Room(2)) }).Cause);

    [Fact]
    public void Quiet_mic_and_neutral_chain_is_clean() =>
        Assert.Equal(Cause.Clean, Verdict.For(new[] { Stage("off", Room()), Stage("full", Room(2)) }).Cause);
}

/// <summary>Runs only where Equalizer APO is installed and MintMic is hooked into it.</summary>
public sealed class EngineFactAttribute : FactAttribute
{
    public EngineFactAttribute()
    {
        if (!ApoBench.Available) Skip = "Needs Equalizer APO with MintMic set up.";
    }
}

/// <summary>
/// The real engine, the real noise removal plugin and every stage, fed signals known to be clean.
/// Anything that comes out and didn't go in was made by the chain.
/// </summary>
[Collection("Engine")] // one config file on this PC
public class ChainTests
{
    const int Fs = Synth.Fs;
    const string Mic = "{0.0.1.00000000}.{00000000-0000-0000-0000-000000000001}";

    /// <summary>A mic with rumble, hum and noise, so its tuning uses every stage, and a large boost.</summary>
    static IReadOnlyList<ChainStage> Stages()
    {
        var quiet = Synth.Mix(Synth.Pink(4, -56), Synth.Hum(4, 60, -55), Synth.Rumble(4, -48));
        var mic = new MicSettings { Name = "Test mic", Mode = Mode.Gaming, Measurements = Analyzer.Analyze(quiet, Synth.Mix(Synth.Voice(8, -32), Synth.Pink(8, -56)), Fs) };
        var stages = ChainStage.For(Mic, mic);
        Assert.Contains(stages, s => s.Key == "noise");
        Assert.NotNull(stages[^1].Chain!.Noise);

        // The same mic again with every stage of MintMic's own plugin switched on.
        var tuned = mic.Tuned(Mode.Gaming)!;
        mic.For(Mode.Gaming).Sound = tuned with
        {
            Gate = tuned.Gate with { On = true },
            DeEsser = tuned.DeEsser with { On = true },
            Compressor = tuned.Compressor with { On = true },
            VolumeDb = 3,
        };
        var all = ChainStage.For(Mic, mic);
        return stages.Append(all.Single(s => s.Key == "voice") with { Title = "Every voice stage" })
            .Append(all[^1] with { Key = "everything", Title = "Everything on" }).ToList();
    }

    static void ForEachStage(float[] input, Action<ChainStage, float[]> check)
    {
        using var bench = new ApoBench();
        foreach (var stage in Stages())
        {
            var y = bench.Run(input, Fs, stage.Chain);
            Assert.Equal(input.Length, y.Length);
            check(stage, y);
        }
    }

    [EngineFact]
    public void Silence_stays_silent() => ForEachStage(new float[Fs * 4], (stage, y) =>
        Assert.True(y.All(v => Math.Abs(v) < 1e-6), $"{stage.Title} made sound out of silence"));

    [EngineFact]
    public void A_clean_tone_gains_no_other_tones_clicks_or_gaps()
    {
        var tone = Enumerable.Range(0, Fs * 6).Select(i => (float)(0.03 * Math.Sin(2 * Math.PI * 997.0 * i / Fs))).ToArray();
        var before = SignalCheck.Analyze(tone, Fs);
        ForEachStage(tone, (stage, y) =>
        {
            // The first second is noise removal deciding that a pure tone isn't a voice.
            var r = SignalCheck.Analyze(y[Fs..], Fs);
            var added = SignalCheck.NewTones(before, r).Where(t => t.LevelDb > -100).ToList();
            Assert.True(added.Count == 0, $"{stage.Title} added {string.Join(", ", added.Select(t => $"{t.Hz} Hz at {t.LevelDb} dB"))}");
            Assert.True(r.Clicks == 0, $"{stage.Title} clicked {r.Clicks} times");
            Assert.True(r.Gaps == 0, $"{stage.Title} dropped out {r.Gaps} times");
        });
    }

    [EngineFact]
    public void Block_size_does_not_change_the_sound()
    {
        // Noise removal works in 480-sample frames; Windows doesn't always deliver exactly that.
        var x = Synth.Mix(Synth.Voice(6, -30), Synth.Pink(6, -56));
        using var bench = new ApoBench();
        foreach (var stage in Stages().Where(s => s.Key is "noise" or "full" or "everything"))
        {
            var expected = bench.Run(x, Fs, stage.Chain, 480);
            double level = expected.Sum(v => v * (double)v);
            // 441 isn't a multiple of anything the plugin uses, so its gate fades land a hair differently.
            foreach (var (block, limitDb) in new[] { (128, -90.0), (512, -90), (1056, -90), (441, -50) })
            {
                var y = bench.Run(x, Fs, stage.Chain, block);
                double off = y.Zip(expected).Sum(p => (p.First - p.Second) * (double)(p.First - p.Second));
                double db = 10 * Math.Log10(off / level + 1e-20);
                Assert.True(db < limitDb, $"{stage.Title}: {block}-sample blocks change the sound by {db:0} dB");
            }
        }
    }

    [EngineFact]
    public void Nothing_ever_gets_past_the_limiter()
    {
        // Shouting into a sound that adds far too much, with sudden jumps in level.
        var x = Synth.Voice(4, -14);
        for (int i = Fs; i < Fs * 2; i++) x[i] *= 4;
        var loud = new MicChain(Mic, "Loud", new[] { new EqBand(FilterKind.LowShelf, 200, 6, 0.707, "Warmth") }, 20, null,
            After: new VoicePlugin.Settings(VolumeDb: 12, Limiter: new(true, -6)));
        using var bench = new ApoBench();
        double Peak(float[] y) => 20 * Math.Log10(y.Max(Math.Abs));
        // Whatever else is in this PC's config comes after MintMic, so measure what it does by itself.
        var tone = Enumerable.Range(0, Fs).Select(i => (float)(0.1 * Math.Sin(2 * Math.PI * 1000 * i / Fs))).ToArray();
        double rest = Peak(bench.Run(tone, Fs, null)) - Peak(tone);
        Assert.InRange(Peak(bench.Run(x, Fs, loud)) - rest, -7, -5);
    }

    [EngineFact]
    public void The_voice_plugin_adds_exactly_the_delay_the_dashboard_shows()
    {
        var x = Synth.Voice(3, -30);
        var chain = new MicChain(Mic, "Delay", Array.Empty<EqBand>(), 0, null, After: new VoicePlugin.Settings(Limiter: new(true, -1)));
        using var bench = new ApoBench();
        var y = bench.Run(x, Fs, chain);
        int best = Enumerable.Range(0, 400).MinBy(d => Enumerable.Range(Fs, Fs).Sum(i => Math.Pow(y[i + d] - x[i], 2)));
        Assert.Equal(chain.LatencyMs, best * 1000.0 / Fs, 0.05);
    }

    [EngineFact]
    public void Speech_is_never_cut_to_dead_silence_mid_word()
    {
        var x = Synth.Mix(Synth.Voice(8, -30), Synth.Pink(8, -55));
        ForEachStage(x, (stage, y) =>
        {
            int cuts = SignalCheck.VoiceCuts(x, y, Fs);
            Assert.True(cuts == 0, $"{stage.Title} cut the voice {cuts} times");
        });
    }
}
