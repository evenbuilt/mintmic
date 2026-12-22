#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MintMic.UI;

namespace MintMic.Dev;

/// <summary>Debug only: --installer-art &lt;dir&gt; draws the installer's pictures from the logo and the theme's colors.</summary>
static class InstallerArt
{
    public static void Write(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (var (scale, name) in new[] { (1.0, "100"), (1.25, "125"), (1.5, "150"), (2.0, "200") })
        {
            Save(Path.Combine(dir, $"side-{name}.png"), (int)(164 * scale), (int)(314 * scale), dc => Side(dc, 164 * scale, 314 * scale));
            int small = (int)(58 * scale);
            Save(Path.Combine(dir, $"small-{name}.png"), small, small, dc => Small(dc, small));
        }
    }

    static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(0x04, 0x14, 0x0F));
    static Color C(string key) => (Color)Application.Current.FindResource(key);

    /// <summary>The first and last page: a solid mint panel with nothing on it but the mark, and a few pixels from the website at its foot.</summary>
    static void Side(DrawingContext dc, double w, double h)
    {
        dc.DrawRectangle(new SolidColorBrush(C("C.Accent")), null, new Rect(0, 0, w, h));
        double mark = Math.Round(w * 0.5);
        dc.DrawGeometry(Ink, null, Logo.In(new Rect((w - mark) / 2, h * 0.36 - mark / 2, mark, mark)));
        string[] rows = { "0000200030000100", "0301040206030204", "2604380529460638", "7939697959793969" };
        double cell = w / rows[0].Length;
        for (int y = 0; y < rows.Length; y++)
        for (int x = 0; x < rows[y].Length; x++)
        {
            if (rows[y][x] == '0') continue;
            double left = Math.Round(x * cell), top = Math.Round(h - (rows.Length - y) * cell);
            dc.PushOpacity((rows[y][x] - '0') / 9.0);
            dc.DrawRectangle(Ink, null, new Rect(left, top, Math.Round((x + 1) * cell) - left, Math.Round(h - (rows.Length - y - 1) * cell) - top));
            dc.Pop();
        }
    }

    /// <summary>The corner of the other pages: just the mark.</summary>
    static void Small(DrawingContext dc, double size)
    {
        dc.DrawRectangle(new SolidColorBrush(C("C.Bg")), null, new Rect(0, 0, size, size));
        double mark = Math.Round(size * 0.6);
        dc.DrawGeometry(new SolidColorBrush(C("C.Accent")), null, Logo.In(new Rect(Math.Round((size - mark) / 2), (size - mark) / 2, mark, mark)));
    }

    static void Save(string path, int w, int h, Action<DrawingContext> draw)
    {
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen()) draw(dc);
        var b = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        b.Render(v);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(b) } };
        using var f = File.Create(path);
        png.Save(f);
    }
}
#endif
