using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace MintMic.Native;

/// <summary>Windows 11 window styling: native rounded corners, dark or light frame, themed border.</summary>
internal static class Dwm
{
    const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    const int DWMWA_BORDER_COLOR = 34;
    const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    static extern int GetSystemMetricsForDpi(int index, uint dpi);

    /// <summary>How far a maximized window sticks out past each edge of the screen.</summary>
    public static Thickness MaximizedOverhang(Window window)
    {
        const int SM_CXFRAME = 32, SM_CYFRAME = 33, SM_CXPADDEDBORDER = 92;
        double scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        uint dpi = (uint)Math.Round(96 * scale);
        int pad = GetSystemMetricsForDpi(SM_CXPADDEDBORDER, dpi);
        double x = (GetSystemMetricsForDpi(SM_CXFRAME, dpi) + pad) / scale, y = (GetSystemMetricsForDpi(SM_CYFRAME, dpi) + pad) / scale;
        return new Thickness(x, y, x, y);
    }

    public static void Style(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        int dark = UI.Themes.Current == Core.Theme.Dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

        // Ignored on Windows 10, which has square corners.
        int round = DWMWCP_ROUND;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));

        if (window.TryFindResource("C.BorderStrong") is Color c)
        {
            int colorRef = c.R | (c.G << 8) | (c.B << 16);
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref colorRef, sizeof(int));
        }
    }
}
