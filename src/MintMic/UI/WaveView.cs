using System.Windows;
using System.Windows.Media;

namespace MintMic.UI;

/// <summary>
/// A compact bar waveform of a recording. Bars left of <see cref="Progress"/> light up
/// while it plays. Levels are shown after volume matching, so two takes compare fairly:
/// a quieter background really looks quieter.
/// </summary>
public sealed class WaveView : FrameworkElement
{
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(WaveView),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ActiveProperty = DependencyProperty.Register(
        nameof(Active), typeof(bool), typeof(WaveView),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Playback position 0..1.</summary>
    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }

    /// <summary>True while this take is the one playing.</summary>
    public bool Active { get => (bool)GetValue(ActiveProperty); set => SetValue(ActiveProperty, value); }

    const double Bar = 2, Gap = 2, FloorDb = -66, MinBar = 2;

    float[] _samples = Array.Empty<float>();
    double _gainDb;
    double[] _bars = Array.Empty<double>();
    double _barsFor = -1;
    Brush? _dim, _lit, _played;

    public WaveView()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    /// <param name="gainDb">Volume-match gain so both takes are drawn at the level they're heard.</param>
    public void SetSamples(float[] samples, double gainDb)
    {
        _samples = samples;
        _gainDb = gainDb;
        _barsFor = -1;
        InvalidateVisual();
    }

    void Build(int count)
    {
        _bars = new double[count];
        _barsFor = count;
        if (_samples.Length == 0 || count == 0) return;
        double per = _samples.Length / (double)count;
        for (int i = 0; i < count; i++)
        {
            int a = (int)(i * per), b = Math.Min(_samples.Length, (int)((i + 1) * per));
            double sum = 0;
            for (int k = a; k < b; k++) sum += _samples[k] * (double)_samples[k];
            double rms = b > a ? Math.Sqrt(sum / (b - a)) : 0;
            double db = 20 * Math.Log10(rms + 1e-9) + _gainDb;
            _bars[i] = Math.Clamp((db - FloorDb) / -FloorDb, 0, 1);
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        _dim ??= (Brush)FindResource("B.BorderStrong");
        _lit ??= (Brush)FindResource("B.TextTertiary");
        _played ??= (Brush)FindResource("B.Accent");

        int count = (int)((w + Gap) / (Bar + Gap));
        if (_barsFor != count) Build(count);
        double x0 = Math.Round((w - (count * (Bar + Gap) - Gap)) / 2);
        double head = Progress * count;

        for (int i = 0; i < count; i++)
        {
            double bh = Math.Max(MinBar, Math.Round(_bars[i] * h / 2) * 2);
            var brush = !Active ? _lit : i < head ? _played : _dim;
            dc.DrawRoundedRectangle(brush, null, new Rect(x0 + i * (Bar + Gap), Math.Round((h - bh) / 2), Bar, bh), 1, 1);
        }
    }
}
