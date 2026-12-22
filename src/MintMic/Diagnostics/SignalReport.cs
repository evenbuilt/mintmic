using MintMic.Analysis;
using MintMic.Audio.Dsp;

namespace MintMic.Diagnostics;

/// <summary>A steady tone standing out of the noise around it.</summary>
public sealed record Tone(double Hz, double LevelDb, double ProminenceDb);

/// <summary>Tones that share a base frequency, which is what the ear hears as one buzz.</summary>
public sealed record ToneFamily(double BaseHz, string Source, IReadOnlyList<Tone> Tones, double LevelDb);

/// <summary>
/// What one recording contains, in the terms a buzz hunt needs: how loud the background is,
/// which steady tones stick out of it, and whether samples were lost or jumped.
/// </summary>
public sealed record SignalReport
{
    public required double Seconds { get; init; }
    /// <summary>30th percentile of 20 ms frame levels, so one cough can't move it.</summary>
    public required double FloorDb { get; init; }
    public required double RmsDb { get; init; }
    public required double PeakDb { get; init; }
    public required IReadOnlyList<Tone> Tones { get; init; }
    public required IReadOnlyList<ToneFamily> Families { get; init; }
    /// <summary>Everything tonal added together, dBFS.</summary>
    public required double TonalDb { get; init; }
    /// <summary>Sudden one-off jumps between neighbouring samples.</summary>
    public required int Clicks { get; init; }
    /// <summary>Stretches of 1 ms or more where the signal froze on one value.</summary>
    public required int Gaps { get; init; }
    /// <summary>Share of the recording that is exact digital silence, 0 to 1.</summary>
    public required double DigitalSilence { get; init; }
    public required int ClippedSamples { get; init; }
    /// <summary>Level per third-octave band, 25 Hz to 16 kHz, for drawing and comparing.</summary>
    public required double[] BandHz { get; init; }
    public required double[] BandDb { get; init; }
}

public static class SignalCheck
{
    const double MinProminenceDb = 10;

    /// <summary>
    /// Where a family of tones usually comes from. Most specific first: 1000 and 100 are also multiples
    /// of 50, so 50 Hz only counts when an odd multiple of it is there.
    /// </summary>
    static readonly (double Hz, string Source)[] KnownBases =
    {
        (1000, "USB frame noise (1 kHz)"),
        (60, "mains hum (60 Hz)"),
        (50, "mains hum (50 Hz)"),
        (100, "10 ms processing blocks"),
    };

    public static SignalReport Analyze(float[] x, int fs)
    {
        int frame = fs / 50;
        var levels = Analyzer.FrameLevels(x, frame);
        double sum = 0, peak = 0;
        int zeros = 0, clipped = 0;
        foreach (var v in x)
        {
            sum += v * (double)v;
            peak = Math.Max(peak, Math.Abs(v));
            if (v == 0) zeros++;
            if (Math.Abs(v) >= 0.999f) clipped++;
        }

        int size = PowerSpectrum.SizeFor(fs, 0.6);
        while (size > x.Length && size > 1024) size >>= 1;
        var spec = PowerSpectrum.Welch(x, fs, size);
        var tones = FindTones(spec, fs);

        var hz = new List<double>();
        var db = new List<double>();
        for (int n = -16; n <= 12; n++)
        {
            double c = 1000 * Math.Pow(2, n / 3.0);
            if (c * 1.13 > fs / 2.0) break;
            hz.Add(Math.Round(c, 1));
            db.Add(Math.Round(spec.BandDb(c / Math.Pow(2, 1 / 6.0), c * Math.Pow(2, 1 / 6.0)), 1));
        }

        return new SignalReport
        {
            Seconds = x.Length / (double)fs,
            FloorDb = Math.Round(Analyzer.Percentile(levels, 0.30), 1),
            RmsDb = Math.Round(10 * Math.Log10(sum / Math.Max(1, x.Length) + 1e-20), 1),
            PeakDb = Math.Round(20 * Math.Log10(peak + 1e-10), 1),
            Tones = tones,
            Families = Families(tones),
            TonalDb = Math.Round(PowerSum(tones), 1),
            Clicks = CountClicks(x, fs),
            Gaps = CountGaps(x, fs),
            DigitalSilence = x.Length == 0 ? 0 : zeros / (double)x.Length,
            ClippedSamples = clipped,
            BandHz = hz.ToArray(),
            BandDb = db.ToArray(),
        };
    }

    static double PowerSum(IEnumerable<Tone> tones) =>
        10 * Math.Log10(tones.Sum(t => Math.Pow(10, t.LevelDb / 10)) + 1e-20);

    /// <summary>Narrow peaks at least 10 dB above the median of the spectrum next to them.</summary>
    public static IReadOnlyList<Tone> FindTones(PowerSpectrum s, int fs)
    {
        var tones = new List<Tone>();
        var p = s.Power;
        int lo = Math.Max(3, (int)(35 / s.BinHz)), hi = (int)(Math.Min(20000, fs * 0.48) / s.BinHz);
        var near = new List<double>();
        for (int k = lo; k < hi; k++)
        {
            if (p[k] < 1e-15 || p[k] < p[k - 1] || p[k] <= p[k + 1] || p[k] < p[k - 2] || p[k] < p[k + 2]) continue;
            int reach = Math.Max(16, (int)(0.03 * k));
            near.Clear();
            for (int j = Math.Max(1, k - reach); j <= Math.Min(p.Length - 1, k + reach); j++)
                if (Math.Abs(j - k) > 4) near.Add(p[j]);
            near.Sort();
            double floor = near[near.Count / 2];
            double prominence = 10 * Math.Log10(p[k] / (floor + 1e-24));
            if (prominence < MinProminenceDb) continue;

            // Parabolic peak on a log scale: finer than one bin.
            double a = Math.Log(p[k - 1] + 1e-30), b = Math.Log(p[k]), c = Math.Log(p[k + 1] + 1e-30);
            double d = a - 2 * b + c, shift = d == 0 ? 0 : Math.Clamp(0.5 * (a - c) / d, -0.5, 0.5);
            double power = 0;
            for (int j = k - 2; j <= k + 2; j++) power += p[j];
            tones.Add(new Tone(Math.Round((k + shift) * s.BinHz, 1), Math.Round(10 * Math.Log10(power + 1e-20), 1), Math.Round(prominence, 1)));
        }
        return tones;
    }

    static IReadOnlyList<ToneFamily> Families(IReadOnlyList<Tone> tones)
    {
        var found = new List<ToneFamily>();
        var left = tones.ToList();
        foreach (var (hz, source) in KnownBases)
        {
            var mine = left.Where(t =>
            {
                double n = Math.Round(t.Hz / hz);
                return n >= 1 && Math.Abs(t.Hz - n * hz) < Math.Max(1.0, t.Hz * 0.0006);
            }).ToList();
            bool isIt = mine.Count >= 2 || mine.Any(t => Math.Abs(t.Hz - hz) < 1 && t.ProminenceDb > 15);
            if (hz == 50 && !mine.Any(t => Math.Round(t.Hz / 50) % 2 == 1)) continue;
            if (!isIt) continue;
            found.Add(new ToneFamily(hz, source, mine, Math.Round(PowerSum(mine), 1)));
            left.RemoveAll(mine.Contains);
        }
        return found.OrderByDescending(f => f.LevelDb).ToList();
    }

    /// <summary>
    /// A click is a jump far larger than the signal around it. Looks at the second difference,
    /// which is tiny for hum, tones and room noise, against its own level nearby.
    /// </summary>
    public static int CountClicks(float[] x, int fs)
    {
        int block = fs / 50, clicks = 0, last = -fs;
        var d = new float[x.Length];
        for (int i = 2; i < x.Length; i++) d[i] = x[i] - 2 * x[i - 1] + x[i - 2];
        double before = double.NaN;
        for (int start = 0; start + block <= d.Length; start += block)
        {
            var seg = d.AsSpan(start, block);
            double e = 0;
            foreach (var v in seg) e += v * (double)v;
            // The quieter of this block without its single loudest neighbourhood, and the block before.
            int at = 0;
            for (int i = 1; i < block; i++) if (Math.Abs(seg[i]) > Math.Abs(seg[at])) at = i;
            double around = 0;
            int n = 0;
            for (int i = 0; i < block; i++) if (Math.Abs(i - at) > 24) { around += seg[i] * (double)seg[i]; n++; }
            double rms = Math.Sqrt(around / Math.Max(1, n));
            double reference = double.IsNaN(before) ? rms : Math.Max(rms, before);
            double jump = Math.Abs(seg[at]);
            if (jump > 1e-4 && jump > 10 * reference && start + at - last > fs / 100)
            {
                clicks++;
                last = start + at;
            }
            before = rms;
        }
        return clicks;
    }

    /// <summary>Runs of 1 ms or more stuck on one value with sound on both sides.</summary>
    public static int CountGaps(float[] x, int fs)
    {
        int min = fs / 1000, gaps = 0, run = 1;
        for (int i = 1; i <= x.Length; i++)
        {
            if (i < x.Length && x[i] == x[i - 1]) { run++; continue; }
            // Not at the very start or end, where a stream may open or close on silence.
            if (run >= min && i - run > 0 && i < x.Length) gaps++;
            run = 1;
        }
        return gaps;
    }

    /// <summary>
    /// Times the processed voice went to dead silence for 20 ms or more while the untouched mic, recorded
    /// alongside, was in the middle of speech. A gate closing in a pause doesn't count.
    /// </summary>
    public static int VoiceCuts(float[] raw, float[] processed, int fs)
    {
        int frame = fs / 100;
        var levels = Analyzer.FrameLevels(raw, frame);
        double voice = Analyzer.Percentile(levels, 0.15) + 15;
        int cuts = 0, run = 0;
        for (int i = 0; i <= processed.Length; i++)
        {
            if (i < processed.Length && processed[i] == 0) { run++; continue; }
            if (run >= fs / 50)
            {
                // Processing runs up to 40 ms late, so speech must cover the cut from 40 ms before it to its end.
                int from = (i - run) / frame - 4, to = (i - 1) / frame;
                bool talking = from >= 0;
                for (int f = from; talking && f <= Math.Min(to, levels.Length - 1); f++) talking = levels[f] > voice;
                if (talking) cuts++;
            }
            run = 0;
        }
        return cuts;
    }

    /// <summary>Tones in <paramref name="after"/> that weren't in <paramref name="before"/>, allowing for overall gain.</summary>
    public static IReadOnlyList<Tone> NewTones(SignalReport before, SignalReport after) =>
        after.Tones.Where(t => !before.Tones.Any(b => Math.Abs(b.Hz - t.Hz) < Math.Max(2.5, t.Hz * 0.002))).ToList();
}
