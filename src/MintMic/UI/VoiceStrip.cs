using System.Windows;
using System.Windows.Media;
using MintMic.Audio;

namespace MintMic.UI;

/// <summary>The voice as a live landscape: the mic itself in grey behind, what apps hear in the accent in front.</summary>
public sealed class VoiceStrip : FrameworkElement
{
    readonly LiveSpectrum _in = new(), _out = new();
    bool _running;

    public LevelTap? Input { get; set; }
    public LevelTap? Output { get; set; }
    public int SampleRate { get; set; } = 48000;

    public VoiceStrip()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) => { if (!_running) { _running = true; FrameClock.Add(Tick); } };
        Unloaded += (_, _) => { if (_running) { _running = false; FrameClock.Remove(Tick); } };
    }

    void Tick(double dt)
    {
        bool a = _in.Update(Input, SampleRate, dt), b = _out.Update(Output, SampleRate, dt);
        if (a || b) InvalidateVisual();
    }

    /// <summary>A smooth line through the bands. Closed along the bottom when it's to be filled.</summary>
    internal static StreamGeometry Shape(IReadOnlyList<double> db, Func<double, double> x, Func<double, double> y, double bottom, bool closed)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            var p = Enumerable.Range(0, LiveSpectrum.Bands).Select(b => new Point(x(LiveSpectrum.Hz(b)), y(db[b]))).ToList();
            if (closed)
            {
                c.BeginFigure(new Point(p[0].X, bottom), true, true);
                c.LineTo(p[0], false, false);
            }
            else c.BeginFigure(p[0], false, false);
            for (int i = 1; i < p.Count; i++)
                c.QuadraticBezierTo(p[i - 1], new Point((p[i - 1].X + p[i].X) / 2, (p[i - 1].Y + p[i].Y) / 2), true, true);
            c.LineTo(p[^1], true, true);
            if (closed) c.LineTo(new Point(p[^1].X, bottom), false, false);
        }
        g.Freeze();
        return g;
    }

    internal static Brush Fade(Color c, double height, byte top)
    {
        var b = new LinearGradientBrush(Color.FromArgb(top, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B), new Point(0, 0), new Point(0, height))
        { MappingMode = BrushMappingMode.Absolute };
        b.Freeze();
        return b;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        double X(double hz) => Math.Log(hz / LiveSpectrum.MinHz) / Math.Log(LiveSpectrum.MaxHz / LiveSpectrum.MinHz) * w;
        double Y(double db) => Math.Clamp((-18 - db) / 72, 0, 1) * h;
        var grey = (Color)FindResource("C.TextSecondary");
        var mint = (Color)FindResource("C.Accent");
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
        dc.DrawGeometry(Fade(grey, h, 50), null, Shape(_in.Db, X, Y, h, true));
        dc.DrawGeometry(Fade(mint, h, 110), null, Shape(_out.Db, X, Y, h, true));
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(200, mint.R, mint.G, mint.B)), 1.5) { LineJoin = PenLineJoin.Round }, Shape(_out.Db, X, Y, h, false));
        dc.Pop();
    }

#if DEBUG
    internal void Demo()
    {
        FrameClock.Remove(Tick);
        _running = false;
        _in.Demo();
        _out.Demo(1.6);
        InvalidateVisual();
    }
#endif
}
