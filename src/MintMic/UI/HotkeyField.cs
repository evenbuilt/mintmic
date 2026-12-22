using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MintMic.Core;

namespace MintMic.UI;

/// <summary>A box that shows a shortcut and, once clicked, takes the next one that's pressed.</summary>
public sealed class HotkeyField : PressButton
{
    AppCore? _core;
    Func<Hotkey?>? _get;
    Func<Hotkey?, string?>? _set;
    TextBlock? _hint;
    string _idle = "";
    bool _capturing;

    public HotkeyField()
    {
        Click += (_, _) =>
        {
            if (IsChecked == true) Begin();
            else Cancel();
        };
        PreviewKeyDown += OnKey;
        LostKeyboardFocus += (_, _) => Cancel();
        Unloaded += (_, _) => Cancel();
    }

    /// <param name="get">The shortcut in use.</param>
    /// <param name="set">Saves a new one. Returns what's in the way, or null.</param>
    /// <param name="hint">Where to say what to do and what went wrong.</param>
    public void Connect(AppCore core, Func<Hotkey?> get, Func<Hotkey?, string?> set, TextBlock hint)
    {
        (_core, _get, _set, _hint, _idle) = (core, get, set, hint, hint.Text);
        Show();
    }

    /// <summary>Shows the shortcut again, and optionally something wrong with it.</summary>
    public void Show(string? problem = null)
    {
        if (_capturing || _get is null) return;
        IsChecked = false;
        Content = _get()?.ToString() ?? "None";
        Say(problem ?? _idle, problem is null ? null : "B.Danger");
    }

    void Say(string text, string? brush)
    {
        _hint!.Text = text;
        if (brush is null) _hint.ClearValue(TextBlock.ForegroundProperty);
        else _hint.SetResourceReference(TextBlock.ForegroundProperty, brush);
    }

    void Begin()
    {
        _capturing = true;
        _core!.PauseHotkeys();
        Content = "Press keys";
        Say("Esc to cancel, Backspace for none", "B.TextSecondary");
        Focus();
    }

    public void Cancel()
    {
        if (!_capturing) return;
        _capturing = false;
        _core!.ResumeHotkeys();
        Show();
    }

    void End(Hotkey? chosen)
    {
        _capturing = false;
        Show(_set!(chosen)); // also puts the shortcuts back
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (!_capturing) return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;

        if (key == Key.Escape && mods == ModifierKeys.None)
        {
            Cancel();
            return;
        }
        if (key is Key.Back or Key.Delete && mods == ModifierKeys.None)
        {
            End(null);
            return;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin)
        {
            Content = new Hotkey(mods, Key.None).ToString().Replace("None", "").TrimEnd(' ', '+') + " + …";
            return;
        }
        // A shortcut needs Ctrl, Alt or Win so plain typing never sets it off. F13–F24 are free keys.
        bool free = key is >= Key.F13 and <= Key.F24;
        if (!free && (mods & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) == 0)
        {
            Say("Add Ctrl, Alt or Win", "B.TextSecondary");
            return;
        }
        End(new Hotkey(mods, key));
    }

#if DEBUG
    internal void Demo()
    {
        IsChecked = true;
        Content = "Ctrl + Alt + …";
        Say("Esc to cancel, Backspace for none", "B.TextSecondary");
    }
#endif
}
