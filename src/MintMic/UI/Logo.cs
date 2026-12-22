using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace MintMic.UI;

/// <summary>
/// The MintMic mark: two mic capsules joined by a wave. The website draws the same shape (src/lib/logo.ts there).
/// </summary>
public static class Logo
{
    const double Width = 947, Height = 736.5, Cut = 258, Line = 22.5;

    /// <summary>For IconView, in its 24-unit box, with a line that still shows at 16 px.</summary>
    public static Geometry Small { get; } = Shape(60, new Matrix(22 / Width, 0, 0, 22 / Width, 1, 12 - Height * 11 / Width));

    /// <summary>The mark as wide as <paramref name="box"/> and centered in it. The line between capsule and body sits on whole pixels.</summary>
    public static Geometry In(Rect box)
    {
        double s = box.Width / Width, line = Math.Max(1, Math.Round(Line * s));
        double top = Math.Round(box.Top + (box.Height - Height * s) / 2 + Cut * s) - Cut * s;
        return Shape(line / s, new Matrix(s, 0, 0, s, box.Left, top));
    }

    static Geometry Shape(double line, Matrix place)
    {
        string cut = (Cut - line).ToString(CultureInfo.InvariantCulture);
        var g = Geometry.Parse(
            $"F1 M0 {cut}V205.5A205.5 205.5 0 0 1 411 205.5V{cut}Z M536 {cut}V205.5A205.5 205.5 0 0 1 947 205.5V{cut}Z " +
            "M0 258H411V335A62.5 62.5 0 0 0 536 335V258H947V623.5A113 113 0 0 1 721 623.5V478A64.5 64.5 0 0 0 656.5 413.5" +
            "C633 413.5 613 426 598 446L563.5 493C541 521 508 536.5 473.5 536.5C439 536.5 406 521 383.5 493L349 446" +
            "C334 426 314 413.5 290.5 413.5A64.5 64.5 0 0 0 226 478V623.5A113 113 0 0 1 0 623.5Z").Clone();
        g.Transform = new MatrixTransform(place);
        g.Freeze();
        return g;
    }
}
