using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MintMic.UI;

/// <summary>
/// Motion tokens from Theme.xaml plus helpers that respect the Windows
/// "Animation effects" setting. With motion off, every change is instant.
/// </summary>
public static class Motion
{
    static bool _forcedOff;

    public static bool Enabled => !_forcedOff && SystemParameters.ClientAreaAnimation;

    /// <summary>Raised when the Windows animation setting changes.</summary>
    public static event Action? Changed;

    static Motion()
    {
        SystemParameters.StaticPropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) Changed?.Invoke();
        };
    }

    internal static void ForceOff() => _forcedOff = true;

    public static TimeSpan Fast => Time("Motion.Fast");
    public static TimeSpan Slow => Time("Motion.Slow");
    public static TimeSpan Screen => Time("Motion.Screen");
    public static TimeSpan Reveal => Time("Motion.Reveal");

    public static IEasingFunction Out => Ease("Ease.Out");
    public static IEasingFunction Emphasized => Ease("Ease.Emphasized");

    public static double Token(string key) => (double)Application.Current.FindResource(key);

    static TimeSpan Time(string key) =>
        Application.Current.TryFindResource(key) is Duration { HasTimeSpan: true } d ? d.TimeSpan : TimeSpan.FromMilliseconds(200);

    static IEasingFunction Ease(string key) => (IEasingFunction)Application.Current.FindResource(key);

    /// <summary>Animate a double property, or set it instantly when motion is off.</summary>
    public static void To(IAnimatable target, DependencyProperty dp, double to, TimeSpan duration,
                          IEasingFunction? ease = null, TimeSpan? delay = null)
    {
        if (!Enabled || duration <= TimeSpan.Zero)
        {
            Set(target, dp, to);
            return;
        }
        var anim = new DoubleAnimation(to, duration)
        {
            EasingFunction = ease ?? Out,
            BeginTime = delay ?? TimeSpan.Zero,
        };
        target.BeginAnimation(dp, anim, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>
    /// Counts a number up (or down) on the frame clock, easing out hard so it lands softly.
    /// Returns a cancel action. With motion off it jumps straight to the end value.
    /// </summary>
    public static Action Count(Action<double> set, double from, double to, TimeSpan duration, TimeSpan delay = default)
    {
        if (!Enabled || duration <= TimeSpan.Zero)
        {
            set(to);
            return static () => { };
        }
        double t = -delay.TotalSeconds, d = duration.TotalSeconds;
        set(from);
        Action<double>? tick = null;
        tick = dt =>
        {
            t += dt;
            if (t < 0) return;
            double p = Math.Min(1, t / d);
            set(from + (to - from) * (1 - Math.Pow(1 - p, 5)));
            if (p >= 1) FrameClock.Remove(tick!);
        };
        FrameClock.Add(tick);
        return () => FrameClock.Remove(tick);
    }

    /// <summary>Fade and rise an element into place, optionally after a delay.</summary>
    public static void Rise(UIElement e, TranslateTransform shift, TimeSpan? delay = null, double from = 8)
    {
        Set(e, UIElement.OpacityProperty, 0);
        Set(shift, TranslateTransform.YProperty, from);
        To(e, UIElement.OpacityProperty, 1, Screen, Emphasized, delay);
        To(shift, TranslateTransform.YProperty, 0, Screen, Emphasized, delay);
    }

    /// <summary>Cancel any animation on the property and set it now.</summary>
    public static void Set(IAnimatable target, DependencyProperty dp, double value)
    {
        target.BeginAnimation(dp, null);
        ((DependencyObject)target).SetValue(dp, value);
    }
}
