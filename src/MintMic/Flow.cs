using System.Diagnostics;
using MintMic.Apo;
using MintMic.Audio;
using MintMic.Core;
using MintMic.Diagnostics;
using MintMic.UI;
using MintMic.Views;

namespace MintMic;

public enum SetupState { Ready, Checking, NeedsVirtualMic, FoundVirtualMic }

/// <summary>
/// Walks one window through Detect → Setup → Choose → Listen → Tune → Listen again → Reveal → Home,
/// and owns the open mic for whichever screen needs it. The mic is released whenever the window hides.
/// </summary>
public sealed class Flow
{
    public MainWindow Shell { get; }
    public AppCore Core { get; }
    public AppSettings Settings => Core.Settings;

    /// <summary>The mic being tuned or shown. Null on Home when the tuned mic is unplugged.</summary>
    public MicInfo? Mic
    {
        get => _mic;
        private set
        {
            _mic = value;
            Core.FocusOn(value?.Id);
        }
    }
    MicInfo? _mic;

    public Mode Mode { get; set; } = Mode.Gaming;
#if COMMUNITY
    /// <summary>Null while there's no server.</summary>
    public MintMic.Community.CommunitySession? Community { get; }
#endif
    public TuningSession? Session { get; private set; }

    /// <summary>The mic itself, before MintMic. Null where Equalizer APO is in the way and the driver has no raw mode.</summary>
    DiagCapture? _input;

    // The engine leaves the real mic as it is, so only Equalizer APO needs going around.
    bool NeedsRaw => Core.Engine is null;
    MicListener? _listener;
    Task<MicListener?>? _opening;
    readonly HashSet<string> _verified = new(StringComparer.OrdinalIgnoreCase);

    public Flow(MainWindow shell, AppCore core)
    {
        Shell = shell;
        Core = core;
#if COMMUNITY
        if (MintMic.Community.CommunityServer.Address is { } server) Community = new(core, new(server));
#endif
        Shell.ShownChanged += OnShownChanged;
        Shell.PreviewKeyDown += OnShellKey;
        Shell.PageChosen += ShowPage;
    }

    // ------------------------------------------------------------ startup

    /// <summary>Opens on Home when a tuned mic is connected (or remembered), otherwise on Detect.</summary>
    public void Start()
    {
        List<MicInfo> mics;
        try { mics = MicCatalog.GetActive(); }
        catch { mics = new(); }

        var mic = Core.ConnectedTunedMic(mics);
        if (mic is not null)
        {
            Mic = mic;
            Core.SetCurrentMic(mic.Id);
            Shell.Show(new DashboardView(this));
        }
        else if (Settings.Current is { IsTuned: true })
        {
            Mic = null;
            Shell.Show(new DashboardView(this));
        }
        else
        {
            ShowDetect(instant: true);
        }
    }

    /// <summary>A mic was plugged in or removed: Home follows the tuned mic that is connected.</summary>
    public void OnDevicesChanged(IReadOnlyList<MicInfo> mics)
    {
        if (Shell.Screen is not ILivePage page) return;
        var mic = Core.ConnectedTunedMic(mics);
        if (mic?.Id == Mic?.Id && (mic is null || Mic is not null))
        {
            page.Reload(); // the list of mics may have changed
            return;
        }
        ReleaseListener();
        Mic = mic;
        if (mic is not null) Core.SetCurrentMic(mic.Id);
        page.Reload();
        page.Listen();
    }

    // ------------------------------------------------------------ the mic

    /// <summary>The open mic for <see cref="Mic"/>, opening it if needed. Null if it can't be opened or the window is hidden.</summary>
    public async Task<MicListener?> ListenerAsync()
    {
        if (Mic is null || !Shell.IsShown) return null;
        if (_listener is { IsHealthy: true } open && open.Mic.Id == Mic.Id) return open;
        if (_opening is not null) return await _opening;

        _opening = OpenAsync(Mic);
        try { return await _opening; }
        finally { _opening = null; }
    }

    async Task<MicListener?> OpenAsync(MicInfo mic)
    {
        ReleaseListener();
        var l = await Task.Run(() => MicListener.Start(mic, Core.Engine?.VirtualMic?.RecordId));
        if (Mic?.Id != mic.Id || !Shell.IsShown)
        {
            _ = Task.Run(l.Dispose);
            return null;
        }
        _listener = l;
        return l;
    }

    /// <summary>The same mic before MintMic, for the input meter and "before" recordings.</summary>
    public async Task<DiagCapture?> InputAsync()
    {
        if (Mic is not { } mic || !Shell.IsShown) return null;
        if (_input is { Error: null }) return _input;
        bool needsRaw = NeedsRaw;
        var input = await Task.Run(() =>
        {
            try { return new DiagCapture(mic.Id, needsRaw) { Tap = new LevelTap() }; }
            catch { return null; }
        });
        if (input is null) return null;
        if (Mic?.Id != mic.Id || !Shell.IsShown || _input is { Error: null } || Shell.Screen is not ILivePage)
        {
            _ = Task.Run(input.Dispose);
            return Mic?.Id == mic.Id ? _input : null;
        }
        if (_input is { } dead) _ = Task.Run(dead.Dispose);
        return _input = input;
    }

    /// <summary>
    /// A few seconds of the mic itself, before MintMic, to try a sound on. Null if it can't be opened.
    /// <paramref name="stop"/> ends it early and keeps what was said so far.
    /// </summary>
    public async Task<(float[] Samples, int Rate)?> RecordVoiceAsync(double seconds, Action<double> left, CancellationToken stop)
    {
        if (Mic is not { } mic) return null;
        DiagCapture? Open(bool raw)
        {
            try { return new DiagCapture(mic.Id, raw); }
            catch { return null; }
        }
        bool needsRaw = NeedsRaw;
        var capture = await Task.Run(() => Open(needsRaw));
        bool bypassed = false;
        try
        {
            if (capture is null && needsRaw)
            {
                // No way around Equalizer APO on this mic: take MintMic's sound off it for a moment.
                bypassed = !Core.Bypassed;
                if (bypassed)
                {
                    Core.SetBypassed(true);
                    await Task.Delay(400);
                }
                capture = await Task.Run(() => Open(raw: false));
            }
            if (capture is null) return null;
            capture.Begin(seconds);
            while (capture.Seconds < seconds && capture.Error is null && !stop.IsCancellationRequested)
            {
                left(seconds - capture.Seconds);
                await Task.WhenAny(Task.Delay(100, stop));
            }
            if (capture.Error is not null) return null;
            var take = capture.End();
            return (take.Samples, take.SampleRate);
        }
        finally
        {
            if (capture is not null) _ = Task.Run(capture.Dispose);
            if (bypassed) Core.SetBypassed(false);
        }
    }

    /// <summary>The listener that is open right now, without opening one.</summary>
    public MicListener? OpenListener => _listener;

    public void ReleaseListener()
    {
        HearYourself(false);
        var l = _listener;
        _listener = null;
        if (l is not null) _ = Task.Run(l.Dispose);
        ReleaseInput();
    }

    void ReleaseInput()
    {
        var i = _input;
        _input = null;
        if (i is not null) _ = Task.Run(i.Dispose);
    }

    // ------------------------------------------------------------ hear yourself

    public bool HearsSelf => _listener?.Monitor is not null;

    /// <summary>"Hear yourself" went on or off. The text says why, when it stopped by itself.</summary>
    public event Action<string?>? HearsSelfChanged;

    /// <summary>Plays the mic through the headphones. Always off until asked for, and off again when the window hides.</summary>
    public bool HearYourself(bool on)
    {
        if (_listener is not { } l || on == HearsSelf) return HearsSelf == on;
        if (!on)
        {
            var m = l.Monitor;
            l.Monitor = null;
            if (m is not null) _ = Task.Run(m.Dispose);
            HearsSelfChanged?.Invoke(null);
            return true;
        }
        try
        {
            var m = new SelfMonitor(l.SampleRate);
            m.Stopped += feedback => Shell.Dispatcher.BeginInvoke(() =>
            {
                if (l.Monitor != m) return;
                l.Monitor = null;
                _ = Task.Run(m.Dispose);
                HearsSelfChanged?.Invoke(feedback ? "Turned off: your mic was picking up its own sound" : "Turned off: your headphones went away");
            });
            l.Monitor = m;
            HearsSelfChanged?.Invoke(null);
            return true;
        }
        catch
        {
            HearsSelfChanged?.Invoke("There's nothing to play through");
            return false;
        }
    }

    void OnShownChanged(bool shown)
    {
        if (Shell.Screen is IScreen screen) screen.OnWindowShown(shown);
        if (shown) return;
        ReleaseListener();
        Core.SetBypassed(false);
        Core.Desk.Flush();
    }

    // ------------------------------------------------------------ screens

    public void ShowDetect(bool instant = false)
    {
        ReleaseListener();
        var detect = new DetectView(Shell, CanGoHome ? ShowHome : null);
        detect.Confirmed += OnMicConfirmed;
        if (instant) Shell.Show(detect);
        else Shell.Navigate(detect);
    }

    void OnMicConfirmed(DetectView detect, MicInfo mic)
    {
        Mic = mic;
        ReleaseListener();
        // With the engine, apps hear the virtual mic; what the first screen listened to was the mic itself.
        if (Core.Engine is null) _listener = detect.TakeListener(mic.Id);
        if (Settings.Mics.TryGetValue(mic.Id, out var s) && s.IsTuned)
        {
            // Already tuned: just switch to it. Retune is one click away on the dashboard.
            Core.SetCurrentMic(mic.Id);
            ShowHome();
            return;
        }
        var state = QuickCheck();
        if (state == SetupState.Ready) ShowChoose();
        else Shell.Navigate(new SetupView(this, state));
    }

    /// <summary>Everything that can be checked without listening. Checking means the live test is still needed.</summary>
    public SetupState QuickCheck()
    {
        if (Core.Engine is not null)
        {
            Core.RefreshDevices();
            return Core.Engine.VirtualMic is null ? SetupState.NeedsVirtualMic : SetupState.Ready;
        }
        Core.RefreshInstall();
        // Those who already have Equalizer APO on this mic can stay with it. Everyone else gets the virtual mic.
        if (Mic is null || _apoFailed.Contains(Mic.Id) || Core.Install is null || ApoInfo.StateFor(Mic.Id, Core.Install) != ApoDeviceState.OnDevice
            || ApoInfo.EnhancementsDisabled(Mic.Id) || !ApoInfo.CanWrite(Core.Install))
            return Core.Driver.Find() is null ? SetupState.NeedsVirtualMic : SetupState.FoundVirtualMic;
        bool known = _verified.Contains(Mic.Id) || Settings.Mics.TryGetValue(Mic.Id, out var s) && s.IsTuned;
        return known ? SetupState.Ready : SetupState.Checking;
    }

    readonly HashSet<string> _apoFailed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Moves to MintMic's own engine and goes on from here: to the apps when there's a tuning already, else to tuning.
    /// Returns what's in the way, if anything.
    /// </summary>
    public string? UseEngine()
    {
        ReleaseListener();
        Core.SwitchToEngine();
        Core.FocusOn(Mic?.Id);
        if (Core.Problem is { } problem) return problem;
        if (Mic is not null && !(Settings.Mics.TryGetValue(Mic.Id, out var s) && s.IsTuned)) ShowChoose();
        else ShowConnect();
        return null;
    }

    /// <summary>From Settings or the dashboard: the virtual mic, wherever things stand with it.</summary>
    public void ShowVirtualMic()
    {
        Core.RefreshDevices();
        if (Core.Engine?.VirtualMic is not null) ShowConnect();
        else Shell.Navigate(new SetupView(this, Core.Driver.Find() is null ? SetupState.NeedsVirtualMic : SetupState.FoundVirtualMic, toApps: true));
    }

    public void ShowConnect() => Shell.Navigate(new ConnectView(this));

    /// <summary>Checks Equalizer APO really changes this mic's sound: drops it 30 dB for a moment and listens.</summary>
    public async Task<SetupState> ProbeAsync(CancellationToken ct)
    {
        if (Mic is null || Core.Sync is null) return QuickCheck();
        var listener = await ListenerAsync();
        if (listener is null || !listener.IsHealthy) return SetupState.Ready; // the Listen step reports mic trouble
        try
        {
            var result = await TuningSession.ProbeAsync(Settings, Core.Sync, listener, ct);
            if (result == TuningSession.ProbeResult.NotActive)
            {
                _apoFailed.Add(Mic.Id);
                return QuickCheck();
            }
            _verified.Add(Mic.Id);
            return SetupState.Ready;
        }
        catch (ApoWriteException)
        {
            _apoFailed.Add(Mic.Id);
            return QuickCheck();
        }
    }

    public void ShowChoose() => Shell.Navigate(new ChooseView(this));

    /// <summary>True when there's a working tuning to go back to instead of finishing this one.</summary>
    public bool CanGoHome => Settings.Current is { IsTuned: true };

    /// <summary>
    /// A mic is being set up, tuned or diagnosed. Switching sounds then would spoil the recordings it's judged by.
    /// </summary>
    public bool IsMeasuring => Shell.Screen is not IPage;

    public void ShowHome()
    {
        Session = null;
        ShowPage(Page.Dashboard);
    }

    public void ShowPage(Page page)
    {
        GetReadyFor(page);
        Shell.Navigate(page switch
        {
            Page.Sound => new SoundView(this),
            Page.Profiles => new ProfilesView(this),
#if COMMUNITY
            Page.Community when Community is not null => new MintMic.Community.CommunityView(this, Community),
#endif
            Page.Settings => new SettingsView(this),
            _ => new DashboardView(this),
        });
    }

    void GetReadyFor(Page page)
    {
        // Backing out of setting up another mic leaves that one selected; pages are about the current mic.
        if (Settings.Current is { IsTuned: true } && Settings.CurrentMicId is { } id && Mic?.Id != id) SelectMic(id);
        if (page is not (Page.Dashboard or Page.Sound)) ReleaseListener();
    }

    /// <summary>Profile files opened from Explorer. They land in the list; using one stays the person's choice.</summary>
    public void OpenProfiles(string[] files)
    {
        if (!CanGoHome || IsMeasuring)
        {
            NoticeWindow.Tell(Shell, "Finish tuning your mic first", "Then open the profile again, and MintMic adds it to your list.");
            return;
        }
        GetReadyFor(Page.Profiles);
        // Shown at once: a page that is still fading in isn't there yet to take the files.
        var page = new ProfilesView(this);
        Shell.Show(page);
        page.Import(files);
    }

    /// <summary>Changes the look at once. Pages take their styles when they're made, so Settings is made again.</summary>
    public void SetTheme(Theme theme)
    {
        if (Settings.Theme == theme) return;
        Settings.Theme = theme;
        Core.Save();
        Themes.Use(theme);
        Shell.Restyle();
        var page = new SettingsView(this);
        Shell.Show(page);
        page.FocusTheme();
    }

    /// <summary>Undo and redo on the pages with sliders. Ctrl+Shift+D on the dashboard opens the hidden diagnostics page.</summary>
    void OnShellKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (Shell.Screen is ILivePage && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control
            && e.Key is System.Windows.Input.Key.Z or System.Windows.Input.Key.Y)
        {
            e.Handled = true;
            if (e.Key == System.Windows.Input.Key.Z) Core.Desk.Undo();
            else Core.Desk.Redo();
            return;
        }
        const System.Windows.Input.ModifierKeys keys = System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift;
        if (e.Key != System.Windows.Input.Key.D || System.Windows.Input.Keyboard.Modifiers != keys || Shell.Screen is not DashboardView) return;
        e.Handled = true;
        ShowDiagnostics();
    }

    internal void ShowDiagnostics()
    {
        ReleaseListener();
        Shell.Navigate(new DiagnosticsView(this));
    }

    /// <summary>The dashboard's mic picker: a tuned mic is shown at once, a new one is tuned first.</summary>
    public void SelectMic(string id)
    {
        ReleaseListener();
        MicInfo? mic = null;
        try { mic = MicCatalog.GetActive().FirstOrDefault(m => m.Id == id); }
        catch { /* shown as not plugged in */ }
        Mic = mic;
        if (Settings.Mics.TryGetValue(id, out var s) && s.IsTuned)
        {
            Core.SetCurrentMic(id);
            return;
        }
        if (mic is null) return;
        var state = QuickCheck();
        if (state == SetupState.Ready) ShowChoose();
        else Shell.Navigate(new SetupView(this, state));
    }

    /// <summary>Retune from Home: straight to choosing a mode for the same mic.</summary>
    public void Retune()
    {
        if (Mic is null)
        {
            ShowDetect();
            return;
        }
        Mode = Settings.Current?.Mode ?? Mode;
        var state = QuickCheck();
        if (state == SetupState.Ready) ShowChoose();
        else Shell.Navigate(new SetupView(this, state));
    }

    // ------------------------------------------------------------ tuning

    /// <summary>Starts a fresh before/after run for the chosen mode.</summary>
    public void BeginTuning(Mode mode)
    {
        Mode = mode;
        Session = null;
        Core.SetBypassed(false);
        Shell.Navigate(new ListenView(this, after: false));
    }

    /// <summary>Called by Listen once the mic is open.</summary>
    public TuningSession NewSession(MicListener listener)
    {
        Session?.ClearAudio();
        Session = new TuningSession(Settings, Core.Output, listener, Mode);
        return Session;
    }

    public void ShowTune() => Shell.Navigate(new TuneView(this));

    public void ShowAfterTake() => Shell.Navigate(new ListenView(this, after: true));

    public void ShowReveal() => Shell.Navigate(new RevealView(this));

    /// <summary>Keep it: save, wipe the recordings, go Home.</summary>
    public void Accept()
    {
        if (Session is null) return;
        Session.Accept(Core.Store);
        Core.Desk.Forget(Settings.CurrentMicId);
        Core.Commit();
        if (Settings.StartWithWindows && !StartupEntry.IsSet()) StartupEntry.Set(true);
        Session = null;
        // The first time, the sound still has to be picked in Discord and the like.
        if (Core.Engine is not null && !Settings.SawConnect) ShowConnect();
        else ShowHome();
    }

    /// <summary>Throw this run away and put back the previous sound.</summary>
    public async Task DiscardAsync()
    {
        var s = Session;
        Session = null;
        if (s is null) return;
        try { await s.RevertAsync(); }
        catch (ApoWriteException) { /* Home shows the problem on the next write. */ }
    }

    /// <summary>Leave the run: back Home if there's a tuning, otherwise to choosing a mode.</summary>
    public async void CancelTuning()
    {
        await DiscardAsync();
        if (CanGoHome) ShowHome();
        else ShowChoose();
    }

    /// <summary>Record the "before" take again.</summary>
    public async void RetryTuning()
    {
        await DiscardAsync();
        Shell.Navigate(new ListenView(this, after: false));
    }

    /// <summary>The window is closing: stop the screen, put back any unfinished tuning, close the mic.</summary>
    public void Shutdown()
    {
        Shell.ShownChanged -= OnShownChanged;
        Shell.PreviewKeyDown -= OnShellKey;
        Shell.PageChosen -= ShowPage;
        Core.Desk.Flush();
        Core.SetBypassed(false);
        if (Shell.Screen is IScreen screen) screen.OnLeaving();
        var s = Session;
        Session = null;
        if (s is not null)
        {
            try { s.Revert(); }
            catch (ApoWriteException) { /* The next start repairs it from saved settings. */ }
        }
        ReleaseListener();
        Core.FocusOn(null);
    }

#if DEBUG
    internal void DemoState(MicInfo? mic, TuningSession? session, Mode mode)
    {
        Mic = mic;
        Session = session;
        Mode = mode;
    }
#endif

    // ------------------------------------------------------------ helpers

    public static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch { /* Nothing to open it with; nothing more we can do. */ }
    }
}
