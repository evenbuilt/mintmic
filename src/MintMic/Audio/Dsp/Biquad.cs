namespace MintMic.Audio.Dsp;

/// <summary>RBJ cookbook biquad. Used for metering filters and for drawing the EQ curve.</summary>
public sealed class Biquad
{
    readonly double _b0, _b1, _b2, _a1, _a2;
    double _z1, _z2;

    Biquad(double b0, double b1, double b2, double a0, double a1, double a2)
    {
        _b0 = b0 / a0; _b1 = b1 / a0; _b2 = b2 / a0; _a1 = a1 / a0; _a2 = a2 / a0;
    }

    public static Biquad HighPass(double fs, double f, double q)
    {
        double w = 2 * Math.PI * f / fs, cos = Math.Cos(w), alpha = Math.Sin(w) / (2 * q);
        return new Biquad((1 + cos) / 2, -(1 + cos), (1 + cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
    }

    public static Biquad LowPass(double fs, double f, double q)
    {
        double w = 2 * Math.PI * f / fs, cos = Math.Cos(w), alpha = Math.Sin(w) / (2 * q);
        return new Biquad((1 - cos) / 2, 1 - cos, (1 - cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
    }

    public static Biquad Peaking(double fs, double f, double q, double gainDb)
    {
        double a = Math.Pow(10, gainDb / 40), w = 2 * Math.PI * f / fs, cos = Math.Cos(w), alpha = Math.Sin(w) / (2 * q);
        return new Biquad(1 + alpha * a, -2 * cos, 1 - alpha * a, 1 + alpha / a, -2 * cos, 1 - alpha / a);
    }

    public static Biquad LowShelf(double fs, double f, double gainDb, double slope = 1)
    {
        double a = Math.Pow(10, gainDb / 40), w = 2 * Math.PI * f / fs, cos = Math.Cos(w), sin = Math.Sin(w);
        double alpha = sin / 2 * Math.Sqrt((a + 1 / a) * (1 / slope - 1) + 2), sa = 2 * Math.Sqrt(a) * alpha;
        return new Biquad(
            a * ((a + 1) - (a - 1) * cos + sa), 2 * a * ((a - 1) - (a + 1) * cos), a * ((a + 1) - (a - 1) * cos - sa),
            (a + 1) + (a - 1) * cos + sa, -2 * ((a - 1) + (a + 1) * cos), (a + 1) + (a - 1) * cos - sa);
    }

    public static Biquad HighShelf(double fs, double f, double gainDb, double slope = 1)
    {
        double a = Math.Pow(10, gainDb / 40), w = 2 * Math.PI * f / fs, cos = Math.Cos(w), sin = Math.Sin(w);
        double alpha = sin / 2 * Math.Sqrt((a + 1 / a) * (1 / slope - 1) + 2), sa = 2 * Math.Sqrt(a) * alpha;
        return new Biquad(
            a * ((a + 1) + (a - 1) * cos + sa), -2 * a * ((a - 1) + (a + 1) * cos), a * ((a + 1) + (a - 1) * cos - sa),
            (a + 1) - (a - 1) * cos + sa, 2 * ((a - 1) - (a + 1) * cos), (a + 1) - (a - 1) * cos - sa);
    }

    public float Process(float x)
    {
        double y = _b0 * x + _z1;
        _z1 = _b1 * x - _a1 * y + _z2;
        _z2 = _b2 * x - _a2 * y;
        return (float)y;
    }

    public void Reset() => _z1 = _z2 = 0;

    /// <summary>Magnitude response in dB at frequency f.</summary>
    public double ResponseDb(double f, double fs)
    {
        double w = 2 * Math.PI * f / fs;
        double cr = Math.Cos(w), ci = -Math.Sin(w), c2r = Math.Cos(2 * w), c2i = -Math.Sin(2 * w);
        double nr = _b0 + _b1 * cr + _b2 * c2r, ni = _b1 * ci + _b2 * c2i;
        double dr = 1 + _a1 * cr + _a2 * c2r, di = _a1 * ci + _a2 * c2i;
        return 10 * Math.Log10((nr * nr + ni * ni) / (dr * dr + di * di));
    }
}
