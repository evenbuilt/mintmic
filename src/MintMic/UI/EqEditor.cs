using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MintMic.Analysis;
using MintMic.Audio;
using MintMic.Core;

namespace MintMic.UI;

/// <summary>
/// The equalizer: up to ten points to drag over the live voice. Double-click adds or removes a point, the wheel makes
/// one wider or narrower, and everything works from the keyboard too: arrows move, plus and minus set the width,
/// Delete removes, Page Up and Page Down go from point to point.
/// </summary>
public sealed class EqEditor : FrameworkElement
{
    const double MinHz = LiveSpectrum.MinHz, MaxHz = LiveSpectrum.MaxHz, RangeDb = Sound.EqRange + 3, LabelHeight = 20, DotRadius = 9, Reach = 16;
    const int Points = 220;
    static readonly double[] GridHz = { 50, 100, 200, 500, 1000, 2000, 5000, 10000 }, GridDb = { -12, -6, 6, 12 };

    readonly LiveSpectrum _spectrum = new();
    readonly double[] _hz = new double[Points], _db = new double[Points];
    Sound? _sound;
    double _sampleRate = 48000;
    int _selected = -1, _hover = -1;
    bool _dragging, _running;
#pragma warning disable CS0649 // Only set for screenshots, in Debug builds.
    bool _demo;
#pragma warning restore CS0649

    public LevelTap? Input { get; set; }

    /// <summary>A point was moved, reshaped, added or removed. The second value names the drag, for undo.</summary>
    public event Action<IReadOnlyList<EqPoint>, string?>? Edited;
    public event Action? SelectionChanged;

    /// <summary>The point being worked on, or -1.</summary>
    public int Selected
    {
        get => _selected;
        set
        {
            value = Math.Clamp(value, -1, Count - 1);
            if (_selected == value) return;
            _selected = value;
            InvalidateVisual();
            SelectionChanged?.Invoke();
        }
    }

    int Count => _sound?.Eq.Points.Count ?? 0;

    public EqEditor()
    {
        Focusable = true;
        ClipToBounds = false;
        for (int i = 0; i < Points; i++) _hz[i] = MinHz * Math.Pow(MaxHz / MinHz, i / (Points - 1.0));
        SetResourceReference(FocusVisualStyleProperty, "Focus.RingSm");
        System.Windows.Automation.AutomationProperties.SetName(this, "Equalizer curve");
        System.Windows.Automation.AutomationProperties.SetHelpText(this, "Arrow keys move the point, plus and minus change its width, Delete removes it, Page Up and Page Down pick another.");
        Loaded += (_, _) => { if (!_running) { _running = true; FrameClock.Add(Tick); } };
        Unloaded += (_, _) => { if (_running) { _running = false; FrameClock.Remove(Tick); } };
    }

    public void Show(Sound sound, double sampleRate)
    {
        _sampleRate = sampleRate > 0 ? sampleRate : 48000;
        if (_sound != sound)
        {
            _sound = sound;
            var bands = sound.AllBands;
            for (int i = 0; i < Points; i++) _db[i] = Tuner.ResponseDb(bands, _hz[i], _sampleRate);
        }
        if (_selected >= Count) Selected = Count - 1;
        InvalidateVisual();
    }

    void Tick(double dt)
    {
        if (!_demo && IsVisible && _spectrum.Update(Input, (int)_sampleRate, dt)) InvalidateVisual();
    }

    // ---------------------------------------------------------------- geometry

    double W => ActualWidth;
    double H => ActualHeight - LabelHeight;
    double X(double hz) => Math.Log(hz / MinHz) / Math.Log(MaxHz / MinHz) * W;
    double Y(double db) => H / 2 - db / RangeDb * (H / 2);
    double HzAt(double x) => MinHz * Math.Pow(MaxHz / MinHz, Math.Clamp(x / W, 0, 1));
    double DbAt(double y) => (H / 2 - y) / (H / 2) * RangeDb;

    Point Spot(EqPoint p) => new(X(p.Hz), Y(p.GainDb));

    int Hit(Point at)
    {
        int best = -1;
        double near = Reach;
        for (int i = 0; i < Count; i++)
        {
            double d = (Spot(_sound!.Eq.Points[i]) - at).Length;
            if (d < near) (near, best) = (d, i);
        }
        return best;
    }

    static EqPoint Round(EqPoint p) => p with
    {
        Hz = p.Hz >= 1000 ? Math.Round(p.Hz / 10) * 10 : Math.Round(p.Hz),
        GainDb = Math.Round(Math.Clamp(p.GainDb, -Sound.EqRange, Sound.EqRange), 1),
        Q = Math.Round(Math.Clamp(p.Q, 0.3, 10), 2),
    };

    // ---------------------------------------------------------------- changes

    /// <summary>Replaces the selected point.</summary>
    public void Change(Func<EqPoint, EqPoint> change, string? gesture = null)
    {
        if (_sound is null || _selected < 0) return;
        var list = _sound.Eq.Points.ToList();
        list[_selected] = Round(change(list[_selected]));
        Edited?.Invoke(list, gesture);
    }

    public bool CanAdd => Count < Sound.MaxPoints;

    /// <summary>Adds a point, by default in the widest empty stretch of the voice.</summary>
    public void Add(double? hz = null, double gainDb = 0)
    {
        if (_sound is null || !CanAdd) return;
        double at = hz ?? new[] { 1000.0, 300, 3000, 150, 6000, 600, 10000, 2000, 4500, 450 }
            .MaxBy(c => _sound.Eq.Points.Select(p => Math.Abs(Math.Log(p.Hz / c))).DefaultIfEmpty(9).Min());
        var list = _sound.Eq.Points.Append(Round(new EqPoint(EqShape.Bell, at, gainDb, 1))).ToList();
        Edited?.Invoke(list, null);
        Selected = list.Count - 1;
    }

    public void Remove(int index)
    {
        if (_sound is null || index < 0 || index >= Count) return;
        var list = _sound.Eq.Points.ToList();
        list.RemoveAt(index);
        Edited?.Invoke(list, null);
        Selected = Math.Min(index, list.Count - 1);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        var at = e.GetPosition(this);
        int hit = Hit(at);
        if (e.ClickCount == 2)
        {
            if (hit >= 0) Remove(hit);
            else if (at.Y <= H) Add(HzAt(at.X), DbAt(at.Y));
        }
        else if (hit >= 0)
        {
            Selected = hit;
            _dragging = CaptureMouse();
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var at = e.GetPosition(this);
        if (_dragging)
        {
            Change(p => p with { Hz = Math.Clamp(HzAt(at.X), 20, 20000), GainDb = DbAt(at.Y) }, "eq-drag");
            return;
        }
        int hover = Hit(at);
        if (hover == _hover) return;
        _hover = hover;
        Cursor = hover >= 0 ? Cursors.Hand : null;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_dragging) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) => _dragging = false;

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (_hover < 0) return;
        _hover = -1;
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        int hit = Hit(e.GetPosition(this));
        if (hit < 0) return;
        Selected = hit;
        Change(p => p with { Q = p.Q * Math.Pow(1.12, e.Delta / 120.0) }, "eq-width");
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        bool fine = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        Action? act = e.Key switch
        {
            Key.Left => () => Change(p => p with { Hz = p.Hz / (fine ? 1.02 : 1.06) }, "eq-keys"),
            Key.Right => () => Change(p => p with { Hz = p.Hz * (fine ? 1.02 : 1.06) }, "eq-keys"),
            Key.Up => () => Change(p => p with { GainDb = p.GainDb + (fine ? 0.1 : 0.5) }, "eq-keys"),
            Key.Down => () => Change(p => p with { GainDb = p.GainDb - (fine ? 0.1 : 0.5) }, "eq-keys"),
            Key.OemPlus or Key.Add => () => Change(p => p with { Q = p.Q * 1.12 }, "eq-keys"),
            Key.OemMinus or Key.Subtract => () => Change(p => p with { Q = p.Q / 1.12 }, "eq-keys"),
            Key.Delete => () => Remove(_selected),
            Key.PageDown => () => Selected = Count == 0 ? -1 : (_selected + 1) % Count,
            Key.PageUp => () => Selected = Count == 0 ? -1 : (_selected + Count - 1) % Count,
            Key.Insert => () => Add(),
            _ => null,
        };
        if (act is null) return;
        if (_selected < 0 && Count > 0) Selected = 0;
        act();
        e.Handled = true;
    }

    // ---------------------------------------------------------------- drawing

    protected override void OnRender(DrawingContext dc)
    {
        double w = W, h = H;
        if (w <= 0 || h <= 0) return;
        Brush B(string key) => (Brush)FindResource(key);
        Color C(string key) => (Color)FindResource(key);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, ActualHeight)); // catches the mouse everywhere

        var type = new Typeface((FontFamily)FindResource("Font.Sans"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip, size = (double)FindResource("Type.Caption");
        FormattedText Text(string s, Brush b, Typeface? f = null) => new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, f ?? type, size, b, dip);

        var grid = new Pen(B("B.Border"), 1);
        foreach (var hz in GridHz)
        {
            double x = Math.Round(X(hz)) + 0.5;
            dc.DrawLine(grid, new Point(x, 0), new Point(x, h));
            var t = Text(hz >= 1000 ? $"{hz / 1000:0}k" : $"{hz:0}", B("B.TextTertiary"));
            dc.DrawText(t, new Point(Math.Clamp(x - t.Width / 2, 0, w - t.Width), h + LabelHeight - t.Height));
        }
        foreach (var db in GridDb)
        {
            double y = Math.Round(Y(db)) + 0.5;
            dc.DrawLine(grid, new Point(0, y), new Point(w, y));
            dc.DrawText(Text(db > 0 ? $"+{db:0}" : $"−{-db:0}", B("B.TextTertiary")), new Point(4, y - 16));
        }
        dc.DrawLine(new Pen(B("B.BorderStrong"), 1), new Point(0, Math.Round(Y(0)) + 0.5), new Point(w, Math.Round(Y(0)) + 0.5));

        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h)));
        double Ys(double db) => Math.Clamp((-18 - db) / 72, 0, 1) * h;
        dc.DrawGeometry(VoiceStrip.Fade(C("C.TextSecondary"), h, 70), null, VoiceStrip.Shape(_spectrum.Db, X, Ys, h, true));

        var line = new StreamGeometry();
        using (var c = line.Open())
        {
            c.BeginFigure(new Point(X(_hz[0]), Y(_db[0])), false, false);
            c.PolyLineTo(Enumerable.Range(1, Points - 1).Select(i => new Point(X(_hz[i]), Y(Math.Max(_db[i], -60)))).ToList(), true, true);
        }
        line.Freeze();
        bool on = _sound?.Eq.On == true;
        dc.DrawGeometry(null, new Pen(on ? B("B.Accent") : B("B.TextDisabled"), 2) { LineJoin = PenLineJoin.Round }, line);
        dc.Pop();

        for (int i = 0; i < Count; i++)
        {
            var p = _sound!.Eq.Points[i];
            var at = Spot(p);
            bool selected = i == _selected;
            if (selected)
                dc.DrawLine(new Pen(B("B.AccentEdge"), 1), new Point(at.X, Y(0)), at);
            dc.DrawEllipse(selected ? B("B.Accent") : B(i == _hover ? "B.Surface3" : "B.Surface2"),
                new Pen(on ? B("B.Accent") : B("B.TextDisabled"), 1.5), at, DotRadius, DotRadius);
            var t = Text((i + 1).ToString(), selected ? B("B.OnAccent") : B("B.Text"), new Typeface(type.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal));
            dc.DrawText(t, new Point(at.X - t.Width / 2, at.Y - t.Height / 2));
        }
    }

#if DEBUG
    internal void Demo(int selected)
    {
        _demo = true;
        _spectrum.Demo(1);
        Selected = selected;
        InvalidateVisual();
    }
#endif
}
