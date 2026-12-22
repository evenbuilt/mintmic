using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MintMic.UI;

/// <summary>
/// Draws the app and tray icons from the logo geometry at the exact pixel size Windows asks for,
/// so they stay sharp at 100/150/200% scaling. No bitmap assets to go blurry.
/// </summary>
public static class AppIcons
{
    public enum Kind { App, Tray, TrayOff, TrayMuted }

    static Color C(string key) => Themes.ForIcon(key);

    public static BitmapSource Render(int px, Kind kind)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            double inset = 0;
            if (kind == Kind.App)
            {
                double r = px * 0.225;
                var bg = new SolidColorBrush(C("C.Bg"));
                var edge = new Pen(new SolidColorBrush(C("C.BorderStrong")), Math.Max(1, px / 64.0));
                double e = edge.Thickness / 2;
                dc.DrawRoundedRectangle(bg, edge, new Rect(e, e, px - 2 * e, px - 2 * e), r, r);
                inset = Math.Round(px * (px < 32 ? 0.13 : 0.17));
            }

            var ink = kind switch
            {
                Kind.TrayOff => C("C.TextTertiary"),
                Kind.TrayMuted => C("C.Danger"),
                _ => C("C.Accent"),
            };
            var brush = new SolidColorBrush(ink);
            Point from = new(px * 0.1, px * 0.06), to = new(px * 0.9, px * 0.94);
            double slash = Math.Max(1.6, px * 0.11);
            if (kind == Kind.TrayMuted)
            {
                var gap = new LineGeometry(from, to).GetWidenedPathGeometry(new Pen(Brushes.Black, slash * 2.4));
                dc.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, px, px)), gap));
            }
            dc.DrawGeometry(brush, null, Logo.In(new Rect(inset, inset, px - 2 * inset, px - 2 * inset)));
            if (kind == Kind.TrayMuted)
            {
                dc.Pop();
                // A slash across the mark, with a gap cut around it so it still reads at 16 px.
                dc.DrawLine(new Pen(brush, slash) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, from, to);
            }
        }
        var bmp = new RenderTargetBitmap(px, px, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(dv);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>The small-icon size for the system DPI: 16 at 100%, 24 at 150%, 32 at 200%.</summary>
    public static int TraySize()
    {
        try
        {
            uint dpi = GetDpiForSystem();
            int px = GetSystemMetricsForDpi(49 /* SM_CXSMICON */, dpi);
            return px > 0 ? px : 16;
        }
        catch (EntryPointNotFoundException)
        {
            return 16;
        }
    }

    /// <summary>A Windows icon handle from a rendered bitmap. Free with <see cref="Destroy"/>.</summary>
    public static IntPtr ToHIcon(BitmapSource src)
    {
        int w = src.PixelWidth, h = src.PixelHeight;
        var pixels = new byte[w * h * 4];
        src.CopyPixels(pixels, w * 4, 0);

        var bmi = new BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = w,
            biHeight = -h, // top-down
            biPlanes = 1,
            biBitCount = 32,
        };
        IntPtr color = CreateDIBSection(IntPtr.Zero, ref bmi, 0, out var bits, IntPtr.Zero, 0);
        if (color == IntPtr.Zero) return IntPtr.Zero;
        // WPF gives premultiplied BGRA; icons want straight alpha.
        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte a = pixels[i + 3];
            if (a is 0 or 255) continue;
            pixels[i] = (byte)Math.Min(255, pixels[i] * 255 / a);
            pixels[i + 1] = (byte)Math.Min(255, pixels[i + 1] * 255 / a);
            pixels[i + 2] = (byte)Math.Min(255, pixels[i + 2] * 255 / a);
        }
        Marshal.Copy(pixels, 0, bits, pixels.Length);
        // An all-zero AND mask: the alpha channel decides what shows.
        var maskBits = new byte[(w + 15) / 16 * 2 * h];
        var pin = GCHandle.Alloc(maskBits, GCHandleType.Pinned);
        IntPtr mask;
        try { mask = CreateBitmap(w, h, 1, 1, pin.AddrOfPinnedObject()); }
        finally { pin.Free(); }
        var info = new ICONINFO { fIcon = true, hbmColor = color, hbmMask = mask };
        IntPtr icon = CreateIconIndirect(ref info);
        DeleteObject(color);
        DeleteObject(mask);
        return icon;
    }

    public static void Destroy(IntPtr icon)
    {
        if (icon != IntPtr.Zero) DestroyIcon(icon);
    }

    /// <summary>Writes a multi-size .ico (PNG entries) for the exe and window icon.</summary>
    public static void WriteIco(string path, params int[] sizes)
    {
        var pngs = sizes.Select(px =>
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(Render(px, Kind.App)));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return (px, data: ms.ToArray());
        }).ToList();

        using var f = File.Create(path);
        using var w = new BinaryWriter(f);
        w.Write((short)0);
        w.Write((short)1);
        w.Write((short)pngs.Count);
        int offset = 6 + 16 * pngs.Count;
        foreach (var (px, data) in pngs)
        {
            w.Write((byte)(px >= 256 ? 0 : px));
            w.Write((byte)(px >= 256 ? 0 : px));
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((short)1);
            w.Write((short)32);
            w.Write(data.Length);
            w.Write(offset);
            offset += data.Length;
        }
        foreach (var (_, data) in pngs) w.Write(data);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)] public bool fIcon;
        public int xHotspot, yHotspot;
        public IntPtr hbmMask, hbmColor;
    }

    [DllImport("gdi32.dll")]
    static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);

    [DllImport("gdi32.dll")]
    static extern IntPtr CreateBitmap(int w, int h, uint planes, uint bitCount, IntPtr bits);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr obj);

    [DllImport("user32.dll")]
    static extern IntPtr CreateIconIndirect(ref ICONINFO info);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    static extern int GetSystemMetricsForDpi(int index, uint dpi);
}
