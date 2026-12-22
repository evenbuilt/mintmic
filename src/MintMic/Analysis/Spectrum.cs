namespace MintMic.Analysis;

/// <summary>In-place radix-2 FFT.</summary>
public static class Fft
{
    public static void Forward(double[] re, double[] im)
    {
        int n = re.Length;
        if (n == 0 || (n & (n - 1)) != 0) throw new ArgumentException("Length must be a power of two.");

        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            int half = len >> 1;
            double step = -2 * Math.PI / len;
            for (int k = 0; k < half; k++)
            {
                double wr = Math.Cos(step * k), wi = Math.Sin(step * k);
                for (int i = k; i < n; i += len)
                {
                    int b = i + half;
                    double xr = re[b] * wr - im[b] * wi;
                    double xi = re[b] * wi + im[b] * wr;
                    re[b] = re[i] - xr;
                    im[b] = im[i] - xi;
                    re[i] += xr;
                    im[i] += xi;
                }
            }
        }
    }
}

/// <summary>
/// One-sided power spectrum, averaged over Hann-windowed segments (Welch).
/// Scaled so the sum over all bins equals the signal's mean square.
/// </summary>
public sealed class PowerSpectrum
{
    public required double[] Power { get; init; }
    public required double BinHz { get; init; }
    public required int Segments { get; init; }

    public double SampleRate => BinHz * (Power.Length - 1) * 2;

    /// <summary>Mean-square power between two frequencies.</summary>
    public double BandPower(double loHz, double hiHz)
    {
        int lo = Math.Max(1, (int)Math.Ceiling(loHz / BinHz));
        int hi = Math.Min(Power.Length - 1, (int)Math.Floor(hiHz / BinHz));
        double sum = 0;
        for (int k = lo; k <= hi; k++) sum += Power[k];
        return sum;
    }

    public double BandDb(double loHz, double hiHz) => 10 * Math.Log10(BandPower(loHz, hiHz) + 1e-20);

    public double At(double hz)
    {
        int k = (int)Math.Round(hz / BinHz);
        return k >= 0 && k < Power.Length ? Power[k] : 0;
    }

    /// <summary>Welch average. <paramref name="accept"/> can skip segments by their start sample.</summary>
    public static PowerSpectrum Welch(ReadOnlySpan<float> x, int sampleRate, int size, Func<int, bool>? accept = null)
    {
        int hop = size / 2;
        var window = new double[size];
        double windowPower = 0;
        for (int i = 0; i < size; i++)
        {
            window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (size - 1));
            windowPower += window[i] * window[i];
        }

        var acc = new double[size / 2 + 1];
        var re = new double[size];
        var im = new double[size];
        int segments = 0;

        for (int start = 0; start + size <= x.Length; start += hop)
        {
            if (accept is not null && !accept(start)) continue;
            double mean = 0;
            for (int i = 0; i < size; i++) mean += x[start + i];
            mean /= size;
            for (int i = 0; i < size; i++)
            {
                re[i] = (x[start + i] - mean) * window[i];
                im[i] = 0;
            }
            Fft.Forward(re, im);
            for (int k = 0; k <= size / 2; k++) acc[k] += re[k] * re[k] + im[k] * im[k];
            segments++;
        }

        double scale = segments == 0 ? 0 : 1.0 / (segments * (double)size * windowPower);
        for (int k = 0; k <= size / 2; k++)
            acc[k] *= scale * (k == 0 || k == size / 2 ? 1 : 2);

        return new PowerSpectrum { Power = acc, BinHz = (double)sampleRate / size, Segments = segments };
    }

    public static int SizeFor(int sampleRate, double seconds)
    {
        int n = 256;
        while (n < sampleRate * seconds) n <<= 1;
        return n;
    }
}
