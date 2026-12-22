using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace MintMic.UI;

/// <summary>
/// Draws a 24-unit stroke icon at any size while keeping the stroke weight fixed,
/// so every icon in the app has the same line weight whatever its size.
/// Color comes from the inherited text foreground.
/// </summary>
public sealed class IconView : FrameworkElement
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(
        nameof(Data), typeof(Geometry), typeof(IconView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((IconView)d)._scaled = null));

    public static readonly DependencyProperty SolidProperty = DependencyProperty.Register(
        nameof(Solid), typeof(Geometry), typeof(IconView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size), typeof(double), typeof(IconView),
        new FrameworkPropertyMetadata(20.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
            (d, _) => ((IconView)d)._scaled = null));

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness), typeof(double), typeof(IconView),
        new FrameworkPropertyMetadata(1.5, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(IconView),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    Geometry? _scaled;

    public Geometry? Data { get => (Geometry?)GetValue(DataProperty); set => SetValue(DataProperty, value); }
    /// <summary>A filled shape in the same box, such as the MintMic mark.</summary>
    public Geometry? Solid { get => (Geometry?)GetValue(SolidProperty); set => SetValue(SolidProperty, value); }
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public double StrokeThickness { get => (double)GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    public IconView()
    {
        SnapsToDevicePixels = true;
        if (Application.Current?.TryFindResource("Icon.Stroke") is double stroke)
            SetCurrentValue(StrokeThicknessProperty, stroke);
    }

    protected override Size MeasureOverride(Size available) => new(Size, Size);

    protected override void OnRender(DrawingContext dc)
    {
        if (Data is not null) DrawLines(dc);
        if (Solid is null) return;
        dc.PushTransform(new ScaleTransform(Size / 24.0, Size / 24.0));
        dc.DrawGeometry(Foreground, null, Solid);
        dc.Pop();
    }

    void DrawLines(DrawingContext dc)
    {
        if (_scaled is null)
        {
            var g = Data!.Clone();
            g.Transform = new ScaleTransform(Size / 24.0, Size / 24.0);
            g.Freeze();
            _scaled = g;
        }
        var pen = new Pen(Foreground, StrokeThickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        dc.DrawGeometry(null, pen, _scaled);
    }
}
