using System.Globalization;
using System.Windows;
using System.Windows.Media;
using MintMic.Analysis;

namespace MintMic.UI;

/// <summary>
/// The tuning as a frequency-response curve. <see cref="Morph"/> runs 0 → 1 to grow the
/// curve out of a flat line. Log frequency axis 30 Hz–16 kHz, ±9 dB.
/// </summary>
public sealed class EqCurveView : FrameworkElement
{
    public static readonly DependencyProperty MorphProperty = DependencyProperty.Register(
        nameof(Morph), typeof(double), typeof(EqCurveView),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>0 = flat line, 1 = the full curve.</summary>
    public double Morph { get => (double)GetValue(MorphProperty); set => SetValue(MorphProperty, value); }

    const double MinHz = 30, MaxHz = 16000, RangeDb = 9, LabelHeight = 16;
    const int Points = 180;
    static readonly double[] GridHz = { 100, 1000, 10000 };

    readonly double[] _hz = new double[Points];
    double[] _db = new double[Points];
    Pen? _grid, _zero, _curve;
    Brush? _fill, _label;
    Typeface? _type;
    double _labelSize = 12;

    public EqCurveView()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
        for (int i = 0; i < Points; i++) _hz[i] = MinHz * Math.Pow(MaxHz / MinHz, i / (Points - 1.0));
    }

    /// <summary>Shows a set of EQ bands at the given sample rate. Null or empty draws a flat line.</summary>
    public void SetBands(IReadOnlyList<EqBand>? bands, double sampleRate = 48000)
    {
        var db = new double[Points];
        if (bands is { Count: > 0 })
            for (int i = 0; i < Points; i++) db[i] = Tuner.ResponseDb(bands, _hz[i], sampleRate);
        _db = db;
        InvalidateVisual();
    }

    void EnsureResources()
    {
        if (_curve is not null) return;
        Color C(string k) => (Color)FindResource(k);
        _grid = Frozen(new Pen(new SolidColorBrush(C("C.Border")), 1));
        _zero = Frozen(new Pen(new SolidColorBrush(C("C.BorderStrong")), 1) { DashStyle = new DashStyle(new[] { 2.0, 3.0 }, 0) });
        _curve = Frozen(new Pen(new SolidColorBrush(C("C.Accent")), 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        _label = (Brush)FindResource("B.TextTertiary");
        _type = new Typeface((FontFamily)FindResource("Font.Sans"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        _labelSize = (double)FindResource("Type.Caption");

        _accent = C("C.Accent");
    }

    Color _accent;
    double _fillFor = -1;

    // Strongest at the edges of the plot, fading to nothing at 0 dB, so the fill reads as glow off the line.
    Brush FillFor(double h)
    {
        if (_fill is not null && _fillFor == h) return _fill;
        var a = _accent;
        var b = new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(44, a.R, a.G, a.B), 0),
            new(Color.FromArgb(0, a.R, a.G, a.B), 0.5),
            new(Color.FromArgb(44, a.R, a.G, a.B), 1),
        }, new Point(0, 0), new Point(0, h)) { MappingMode = BrushMappingMode.Absolute };
        b.Freeze();
        _fillFor = h;
        return _fill = b;
    }

    static Pen Frozen(Pen p)
    {
        p.Freeze();
        return p;
    }

    double X(double hz, double w) => Math.Log(hz / MinHz) / Math.Log(MaxHz / MinHz) * w;

    protected override void OnRender(DrawingContext dc)
    {
        EnsureResources();
        double w = ActualWidth, h = ActualHeight - LabelHeight;
        if (w <= 0 || h <= 0) return;
        double mid = h / 2, scale = mid / RangeDb;

        // Frequency grid and labels
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var hz in GridHz)
        {
            double x = Math.Round(X(hz, w)) + 0.5;
            dc.DrawLine(_grid!, new Point(x, 0), new Point(x, h));
            var text = new FormattedText(hz >= 1000 ? $"{hz / 1000:0}k" : $"{hz:0}", CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, _type!, _labelSize, _label!, dip);
            dc.DrawText(text, new Point(Math.Clamp(x - text.Width / 2, 0, w - text.Width), h + LabelHeight - text.Height + 1));
        }
        dc.DrawLine(_zero!, new Point(0, Math.Round(mid) + 0.5), new Point(w, Math.Round(mid) + 0.5));

        // Curve, clipped to the plot so a steep high-pass simply leaves through the floor
        double m = Math.Clamp(Morph, 0, 1);
        var pts = new Point[Points];
        for (int i = 0; i < Points; i++)
            pts[i] = new Point(X(_hz[i], w), mid - Math.Clamp(_db[i] * m, -RangeDb - 2, RangeDb + 2) * scale);

        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(pts[0], false, false);
            ctx.PolyLineTo(pts[1..], true, true);
        }
        line.Freeze();

        var area = new StreamGeometry();
        using (var ctx = area.Open())
        {
            ctx.BeginFigure(new Point(pts[0].X, mid), true, true);
            ctx.PolyLineTo(pts, true, true);
            ctx.LineTo(new Point(pts[^1].X, mid), true, true);
        }
        area.Freeze();

        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
        dc.DrawGeometry(FillFor(h), null, area);
        dc.DrawGeometry(null, _curve, line);
        dc.Pop();
    }
}
