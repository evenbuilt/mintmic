using MintMic.Audio.Dsp;
using MintMic.Core;

namespace MintMic.Analysis;

public enum FilterKind { HighPass, Peak, LowShelf, HighShelf }

/// <summary>One EQ move. Gain is ignored for high-pass.</summary>
public sealed record EqBand(FilterKind Kind, double FreqHz, double GainDb, double Q, string Purpose)
{
    public Biquad ToBiquad(double fs) => Kind switch
    {
        FilterKind.HighPass => Biquad.HighPass(fs, FreqHz, Q),
        FilterKind.LowShelf => Biquad.LowShelf(fs, FreqHz, GainDb),
        FilterKind.HighShelf => Biquad.HighShelf(fs, FreqHz, GainDb),
        _ => Biquad.Peaking(fs, FreqHz, Q, GainDb),
    };
}

public enum GainIssue { None, Clipping, TooQuiet, NoSpeech }

public enum FindingKind { Found, Fixed, Note }

/// <summary>A short, real observation shown while tuning: "Low rumble found".</summary>
public sealed record Finding(FindingKind Kind, string Text);

/// <summary>Small user tweaks on top of the tuned result, from the Home sliders.</summary>
public sealed record Tweaks(double Warmth = 0, double Clarity = 0)
{
    public const double Range = 3;
}

public sealed record TuneResult
{
    public required Mode Mode { get; init; }
    public required IReadOnlyList<EqBand> Bands { get; init; }
    public required double PreampDb { get; init; }
    public required NoiseLevel Noise { get; init; }
    public required bool NoiseAvailable { get; init; }
    public required GainIssue Issue { get; init; }
    public required IReadOnlyList<Finding> Findings { get; init; }
    /// <summary>Estimated speech level after tuning, before Windows/app gain.</summary>
    public required double ExpectedSpeechDb { get; init; }
}

/// <summary>
/// Compares the voice to the mode's target curve and builds a gentle correction.
/// Every gain move is capped at ±6 dB; highs are never boosted on a noisy recording.
/// </summary>
public static class Tuner
{
    public const double MaxMoveDb = 6;
    public const string HumPurpose = "Hum notch";
    const double Tolerance = 1.5;     // differences smaller than this are left alone
    const double Strength = 0.7;      // correct most of the gap, not all of it
    public const double ClipEventLimit = 8;
    public const double TooQuietDb = -40;   // needs more than MaxPreampDb to reach any target
    public const double MinSpeechSeconds = 1.5;
    public const double MaxPreampDb = 20;
    public const double TruePeakCeilingDb = -1;
    const double NoticeableDb = 1.5;

    /// <summary>
    /// Voice minus target per band, with the median offset over 250 Hz–6.3 kHz removed.
    /// Positive means the voice has too much there. NaN where the band is above Nyquist.
    /// </summary>
    public static double[] ShapeDeviation(Measurements m, ModeTarget target)
    {
        var raw = new double[m.VoiceRelativeDb.Length];
        var mid = new List<double>();
        for (int b = 0; b < raw.Length; b++)
        {
            raw[b] = double.IsNaN(m.VoiceRelativeDb[b]) ? double.NaN : m.VoiceRelativeDb[b] - target.TargetAt(b);
            if (!double.IsNaN(raw[b]) && m.BandHz[b] >= 250 && m.BandHz[b] <= 6300) mid.Add(raw[b]);
        }
        if (mid.Count == 0) return raw;
        mid.Sort();
        double offset = mid.Count % 2 == 1 ? mid[mid.Count / 2] : (mid[mid.Count / 2 - 1] + mid[mid.Count / 2]) / 2;
        return raw.Select(d => d - offset).ToArray();
    }

    /// <summary>
    /// How far the voice's tone is from the mode's target, in dB: the RMS of the per-band
    /// difference over 250 Hz–10 kHz with its mean removed, so overall level doesn't count.
    /// </summary>
    public static double ShapeDistance(Measurements m, ModeTarget target)
    {
        var d = new List<double>();
        for (int b = 0; b < m.BandHz.Length; b++)
        {
            if (m.BandHz[b] < 250 || m.BandHz[b] > 10000 || double.IsNaN(m.VoiceRelativeDb[b])) continue;
            d.Add(m.VoiceRelativeDb[b] - target.TargetAt(b));
        }
        if (d.Count == 0) return 0;
        double mean = d.Average();
        return Math.Sqrt(d.Average(x => (x - mean) * (x - mean)));
    }

    /// <remarks>
    /// The measurements come from the mic as Windows delivers it with MintMic's own section
    /// bypassed, so anything else in the user's Equalizer APO config is already included.
    /// </remarks>
    public static TuneResult Tune(Measurements m, Mode mode, Tweaks? tweaks = null, NoiseLevel? noiseOverride = null)
    {
        var target = ModeTarget.For(mode);
        var findings = new List<Finding>();
        var bands = new List<EqBand>();

        // ---------- recording problems EQ can't fix
        var issue = GainIssue.None;
        if (m.SpeechSeconds < MinSpeechSeconds) issue = GainIssue.NoSpeech;
        else if (m.ClipEvents >= ClipEventLimit) issue = GainIssue.Clipping;
        else if (m.SpeechDb < TooQuietDb) issue = GainIssue.TooQuiet;

        // ---------- background
        if (m.SteadyNoise) findings.Add(new(FindingKind.Found, "Fan or room noise found"));
        else if (m.NoiseFloorDb > -62) findings.Add(new(FindingKind.Found, "Background noise found"));
        else findings.Add(new(FindingKind.Note, "Quiet room"));
        if (m.Clicks) findings.Add(new(FindingKind.Found, "Keyboard or click noise found"));

        // ---------- high-pass, raised if there's rumble
        double hp = target.HighPassHz;
        if (m.Rumble)
        {
            hp = Math.Max(hp, mode == Mode.Podcast ? 90 : 110);
            findings.Add(new(FindingKind.Found, "Low rumble found"));
        }
        bands.Add(new EqBand(FilterKind.HighPass, hp, 0, 0.707, "Cuts rumble below the voice"));

        // ---------- hum
        if (m.Hum is { } hum)
        {
            findings.Add(new(FindingKind.Found, $"{hum.BaseHz:0} Hz electrical hum found"));
            int notches = 0;
            for (int i = 0; i < hum.HarmonicsHz.Length && notches < 4; i++)
            {
                if (hum.ProminenceDb[i] < 10) continue;
                bands.Add(new EqBand(FilterKind.Peak, hum.HarmonicsHz[i], -MaxMoveDb, 8, HumPurpose));
                notches++;
            }
        }

        // ---------- tone, relative to the mode's target
        // Only the shape matters here (the preamp handles level), so the typical offset
        // between voice and target is removed first. The median keeps one odd band from
        // shifting everything else.
        var shape = ShapeDeviation(m, target);
        double Dev(int b) => shape[b];
        int B(double hz) => Array.IndexOf(ModeTarget.Bands, hz);
        bool Has(int b) => b >= 0 && b < m.VoiceRelativeDb.Length && !double.IsNaN(m.VoiceRelativeDb[b]);
        double Move(double gap) => Math.Clamp(Strength * (Math.Abs(gap) - Tolerance + 0.5), 0, MaxMoveDb);
        // Small moves are applied quietly; only ones you'd hear are announced.
        void Announce(double g, string text) { if (Math.Abs(g) >= NoticeableDb) findings.Add(new(FindingKind.Fixed, text)); }

        // Noisy highs: if the voice doesn't clear the background up top, boosting raises hiss.
        int b6k = B(6300), b10k = B(10000), b4k = B(4000), b25k = B(2500);
        bool highsNoisy = m.NoiseFloorDb > -58
                          || (Has(b6k) && m.BandSnrDb[b6k] < 20)
                          || (Has(b10k) && m.BandSnrDb[b10k] < 15);

        // Mud: too much 250–400 Hz.
        int b250 = B(250), b400 = B(400);
        double mud = Math.Max(Dev(b250), Dev(b400));
        if (mud > Tolerance)
        {
            // Centre the cut between the two bands, leaning toward the worse one.
            double w = Math.Clamp((Dev(b400) - Dev(b250)) / 6 + 0.5, 0, 1);
            double fc = Math.Round(250 * Math.Pow(380 / 250.0, w) / 10) * 10;
            double g = Move(mud);
            if (g >= 0.5)
            {
                bands.Add(new EqBand(FilterKind.Peak, fc, -g, 1.2, "Mud cut"));
                Announce(g, $"Muddy around {fc:0} Hz");
            }
        }

        // Boxy: too much around 630 Hz.
        int b630 = B(630);
        if (Dev(b630) > Tolerance + 1)
        {
            double g = Move(Dev(b630));
            if (g >= 0.5)
            {
                bands.Add(new EqBand(FilterKind.Peak, 630, -g, 1.4, "Boxiness cut"));
                Announce(g, "Boxy tone around 600 Hz");
            }
        }

        // Body: a thin voice gets a little low-mid warmth (not in Gaming, and never with rumble).
        int b160 = B(160);
        double thin = (Dev(b160) + Dev(b250)) / 2;
        if (mode != Mode.Gaming && !m.Rumble && thin < -Tolerance - 1)
        {
            double g = Math.Min(mode == Mode.Podcast ? 4 : 3, Move(thin));
            if (g >= 0.5)
            {
                bands.Add(new EqBand(FilterKind.LowShelf, 180, g, 0.707, "Warmth"));
                Announce(g, "Thin low end, adding body");
            }
        }

        // Clarity: presence region 2.5–4 kHz.
        double presence = (Dev(b25k) + Dev(b4k)) / 2;
        if (presence < -Tolerance)
        {
            double g = Move(presence);
            if (highsNoisy) g = Math.Min(g / 2, 3);
            if (g >= 0.5)
            {
                bands.Add(new EqBand(FilterKind.Peak, 3000, g, 1.0, "Clarity"));
                Announce(g, "Voice needs more presence");
            }
        }
        else if (presence > Tolerance + 1)
        {
            double g = Move(presence);
            if (g >= 0.5) bands.Add(new EqBand(FilterKind.Peak, 3000, -g, 1.0, "Presence trim"));
        }

        // Harshness: 4–8 kHz sticking out.
        double harsh = Math.Max(Has(b6k) ? Dev(b6k) : double.MinValue, Dev(b4k) - 1);
        if (harsh > Tolerance)
        {
            double fc = Has(b6k) && Dev(b6k) >= Dev(b4k) - 1 ? 6300 : 4500;
            double g = Move(harsh);
            if (g >= 0.5)
            {
                bands.Add(new EqBand(FilterKind.Peak, fc, -g, 2.0, "Harshness control"));
                Announce(g, $"Harsh edge around {fc / 1000:0.#} kHz");
            }
        }

        // Air: above 10 kHz, only when the recording is clean enough.
        if (Has(b10k))
        {
            double air = Dev(b10k);
            if (air < -Tolerance - 0.5)
            {
                double g = Math.Min(4, Move(air));
                if (highsNoisy)
                    findings.Add(new(FindingKind.Note, "Highs left alone to avoid hiss"));
                else if (g >= 0.5)
                {
                    bands.Add(new EqBand(FilterKind.HighShelf, 10000, g, 0.707, "Air"));
                    Announce(g, "Adding a little air");
                }
            }
            else if (air > Tolerance + 1.5)
            {
                double g = Math.Min(4, Move(air));
                if (g >= 0.5) bands.Add(new EqBand(FilterKind.HighShelf, 10000, -g, 0.707, "Hiss trim"));
            }
        }

        // ---------- user tweaks, still inside the cap
        if (tweaks is not null)
        {
            if (Math.Abs(tweaks.Warmth) >= 0.1)
                bands.Add(new EqBand(FilterKind.LowShelf, 200, Math.Clamp(tweaks.Warmth, -Tweaks.Range, Tweaks.Range), 0.707, "Warmth (yours)"));
            if (Math.Abs(tweaks.Clarity) >= 0.1)
                bands.Add(new EqBand(FilterKind.Peak, 3500, Math.Clamp(tweaks.Clarity, -Tweaks.Range, Tweaks.Range), 0.9, "Clarity (yours)"));
        }
        bands = CapCombined(bands, m.SampleRate);

        // ---------- noise removal
        bool noiseAvailable = m.SampleRate == 48000;
        var auto = AutoNoise(m, target);
        var noise = noiseOverride ?? auto;
        if (!noiseAvailable)
        {
            noise = NoiseLevel.Off;
            findings.Add(new(FindingKind.Note, "Noise removal needs your mic at 48 kHz"));
        }
        else if (noise != NoiseLevel.Off)
        {
            findings.Add(new(FindingKind.Fixed, $"Noise removal: {noise}"));
        }

        // ---------- level: healthy loudness with headroom
        // Peaks follow the voice's overall level change through the EQ. Near-peaks (99.9th
        // percentile) must stay under the mode's ceiling and the single loudest sample
        // under -1 dBFS, so nothing clips downstream.
        double gainChange = LevelChangeDb(m, bands);
        double afterEq = m.SpeechDb + gainChange;
        double preamp = target.TargetSpeechDb - afterEq;
        preamp = Math.Min(preamp, target.PeakCeilingDb - (m.NearPeakDb + gainChange));
        preamp = Math.Min(preamp, TruePeakCeilingDb - (m.PeakDb + gainChange));
        preamp = Math.Clamp(preamp, -12, MaxPreampDb);
        preamp = Math.Floor(preamp * 2) / 2; // half-dB steps, never above the limits
        double expected = afterEq + preamp;
        findings.Add(new(FindingKind.Fixed, preamp >= 0
            ? $"Level set: +{preamp:0.#} dB with headroom"
            : $"Level set: {preamp:0.#} dB to stop peaks"));

        return new TuneResult
        {
            Mode = mode,
            Bands = bands,
            PreampDb = preamp,
            Noise = noise,
            NoiseAvailable = noiseAvailable,
            Issue = issue,
            Findings = findings,
            ExpectedSpeechDb = Math.Round(expected, 1),
        };
    }

    /// <summary>Picks noise removal from the measured background and the mode.</summary>
    public static NoiseLevel AutoNoise(Measurements m, ModeTarget target)
    {
        double score = m.NoiseFloorDb switch
        {
            < -72 => 0,
            < -62 => 1,
            < -52 => 2,
            _ => 3,
        };
        if (m.Clicks && score < 2) score += 1;
        if (m.SnrDb < 25) score = Math.Max(score, 2);
        score += target.NoiseBias;
        int level = (int)Math.Round(score, MidpointRounding.AwayFromZero);
        level = Math.Clamp(level, (int)target.MinNoise, (int)target.MaxNoise);
        return (NoiseLevel)level;
    }

    /// <summary>Overall level change of the voice through the EQ, weighted by its own spectrum.</summary>
    static double LevelChangeDb(Measurements m, IReadOnlyList<EqBand> bands)
    {
        double fs = m.SampleRate > 0 ? m.SampleRate : 48000;
        double before = 0, after = 0;
        for (int b = 0; b < m.BandHz.Length; b++)
        {
            if (double.IsNaN(m.VoiceRelativeDb[b])) continue;
            double p = Math.Pow(10, m.VoiceRelativeDb[b] / 10);
            before += p;
            after += p * Math.Pow(10, ResponseDb(bands, m.BandHz[b], fs) / 10);
        }
        return before > 0 ? 10 * Math.Log10(after / before) : 0;
    }

    /// <summary>Total response of the chain in dB at a frequency.</summary>
    public static double ResponseDb(IReadOnlyList<EqBand> bands, double hz, double fs)
    {
        double sum = 0;
        foreach (var b in bands)
        {
            if (b.FreqHz >= fs / 2) continue;
            sum += b.ToBiquad(fs).ResponseDb(hz, fs);
        }
        return sum;
    }

    /// <summary>
    /// Keeps the combined curve within ±6 dB anywhere in the voice range
    /// (100 Hz to 12 kHz), scaling tonal moves down together if they stack up.
    /// Hum notches and the high-pass are left as they are.
    /// </summary>
    static List<EqBand> CapCombined(List<EqBand> bands, double fsIn)
    {
        double fs = fsIn > 0 ? fsIn : 48000;
        var tonal = bands.Where(b => b.Kind != FilterKind.HighPass && b.Purpose != HumPurpose).ToList();
        if (tonal.Count == 0) return bands;

        double worst = 0;
        for (double hz = 100; hz <= Math.Min(12000, fs * 0.45); hz *= 1.05)
            worst = Math.Max(worst, Math.Abs(ResponseDb(tonal, hz, fs)));
        if (worst <= MaxMoveDb) return bands;

        double scale = MaxMoveDb / worst;
        return bands.Select(b => tonal.Contains(b) ? b with { GainDb = Math.Round(b.GainDb * scale, 1) } : b).ToList();
    }
}
