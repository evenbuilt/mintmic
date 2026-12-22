using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MintMic.Audio;
using MintMic.UI;
using RingMode = MintMic.UI.VoiceRing.RingMode;
using Tone = MintMic.MainWindow.GlyphTone;

namespace MintMic.Views;

/// <summary>
/// Step 1. Finds every connected mic. One mic: reveal it. Several: listen to all of them
/// while you talk, highlight the one with the cleanest signal, and let you override.
/// </summary>
public partial class DetectView : UserControl, IScreen
{
    enum Phase { Idle, Scanning, Found, Choosing, Problem }
    enum Issue { NoMics, Blocked, Muted, Silent, Unplugged, Busy, Failed }

    /// <summary>Everything one state shows. Applied with motion by <see cref="Apply"/>.</summary>
    sealed record Look(
        string Title,
        string? Body = null,
        string? MicName = null,
        bool Eyebrow = false,
        bool List = false,
        string Primary = "",
        bool Loading = false,
        string? Secondary = null,
        bool Footnote = false,
        bool Compact = false,
        RingMode Ring = RingMode.Idle,
        Geometry? Glyph = null,
        Tone Tone = Tone.Dim,
        bool Reveal = false,
        bool Hero = false);

    // Speech must sit this far above a mic's own background before we call it a winner.
    const double SpeechMarginDb = 12;
    const double SpeechFloorDb = -62;
    const double SwitchHysteresisDb = 3;
    const double AutoLockAfter = 2.0;

    readonly MainWindow _shell;
    readonly ObservableCollection<MicRow> _rows = new();
    readonly Dictionary<string, MicListener> _listeners = new();
    readonly double _meterWidth;

    Phase _phase = Phase.Idle;
    Issue _issue;
    MicPrivacy _privacy;
    MicInfo? _issueMic, _found;
    MicRow? _best;
    double _bestSince, _elapsed, _scoreClock;
    bool _userPicked, _selectingInCode, _ticking, _resumeScan;
    int _scanVersion, _headerVersion;
    Look? _look;

    /// <summary>Raised when the person confirms a mic.</summary>
    public event Action<DetectView, MicInfo>? Confirmed;

    /// <param name="back">Where Back leads. Null when this is the first screen there is.</param>
    public DetectView(MainWindow shell, Action? back = null)
    {
        InitializeComponent();
        _shell = shell;
        BackButton.Visibility = back is null ? Visibility.Collapsed : Visibility.Visible;
        BackButton.Click += (_, _) => back?.Invoke();
        _meterWidth = Motion.Token("Meter.Width");
        MicList.ItemsSource = _rows;
        MicList.SelectionChanged += OnSelectionChanged;
        _shell.ShownChanged += OnShownChanged;
        ShowIdle();
    }

    // ---------------------------------------------------------------- looks

    void ShowIdle()
    {
        _phase = Phase.Idle;
        Apply(new Look("Make Your Mic Sound Better in One Click",
            Hero: true,
            Body: "MintMic listens for a few seconds, then tunes your mic for what you're doing.",
            Primary: "Detect Mic",
            Footnote: true));
    }

    static Look ScanningLook => new("Looking for mics…",
        Body: "Hang on a second.",
        Primary: "Detecting",
        Loading: true,
        Ring: RingMode.Scanning);

    Look FoundLook(MicInfo mic) => new("",
        MicName: mic.Name,
        Eyebrow: true,
        Body: mic.Detail,
        Primary: "Continue",
        Secondary: _rows.Count > 1 ? "Use a different mic" : null,
        Ring: RingMode.Live,
        Tone: Tone.Bright,
        Reveal: true);

    Look ChoosingLook => new($"Found {_rows.Count} mics",
        Body: "Say a few words. We'll pick the clearest one.",
        List: true,
        Primary: "Use this mic",
        Compact: true,
        Ring: RingMode.Live,
        Tone: Tone.Bright);

    Look ProblemLook(Issue issue, MicInfo? mic)
    {
        string name = mic?.Name ?? "Your mic";
        Look Make(string title, string body, string primary, string? secondary = null, Geometry? glyph = null) =>
            new(title, Body: body, Primary: primary, Secondary: secondary,
                Ring: RingMode.Error, Glyph: glyph ?? Icons.MicOff, Tone: Tone.Problem);

        return issue switch
        {
            Issue.NoMics => Make("No mic found", "Plug in a mic or headset, then try again.", "Try again"),
            Issue.Blocked => Make("Windows is blocking your mic", _privacy switch
            {
                MicPrivacy.BlockedForDevice => "Microphone access is off for this PC. Turn it on in Privacy settings, then try again.",
                MicPrivacy.BlockedForApps => "Turn on “Let apps access your microphone” in Privacy settings, then try again.",
                MicPrivacy.BlockedForDesktopApps => "Turn on “Let desktop apps access your microphone” in Privacy settings, then try again.",
                _ => "Windows turned down access to your mic. Check Privacy settings, then try again.",
            }, "Open privacy settings", "Try again", Icons.Lock),
            Issue.Muted => Make("Your mic is muted", $"{name} is muted in Windows.", "Unmute", "Try again"),
            Issue.Silent => Make("We can't hear your mic",
                $"{name} is connected but sending silence. Check its mute switch or cable.", "Try again", "Open sound settings"),
            Issue.Unplugged => Make("Your mic was unplugged", "Plug it back in, then try again.", "Try again"),
            Issue.Busy => Make("Your mic is busy",
                "Another app is using it on its own. Close that app, then try again.", "Try again"),
            _ => Make("Couldn't open your mic", "Windows wouldn't let us open it. Try again, or plug it in again.", "Try again"),
        };
    }

    void Apply(Look look)
    {
        var prev = _look;
        _look = look;

        _shell.SetRing(look.Compact, look.Ring, look.Glyph ?? Icons.Mic, look.Tone);
        Motion.To(RingSpace, HeightProperty, Motion.Token(look.Compact ? "Ring.CompactSpace" : "Ring.HeroSpace"),
            Motion.Screen, Motion.Emphasized);

        bool headerChanged = prev is null || prev.Title != look.Title || prev.Body != look.Body
                             || prev.MicName != look.MicName || prev.Eyebrow != look.Eyebrow;
        if (headerChanged) _ = SwapHeader(look, prev is null);

        if (look.List && MicList.Visibility != Visibility.Visible)
        {
            MicList.Visibility = Visibility.Visible;
            Motion.Set(MicList, OpacityProperty, 0);
            Motion.To(MicList, OpacityProperty, 1, Motion.Screen, Motion.Emphasized, Motion.Fast);
        }
        else if (!look.List)
        {
            MicList.Visibility = Visibility.Collapsed;
        }

        Primary.Content = look.Primary;
        Ui.SetIsLoading(Primary, look.Loading);
        Secondary.Content = look.Secondary;
        Secondary.Visibility = look.Secondary is null ? Visibility.Collapsed : Visibility.Visible;
        Footnote.Visibility = look.Footnote && look.Secondary is null ? Visibility.Visible : Visibility.Collapsed;
    }

    async Task SwapHeader(Look look, bool first)
    {
        int v = ++_headerVersion;
        if (!first && Motion.Enabled)
        {
            Motion.To(Header, OpacityProperty, 0, Motion.Fast);
            Motion.To(HeaderShift, TranslateTransform.YProperty, -6, Motion.Fast);
            await Task.Delay(Motion.Fast);
            if (v != _headerVersion) return;
        }

        Eyebrow.Visibility = look.Eyebrow ? Visibility.Visible : Visibility.Collapsed;
        TitleText.Text = look.Title;
        TitleText.Style = (Style)FindResource(look.Hero ? "Text.Display" : "Text.Title");
        TitleText.Visibility = look.Title.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        MicName.Text = look.MicName ?? "";
        MicName.Visibility = look.MicName is null ? Visibility.Collapsed : Visibility.Visible;
        BodyText.Text = look.Body ?? "";
        BodyText.Visibility = look.Body is null ? Visibility.Collapsed : Visibility.Visible;

        Motion.Set(HeaderShift, TranslateTransform.YProperty, 8);
        Motion.To(Header, OpacityProperty, 1, Motion.Screen, Motion.Emphasized);
        Motion.To(HeaderShift, TranslateTransform.YProperty, 0, Motion.Screen, Motion.Emphasized);

        if (look.Reveal) SettleName();
    }

    /// <summary>The mic name drops in slightly large and settles into place.</summary>
    void SettleName()
    {
        var nameDelay = TimeSpan.FromMilliseconds(80);
        var detailDelay = TimeSpan.FromMilliseconds(260);

        Motion.Set(Eyebrow, OpacityProperty, 0);
        Motion.To(Eyebrow, OpacityProperty, 1, Motion.Slow);

        Motion.Set(MicName, OpacityProperty, 0);
        Motion.Set(MicNameShift, TranslateTransform.YProperty, 14);
        Motion.Set(MicNameScale, ScaleTransform.ScaleXProperty, 1.06);
        Motion.Set(MicNameScale, ScaleTransform.ScaleYProperty, 1.06);
        Motion.To(MicName, OpacityProperty, 1, Motion.Reveal, Motion.Emphasized, nameDelay);
        Motion.To(MicNameShift, TranslateTransform.YProperty, 0, Motion.Reveal, Motion.Emphasized, nameDelay);
        Motion.To(MicNameScale, ScaleTransform.ScaleXProperty, 1, Motion.Reveal, Motion.Emphasized, nameDelay);
        Motion.To(MicNameScale, ScaleTransform.ScaleYProperty, 1, Motion.Reveal, Motion.Emphasized, nameDelay);

        Motion.Set(BodyText, OpacityProperty, 0);
        Motion.To(BodyText, OpacityProperty, 1, Motion.Screen, Motion.Out, detailDelay);
    }

    // ------------------------------------------------------------- detection

    async Task ScanAsync()
    {
        int v = ++_scanVersion;
        _resumeScan = false;
        StopTicking();
        StopListening();
        _rows.Clear();
        _best = null;
        _userPicked = false;
        _found = null;
        _phase = Phase.Scanning;
        Apply(ScanningLook);

        // Long enough to feel deliberate, short enough to never feel slow.
        var minimum = Task.Delay(Motion.Enabled ? 1600 : 500);

        _privacy = MicAccess.Check();
        List<MicInfo> mics;
        try { mics = await Task.Run(MicCatalog.GetActive); }
        catch { mics = new List<MicInfo>(); }
        if (v != _scanVersion) return;

        if (_privacy != MicPrivacy.Allowed || mics.Count == 0)
        {
            await minimum;
            if (v == _scanVersion) ShowProblem(mics.Count == 0 && _privacy == MicPrivacy.Allowed ? Issue.NoMics : Issue.Blocked);
            return;
        }

        foreach (var m in mics) _rows.Add(new MicRow(m, _meterWidth));
        await StartListening(mics.Where(m => !m.IsMuted));
        if (v != _scanVersion) return;
        _shell.RingView.LevelSource = LoudestLevel;

        await minimum;
        // Make sure every open mic has had time to deliver real audio before judging it.
        for (int i = 0; i < 20 && _listeners.Values.Any(l => l.IsHealthy && l.SecondsSeen < 0.6); i++)
            await Task.Delay(50);
        if (v != _scanVersion) return;

        foreach (var row in _rows) row.Status = StatusFor(row.Mic);
        var usable = _rows.Where(r => r.IsUsable).ToList();

        if (usable.Count == 0)
        {
            var (issue, mic) = WorstIssue();
            ShowProblem(issue, mic);
            return;
        }
        if (_rows.Count == 1)
        {
            Lock(usable[0].Mic);
            return;
        }
        EnterChoosing(selectFirst: null);
    }

    string? StatusFor(MicInfo mic)
    {
        if (mic.IsMuted) return "Muted in Windows";
        if (!_listeners.TryGetValue(mic.Id, out var l)) return "Can't open";
        return l.Fault switch
        {
            MicFault.Blocked => "Blocked by Windows",
            MicFault.Busy => "In use by another app",
            MicFault.Unplugged => "Disconnected",
            MicFault.Failed => "Can't open",
            _ => l.HeardSignal ? null : "No signal",
        };
    }

    (Issue, MicInfo?) WorstIssue()
    {
        Issue? Of(MicInfo m)
        {
            if (m.IsMuted) return Issue.Muted;
            if (!_listeners.TryGetValue(m.Id, out var l)) return Issue.Failed;
            return l.Fault switch
            {
                MicFault.Blocked => Issue.Blocked,
                MicFault.Busy => Issue.Busy,
                MicFault.Unplugged => Issue.Unplugged,
                MicFault.Failed => Issue.Failed,
                _ => l.HeardSignal ? null : Issue.Silent,
            };
        }

        var order = new[] { Issue.Blocked, Issue.Muted, Issue.Busy, Issue.Silent, Issue.Unplugged, Issue.Failed };
        var found = _rows.Select(r => (Issue: Of(r.Mic), r.Mic)).Where(x => x.Issue.HasValue)
            .OrderBy(x => Array.IndexOf(order, x.Issue!.Value)).ThenByDescending(x => x.Mic.IsDefault).FirstOrDefault();
        return found.Issue.HasValue ? (found.Issue.Value, found.Mic) : (Issue.Failed, _rows.FirstOrDefault()?.Mic);
    }

    void EnterChoosing(MicInfo? selectFirst)
    {
        _phase = Phase.Choosing;
        _elapsed = 0;
        _scoreClock = 0;
        _best = null;
        foreach (var r in _rows) r.IsBest = false;

        var initial = _rows.FirstOrDefault(r => r.IsUsable && r.Mic.Id == selectFirst?.Id)
                      ?? _rows.FirstOrDefault(r => r.IsUsable && r.Mic.IsDefault)
                      ?? _rows.First(r => r.IsUsable);
        SelectInCode(initial);
        _shell.RingView.LevelSource = SelectedLevel;
        Apply(ChoosingLook);
        StartTicking();
    }

    async Task BackToChoosing()
    {
        var current = _found;
        _userPicked = true;
        foreach (var r in _rows.Where(r => r.Status is "No signal" or "Disconnected" or "Can't open")) r.Status = null;
        await StartListening(_rows.Where(r => r.IsUsable).Select(r => r.Mic));
        foreach (var r in _rows) r.Status = StatusFor(r.Mic);
        if (!_rows.Any(r => r.IsUsable))
        {
            var (issue, mic) = WorstIssue();
            ShowProblem(issue, mic);
            return;
        }
        EnterChoosing(current);
    }

    void Lock(MicInfo mic)
    {
        StopTicking();
        _phase = Phase.Found;
        _found = mic;
        StopListening(l => l.Mic.Id != mic.Id);
        if (!_listeners.ContainsKey(mic.Id)) _ = StartListening(new[] { mic });
        _shell.RingView.LevelSource = () => _listeners.TryGetValue(mic.Id, out var l) ? l.Level01 : 0;
        _shell.RingView.Lock();
        Apply(FoundLook(mic));
    }

    void ShowProblem(Issue issue, MicInfo? mic = null)
    {
        StopTicking();
        StopListening();
        _phase = Phase.Problem;
        _issue = issue;
        _issueMic = mic;
        _shell.RingView.LevelSource = null;
        Apply(ProblemLook(issue, mic));
    }

    // ------------------------------------------------------- choosing loop

    void StartTicking()
    {
        if (_ticking) return;
        _ticking = true;
        FrameClock.Add(Tick);
    }

    void StopTicking()
    {
        if (!_ticking) return;
        _ticking = false;
        FrameClock.Remove(Tick);
    }

    void Tick(double dt)
    {
        _elapsed += dt;
        foreach (var row in _rows)
        {
            double target = _listeners.TryGetValue(row.Mic.Id, out var l) && l.IsHealthy ? l.Level01 : 0;
            double tau = target > row.Level ? 0.04 : 0.18;
            row.Level += (target - row.Level) * (1 - Math.Exp(-dt / tau));
        }

        if (_phase != Phase.Choosing) return;
        _scoreClock += dt;
        if (_scoreClock >= 0.25)
        {
            _scoreClock = 0;
            Score();
        }
        if (!_userPicked && _best is not null && _elapsed - _bestSince >= AutoLockAfter)
            Lock(_best.Mic);
    }

    /// <summary>
    /// The mic that hears you best is the one where your voice stands furthest above
    /// that mic's own background noise, not simply the loudest one.
    /// </summary>
    void Score()
    {
        MicRow? top = null;
        double topScore = double.MinValue, currentBest = double.MinValue;
        foreach (var row in _rows)
        {
            if (!row.IsUsable || !_listeners.TryGetValue(row.Mic.Id, out var l)) continue;
            var (floor, speech) = l.Stats();
            double snr = speech - floor;
            bool speaking = speech > SpeechFloorDb && snr >= SpeechMarginDb;
            if (row == _best) currentBest = speaking ? snr : double.MinValue;
            if (speaking && snr > topScore)
            {
                top = row;
                topScore = snr;
            }
        }
        if (top is null || top == _best) return;
        if (_best is not null && topScore < currentBest + SwitchHysteresisDb) return;

        if (_best is not null) _best.IsBest = false;
        _best = top;
        _best.IsBest = true;
        _bestSince = _elapsed;
        if (!_userPicked) SelectInCode(top);
    }

    void SelectInCode(MicRow row)
    {
        _selectingInCode = true;
        MicList.SelectedItem = row;
        _selectingInCode = false;
    }

    void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_selectingInCode || _phase != Phase.Choosing) return;
        _userPicked = true;
    }

    double LoudestLevel()
    {
        double max = 0;
        foreach (var l in _listeners.Values)
            if (l.IsHealthy) max = Math.Max(max, l.Level01);
        return max;
    }

    double SelectedLevel() =>
        MicList.SelectedItem is MicRow r && _listeners.TryGetValue(r.Mic.Id, out var l) && l.IsHealthy ? l.Level01 : 0;

    // ------------------------------------------------------------ capture

    async Task StartListening(IEnumerable<MicInfo> mics)
    {
        var todo = mics.Where(m => !_listeners.ContainsKey(m.Id)).ToList();
        if (todo.Count == 0) return;
        var started = await Task.Run(() => todo.Select(m => MicListener.Start(m)).ToList());
        if (!_shell.IsShown)
        {
            _ = Task.Run(() => started.ForEach(l => l.Dispose()));
            return;
        }
        foreach (var l in started)
        {
            if (_listeners.Remove(l.Mic.Id, out var old)) _ = Task.Run(old.Dispose);
            _listeners[l.Mic.Id] = l;
            l.Faulted += OnListenerFaulted;
        }
    }

    void StopListening(Func<MicListener, bool>? which = null)
    {
        var stop = _listeners.Values.Where(l => which?.Invoke(l) ?? true).ToList();
        foreach (var l in stop)
        {
            _listeners.Remove(l.Mic.Id);
            l.Faulted -= OnListenerFaulted;
        }
        if (stop.Count > 0) _ = Task.Run(() => stop.ForEach(l => l.Dispose()));
    }

    void OnListenerFaulted(MicListener listener) =>
        Dispatcher.BeginInvoke(() => HandleFault(listener));

    void HandleFault(MicListener listener)
    {
        if (!_listeners.TryGetValue(listener.Mic.Id, out var current) || current != listener) return;
        if (_phase == Phase.Scanning) return; // judged when the scan finishes

        var mic = listener.Mic;
        if (_phase == Phase.Found && _found?.Id == mic.Id)
        {
            ShowProblem(listener.Fault == MicFault.Busy ? Issue.Busy : Issue.Unplugged, mic);
            return;
        }
        if (_phase == Phase.Choosing)
        {
            var row = _rows.FirstOrDefault(r => r.Mic.Id == mic.Id);
            if (row is null) return;
            row.Status = StatusFor(mic);
            if (row == _best)
            {
                row.IsBest = false;
                _best = null;
            }
            var next = _rows.FirstOrDefault(r => r.IsUsable);
            if (next is null) ShowProblem(Issue.Unplugged, mic);
            else if (MicList.SelectedItem == row) SelectInCode(next);
        }
    }

    void OnShownChanged(bool shown)
    {
        if (!shown)
        {
            if (_phase == Phase.Scanning)
            {
                ++_scanVersion;
                _resumeScan = true;
            }
            StopListening();
            return;
        }

        if (_resumeScan)
        {
            _ = ScanAsync();
            return;
        }
        switch (_phase)
        {
            case Phase.Found when _found is not null:
                _ = StartListening(new[] { _found });
                break;
            case Phase.Choosing:
                _ = StartListening(_rows.Where(r => r.IsUsable).Select(r => r.Mic));
                break;
        }
    }

    // ------------------------------------------------------------ actions

    async void OnPrimary(object sender, RoutedEventArgs e)
    {
        switch (_phase)
        {
            case Phase.Idle:
                await ScanAsync();
                break;
            case Phase.Found when _found is not null:
                Confirmed?.Invoke(this, _found);
                break;
            case Phase.Choosing when MicList.SelectedItem is MicRow { IsUsable: true } row:
                Lock(row.Mic);
                break;
            case Phase.Problem:
                if (_issue == Issue.Blocked)
                {
                    OpenSettings("ms-settings:privacy-microphone");
                }
                else if (_issue == Issue.Muted && _issueMic is not null)
                {
                    try { MicCatalog.SetMute(_issueMic.Id, false); } catch { /* Rescan reports it. */ }
                    await ScanAsync();
                }
                else
                {
                    await ScanAsync();
                }
                break;
        }
    }

    async void OnSecondary(object sender, RoutedEventArgs e)
    {
        switch (_phase)
        {
            case Phase.Found:
                await BackToChoosing();
                break;
            case Phase.Problem when _issue == Issue.Silent:
                OpenSettings("ms-settings:sound");
                break;
            case Phase.Problem:
                await ScanAsync();
                break;
        }
    }

    static void OpenSettings(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch { /* Settings app missing: nothing more we can do. */ }
    }

    // ------------------------------------------------------------ screen

    /// <summary>Hands the open capture for the confirmed mic to the next step, so it doesn't reopen.</summary>
    public MicListener? TakeListener(string micId)
    {
        if (!_listeners.Remove(micId, out var l)) return null;
        l.Faulted -= OnListenerFaulted;
        return l.IsHealthy ? l : Disposed(l);

        static MicListener? Disposed(MicListener l)
        {
            _ = Task.Run(l.Dispose);
            return null;
        }
    }

    public void OnShown() { }

    public void OnLeaving()
    {
        ++_scanVersion;
        _shell.ShownChanged -= OnShownChanged;
        StopTicking();
        StopListening();
        if (_shell.RingView.LevelSource is not null) _shell.RingView.LevelSource = null;
    }

#if DEBUG
    /// <summary>Puts the screen in a fixed state for design snapshots. No capture runs.</summary>
    internal void Demo(string state, IReadOnlyList<MicInfo> mics)
    {
        ++_scanVersion;
        StopTicking();
        StopListening();
        _rows.Clear();
        var ring = _shell.RingView;
        ring.LevelSource = null;

        switch (state)
        {
            case "idle":
                ShowIdle();
                ring.Demo(RingMode.Idle, 0);
                break;
            case "scanning":
                _phase = Phase.Scanning;
                Apply(ScanningLook);
                ring.Demo(RingMode.Scanning, 0.12, 0.3, 0.85, 1.4);
                break;
            case "found":
                foreach (var m in mics) _rows.Add(new MicRow(m, _meterWidth));
                _phase = Phase.Found;
                _found = mics[0];
                Apply(FoundLook(mics[0]));
                ring.Demo(RingMode.Live, 0.55);
                break;
            case "choosing":
                double[] levels = { 0.72, 0.31, 0.12, 0.05 };
                for (int i = 0; i < mics.Count; i++)
                    _rows.Add(new MicRow(mics[i], _meterWidth) { Level = levels[Math.Min(i, levels.Length - 1)] });
                _phase = Phase.Choosing;
                _best = _rows[0];
                _best.IsBest = true;
                SelectInCode(_rows[0]);
                Apply(ChoosingLook);
                ring.Demo(RingMode.Live, 0.6);
                break;
            case "blocked":
                _privacy = MicPrivacy.BlockedForDesktopApps;
                ShowProblem(Issue.Blocked);
                ring.Demo(RingMode.Error, 0);
                break;
            case "nomic":
                ShowProblem(Issue.NoMics);
                ring.Demo(RingMode.Error, 0);
                break;
            case "silent":
                ShowProblem(Issue.Silent, mics[0]);
                ring.Demo(RingMode.Error, 0);
                break;
        }
    }
#endif
}
