using MintMic.Audio.Dsp;

namespace MintMic.Tests;

/// <summary>
/// Generates test recordings: a synthetic talker (glottal pulses through moving
/// formants, syllable rhythm, fricatives and pauses) and the kinds of background
/// people actually have (room tone, fans, mains hum, rumble, keyboard clicks).
/// Seeded, so every run is identical.
/// </summary>
public static class Synth
{
    public const int Fs = 48000;

    // Vowel formants (Hz), adult male averages (Peterson & Barney 1952).
    static readonly double[][] Vowels =
    {
        new double[] { 730, 1090, 2440, 3400 }, // ɑ  father
        new double[] { 270, 2290, 3010, 3500 }, // i  beet
        new double[] { 390, 1990, 2550, 3600 }, // ɪ  bit
        new double[] { 530, 1840, 2480, 3500 }, // ɛ  bet
        new double[] { 660, 1720, 2410, 3500 }, // æ  bat
        new double[] { 520, 1190, 2390, 3400 }, // ʌ  but
        new double[] { 490, 1350, 1690, 3300 }, // ɝ  bird
        new double[] { 440, 1020, 2240, 3300 }, // ʊ  book
        new double[] { 300, 870, 2240, 3300 },  // u  boot
        new double[] { 570, 840, 2410, 3300 },  // ɔ  bought
    };
    static readonly double[] FormantBw = { 90, 120, 180, 250 };

    /// <summary>Speech at the given active-speech RMS level (dBFS).</summary>
    public static float[] Voice(double seconds, double levelDb = -20, int seed = 1, int fs = Fs, double f0 = 135)
    {
        var rnd = new Random(seed);
        int n = (int)(seconds * fs);
        var y = new double[n];
        var env = Envelope(n, fs, rnd, out var vowelAt, out var fricative);

        var res = new Resonator[4];
        for (int k = 0; k < 4; k++) res[k] = new Resonator();
        // Glottal flow (−12 dB/oct) plus lip radiation (+6 dB/oct) is a net −6 dB/oct
        // above the corner: one pole.
        double pole = Math.Exp(-2 * Math.PI * 160.0 / fs), src = 0;
        double phase = 0;

        for (int i = 0; i < n; i++)
        {
            double t = i / (double)fs;
            double pitch = f0 * (1 + 0.08 * Math.Sin(2 * Math.PI * 0.7 * t) + 0.03 * Math.Sin(2 * Math.PI * 3.1 * t));
            phase += pitch / fs;
            double pulse = 0;
            if (phase >= 1) { phase -= 1; pulse = 1; }
            src = (1 - pole) * pulse * 40 + pole * src;
            double breath = 0.004 * (rnd.NextDouble() * 2 - 1);

            var (fa, fb, mix) = vowelAt[i];
            double v = src + breath;
            for (int k = 0; k < 4; k++)
            {
                double fc = Vowels[fa][k] * (1 - mix) + Vowels[fb][k] * mix;
                v = res[k].Process(v, fc, FormantBw[k], fs);
            }
            y[i] = v * env[i];
        }

        // Fricatives: shape the hiss into the 3–9 kHz region.
        var hissHp = Biquad.HighPass(fs, 2800, 0.707);
        var hissLp = Biquad.LowPass(fs, Math.Min(9000, fs * 0.45), 0.707);
        var rnd2 = new Random(seed + 100);
        var hiss = new double[n];
        for (int i = 0; i < n; i++)
        {
            double w = rnd2.NextDouble() * 2 - 1;
            hiss[i] = hissLp.Process(hissHp.Process((float)w)) * fricative[i];
        }

        // Fricatives sit about 8 dB below the vowels, as in running speech.
        double voicedRms = Rms(y, i => env[i] > 0.2);
        double hissRms = Rms(hiss, i => fricative[i] > 0.1);
        double hissGain = voicedRms / Math.Max(hissRms, 1e-12) * Math.Pow(10, -8 / 20.0);
        for (int i = 0; i < n; i++) y[i] += hiss[i] * hissGain;

        // Calibration: a simple four-formant cascade under-represents chest resonance
        // and the 2–4 kHz region. These two fixed moves bring the long-term spectrum
        // to within a few dB of Byrne et al. (1994), so "clean" means a typical voice.
        var chest = Biquad.LowShelf(fs, 300, 7);
        var presence = Biquad.Peaking(fs, 2600, 1.0, 6);
        for (int i = 0; i < n; i++) y[i] = presence.Process(chest.Process((float)y[i]));

        return ScaleActive(y, levelDb, env, fricative);
    }

    /// <summary>
    /// Syllable rhythm: ~4.5 syllables a second grouped into phrases with pauses.
    /// Also decides each sample's vowel and where fricatives go.
    /// </summary>
    static double[] Envelope(int n, int fs, Random rnd, out (int A, int B, double Mix)[] vowelAt, out double[] fricative)
    {
        var env = new double[n];
        vowelAt = new (int, int, double)[n];
        fricative = new double[n];
        int i = (int)(0.25 * fs);
        int lastVowel = 0;
        while (i < n)
        {
            int syllables = 5 + rnd.Next(6);
            for (int s = 0; s < syllables && i < n; s++)
            {
                int vowel = rnd.Next(Vowels.Length);
                int len = (int)((0.14 + rnd.NextDouble() * 0.1) * fs);
                if (rnd.NextDouble() < 0.35)
                {
                    int fl = (int)(0.07 * fs);
                    for (int k = 0; k < fl && i + k < n; k++)
                        fricative[i + k] = 0.35 * Math.Sin(Math.PI * k / fl);
                    i += fl;
                }
                for (int k = 0; k < len && i + k < n; k++)
                {
                    double x = k / (double)len;
                    env[i + k] = Math.Pow(Math.Sin(Math.PI * x), 0.6) * (0.7 + 0.3 * Math.Sin(Math.PI * x));
                    vowelAt[i + k] = (lastVowel, vowel, Math.Min(1, x * 3));
                }
                lastVowel = vowel;
                i += len + (int)((0.03 + rnd.NextDouble() * 0.05) * fs);
            }
            i += (int)((0.25 + rnd.NextDouble() * 0.3) * fs);
        }
        for (int k = 0; k < n; k++)
            if (vowelAt[k] == default) vowelAt[k] = (lastVowel, lastVowel, 0);
        return env;
    }

    static double Rms(double[] y, Func<int, bool> where)
    {
        double sum = 0;
        int count = 0;
        for (int i = 0; i < y.Length; i++)
        {
            if (!where(i)) continue;
            sum += y[i] * y[i];
            count++;
        }
        return Math.Sqrt(sum / Math.Max(1, count));
    }

    static float[] ScaleActive(double[] y, double levelDb, double[] env, double[] fric)
    {
        double sum = 0;
        int count = 0;
        for (int i = 0; i < y.Length; i++)
        {
            if (env[i] < 0.2 && fric[i] < 0.1) continue;
            sum += y[i] * y[i];
            count++;
        }
        double rms = Math.Sqrt(sum / Math.Max(1, count));
        double g = Math.Pow(10, levelDb / 20) / Math.Max(rms, 1e-12);
        var o = new float[y.Length];
        for (int i = 0; i < y.Length; i++) o[i] = (float)(y[i] * g);
        return o;
    }

    /// <summary>Pink noise (equal energy per octave) at the given RMS level.</summary>
    public static float[] Pink(double seconds, double levelDb, int seed = 7, int fs = Fs)
    {
        var rnd = new Random(seed);
        int n = (int)(seconds * fs);
        var y = new double[n];
        double b0 = 0, b1 = 0, b2 = 0, b3 = 0, b4 = 0, b5 = 0, b6 = 0;
        for (int i = 0; i < n; i++)
        {
            // Paul Kellet's refined pink filter.
            double w = rnd.NextDouble() * 2 - 1;
            b0 = 0.99886 * b0 + w * 0.0555179;
            b1 = 0.99332 * b1 + w * 0.0750759;
            b2 = 0.96900 * b2 + w * 0.1538520;
            b3 = 0.86650 * b3 + w * 0.3104856;
            b4 = 0.55000 * b4 + w * 0.5329522;
            b5 = -0.7616 * b5 - w * 0.0168980;
            y[i] = b0 + b1 + b2 + b3 + b4 + b5 + b6 + w * 0.5362;
            b6 = w * 0.115926;
        }
        var hp = Biquad.HighPass(fs, 25, 0.707);
        for (int i = 0; i < n; i++) y[i] = hp.Process((float)y[i]);
        return Normalize(y, levelDb);
    }

    /// <summary>A PC or desk fan: pink noise with a low-mid hump and a gentle top roll-off.</summary>
    public static float[] Fan(double seconds, double levelDb, int seed = 11, int fs = Fs)
    {
        var p = Pink(seconds, 0, seed, fs);
        var hump = Biquad.Peaking(fs, 400, 0.7, 6);
        var lp = Biquad.LowPass(fs, 6000, 0.707);
        var y = new double[p.Length];
        for (int i = 0; i < p.Length; i++) y[i] = lp.Process(hump.Process(p[i]));
        return Normalize(y, levelDb);
    }

    /// <summary>Mains hum: the fundamental plus odd-leaning harmonics, as ground loops produce.</summary>
    public static float[] Hum(double seconds, double baseHz, double levelDb, int fs = Fs)
    {
        int n = (int)(seconds * fs);
        var y = new double[n];
        double[] amps = { 1.0, 0.45, 0.6, 0.2, 0.3, 0.1 };
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)fs, s = 0;
            for (int h = 0; h < amps.Length; h++) s += amps[h] * Math.Sin(2 * Math.PI * baseHz * (h + 1) * t + h);
            y[i] = s;
        }
        return Normalize(y, levelDb);
    }

    /// <summary>Desk thumps and HVAC: noise below about 70 Hz.</summary>
    public static float[] Rumble(double seconds, double levelDb, int seed = 13, int fs = Fs)
    {
        var rnd = new Random(seed);
        int n = (int)(seconds * fs);
        var lp1 = Biquad.LowPass(fs, 60, 0.707);
        var lp2 = Biquad.LowPass(fs, 60, 0.707);
        var hp = Biquad.HighPass(fs, 22, 0.707);
        var y = new double[n];
        for (int i = 0; i < n; i++) y[i] = hp.Process(lp2.Process(lp1.Process((float)(rnd.NextDouble() * 2 - 1))));
        return Normalize(y, levelDb);
    }

    /// <summary>Keyboard clicks: short, sharp, bright bursts a few times a second.</summary>
    public static float[] Clicks(double seconds, double peakDb, int seed = 17, int fs = Fs)
    {
        var rnd = new Random(seed);
        int n = (int)(seconds * fs);
        var y = new float[n];
        double a = Math.Pow(10, peakDb / 20);
        int i = (int)(0.4 * fs);
        while (i < n)
        {
            int len = (int)(0.012 * fs);
            for (int k = 0; k < len && i + k < n; k++)
                y[i + k] = (float)(a * Math.Exp(-k / (0.002 * fs)) * (rnd.NextDouble() * 2 - 1));
            i += (int)((0.18 + rnd.NextDouble() * 0.35) * fs);
        }
        return y;
    }

    public static float[] Mix(params float[][] parts)
    {
        int n = parts.Max(p => p.Length);
        var y = new float[n];
        foreach (var p in parts)
            for (int i = 0; i < p.Length; i++) y[i] += p[i];
        return y;
    }

    public static float[] Gain(float[] x, double db)
    {
        float g = (float)Math.Pow(10, db / 20);
        return x.Select(v => v * g).ToArray();
    }

    /// <summary>Hard clipping, as an overdriven preamp or ADC does.</summary>
    public static float[] Clip(float[] x) => x.Select(v => Math.Clamp(v, -1f, 1f)).ToArray();

    public static float[] Filter(float[] x, params Biquad[] chain)
    {
        var y = (float[])x.Clone();
        foreach (var b in chain)
        {
            b.Reset();
            for (int i = 0; i < y.Length; i++) y[i] = b.Process(y[i]);
        }
        return y;
    }

    static float[] Normalize(double[] y, double levelDb)
    {
        double sum = 0;
        foreach (var v in y) sum += v * v;
        double rms = Math.Sqrt(sum / Math.Max(1, y.Length));
        double g = Math.Pow(10, levelDb / 20) / Math.Max(rms, 1e-12);
        return y.Select(v => (float)(v * g)).ToArray();
    }

    /// <summary>
    /// Klatt (1980) cascade formant resonator: unity gain at DC, so a cascade of them
    /// forms the natural all-pole vocal tract envelope instead of a narrow band-pass.
    /// </summary>
    sealed class Resonator
    {
        double _y1, _y2;

        public double Process(double x, double fc, double bw, int fs)
        {
            double c = -Math.Exp(-2 * Math.PI * bw / fs);
            double b = 2 * Math.Exp(-Math.PI * bw / fs) * Math.Cos(2 * Math.PI * fc / fs);
            double a = 1 - b - c;
            double y = a * x + b * _y1 + c * _y2;
            _y2 = _y1;
            _y1 = y;
            return y;
        }
    }
}
