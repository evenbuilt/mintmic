using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace MintMic.Native;

/// <summary>
/// The notification-area icon through Shell_NotifyIcon, on a hidden window that also hears
/// Explorer restarting (so the icon comes back). Costs nothing while idle.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    const int CallbackMessage = 0x8000 + 0x4C; // WM_APP + n
    const int NimAdd = 0, NimModify = 1, NimDelete = 2, NimSetVersion = 4;
    const int NifMessage = 0x1, NifIcon = 0x2, NifTip = 0x4, NifInfo = 0x10, NifShowTip = 0x80;
    const int NiifInfo = 0x1, NiifWarning = 0x2, NiifRespectQuietTime = 0x80;
    const int NotifyIconVersion4 = 4;
    const int WmContextMenu = 0x007B, NinSelect = 0x0400, NinKeySelect = 0x0401;

    readonly HwndSource _window;
    readonly int _taskbarCreated;
    IntPtr _icon;
    string _tip = "MintMic";
    bool _added;

    /// <summary>Left click or Enter on the icon.</summary>
    public event Action? Activated;

    /// <summary>Right click or the menu key on the icon.</summary>
    public event Action? MenuRequested;

    public TrayIcon()
    {
        _window = new HwndSource(new HwndSourceParameters("MintMic tray") { Width = 0, Height = 0, WindowStyle = 0 });
        _window.AddHook(WndProc);
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    }

    public IntPtr Handle => _window.Handle;

    /// <summary>Shows or updates the icon. Takes ownership of <paramref name="icon"/>.</summary>
    public void Set(IntPtr icon, string tip)
    {
        var old = _icon;
        _icon = icon;
        _tip = tip.Length > 127 ? tip[..127] : tip;
        var data = Data(NifIcon | NifTip | NifShowTip | NifMessage);
        if (!_added)
        {
            _added = Shell_NotifyIcon(NimAdd, ref data);
            data.uTimeoutOrVersion = NotifyIconVersion4;
            if (_added) Shell_NotifyIcon(NimSetVersion, ref data);
        }
        else
        {
            Shell_NotifyIcon(NimModify, ref data);
        }
        if (old != IntPtr.Zero && old != icon) UI.AppIcons.Destroy(old);
    }

    /// <summary>A Windows notification. Windows keeps it back while a game is on screen or focus is on.</summary>
    public void Tell(string title, string text, bool warning = true)
    {
        if (!_added) return;
        var data = Data(NifInfo);
        (data.szInfoTitle, data.szInfo, data.dwInfoFlags) = (title, text, (warning ? NiifWarning : NiifInfo) | NiifRespectQuietTime);
        Shell_NotifyIcon(NimModify, ref data);
    }

    NOTIFYICONDATAW Data(int flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _window.Handle,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = _tip,
        szInfo = "",
        szInfoTitle = "",
    };

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == CallbackMessage)
        {
            int ev = (int)(lParam.ToInt64() & 0xFFFF);
            switch (ev)
            {
                case NinSelect or NinKeySelect:
                    Activated?.Invoke();
                    break;
                case WmContextMenu:
                    MenuRequested?.Invoke();
                    break;
            }
            handled = true;
        }
        else if (msg == _taskbarCreated && _taskbarCreated != 0)
        {
            // Explorer restarted: the icon is gone, add it again.
            _added = false;
            Set(_icon, _tip);
        }
        return IntPtr.Zero;
    }

    /// <summary>Lets a menu or window we open take the foreground, so clicking elsewhere closes it.</summary>
    public static void Foreground(IntPtr hwnd) => SetForegroundWindow(hwnd);

    public void Dispose()
    {
        if (_added)
        {
            var data = Data(0);
            Shell_NotifyIcon(NimDelete, ref data);
            _added = false;
        }
        UI.AppIcons.Destroy(_icon);
        _icon = IntPtr.Zero;
        _window.RemoveHook(WndProc);
        _window.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NOTIFYICONDATAW
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATAW data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hwnd);
}
