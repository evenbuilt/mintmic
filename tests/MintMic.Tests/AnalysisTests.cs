using MintMic.Analysis;
using MintMic.Audio.Dsp;
using MintMic.Core;
using Xunit.Abstractions;
using static MintMic.Tests.Synth;

namespace MintMic.Tests;

public class AnalysisTests(ITestOutputHelper log)
{
    const double QuietSeconds = 4, ReadSeconds = 10;

    // ---------- scenarios

    /// <summary>A decent USB mic in a quiet room.</summary>
    static (float[] Noise, float[] Speech) Clean(int seed = 1, int fs = Fs)
    {
        var room = Pink(QuietSeconds + ReadSeconds, -78, seed + 50, fs);
        var noise = room[..(int)(QuietSeconds * fs)];
        var speech = Mix(Voice(ReadSeconds, -22, seed, fs), room[(int)(QuietSeconds * fs)..]);
        return (noise, speech);
    }

    static (float[] Noise, float[] Speech) WithBackground(float[] background, double voiceDb = -22, int seed = 1)
    {
        var noise = background[..(int)(QuietSeconds * Fs)];
        var speech = Mix(Voice(ReadSeconds, voiceDb, seed), background[(int)(QuietSeconds * Fs)..]);
        return (noise, speech);
    }

    static float[] Room(double db = -78) => Pink(QuietSeconds + ReadSeconds, db, 61);

    Measurements Measure((float[] Noise, float[] Speech) take, int fs = Fs)
    {
        var m = Analyzer.Analyze(take.Noise, take.Speech, fs);
        log.WriteLine($"floor {m.NoiseFloorDb} speech {m.SpeechDb} peak {m.PeakDb} snr {m.SnrDb} active {m.SpeechSeconds}s clips {m.ClipEvents}");
        log.WriteLine($"rumble {m.Rumble} ({m.RumbleDb}) hum {(m.Hum is null ? "-" : $"{m.Hum.BaseHz} [{string.Join(",", m.Hum.ProminenceDb)}]")} clicks {m.Clicks} steady {m.SteadyNoise}");
        log.WriteLine("voice  " + string.Join(" ", m.BandHz.Select((f, b) => $"{f}:{m.VoiceRelativeDb[b]:0.0}")));
        log.WriteLine("bandSNR " + string.Join(" ", m.BandHz.Select((f, b) => $"{f}:{m.BandSnrDb[b]:0}")));
        return m;
    }

    TuneResult TuneAndLog(Measurements m, Mode mode)
    {
        var r = Tuner.Tune(m, mode);
        log.WriteLine($"[{mode}] issue {r.Issue} noise {r.Noise} preamp {r.PreampDb} expected {r.ExpectedSpeechDb}");
        foreach (var b in r.Bands) log.WriteLine($"   {b.Kind} {b.FreqHz:0} Hz {b.GainDb:+0.0;-0.0} dB Q {b.Q} ({b.Purpose})");
        foreach (var f in r.Findings) log.WriteLine($"   - {f.Kind}: {f.Text}");
        return r;
    }

    static bool HasBand(TuneResult r, string purpose) => r.Bands.Any(b => b.Purpose == purpose);

    // ---------- the five required cases

    [Fact]
    public void Clean_recording_is_healthy_and_left_mostly_alone()
    {
        var m = Measure(Clean());
        Assert.InRange(m.NoiseFloorDb, -81, -75);
        Assert.InRange(m.SpeechDb, -25, -21); // synthesized at -22 active; "active" is defined a little differently
        Assert.True(m.SpeechSeconds > 4, "should find several seconds of speech");
        Assert.Null(m.Hum);
        Assert.False(m.Rumble);
        Assert.False(m.Clicks);
        Assert.False(m.SteadyNoise);
        Assert.Equal(0, m.ClipEvents);

        foreach (var mode in Enum.GetValues<Mode>())
        {
            var r = TuneAndLog(m, mode);
            Assert.Equal(GainIssue.None, r.Issue);
            Assert.True(r.NoiseAvailable);
            AssertWithinCap(r);
        }
        Assert.Equal(NoiseLevel.Off, Tuner.Tune(m, Mode.Podcast).Noise);
        Assert.Equal(NoiseLevel.Medium, Tuner.Tune(m, Mode.Gaming).Noise);
    }

    [Fact]
    public void Noisy_room_gets_strong_noise_removal_and_no_high_boost()
    {
        var m = Measure(WithBackground(Fan(QuietSeconds + ReadSeconds, -50)));
        Assert.InRange(m.NoiseFloorDb, -53, -47);
        Assert.True(m.SteadyNoise, "a fan is steady noise");
        Assert.InRange(m.SnrDb, 22, 32);

        Assert.Equal(NoiseLevel.High, Tuner.Tune(m, Mode.Gaming).Noise);
        Assert.Equal(NoiseLevel.High, Tuner.Tune(m, Mode.Streaming).Noise);
        Assert.True(Tuner.Tune(m, Mode.Podcast).Noise <= NoiseLevel.Medium, "podcast stays light");

        foreach (var mode in Enum.GetValues<Mode>())
        {
            var r = TuneAndLog(m, mode);
            // No shelf or peak may lift anything above 5 kHz on a noisy recording.
            foreach (var b in r.Bands.Where(b => b.Kind != FilterKind.HighPass && b.GainDb > 0))
                Assert.True(Tuner.ResponseDb(new[] { b }, 8000, Fs) < 1.5, $"{b.Purpose} boosts highs on a noisy take");
            Assert.False(HasBand(r, "Air"));
            AssertWithinCap(r);
        }
    }

    [Theory]
    [InlineData(60.0)]
    [InlineData(50.0)]
    public void Hum_is_found_at_the_right_mains_frequency_and_notched(double mains)
    {
        var bg = Mix(Room(), Hum(QuietSeconds + ReadSeconds, mains, -52));
        var m = Measure(WithBackground(bg));
        Assert.NotNull(m.Hum);
        Assert.Equal(mains, m.Hum!.BaseHz);

        var r = TuneAndLog(m, Mode.YouTube);
        var notches = r.Bands.Where(b => b.Purpose == "Hum notch").ToList();
        Assert.NotEmpty(notches);
        Assert.Contains(notches, b => Math.Abs(b.FreqHz - mains) < 0.5 || Math.Abs(b.FreqHz - 3 * mains) < 0.5);
        Assert.All(notches, b => Assert.Equal(0, b.FreqHz % mains, 6));
        Assert.All(notches, b => Assert.InRange(b.GainDb, -Tuner.MaxMoveDb, 0));
        Assert.Contains(r.Findings, f => f.Text.Contains($"{mains:0} Hz"));
    }

    [Fact]
    public void Clipped_recording_asks_to_lower_gain()
    {
        var (noise, speech) = Clean();
        var hot = Clip(Gain(speech, 24)); // peaks well past full scale
        var m = Measure((noise, hot));
        Assert.True(m.ClipEvents >= Tuner.ClipEventLimit, $"expected clipping, got {m.ClipEvents}");
        var r = TuneAndLog(m, Mode.Streaming);
        Assert.Equal(GainIssue.Clipping, r.Issue);
    }

    [Fact]
    public void Clean_loud_recording_is_not_called_clipped()
    {
        var (noise, speech) = Clean();
        double peak = speech.Max(v => Math.Abs(v));
        var loud = Gain(speech, -20 * Math.Log10(peak) - 0.5); // peaks at -0.5 dBFS, no flat tops
        var m = Measure((noise, loud));
        Assert.True(m.ClipEvents < Tuner.ClipEventLimit);
        Assert.Equal(GainIssue.None, Tuner.Tune(m, Mode.Streaming).Issue);
    }

    [Fact]
    public void Too_quiet_recording_asks_to_raise_gain()
    {
        var room = Room(-92);
        var m = Measure(WithBackground(room, voiceDb: -50));
        var r = TuneAndLog(m, Mode.Gaming);
        Assert.Equal(GainIssue.TooQuiet, r.Issue);
    }

    // ---------- other real-world cases

    [Fact]
    public void Silence_where_speech_should_be_is_reported()
    {
        var room = Room();
        var m = Measure((room[..(int)(QuietSeconds * Fs)], room[(int)(QuietSeconds * Fs)..]));
        Assert.Equal(GainIssue.NoSpeech, Tuner.Tune(m, Mode.Gaming).Issue);
    }

    [Fact]
    public void Rumble_raises_the_high_pass()
    {
        var bg = Mix(Room(), Rumble(QuietSeconds + ReadSeconds, -48));
        var m = Measure(WithBackground(bg));
        Assert.True(m.Rumble);
        var clean = Tuner.Tune(Measure(Clean()), Mode.Gaming).Bands.Single(b => b.Kind == FilterKind.HighPass);
        var r = TuneAndLog(m, Mode.Gaming);
        var hp = r.Bands.Single(b => b.Kind == FilterKind.HighPass);
        Assert.True(hp.FreqHz > clean.FreqHz, "rumble should raise the high-pass");
        Assert.Contains(r.Findings, f => f.Text.Contains("rumble", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Keyboard_clicks_are_noticed()
    {
        var bg = Mix(Room(), Clicks(QuietSeconds + ReadSeconds, -30));
        var m = Measure(WithBackground(bg));
        Assert.True(m.Clicks);
        Assert.False(m.SteadyNoise);
    }

    [Fact]
    public void Muddy_voice_gets_a_mud_cut()
    {
        var (noise, speech) = Clean();
        var muddy = Filter(speech, Biquad.Peaking(Fs, 300, 1.0, 8));
        var m = Measure((noise, muddy));
        var r = TuneAndLog(m, Mode.Streaming);
        Assert.Contains(r.Bands, b => b.Purpose == "Mud cut" && b.GainDb < -1);
        AssertWithinCap(r);
    }

    [Fact]
    public void Dull_voice_gets_clarity_when_the_room_is_quiet()
    {
        var (noise, speech) = Clean();
        var dull = Filter(speech, Biquad.HighShelf(Fs, 2000, -9));
        var m = Measure((noise, dull));
        var r = TuneAndLog(m, Mode.YouTube);
        Assert.Contains(r.Bands, b => b.Purpose == "Clarity" && b.GainDb > 1);
        AssertWithinCap(r);
    }

    [Fact]
    public void Noise_removal_is_off_at_44_1_kHz()
    {
        const int fs = 44100;
        var m = Measure(Clean(fs: fs), fs);
        var r = TuneAndLog(m, Mode.Gaming);
        Assert.False(r.NoiseAvailable);
        Assert.Equal(NoiseLevel.Off, r.Noise);
        Assert.Contains(r.Findings, f => f.Text.Contains("48 kHz"));
    }

    [Fact]
    public void Manual_noise_level_overrides_auto()
    {
        var m = Measure(Clean());
        Assert.Equal(NoiseLevel.High, Tuner.Tune(m, Mode.Podcast, noiseOverride: NoiseLevel.High).Noise);
    }

    // ---------- the EQ actually helps

    public static TheoryData<string, Mode> Cases()
    {
        var d = new TheoryData<string, Mode>();
        foreach (var s in new[] { "clean", "muddy", "dull", "bright" })
            foreach (var mode in Enum.GetValues<Mode>())
                d.Add(s, mode);
        return d;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Applying_the_eq_moves_the_voice_toward_the_target(string scenario, Mode mode)
    {
        var (noise, speech) = Clean(seed: 3);
        speech = scenario switch
        {
            "muddy" => Filter(speech, Biquad.Peaking(Fs, 300, 1.0, 8)),
            "dull" => Filter(speech, Biquad.HighShelf(Fs, 2000, -9)),
            "bright" => Filter(speech, Biquad.Peaking(Fs, 5500, 1.5, 8)),
            _ => speech,
        };
        var before = Measure((noise, speech));
        var r = TuneAndLog(before, mode);

        // Fresh filters for each signal so state doesn't carry over.
        var after = Analyzer.Analyze(
            Filter(noise, r.Bands.Select(b => b.ToBiquad(Fs)).ToArray()),
            Filter(speech, r.Bands.Select(b => b.ToBiquad(Fs)).ToArray()), Fs);

        double e0 = Error(before, mode), e1 = Error(after, mode);
        log.WriteLine($"distance to target: {e0:0.00} dB -> {e1:0.00} dB");
        Assert.True(e1 <= e0 + 0.25, $"EQ made it worse: {e0:0.00} -> {e1:0.00}");
        if (scenario != "clean") Assert.True(e1 < e0 - 0.5, $"EQ should clearly help a {scenario} voice: {e0:0.00} -> {e1:0.00}");
    }

    /// <summary>
    /// Shape distance (dB) from the mode's target over 250 Hz to 10 kHz: the RMS of the
    /// per-band difference after removing its mean, so overall level doesn't count.
    /// </summary>
    static double Error(Measurements m, Mode mode) => Tuner.ShapeDistance(m, ModeTarget.For(mode));

    // ---------- the analyzer measures what is really there

    [Fact]
    public void Analyzer_reads_a_known_spectrum_correctly()
    {
        // Pink noise has equal energy per octave, so every band reads the same before shaping.
        // Shape it with a known EQ and the measured bands must follow that EQ's response.
        var shaping = new[] { Biquad.Peaking(Fs, 400, 1.2, 6), Biquad.HighShelf(Fs, 5000, -8) };
        var noise = Pink(4, -90, 3);
        var talk = Filter(Pink(10, -20, 5), shaping);
        var m = Measure((noise, talk));
        double at1k = shaping.Sum(b => b.ResponseDb(1000, Fs));
        for (int b = 0; b < m.BandHz.Length; b++)
        {
            double f = m.BandHz[b];
            if (f > 12000) continue;
            // Average the filter over the band, as the analyzer does, in power.
            double lo = f / Math.Pow(2, 1.0 / 3), hi = f * Math.Pow(2, 1.0 / 3), p = 0;
            int k = 0;
            for (double x = lo; x <= hi; x *= 1.01, k++) p += Math.Pow(10, shaping.Sum(s => s.ResponseDb(x, Fs)) / 10);
            double expected = 10 * Math.Log10(p / k) - at1k;
            Assert.True(Math.Abs(m.VoiceRelativeDb[b] - expected) < 1.0,
                $"{f} Hz: measured {m.VoiceRelativeDb[b]:0.0}, expected {expected:0.0}");
        }
    }

    [Fact]
    public void Analyzer_reads_levels_correctly()
    {
        var noise = Pink(4, -63, 3);
        var talk = Mix(Pink(10, -18, 5), Pink(10, -63, 9));
        var m = Measure((noise, talk));
        Assert.InRange(m.NoiseFloorDb, -64.5, -62);
        Assert.InRange(m.SpeechDb, -18.6, -17.4);
    }

    [Fact]
    public void Synthetic_voice_is_close_to_a_real_long_term_speech_spectrum()
    {
        // Guards the realism of every other test here: Byrne et al. (1994) within 4 dB.
        var m = Measure(Clean());
        for (int b = 0; b < m.BandHz.Length; b++)
        {
            if (m.BandHz[b] > 10000) continue;
            Assert.True(Math.Abs(m.VoiceRelativeDb[b] - ModeTarget.Neutral[b]) <= 4,
                $"{m.BandHz[b]} Hz: synth {m.VoiceRelativeDb[b]:0.0} vs Byrne {ModeTarget.Neutral[b]}");
        }
    }

    // ---------- level

    [Theory]
    [InlineData(-34.0)]
    [InlineData(-22.0)]
    [InlineData(-14.0)]
    public void Preamp_lands_near_target_without_going_over_the_ceiling(double inputDb)
    {
        var (noise, speech) = Clean();
        speech = Gain(speech, inputDb + 22);
        var m = Measure((noise, speech));
        foreach (var mode in Enum.GetValues<Mode>())
        {
            var r = TuneAndLog(m, mode);
            var t = ModeTarget.For(mode);
            var chain = r.Bands.Select(b => b.ToBiquad(Fs)).ToArray();
            var outp = Gain(Filter(speech, chain), r.PreampDb);
            double peak = 20 * Math.Log10(outp.Max(v => Math.Abs(v)));
            var after = Analyzer.Analyze(noise, outp, Fs);
            log.WriteLine($"   out speech {after.SpeechDb} peak {peak:0.0}");
            log.WriteLine($"   near-peak {after.NearPeakDb}");
            Assert.True(peak <= Tuner.TruePeakCeilingDb + 1, $"peak {peak:0.0} dBFS risks clipping");
            Assert.True(after.NearPeakDb <= t.PeakCeilingDb + 1, $"near-peaks {after.NearPeakDb} over ceiling {t.PeakCeilingDb}");
            Assert.True(after.SpeechDb <= t.TargetSpeechDb + 1.5, "louder than target");
            // Either on target, or held back by one of the peak limits.
            bool held = peak >= Tuner.TruePeakCeilingDb - 2 || after.NearPeakDb >= t.PeakCeilingDb - 2;
            Assert.True(after.SpeechDb >= t.TargetSpeechDb - 2 || held,
                $"speech {after.SpeechDb} too far under {t.TargetSpeechDb} with peaks only at {peak:0.0}");
        }
    }

    static void AssertWithinCap(TuneResult r)
    {
        foreach (var b in r.Bands)
            Assert.InRange(b.GainDb, -Tuner.MaxMoveDb, Tuner.MaxMoveDb);
        var tonal = r.Bands.Where(b => b.Kind != FilterKind.HighPass && b.Purpose != "Hum notch").ToList();
        for (double hz = 100; hz <= 12000; hz *= 1.05)
            Assert.InRange(Tuner.ResponseDb(tonal, hz, Fs), -Tuner.MaxMoveDb - 0.05, Tuner.MaxMoveDb + 0.05);
    }
}
