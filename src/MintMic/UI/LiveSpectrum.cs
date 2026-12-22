using MintMic.Analysis;
using MintMic.Audio;

namespace MintMic.UI;

/// <summary>Turns a live stream into a smooth spectrum: evenly spaced bands on a log scale, quick to rise and slow to fall.</summary>
public sealed class LiveSpectrum
{
    public const int Bands = 96;
    public const double MinHz = 30, MaxHz = 20000, FloorDb = -100;

    readonly double[] _re = new double[LevelTap.Window], _im = new double[LevelTap.Window], _window = new double[LevelTap.Window];
    readonly double[] _db = Enumerable.Repeat(FloorDb, Bands).ToArray();
    double _wait;

    public IReadOnlyList<double> Db => _db;

    public LiveSpectrum()
    {
        for (int i = 0; i < _window.Length; i++) _window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (_window.Length - 1));
    }

    public static double Hz(double band) => MinHz * Math.Pow(MaxHz / MinHz, band / (Bands - 1));

    /// <summary>Call every frame. Works about 30 times a second; true when there's something new to draw.</summary>
    public bool Update(LevelTap? tap, int sampleRate, double dt)
    {
        if ((_wait += dt) < 0.03) return false;
        double step = _wait;
        _wait = 0;
        if (tap is null) Array.Clear(_re);
        else tap.Copy(_re);
        Array.Clear(_im);
        for (int i = 0; i < _re.Length; i++) _re[i] *= _window[i];
        Fft.Forward(_re, _im);
        double bin = sampleRate / (double)LevelTap.Window, scale = 16.0 / 3 / ((double)LevelTap.Window * LevelTap.Window);
        for (int b = 0; b < Bands; b++)
        {
            int lo = Math.Max(1, (int)Math.Round(Hz(b - 0.5) / bin)), hi = Math.Max(lo + 1, (int)Math.Round(Hz(b + 0.5) / bin));
            double p = 0;
            for (int k = lo; k < hi && k < _re.Length / 2; k++) p += _re[k] * _re[k] + _im[k] * _im[k];
            double db = Math.Max(FloorDb, 10 * Math.Log10(p * scale + 1e-12));
            _db[b] = db > _db[b] ? _db[b] + (db - _db[b]) * 0.6 : Math.Max(db, _db[b] - 45 * step);
        }
        return true;
    }

#if DEBUG
    /// <summary>A voice-like shape for design snapshots.</summary>
    internal void Demo(double tilt = 0)
    {
        for (int b = 0; b < Bands; b++)
        {
            double hz = Hz(b), o = Math.Log2(hz / 200);
            _db[b] = -46 - Math.Max(0, o) * 5 + tilt * o + 7 * Math.Sin(b * 0.9) * Math.Exp(-Math.Max(0, o) / 3) - (hz < 110 ? (110 - hz) * 0.5 : 0);
        }
    }
#endif
}
