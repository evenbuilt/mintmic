using System.Windows;
using System.Windows.Media;

namespace MintMic.UI;

/// <summary>
/// The colored part of a slider track. It grows from zero, so a two-way slider such as Warmth
/// shows which way and how far it's turned; a small mark shows where zero is.
/// </summary>
public sealed class SliderFill : FrameworkElement
{
    static DependencyProperty Prop(string name, double value) => DependencyProperty.Register(name, typeof(double), typeof(SliderFill),
        new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ValueProperty = Prop(nameof(Value), 0);
    public static readonly DependencyProperty MinimumProperty = Prop(nameof(Minimum), 0);
    public static readonly DependencyProperty MaximumProperty = Prop(nameof(Maximum), 1);

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }

    public SliderFill() => IsHitTestVisible = false;

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, range = Maximum - Minimum;
        if (w <= 0 || h <= 0 || range <= 0) return;
        double X(double v) => Math.Clamp((v - Minimum) / range, 0, 1) * w;
        double bar = (double)FindResource("Meter.Height"), top = (h - bar) / 2;
        double zero = Maximum > 0 ? X(0) : 0, at = X(Value);

        if (Math.Abs(at - zero) > 0.5)
            dc.DrawRoundedRectangle((Brush)FindResource("B.Accent"), null, new Rect(Math.Min(zero, at), top, Math.Abs(at - zero), bar), bar / 2, bar / 2);
        if (Minimum < 0 && Maximum > 0)
            dc.DrawRoundedRectangle((Brush)FindResource("B.TextTertiary"), null, new Rect(zero - 1, h / 2 - 5, 2, 10), 1, 1);
    }
}
