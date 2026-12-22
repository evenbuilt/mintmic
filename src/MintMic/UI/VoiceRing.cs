using System.Windows;
using System.Windows.Media;

namespace MintMic.UI;

/// <summary>
/// The hero ring. Glow is a radial gradient (no blur effects); the outline bends with
/// the live input level; scan pulses ripple outward while detecting.
/// Ticks only while something is moving, so an idle ring costs nothing.
/// </summary>
public sealed class VoiceRing : FrameworkElement
{
    public enum RingMode { Idle, Scanning, Live, Error }

    // Tokens
    double _r0 = 84, _stroke = 2, _glowRatio = 0.6, _scanReach = 88, _scanEvery = 0.55, _pulseLife = 1.6, _deform = 5;
    Color _accent = Colors.Aquamarine, _muted = Colors.Gray;
    bool _tokensRead;

    // State
    RingMode _mode = RingMode.Idle;
    double _t, _level, _intensity = 0.55, _tint, _bump, _nextPulse, _spin;
    double _progress, _progressTarget = double.NaN, _progressAlpha;
    readonly List<double> _pulses = new();
    bool _running;
#if DEBUG
    bool _demo; // set by the snapshot tool so stills show the ring's shape with motion off
#else
    const bool _demo = false;
#endif

    // Cached drawing resources
    RadialGradientBrush? _glow;
    Color _cachedTint;
    readonly LinearGradientBrush _strokeBrush;
    readonly RotateTransform _spinTransform = new(0, 0.5, 0.5);

    /// <summary>Returns the current input level, 0..1. Polled once per frame.</summary>
    public Func<double>? LevelSource { get; set; }

    public VoiceRing()
    {
        IsHitTestVisible = false;
        _strokeBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1), RelativeTransform = _spinTransform };
        Loaded += (_, _) => { ReadTokens(); Kick(); };
        Unloaded += (_, _) => Stop();
        Motion.Changed += () => { if (!Motion.Enabled) _pulses.Clear(); Kick(); };
    }

    public RingMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            _mode = value;
            if (value == RingMode.Scanning) _nextPulse = _t;
            Kick();
        }
    }

    /// <summary>
    /// A thin arc around the ring that fills clockwise from the top, 0..1.
    /// NaN hides it. Used to show how long is left while recording.
    /// </summary>
    public double Progress
    {
        get => _progressTarget;
        set
        {
            if (!double.IsNaN(value) && (double.IsNaN(_progressTarget) || value < _progress - 0.25)) _progress = Math.Clamp(value, 0, 1);
            _progressTarget = double.IsNaN(value) ? value : Math.Clamp(value, 0, 1);
            Kick();
        }
    }

    /// <summary>The ring snaps when a mic locks in: a brief swell plus one bright pulse.</summary>
    public void Lock()
    {
        if (!Motion.Enabled) return;
        _bump = 1;
        _pulses.Add(_t);
        Kick();
    }

    /// <summary>Takes its colors again after a change of theme.</summary>
    internal void Restyle()
    {
        _tokensRead = false;
        ReadTokens();
        Kick();
    }

    void ReadTokens()
    {
        if (_tokensRead) return;
        double D(string k, double f) => TryFindResource(k) is double v ? v : f;
        Color C(string k, Color f) => TryFindResource(k) is Color v ? v : f;
        _r0 = D("Ring.Radius", _r0);
        _stroke = D("Ring.Stroke", _stroke);
        _glowRatio = D("Ring.GlowRatio", _glowRatio);
        _scanReach = D("Ring.ScanReach", _scanReach);
        _scanEvery = D("Ring.ScanEvery", _scanEvery);
        _pulseLife = D("Ring.PulseLife", _pulseLife);
        _deform = D("Ring.Deform", _deform);
        _accent = C("C.Accent", _accent);
        _muted = C("C.TextTertiary", _muted);
        _tokensRead = true;
        _glow = null;
    }

    void Kick()
    {
        if (_running) return;
        _running = true;
        FrameClock.Add(Tick);
    }

    void Stop()
    {
        if (!_running) return;
        _running = false;
        FrameClock.Remove(Tick);
    }

    static double TargetIntensity(RingMode m) => m switch
    {
        RingMode.Scanning => 0.85,
        RingMode.Live => 1.0,
        RingMode.Error => 0.45,
        _ => 0.72,
    };

    static double Approach(double current, double target, double dt, double tau) =>
        current + (target - current) * (1 - Math.Exp(-dt / tau));

    void Tick(double dt)
    {
        bool motion = Motion.Enabled;
        _t += dt;

        bool listening = _mode is RingMode.Live or RingMode.Scanning;
        double target = listening ? Math.Clamp(LevelSource?.Invoke() ?? 0, 0, 1) : 0;
        _level = Approach(_level, target, dt, target > _level ? 0.045 : 0.22);

        double ti = TargetIntensity(_mode);
        double tt = _mode == RingMode.Error ? 1 : 0;
        _intensity = Approach(_intensity, ti, dt, 0.3);
        _tint = Approach(_tint, tt, dt, 0.3);
        _bump *= Math.Exp(-dt / 0.16);
        bool showProgress = !double.IsNaN(_progressTarget);
        _progressAlpha = Approach(_progressAlpha, showProgress ? 1 : 0, dt, 0.12);
        if (showProgress) _progress = motion ? Approach(_progress, _progressTarget, dt, 0.08) : _progressTarget;

        if (motion && listening)
            _spin = (_spin + dt * (_mode == RingMode.Scanning ? 90 : 20)) % 360;

        if (motion && _mode == RingMode.Scanning && _t >= _nextPulse)
        {
            _pulses.Add(_t);
            _nextPulse = _t + _scanEvery;
        }
        _pulses.RemoveAll(p => _t - p >= _pulseLife);

        InvalidateVisual();

        bool settled = !listening && _pulses.Count == 0 && _bump < 0.002 && _level < 0.002
                       && Math.Abs(ti - _intensity) < 0.003 && Math.Abs(tt - _tint) < 0.003
                       && (showProgress ? Math.Abs(_progress - _progressTarget) < 0.001 && _progressAlpha > 0.998 : _progressAlpha < 0.002);
        if (settled)
        {
            _intensity = ti; _tint = tt; _level = 0; _bump = 0;
            _progressAlpha = showProgress ? 1 : 0;
            if (showProgress) _progress = _progressTarget;
            Stop();
            InvalidateVisual();
        }
    }

    static Color Lerp(Color a, Color b, double t) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    static Color Alpha(Color c, double a) => Color.FromArgb((byte)Math.Clamp(a * 255, 0, 255), c.R, c.G, c.B);

    void UpdateBrushes(Color tint)
    {
        if (_glow != null && tint == _cachedTint) return;
        _cachedTint = tint;

        // Glow peaks right at the ring line and falls off outward, like light, not a blur.
        double k = _glowRatio, o = 1 - k;
        var stops = new GradientStopCollection
        {
            new(Alpha(tint, 0), 0),
            new(Alpha(tint, 0), k * 0.70),
            new(Alpha(tint, 0.07), k * 0.90),
            new(Alpha(tint, 0.28), k * 0.97),
            new(Alpha(tint, 0.42), k),
            new(Alpha(tint, 0.28), k + o * 0.08),
            new(Alpha(tint, 0.13), k + o * 0.25),
            new(Alpha(tint, 0.05), k + o * 0.50),
            new(Alpha(tint, 0.015), k + o * 0.75),
            new(Alpha(tint, 0), 1),
        };
        _glow = new RadialGradientBrush(stops);
        _glow.Freeze();

        _strokeBrush.GradientStops = new GradientStopCollection
        {
            new(Alpha(tint, 1.0), 0),
            new(Alpha(tint, 0.38), 0.55),
            new(Alpha(tint, 0.85), 1),
        };

    }

    protected override void OnRender(DrawingContext dc)
    {
        ReadTokens();
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        var tint = Lerp(_accent, _muted, _tint);
        UpdateBrushes(tint);

        double r = _r0 * (1 + 0.035 * _level + 0.05 * _bump);

        // 1. Glow
        double glowAlpha = Math.Clamp((0.30 + 0.70 * _level + 0.5 * _bump) * _intensity, 0, 1);
        double glowR = r / _glowRatio;
        dc.PushOpacity(glowAlpha);
        dc.DrawEllipse(_glow, null, c, glowR, glowR);
        dc.Pop();

        // 2. Scan pulses
        foreach (var start in _pulses)
        {
            double f = (_t - start) / _pulseLife;
            double eased = 1 - Math.Pow(1 - f, 3);
            double pr = r + eased * _scanReach;
            double a = 0.55 * Math.Pow(1 - f, 2) * _intensity;
            var brush = new SolidColorBrush(Alpha(tint, a));
            brush.Freeze();
            var pen = new Pen(brush, 1.5);
            pen.Freeze();
            dc.DrawEllipse(null, pen, c, pr, pr);
        }

        // 3. The ring itself
        _spinTransform.Angle = _spin;
        _strokeBrush.Opacity = 0.55 + 0.45 * _intensity;
        var ringPen = new Pen(_strokeBrush, _stroke + 1.2 * _level + 1.0 * _bump) { LineJoin = PenLineJoin.Round };

        double amp = (Motion.Enabled || _demo) ? _deform * _level : 0;
        if (amp < 0.15) dc.DrawEllipse(null, ringPen, c, r, r);
        else dc.DrawGeometry(null, ringPen, Blob(c, r, amp));

        // 4. Progress: a quiet track with the elapsed part in the accent
        if (_progressAlpha > 0.01) DrawProgress(dc, c);
    }

    const double ProgressGap = 18, ProgressStroke = 2;

    void DrawProgress(DrawingContext dc, Point c)
    {
        double pr = _r0 + ProgressGap;
        var track = new Pen(new SolidColorBrush(Alpha(_muted, 0.22 * _progressAlpha)), ProgressStroke);
        track.Freeze();
        dc.DrawEllipse(null, track, c, pr, pr);

        double p = Math.Clamp(_progress, 0, 1);
        if (p <= 0.002) return;
        var fill = new Pen(new SolidColorBrush(Alpha(_accent, 0.95 * _progressAlpha)), ProgressStroke)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        fill.Freeze();
        if (p >= 0.999)
        {
            dc.DrawEllipse(null, fill, c, pr, pr);
            return;
        }
        double a = p * Math.PI * 2;
        var start = new Point(c.X, c.Y - pr);
        var end = new Point(c.X + pr * Math.Sin(a), c.Y - pr * Math.Cos(a));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(start, false, false);
            ctx.ArcTo(end, new Size(pr, pr), 0, p > 0.5, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, fill, g);
    }

    StreamGeometry Blob(Point c, double r, double amp)
    {
        const int n = 144;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            var pts = new List<Point>(n);
            for (int i = 0; i < n; i++)
            {
                double a = i * Math.PI * 2 / n;
                // Mostly fine, fast ripples so it reads as a vibrating string, not a blob.
                double d = 0.30 * Math.Sin(3 * a + _t * 1.4)
                         + 0.30 * Math.Sin(7 * a - _t * 3.2)
                         + 0.25 * Math.Sin(12 * a + _t * 5.3)
                         + 0.15 * Math.Sin(19 * a - _t * 7.9);
                double rr = r + amp * d;
                pts.Add(new Point(c.X + rr * Math.Cos(a), c.Y + rr * Math.Sin(a)));
            }
            ctx.BeginFigure(pts[0], false, true);
            ctx.PolyLineTo(pts.Skip(1).ToList(), true, true);
        }
        g.Freeze();
        return g;
    }

#if DEBUG
    /// <summary>Freeze the ring in a given look for design snapshots.</summary>
    internal void Demo(RingMode mode, double level, params double[] pulseAges)
    {
        Stop();
        ReadTokens();
        _demo = true;
        _mode = mode;
        _t = 10;
        _level = level;
        _intensity = TargetIntensity(mode);
        _tint = mode == RingMode.Error ? 1 : 0;
        _bump = 0;
        _spin = 35;
        _pulses.Clear();
        foreach (var age in pulseAges) _pulses.Add(_t - age);
        InvalidateVisual();
    }

    internal void DemoProgress(double p)
    {
        _progressTarget = p;
        _progress = double.IsNaN(p) ? 0 : p;
        _progressAlpha = double.IsNaN(p) ? 0 : 1;
        InvalidateVisual();
    }
#endif
}
