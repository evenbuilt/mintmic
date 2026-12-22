using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using MintMic.Core;

namespace MintMic.Native;

/// <summary>
/// Global shortcuts through RegisterHotKey on a hidden message-only window: one for mute, one per profile that has one.
/// No keyboard hooks, no polling: Windows posts WM_HOTKEY only when a combination is pressed,
/// which keeps MintMic safe to run next to anti-cheat software.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    const int WmHotkey = 0x0312;
    const int Id = 0xC1C7;
    const uint ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModWin = 0x8, ModNoRepeat = 0x4000;

    readonly HwndSource _window;
    readonly List<string> _profiles = new();
    bool _registered;

    public event Action? Pressed;

    /// <summary>The id of the profile whose shortcut was pressed.</summary>
    public event Action<string>? ProfilePressed;

    public Hotkey? Current { get; private set; }

    public HotkeyService()
    {
        var p = new HwndSourceParameters("MintMic hotkey")
        {
            ParentWindow = new IntPtr(-3), // HWND_MESSAGE
            Width = 0,
            Height = 0,
            WindowStyle = 0,
        };
        _window = new HwndSource(p);
        _window.AddHook(WndProc);
    }

    /// <summary>Registers the shortcut, replacing the previous one. False if another app already owns it.</summary>
    public bool Set(Hotkey? hotkey)
    {
        Unregister();
        Current = null;
        if (hotkey is null) return true;
        _registered = Register(Id, hotkey);
        if (_registered) Current = hotkey;
        return _registered;
    }

    /// <summary>Registers the profiles' shortcuts, replacing the previous ones. Returns the ones another app already owns.</summary>
    public HashSet<string> SetProfiles(IEnumerable<(string Id, Hotkey Key)> profiles)
    {
        for (int i = 0; i < _profiles.Count; i++) UnregisterHotKey(_window.Handle, Id + 1 + i);
        _profiles.Clear();
        var taken = new HashSet<string>();
        foreach (var (id, key) in profiles)
        {
            _profiles.Add(id);
            if (!Register(Id + _profiles.Count, key)) taken.Add(id);
        }
        return taken;
    }

    bool Register(int id, Hotkey hotkey)
    {
        uint mods = ModNoRepeat;
        if (hotkey.Modifiers.HasFlag(ModifierKeys.Alt)) mods |= ModAlt;
        if (hotkey.Modifiers.HasFlag(ModifierKeys.Control)) mods |= ModControl;
        if (hotkey.Modifiers.HasFlag(ModifierKeys.Shift)) mods |= ModShift;
        if (hotkey.Modifiers.HasFlag(ModifierKeys.Windows)) mods |= ModWin;
        uint vk = (uint)KeyInterop.VirtualKeyFromKey(hotkey.Key);
        return RegisterHotKey(_window.Handle, id, mods, vk);
    }

    void Unregister()
    {
        if (!_registered) return;
        UnregisterHotKey(_window.Handle, Id);
        _registered = false;
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmHotkey) return IntPtr.Zero;
        int id = wParam.ToInt32() - Id;
        if (id == 0)
        {
            handled = true;
            Pressed?.Invoke();
        }
        else if (id > 0 && id <= _profiles.Count)
        {
            handled = true;
            ProfilePressed?.Invoke(_profiles[id - 1]);
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        Unregister();
        SetProfiles(Array.Empty<(string, Hotkey)>());
        _window.RemoveHook(WndProc);
        _window.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
