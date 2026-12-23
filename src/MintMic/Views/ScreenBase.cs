using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MintMic.UI;
using RingMode = MintMic.UI.VoiceRing.RingMode;
using Tone = MintMic.MainWindow.GlyphTone;
using Place = MintMic.MainWindow.RingPlace;

namespace MintMic.Views;

/// <summary>
/// Shared plumbing for every step after Detect: moving the ring, making room for it,
/// and swapping header text with the same quick fade-out, settle-in motion.
/// </summary>
public class ScreenBase : UserControl, IScreen
{
    protected readonly Flow Flow;
    protected MainWindow Shell => Flow.Shell;
    protected VoiceRing Ring => Flow.Shell.RingView;

    readonly Dictionary<FrameworkElement, int> _swaps = new();

    // For the XAML designer only.
    protected ScreenBase() => Flow = null!;

    protected ScreenBase(Flow flow) => Flow = flow;

    /// <summary>This step needs more than the usual narrow column.</summary>
    public virtual bool IsWide => false;

    /// <summary>Moves the ring and resizes the space reserved for it (a Border named RingSpace).</summary>
    protected void MoveRing(Place place, RingMode mode, Geometry glyph, Tone tone = Tone.Dim)
    {
        Shell.SetRing(place, mode, glyph, tone);
        if (FindName("RingSpace") is FrameworkElement space)
        {
            if (space.IsLoaded || space.ActualHeight > 0)
                Motion.To(space, HeightProperty, MainWindow.SpaceFor(place), Motion.Screen, Motion.Emphasized);
            else
                Motion.Set(space, HeightProperty, MainWindow.SpaceFor(place));
        }
    }

    /// <summary>Fades a block out, runs <paramref name="update"/>, then settles it back in from below.</summary>
    protected async Task Swap(FrameworkElement block, TranslateTransform shift, Action update, bool instant = false)
    {
        int v = _swaps.TryGetValue(block, out var n) ? n + 1 : 1;
        _swaps[block] = v;
        if (!instant && Motion.Enabled && block.Opacity > 0)
        {
            Motion.To(block, OpacityProperty, 0, Motion.Fast);
            Motion.To(shift, TranslateTransform.YProperty, -6, Motion.Fast);
            await Task.Delay(Motion.Fast);
            if (_swaps[block] != v) return;
        }
        update();
        if (instant)
        {
            Motion.Set(block, OpacityProperty, 1);
            Motion.Set(shift, TranslateTransform.YProperty, 0);
            return;
        }
        Motion.Rise(block, shift);
    }

    /// <summary>Shows or collapses an element, fading it in when it appears.</summary>
    protected static void Reveal(UIElement e, bool show, TimeSpan? delay = null)
    {
        if (!show)
        {
            e.Visibility = Visibility.Collapsed;
            return;
        }
        if (e.Visibility == Visibility.Visible) return;
        e.Visibility = Visibility.Visible;
        Motion.Set(e, OpacityProperty, 0);
        Motion.To(e, OpacityProperty, 1, Motion.Screen, Motion.Emphasized, delay);
    }

    protected static void SetText(TextBlock block, string? text)
    {
        block.Text = text ?? "";
        block.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    public virtual void OnShown() { }

    public virtual void OnLeaving() { }

    public virtual void OnWindowShown(bool shown) { }
}
