using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using MintMic.Audio;
using MintMic.Core;
using MintMic.Native;

namespace MintMic;

/// <summary>
/// Runs in the tray. The window exists only while it's open: closing it frees its memory,
/// stops capture and animation, and leaves the tray icon, hotkey and the sound engine doing the work.
/// </summary>
public partial class App : Application
{
    static string InstanceName =>
#if DEBUG
        // A dev run has its own settings, so it runs next to the real MintMic instead of bringing that one up.
        SettingsStore.IsDevRun ? @"Local\MintMic-dev-3f6d2a71" :
#endif
        @"Local\MintMic-3f6d2a71";

#if DEBUG
    /// <summary>Started by try-community.cmd: opens on the Community tab, and closing the window ends it.</summary>
    static readonly bool CommunityPreview = Environment.GetCommandLineArgs().Contains("--community");
#endif

    static string PipeName => InstanceName[(InstanceName.IndexOf('\\') + 1)..] + "-files";

    Mutex? _single;
    EventWaitHandle? _showSignal;
    RegisteredWaitHandle? _showWait, _quitWait;
    EventWaitHandle? _quitSignal;
    HandOver? _handOver;
    AppCore? _core;
    MicWatcher? _watcher;
    AppWatcher? _apps;
    Tray? _tray;
    DispatcherTimer? _updates;
    MainWindow? _window;
    Flow? _flow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        UI.Themes.Use(Theme.Dark);
#if DEBUG
        if (Dev.DevTools.TryRun(this, e.Args)) return;
#endif
        if (SetupTasks.TryRun(e.Args) is { } done)
        {
            Shutdown(done);
            return;
        }
        var files = HandOver.Files(e.Args);
        // One MintMic per user. A second launch just brings the first one's window up.
        _single = new Mutex(true, InstanceName, out bool first);
        if (!first)
        {
            if (files.Length == 0 || !HandOver.Send(PipeName, files))
                try { EventWaitHandle.OpenExisting(InstanceName + "-show").Set(); }
                catch (WaitHandleCannotBeOpenedException) { }
            _single.Dispose();
            _single = null;
            Shutdown();
            return;
        }
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + "-show");
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showSignal,
            (_, _) => Dispatcher.BeginInvoke(ShowWindow), null, Timeout.Infinite, false);
        // The installer closes MintMic with this one before it replaces or removes it.
        _quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName + "-quit");
        _quitWait = ThreadPool.RegisterWaitForSingleObject(_quitSignal, (_, _) => Dispatcher.BeginInvoke(Quit), null, Timeout.Infinite, true);
        _handOver = new HandOver(PipeName, f => Dispatcher.BeginInvoke(() => OpenFiles(f)));

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += OnUnhandled;
        if (!MoveFromClearcut())
        {
            Shutdown();
            return;
        }

        var core = _core = new AppCore(new SettingsStore());
        UI.Themes.Use(core.Settings.Theme);
        // Repairs anything a crash left behind, such as a mic still bypassed mid-recording.
        if (core.Apply() && core.Install is { } install) Apo.VoicePlugin.DropOld(install.ConfigPath);

        core.Hotkeys = new HotkeyService();
        core.Hotkeys.Pressed += core.ToggleMute;
        core.Hotkeys.ProfilePressed += id =>
        {
            if (_flow?.IsMeasuring != true && core.Settings.Profiles.FirstOrDefault(p => p.Id == id) is { } profile) core.Desk.Use(profile);
        };
        core.ResumeHotkeys();
        core.RefreshDevices(); // the virtual mic may be here since the last restart

        // Start with Windows only once there is a tuning worth keeping.
        if (core.Settings.StartWithWindows && core.Settings.Mics.Values.Any(m => m.IsTuned) && !StartupEntry.IsSet())
            StartupEntry.Set(true);

        FollowConnectedMic(SafeMics());
        _watcher = new MicWatcher(Dispatcher);
        _watcher.DevicesChanged += OnDevicesChanged;
        _watcher.MuteChanged += _ => core.NotifyChanged();
        _watcher.Watch(core.Settings.CurrentMicId);
        core.Changed += () => Dispatcher.BeginInvoke(() => _watcher?.Watch(core.Settings.CurrentMicId));

        var auto = new AutoSwitch(core.Desk);
        _apps = new AppWatcher(running => Dispatcher.BeginInvoke(() =>
        {
            // Skipped, not lost: the next look is a few seconds away.
            if (_flow?.IsMeasuring != true) auto.See(running);
        }));
        _apps.Watch(AutoSwitch.Watched(core.Settings));
        core.Changed += () => Dispatcher.BeginInvoke(() => _apps?.Watch(AutoSwitch.Watched(core.Settings)));

        _tray = new Tray(core, ShowWindow, Quit);
        core.Updates.DropOld();
        _updates = new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, OnUpdateTime, Dispatcher);
#if DEBUG
        if (SettingsStore.IsDevRun) _updates.Stop(); // a dev run doesn't go online by itself
        if (e.Args.Contains("--update-now")) Dispatcher.BeginInvoke(async () => { await core.Updates.LookAsync(); await core.Updates.InstallAsync(); });
#endif

        bool toTray = files.Length == 0 && e.Args.Contains(StartupEntry.TrayArg) && core.Settings.Mics.Values.Any(m => m.IsTuned);
        if (toTray) Dispatcher.BeginInvoke(TrimMemory, DispatcherPriority.ApplicationIdle);
        else if (files.Length > 0) OpenFiles(files);
        else ShowWindow();
#if DEBUG
        if (e.Args.Contains("--diagnostics")) _flow?.ShowDiagnostics();
#endif
    }

    /// <summary>
    /// MintMic used to be called Clearcut. Brings its settings along, once. False if the person chose to stop here;
    /// starting anyway would save fresh settings and hide the old ones for good.
    /// </summary>
    static bool MoveFromClearcut()
    {
#if DEBUG
        if (SettingsStore.IsDevRun)
        {
            if (Environment.GetEnvironmentVariable("CLEARCUT_SETTINGS_DIR") is { Length: > 0 } old)
                ClearcutMove.MoveSettings(old, SettingsStore.DefaultDir);
            return true;
        }
#endif
        while (ClearcutMove.OldAppRunning())
        {
            if (!Views.NoticeWindow.Ask("Clearcut is now MintMic",
                    "The old version is still running. Close it and MintMic picks up your mics, tunings and shortcut.",
                    "Close it and continue", "Not now")) return false;
            ClearcutMove.CloseOldApp();
        }
        while (true)
        {
            try
            {
                ClearcutMove.MoveSettings(ClearcutMove.OldDir, SettingsStore.DefaultDir);
                ClearcutMove.DropStartup();
                return true;
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                if (!Views.NoticeWindow.Ask("Couldn't bring your settings over",
                        "Your old settings are safe and unchanged. Another program may be using them.",
                        "Try again", "Quit", ex.Message, problem: true)) return false;
            }
        }
    }

    // ---------------------------------------------------------------- window

    void ShowWindow()
    {
        if (_core is null) return;
        if (_window is null)
        {
            var window = _window = new MainWindow();
            window.Restore(_core.Settings);
            window.CloseRequested += OnCloseRequested;
            window.Closing += (_, _) =>
            {
                // Before the first tuning (or after removing everything) there's no file worth creating.
                if (!_core.Settings.Mics.Values.Any(m => m.IsTuned)) return;
                window.Remember(_core.Settings);
                _core.Save();
            };
            window.Closed += OnWindowClosed;
            MainWindow = window;
            _flow = new Flow(window, _core);
            _flow.Start();
#if DEBUG
            if (CommunityPreview)
            {
                window.Title = "MintMic community preview";
                _flow.ShowPage(UI.Page.Community);
            }
            // Scripted runs: a real window nobody can see or bump into, and that never takes focus.
            if (Environment.GetCommandLineArgs().Contains("--offscreen"))
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = window.Top = -20000;
                window.ShowActivated = window.ShowInTaskbar = false;
                window.Show();
                return;
            }
#endif
            window.Show();
        }
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    void OpenFiles(string[] files)
    {
        ShowWindow();
        _flow?.OpenProfiles(files);
    }

    // The close button hides MintMic to the tray once a tuning is running; before that there's nothing to keep running.
    void OnCloseRequested()
    {
#if DEBUG
        if (CommunityPreview)
        {
            Quit();
            return;
        }
#endif
        if (_core?.Settings.Mics.Values.Any(m => m.IsTuned) == true) _window?.Close();
        else Quit();
    }

    void OnWindowClosed(object? sender, EventArgs e)
    {
        _flow?.Shutdown();
        _flow = null;
        _window = null;
        MainWindow = null;
        _core?.NotifyChanged();
        Dispatcher.BeginInvoke(TrimMemory, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Hands back memory the window used, so the tray-only app stays small.</summary>
    static void TrimMemory()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        // Aggressive also decommits the heap the window grew, not just the objects in it.
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        using var self = Process.GetCurrentProcess();
        SetProcessWorkingSetSize(self.Handle, -1, -1);
    }

    // ---------------------------------------------------------------- devices

    static List<MicInfo> SafeMics()
    {
        try { return MicCatalog.GetActive(); }
        catch { return new(); }
    }

    /// <summary>When the current mic is gone and another tuned mic is here, switch to that mic's profile.</summary>
    void FollowConnectedMic(List<MicInfo> mics)
    {
        if (_core is null) return;
        if (mics.Any(m => m.Id == _core.Settings.CurrentMicId)) return;
        if (_core.ConnectedTunedMic(mics) is { } other) _core.SetCurrentMic(other.Id);
    }

    void OnDevicesChanged()
    {
        var mics = SafeMics();
        _core?.RefreshDevices();
        FollowConnectedMic(mics);
        _flow?.OnDevicesChanged(mics);
        _core?.NotifyChanged();
    }

    // ---------------------------------------------------------------- updates

    async void OnUpdateTime(object? sender, EventArgs e)
    {
        _updates!.Interval = TimeSpan.FromHours(1);
        if (_core is not { } core || !Updates.Due(core.Settings, DateTimeOffset.Now)) return;
        await core.Updates.LookAsync(quietly: true);
        // Without an answer it tries again in an hour.
        if (core.Updates.State is not (UpdateState.Found or UpdateState.Newest)) return;
        core.Settings.UpdatesLookedAt = DateTimeOffset.Now;
        if (core.Updates.Found is { } update && core.Settings.UpdateTold != update.Version.ToString())
        {
            core.Settings.UpdateTold = update.Version.ToString();
            _tray?.TellUpdate(update);
        }
        // Before the first tuning there's no file worth creating.
        if (core.Settings.Mics.Values.Any(m => m.IsTuned)) core.Save();
    }

    // ---------------------------------------------------------------- exit

    void Quit()
    {
        _window?.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _updates?.Stop();
        _tray?.Dispose();
        _watcher?.Dispose();
        _apps?.Dispose();
        _core?.Hotkeys?.Dispose();
        _core?.Close();
        _showWait?.Unregister(null);
        _showSignal?.Dispose();
        _quitWait?.Unregister(null);
        _quitSignal?.Dispose();
        _handOver?.Dispose();
        if (_single is not null)
        {
            _single.ReleaseMutex();
            _single.Dispose();
        }
        if (_reopen && Environment.ProcessPath is { } exe) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false });
        base.OnExit(e);
    }

    bool _crashed, _reopen;

    void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        if (_crashed) return; // the message below is already up
        _crashed = true;
        // Never leave a mic bypassed or half-tuned behind: put the saved tuning back before going down.
        try { _flow?.Shutdown(); } catch { }
        try { _core?.Apply(); } catch { }
        try
        {
            _window?.Close();
            _reopen = Views.NoticeWindow.Ask("MintMic ran into a problem", "It needs to close. Your settings are saved.",
                "Open again", "Close", e.Exception.Message, problem: true);
        }
        catch { /* If even this can't be drawn, just close. */ }
        Shutdown();
    }

    [DllImport("kernel32.dll")]
    static extern bool SetProcessWorkingSetSize(IntPtr process, nint min, nint max);
}
