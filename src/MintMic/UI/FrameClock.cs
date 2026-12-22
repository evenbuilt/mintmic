using System.Diagnostics;
using System.Windows.Media;

namespace MintMic.UI;

/// <summary>
/// One shared per-frame tick. It only hooks the WPF render loop while something
/// is subscribed and the window is visible, so an idle or hidden app costs no CPU.
/// </summary>
public static class FrameClock
{
    static readonly List<Action<double>> Subscribers = new();
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static bool _hooked, _paused;
    static double _last;
    static TimeSpan _lastRenderTime;

    // Just under a 60 Hz frame (16.7 ms), so a 60 Hz screen still ticks every frame despite jitter.
    const double MinFrameSeconds = 0.0135;

    public static bool Paused
    {
        get => _paused;
        set { _paused = value; Sync(); }
    }

    public static bool IsRunning => _hooked;

    public static void Add(Action<double> tick)
    {
        if (!Subscribers.Contains(tick)) Subscribers.Add(tick);
        Sync();
    }

    public static void Remove(Action<double> tick)
    {
        Subscribers.Remove(tick);
        Sync();
    }

    static void Sync()
    {
        bool want = !_paused && Subscribers.Count > 0;
        if (want && !_hooked)
        {
            _last = Clock.Elapsed.TotalSeconds;
            CompositionTarget.Rendering += OnRendering;
            _hooked = true;
        }
        else if (!want && _hooked)
        {
            CompositionTarget.Rendering -= OnRendering;
            _hooked = false;
        }
    }

    static void OnRendering(object? sender, EventArgs e)
    {
        // Rendering can fire more than once per frame; only tick once.
        if (e is RenderingEventArgs r)
        {
            if (r.RenderingTime == _lastRenderTime) return;
            _lastRenderTime = r.RenderingTime;
        }
        double now = Clock.Elapsed.TotalSeconds;
        // Rendering fires every display refresh: 144, 240 Hz and up. Tick on whole frames
        // at about 60 fps (60 to 75 on fast screens) so a gaming monitor doesn't multiply the cost.
        if (now - _last < MinFrameSeconds) return;
        double dt = Math.Clamp(now - _last, 0, 0.05);
        _last = now;
        foreach (var tick in Subscribers.ToArray()) tick(dt);
    }
}
