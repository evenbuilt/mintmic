using MintMic.Audio.Dsp;
using MintMic.Core;

namespace MintMic.Analysis;

/// <summary>Electrical hum: the mains frequency and how far its harmonics stick out.</summary>
public sealed record HumInfo(double BaseHz, double[] HarmonicsHz, double[] ProminenceDb, double LevelDb);

/// <summary>
/// Everything measured from one tuning session. Contains numbers only, never audio,
/// so it can be kept to re-tune for another mode without recording again.
/// </summary>
public sealed record Measurements
{
    public int SampleRate { get; init; }
    public double NoiseFloorDb { get; init; }
    public double SpeechDb { get; init; }
    public double PeakDb { get; init; }
    /// <summary>99.9th percentile of the absolute sample value during speech: peaks without the odd spike.</summary>
    public double NearPeakDb { get; init; }
    public double SpeechSeconds { get; init; }
    public int ClipEvents { get; init; }
    public double SnrDb { get; init; }
    public double[] BandHz { get; init; } = Array.Empty<double>();
    /// <summary>Voice spectrum per band, relative to the 1 kHz band. NaN above Nyquist.</summary>
    public double[] VoiceRelativeDb { get; init; } = Array.Empty<double>();
    /// <summary>How far the voice sits above background noise, per band.</summary>
    public double[] BandSnrDb { get; init; } = Array.Empty<double>();
    public double RumbleDb { get; init; }
    public bool Rumble { get; init; }
    public HumInfo? Hum { get; init; }
    public bool Clicks { get; init; }
    public bool SteadyNoise { get; init; }
    /// <summary>How long the room rings: the time to fall by 60 dB. Null when the take doesn't show it.</summary>
    public double? EchoMs { get; init; }
}

/// <summary>Turns a noise recording and a speech recording into <see cref="Measurements"/>.</summary>
public static class Analyzer
{
    const double FrameSeconds = 0.02;

    public static Measurements Analyze(float[] noise, float[] speech, int sampleRate)
    {
        var n = Clean(noise, sampleRate);
        var s = Clean(speech, sampleRate);
        int frame = Math.Max(1, (int)(sampleRate * FrameSeconds));

        // Background: skip the first 300 ms (button clicks, settling), then take the
        // 30th percentile of frame levels so a cough or a word can't inflate it.
        int skip = Math.Min(n.Length / 4, (int)(sampleRate * 0.3));
        var noiseFrames = FrameLevels(n.AsSpan(skip), frame);
        double noiseFloor = Percentile(noiseFrames, 0.30);

        // Speech: frames clearly above the background are voice.
        var speechFrames = FrameLevels(s, frame);
        double activeThreshold = Math.Max(noiseFloor + 10, -65);
        var active = speechFrames.Select(db => db > activeThreshold).ToArray();
        double activeSeconds = active.Count(a => a) * FrameSeconds;

        double power = 0;
        int count = 0;
        var magnitudes = new List<float>(active.Count(a => a) * frame);
        for (int f = 0; f < active.Length; f++)
        {
            if (!active[f]) continue;
            for (int i = f * frame; i < Math.Min(s.Length, (f + 1) * frame); i++)
            {
                power += s[i] * (double)s[i];
                magnitudes.Add(Math.Abs(speech[i]));
            }
            count += frame;
        }
        double speechDb = count > 0 ? 10 * Math.Log10(power / count + 1e-20) : -120;

        double peak = 0;
        foreach (var v in speech) peak = Math.Max(peak, Math.Abs(v));
        double peakDb = 20 * Math.Log10(peak + 1e-12);

        double nearPeakDb = peakDb;
        if (magnitudes.Count > 100)
        {
            magnitudes.Sort();
            nearPeakDb = 20 * Math.Log10(magnitudes[(int)(magnitudes.Count * 0.999)] + 1e-12);
        }

        // Voice balance from active speech only; background over the same band layout.
        int size = PowerSpectrum.SizeFor(sampleRate, 0.085);
        var voice = PowerSpectrum.Welch(s, sampleRate, size, start =>
        {
            int f = (start + size / 2) / frame;
            return f < active.Length && active[f];
        });
        var background = PowerSpectrum.Welch(n.AsSpan(skip), sampleRate, size);

        var bands = ModeTarget.Bands;
        var voiceDb = new double[bands.Length];
        var snr = new double[bands.Length];
        double nyquist = sampleRate / 2.0;
        for (int b = 0; b < bands.Length; b++)
        {
            double lo = bands[b] / Math.Pow(2, 1.0 / 3), hi = bands[b] * Math.Pow(2, 1.0 / 3);
            if (hi > nyquist * 0.95)
            {
                voiceDb[b] = double.NaN;
                snr[b] = double.NaN;
                continue;
            }
            voiceDb[b] = voice.BandDb(lo, hi);
            snr[b] = voiceDb[b] - background.BandDb(lo, hi);
        }
        int k1 = Array.IndexOf(bands, 1000.0);
        var relative = voiceDb.Select(v => double.IsNaN(v) ? double.NaN : v - voiceDb[k1]).ToArray();

        // Rumble: energy below 80 Hz that dwarfs the background's mid band.
        double rumbleDb = background.BandDb(20, 80);
        double midNoiseDb = background.BandDb(200, 2000);
        bool rumble = rumbleDb > -70 && rumbleDb - midNoiseDb > 6;

        var hum = FindHum(n.AsSpan(skip), sampleRate);

        // Clicks (keyboard, mouse): short frames far above the background.
        int spikes = noiseFrames.Count(db => db > noiseFloor + 12);
        bool clicks = spikes >= 3 && spikes < noiseFrames.Length / 4;

        // Steady noise (fans, AC): a high floor that barely moves.
        double spread = Percentile(noiseFrames, 0.80) - Percentile(noiseFrames, 0.20);
        bool steady = noiseFloor > -66 && spread < 6;

        return new Measurements
        {
            SampleRate = sampleRate,
            NoiseFloorDb = Math.Round(noiseFloor, 1),
            SpeechDb = Math.Round(speechDb, 1),
            PeakDb = Math.Round(peakDb, 1),
            NearPeakDb = Math.Round(nearPeakDb, 1),
            SpeechSeconds = Math.Round(activeSeconds, 2),
            ClipEvents = CountClipEvents(speech),
            SnrDb = Math.Round(speechDb - noiseFloor, 1),
            BandHz = bands.ToArray(),
            VoiceRelativeDb = relative.Select(v => Math.Round(v, 2)).ToArray(),
            BandSnrDb = snr.Select(v => Math.Round(v, 1)).ToArray(),
            RumbleDb = Math.Round(rumbleDb, 1),
            Rumble = rumble,
            Hum = hum,
            Clicks = clicks,
            SteadyNoise = steady,
            EchoMs = Echo(s, sampleRate, noiseFloor, speechDb),
        };
    }

    /// <summary>
    /// How long the room rings, from the ends of words. A word can end slowly by itself, but in a room nothing ends faster
    /// than the room does. So the fastest endings tell, and in a dry room some are always fast.
    /// </summary>
    static double? Echo(float[] x, int sampleRate, double noiseFloor, double speechDb)
    {
        const double Step = 0.01, Skip = 5, MinDrop = 12, MaxDrop = 30, Bounce = 4;
        const int Endings = 5;
        // The voice's middle, where rooms ring and mics don't rumble.
        var low = Biquad.HighPass(sampleRate, 300, 0.707);
        var high = Biquad.LowPass(sampleRate, 4000, 0.707);
        var mid = new float[x.Length];
        for (int i = 0; i < x.Length; i++) mid[i] = high.Process(low.Process(x[i]));
        var level = FrameLevels(mid, Math.Max(1, (int)(sampleRate * Step)));
        double loud = Percentile(level.Where(l => l > noiseFloor + 6).ToArray(), 0.9), floor = Math.Max(noiseFloor + 6, loud - 45);
        var times = new List<double>();
        for (int i = 1; i < level.Length - 1; i++)
        {
            if (level[i] < loud - 12 || level[i + 1] >= level[i]) continue;
            // Down to where the next word starts or the noise does. Echoes make the way down bumpy, so a small rise isn't the end.
            double lowest = level[i];
            int at = i;
            for (int k = i + 1; k < level.Length && level[k] < lowest + Bounce && level[k] > floor && level[i] - lowest < MaxDrop; k++)
                if (level[k] < lowest) (lowest, at) = (level[k], k);
            // The first bit is the voice itself stopping, not the room.
            int from = i;
            while (from < at && level[from] > level[i] - Skip) from++;
            double drop = level[from] - lowest;
            if (drop < MinDrop || at - from < 4) continue;
            times.Add((at - from) * Step * 1000 * 60 / drop);
            i = at;
        }
        return times.Count < Endings ? null : Math.Round(Percentile(times.ToArray(), 0.25) / 10) * 10;
    }

    /// <summary>Removes DC and sub-sonic drift so they don't skew levels.</summary>
    static float[] Clean(float[] x, int sampleRate)
    {
        var hp = Biquad.HighPass(sampleRate, 15, 0.707);
        var y = new float[x.Length];
        for (int i = 0; i < x.Length; i++) y[i] = hp.Process(x[i]);
        return y;
    }

    public static double[] FrameLevels(ReadOnlySpan<float> x, int frame)
    {
        int frames = x.Length / frame;
        var levels = new double[frames];
        for (int f = 0; f < frames; f++)
        {
            double sum = 0;
            var seg = x.Slice(f * frame, frame);
            foreach (var v in seg) sum += v * (double)v;
            levels[f] = 10 * Math.Log10(sum / frame + 1e-20);
        }
        return levels;
    }

    public static double Percentile(double[] values, double p)
    {
        if (values.Length == 0) return -120;
        var sorted = values.OrderBy(v => v).ToArray();
        return sorted[Math.Clamp((int)(p * (sorted.Length - 1)), 0, sorted.Length - 1)];
    }

    /// <summary>
    /// Counts flat-topped runs: three or more consecutive samples pinned near full scale.
    /// Real speech peaks are pointed; clipped ones are flat.
    /// </summary>
    public static int CountClipEvents(float[] x)
    {
        int events = 0, run = 0;
        foreach (var v in x)
        {
            if (Math.Abs(v) >= 0.985f)
            {
                run++;
                if (run == 3) events++;
            }
            else
            {
                run = 0;
            }
        }
        return events;
    }

    /// <summary>
    /// Looks for 50 Hz or 60 Hz mains hum: narrow peaks at the fundamental and its
    /// harmonics that stand well above the neighbouring spectrum.
    /// </summary>
    static HumInfo? FindHum(ReadOnlySpan<float> noise, int sampleRate)
    {
        int size = PowerSpectrum.SizeFor(sampleRate, 0.6);
        if (noise.Length < size) size = Math.Max(4096, PowerSpectrum.SizeFor(sampleRate, noise.Length / (double)sampleRate / 2));
        if (noise.Length < size) return null;
        var spec = PowerSpectrum.Welch(noise, sampleRate, size);

        HumInfo? best = null;
        double bestScore = 0;
        foreach (var baseHz in new[] { 50.0, 60.0 })
        {
            var hz = new List<double>();
            var prom = new List<double>();
            double humPower = 0;
            int strong = 0;
            double score = 0;
            for (int h = 1; h <= 6; h++)
            {
                double f = baseHz * h;
                if (f > 400) break;
                double peak = MaxIn(spec, f - 2, f + 2);
                double floor = MedianIn(spec, f - 25, f + 25, f - 5, f + 5);
                double p = 10 * Math.Log10((peak + 1e-24) / (floor + 1e-24));
                hz.Add(f);
                prom.Add(Math.Round(p, 1));
                if (p > 12)
                {
                    strong++;
                    score += p;
                    humPower += spec.BandPower(f - 2, f + 2);
                }
            }
            bool fundamentalStrong = prom.Count > 0 && prom[0] > 20;
            if ((strong >= 2 || fundamentalStrong) && score > bestScore)
            {
                bestScore = score;
                best = new HumInfo(baseHz, hz.ToArray(), prom.ToArray(), Math.Round(10 * Math.Log10(humPower + 1e-20), 1));
            }
        }
        return best;
    }

    static double MaxIn(PowerSpectrum s, double lo, double hi)
    {
        double max = 0;
        for (int k = Math.Max(1, (int)(lo / s.BinHz)); k <= Math.Min(s.Power.Length - 1, (int)Math.Ceiling(hi / s.BinHz)); k++)
            max = Math.Max(max, s.Power[k]);
        return max;
    }

    static double MedianIn(PowerSpectrum s, double lo, double hi, double exLo, double exHi)
    {
        var vals = new List<double>();
        for (int k = Math.Max(1, (int)(lo / s.BinHz)); k <= Math.Min(s.Power.Length - 1, (int)(hi / s.BinHz)); k++)
        {
            double f = k * s.BinHz;
            if (f >= exLo && f <= exHi) continue;
            vals.Add(s.Power[k]);
        }
        if (vals.Count == 0) return 0;
        vals.Sort();
        return vals[vals.Count / 2];
    }
}
