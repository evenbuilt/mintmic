using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace MintMic.UI;

/// <summary>Two background-noise spectra on one plot: the reference in grey, the chosen state in the accent.</summary>
public sealed class SpectrumView : FrameworkElement
{
    const double MinHz = 25, MaxHz = 16000, LabelHeight = 16;
    static readonly double[] GridHz = { 100, 1000, 10000 };
    double[] _hz = Array.Empty<double>(), _reference = Array.Empty<double>(), _chosen = Array.Empty<double>();

    public SpectrumView() => IsHitTestVisible = false;

    public void Set(double[] hz, double[] reference, double[]? chosen)
    {
        _hz = hz;
        _reference = reference;
        _chosen = chosen ?? Array.Empty<double>();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight - LabelHeight;
        if (w <= 0 || h <= 0) return;
        Brush B(string key) => (Brush)FindResource(key);
        double X(double hz) => Math.Clamp(Math.Log(hz / MinHz) / Math.Log(MaxHz / MinHz), 0, 1) * w;

        var type = new Typeface((FontFamily)FindResource("Font.Sans"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip, size = (double)FindResource("Type.Caption");
        foreach (var hz in GridHz)
        {
            double x = Math.Round(X(hz)) + 0.5;
            dc.DrawLine(new Pen(B("B.Border"), 1), new Point(x, 0), new Point(x, h));
            var text = new FormattedText(hz >= 1000 ? $"{hz / 1000:0}k" : $"{hz:0}", CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, type, size, B("B.TextTertiary"), dip);
            dc.DrawText(text, new Point(Math.Clamp(x - text.Width / 2, 0, w - text.Width), h + LabelHeight - text.Height + 1));
        }
        if (_reference.Length < 2) return;

        // Digital silence would flatten everything else, so the floor of the plot is 60 dB under its top.
        double top = Math.Max(_reference.Max(), _chosen.Length > 0 ? _chosen.Max() : -200) + 4, bottom = top - 60;
        void Line(double[] db, Brush brush, double thickness)
        {
            if (db.Length < 2) return;
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                for (int i = 0; i < db.Length; i++)
                {
                    var p = new Point(X(_hz[i]), (top - Math.Clamp(db[i], bottom, top)) / (top - bottom) * h);
                    if (i == 0) c.BeginFigure(p, false, false);
                    else c.LineTo(p, true, true);
                }
            }
            g.Freeze();
            dc.DrawGeometry(null, new Pen(brush, thickness) { LineJoin = PenLineJoin.Round }, g);
        }
        Line(_reference, B("B.TextSecondary"), 1.5);
        Line(_chosen, B("B.Accent"), 2);
    }
}
