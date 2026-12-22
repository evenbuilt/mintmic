using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace MintMic.UI;

/// <summary>
/// An upright level meter, −60 to 0 dB, with a mark that remembers the last peak. Jumps up at once and falls slowly,
/// so it can be read. Can show a second mark, such as where the gate opens.
/// </summary>
public sealed class LevelMeter : FrameworkElement
{
    public const double Bottom = -60;
    static readonly double[] Scale = { 0, -12, -24, -36, -48 };
    const double Bar = 12, ScaleWidth = 28;

    double _level = -120, _peak = -120, _peakAge;
    double _shown = double.NaN, _shownPeak = double.NaN;
    bool _running;

    /// <summary>Peak level in dBFS since it was last asked. Null when there's no signal to show.</summary>
    public Func<double>? Source { get; set; }

    /// <summary>Numbers to the left of the bar instead of the right.</summary>
    public bool ScaleOnLeft { get; set; }

    double _mark = double.NaN;
    /// <summary>A line across the bar at this level. NaN for none.</summary>
    public double Mark { get => _mark; set { if (_mark.Equals(value)) return; _mark = value; InvalidateVisual(); } }

    public LevelMeter()
    {
        IsHitTestVisible = false;
        Width = Bar + ScaleWidth;
        Loaded += (_, _) => { if (!_running) { _running = true; FrameClock.Add(Tick); } };
        Unloaded += (_, _) => { if (_running) { _running = false; FrameClock.Remove(Tick); } };
    }

    void Tick(double dt)
    {
        double now = Source?.Invoke() ?? -120;
        _level = now > _level ? now : Math.Max(now, _level - 40 * dt);
        if (now >= _peak) { _peak = now; _peakAge = 0; }
        else if ((_peakAge += dt) > 1.2) _peak = Math.Max(_level, _peak - 30 * dt);
        // Redraw only when something moved by a visible amount.
        if (Math.Abs(_level - _shown) < 0.15 && Math.Abs(_peak - _shownPeak) < 0.15) return;
        (_shown, _shownPeak) = (_level, _peak);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double h = ActualHeight;
        if (h <= 0) return;
        Brush B(string key) => (Brush)FindResource(key);
        double Y(double db) => Math.Clamp(-db / -Bottom, 0, 1) * h;
        double x = ScaleOnLeft ? ScaleWidth : 0;
        var box = new Rect(x, 0, Bar, h);

        dc.PushClip(new RectangleGeometry(box, 4, 4));
        dc.DrawRectangle(B("B.Surface3"), null, box);
        double top = Y(_level);
        void Zone(string brush, double from, double to)
        {
            double a = Math.Max(Y(to), top), b = Y(from);
            if (b > a) dc.DrawRectangle(B(brush), null, new Rect(x, a, Bar, b - a));
        }
        Zone("B.Accent", Bottom, -6);
        Zone("B.Warning", -6, -1);
        Zone("B.Danger", -1, 1);
        if (_peak > Bottom + 0.5) dc.DrawRectangle(B(_peak >= -1 ? "B.Danger" : "B.Text"), null, new Rect(x, Math.Min(Y(_peak), h - 2), Bar, 2));
        dc.Pop();
        if (!double.IsNaN(_mark)) dc.DrawRectangle(B("B.Text"), null, new Rect(x - 4, Y(_mark) - 1, Bar + 8, 2));

        var type = new Typeface((FontFamily)FindResource("Font.Sans"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (var db in Scale)
        {
            var t = new FormattedText(db == 0 ? "0" : $"−{-db:0}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, type, (double)FindResource("Type.Caption"), B("B.TextTertiary"), dip);
            double tx = ScaleOnLeft ? ScaleWidth - 6 - t.Width : Bar + 6;
            dc.DrawText(t, new Point(tx, Math.Clamp(Y(db) - t.Height / 2, -2, h - t.Height)));
        }
    }

#if DEBUG
    internal void Demo(double level, double peak)
    {
        FrameClock.Remove(Tick);
        _running = false;
        (_level, _peak) = (level, peak);
        InvalidateVisual();
    }
#endif
}
