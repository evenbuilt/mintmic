using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using MintMic.Core;
using MintMic.Native;
using MintMic.UI;

namespace MintMic;

/// <summary>
/// The tray icon and its menu: mute, on/off, mode, open, quit. The icon shows the state at a
/// glance: teal when tuning is on, grey when off or not tuned, red with a slash when muted.
/// </summary>
public sealed class Tray : IDisposable
{
    readonly AppCore _core;
    readonly TrayIcon _icon = new();
    readonly Action _open, _quit;
    (AppIcons.Kind Kind, int Size, string Tip)? _shown;

    public Tray(AppCore core, Action open, Action quit)
    {
        _core = core;
        _open = open;
        _quit = quit;
        _icon.Activated += open;
        _icon.MenuRequested += ShowMenu;
        core.Changed += OnChanged;
        core.EngineCrashed += OnCrashed;
        Refresh();
    }

    DateTime _told;

    void OnCrashed() => Application.Current.Dispatcher.BeginInvoke(() =>
    {
        // One that keeps failing doesn't need a message each time.
        if (DateTime.UtcNow - _told < TimeSpan.FromMinutes(5)) return;
        _told = DateTime.UtcNow;
        _icon.Tell("Your mic was silent for a moment", "MintMic's sound engine stopped, so MintMic is starting it again.");
    });

    public void TellUpdate(Update update) =>
        _icon.Tell($"MintMic {update.Version} is ready", "Click Update in MintMic's settings to get it.", warning: false);

    void OnChanged() => Application.Current.Dispatcher.BeginInvoke(Refresh);

    public void Refresh()
    {
        var mic = _core.Current;
        bool tuned = mic?.IsTuned == true;
        bool? muted = _core.IsMuted;

        var kind = muted == true ? AppIcons.Kind.TrayMuted
            : tuned && mic!.Enabled ? AppIcons.Kind.Tray
            : AppIcons.Kind.TrayOff;
        string tip = muted == true ? "MintMic: mic muted"
            : !tuned ? "MintMic: not tuned yet"
            : !mic!.Enabled ? "MintMic: off"
            : muted is null ? $"MintMic: {mic.Name} not plugged in"
            : $"MintMic: {_core.Desk.Profile?.Name ?? ModeText.Title(mic.Mode)}";
        if (_core.Problem is { } problem) tip = "MintMic: " + problem;
        else if (tuned && muted is not null && _core.Engine is { } engine && Engine.EngineText.Problem(engine.State, mic!.Name).Text is { Length: > 0 } trouble) tip = "MintMic: " + trouble;

        int size = AppIcons.TraySize();
        if (_shown is { } s && s.Kind == kind && s.Size == size && s.Tip == tip) return;
        _shown = (kind, size, tip);
        _icon.Set(AppIcons.ToHIcon(AppIcons.Render(size, kind)), tip);
    }

    void ShowMenu()
    {
        var menu = BuildMenu(_core, _open, _quit);
        menu.Placement = PlacementMode.MousePoint;
        menu.Opened += (_, _) =>
        {
            // The menu must own the foreground, or clicking elsewhere won't close it.
            if (PresentationSource.FromVisual(menu) is HwndSource src) TrayIcon.Foreground(src.Handle);
        };
        menu.IsOpen = true;
    }

    /// <summary>The menu for the current state. Rebuilt on every open, so it's never stale.</summary>
    internal static ContextMenu BuildMenu(AppCore core, Action open, Action quit)
    {
        var menu = new ContextMenu();
        var mic = core.Current;
        bool tuned = mic?.IsTuned == true;
        bool? muted = core.IsMuted;

        menu.Items.Add(Item("Open MintMic", open));
        menu.Items.Add(new Separator());

        if (muted is not null)
        {
            var mute = Item("Mute mic", core.ToggleMute, check: muted == true);
            if (core.Settings.MuteHotkey is { } h) mute.InputGestureText = h.ToString();
            menu.Items.Add(mute);
        }
        if (tuned)
        {
            menu.Items.Add(Item("MintMic sound", () => core.SetEnabled(!mic!.Enabled), check: mic!.Enabled));
            var modes = new MenuItem { Header = "Mode" };
            foreach (var m in core.Settings.Extras.Modes(mic.Mode))
            {
                var mode = m;
                modes.Items.Add(Item(ModeText.Long(mode), () => core.SetMode(mode), check: mic.Mode == mode));
            }
            menu.Items.Add(modes);
        }
        if (muted is not null || tuned) menu.Items.Add(new Separator());
        if (core.Updates is { State: UpdateState.Found, Found: { } update } && Updates.Installed) menu.Items.Add(Item($"Update to {update.Version}", () => _ = core.Updates.InstallAsync()));
        menu.Items.Add(Item("Quit", quit));
        return menu;
    }

    static MenuItem Item(string header, Action click, bool check = false)
    {
        var item = new MenuItem { Header = header, IsChecked = check };
        item.Click += (_, _) => click();
        return item;
    }

    public void Dispose()
    {
        _core.Changed -= OnChanged;
        _core.EngineCrashed -= OnCrashed;
        _icon.Dispose();
    }
}
