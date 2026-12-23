using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MintMic.Apo;
using MintMic.Audio;
using MintMic.Core;
using MintMic.Engine;
using MintMic.UI;
using Page = MintMic.UI.Page;
using RingMode = MintMic.UI.VoiceRing.RingMode;

namespace MintMic.Views;

/// <summary>The first page: which mic, how it sounds right now, and the few controls used every day.</summary>
public partial class DashboardView : LivePage
{
    readonly CpuUse _cpu = new();
    const string RestartedText = "MintMic's sound engine stopped and was started again. Your mic was silent for a moment.";

    Action? _notice;
    double _engineCpu;

    // Whether Windows really runs MintMic's sound on this mic. Asked a few seconds after things settle.
    const int Settle = 4;
    int _askIn = Settle, _misses;
    bool _asking, _skipped, _enhancementsOff;

    public DashboardView(Flow flow) : base(flow)
    {
        InitializeComponent();
        Modes.ItemsSource = Flow.Settings.Extras.Modes(Mic?.Mode).Select(m => new ModeCard(m, ModeText.Title(m), ModeText.Blurb(m), Icons.For(m))).ToList();
        if (Modes.Items.Count > 4) Modes.Style = (Style)FindResource("List.SegmentedRows");
        Wire(Finish, Warmth, Clarity, Noise, Volume);
    }

    public override Page Page => Page.Dashboard;

    public override void OnLeaving()
    {
        base.OnLeaving();
        Flow.Core.SetBypassed(false);
    }

    // ---------------------------------------------------------------- state

    public override void Reload()
    {
        if (Mic is not { IsTuned: true })
        {
            if (Shown) Flow.ShowDetect();
            return;
        }
        Syncing = true;
        FillMics();
        Syncing = false;
        _enhancementsOff = Flow.Core.Engine is null && Flow.Mic is { } m && ApoInfo.EnhancementsDisabled(m.Id);
        base.Reload();
    }

    protected override void ShowState()
    {
        var mic = Mic!;
        Syncing = true;
        bool connected = Flow.Mic is not null;
        bool? muted = connected ? Flow.Core.IsMuted : null;
        bool before = Flow.Core.Bypassed;

        Enabled.IsChecked = mic.Enabled;
        MuteButton.IsEnabled = connected;
        MuteText.Text = muted == true ? "Muted" : "Mute";
        MuteGlyph.Data = muted == true ? Icons.MicOff : Icons.Mic;
        MuteButton.ToolTip = (muted == true ? "Unmute" : "Mute") + " in every app" + (Flow.Settings.MuteHotkey is { } h ? $" ({h})" : "");
        if (muted == true) ((FrameworkElement)MuteButton.Content).SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "B.Danger");
        else Ui.InheritInk((FrameworkElement)MuteButton.Content);

        Status.Text = !connected ? "Not plugged in. Your sound comes back when it is."
            : muted == true ? "Muted. Nobody can hear you."
            : !mic.Enabled ? "MintMic is off. Your mic sounds like it did before."
            : before ? "This is your mic without MintMic"
            : "This is what others hear";
        Compare.IsEnabled = connected && mic.Enabled;
        Compare.SelectedIndex = before || !mic.Enabled ? 0 : 1;

        LiveRing.Mode = !connected ? RingMode.Idle : muted == true ? RingMode.Error : mic.Enabled && !before ? RingMode.Live : RingMode.Idle;
        RingGlyph.Data = connected && muted != true ? Icons.Mic : Icons.MicOff;
        RingGlyph.Foreground = (Brush)FindResource(!connected || muted == true ? "B.Danger" : mic.Enabled && !before ? "B.Text" : "B.TextTertiary");
        ShowNotice(mic, connected);
        Syncing = false;
    }

    protected override void ShowSound()
    {
        var mic = Mic!;
        _askIn = Settle;
        Syncing = true;
        var profiles = ProfileChoice.For(Desk, mic.Mode);
        // Rebuilt only when it changed: this runs on every step of a slider.
        if (ProfilePicker.ItemsSource is not List<ProfileChoice> shown || !shown.SequenceEqual(profiles)) ProfilePicker.ItemsSource = profiles;
        ProfilePicker.SelectedItem = profiles.First(p => p.Profile?.Id == Desk.Profile?.Id);
        Unsaved.Visibility = Desk.Unsaved ? Visibility.Visible : Visibility.Collapsed;

        Modes.SelectedItem = ((IEnumerable<ModeCard>)Modes.ItemsSource).First(c => c.Mode == mic.Mode);
        bool cleans = Desk.Sound!.Noise.On && mic.NoiseAvailable;
        ModeHint.Text = mic.Mode == Mode.Gaming && cleans ? "For games and voice chat. " + ModeText.DiscordNote : ModeText.Hint(mic.Mode);
        Fill(Finish, Warmth, Clarity, Noise, Volume);

        ShowLatency(mic);
        Syncing = false;
    }

    void ShowLatency(MicSettings mic)
    {
        double ms = Flow.Core.Engine is { } engine ? engine.Process.Stats?.DelayMs ?? 0
            : mic.Enabled && !Flow.Core.Bypassed && Flow.Settings.CurrentMicId is { } id ? mic.Chain(id, Flow.Settings.Extras)!.LatencyMs : 0;
        Latency.Text = ms < 0.1 ? "None" : ParamSlider.Text(Math.Round(ms, 1), Unit.Ms);
    }

    void FillMics()
    {
        List<MicInfo> active;
        try { active = MicCatalog.GetActive(); }
        catch { active = new(); }
        var tuned = Flow.Settings.Mics.Where(p => p.Value.IsTuned).ToList();
        var list = active.Select(m =>
        {
            bool known = Flow.Settings.Mics.TryGetValue(m.Id, out var s) && s.IsTuned;
            return new MicChoice(m.Id, m.Name, known ? "" : "Not tuned yet", known);
        }).ToList();
        list.AddRange(tuned.Where(t => active.All(m => m.Id != t.Key)).Select(t => new MicChoice(t.Key, t.Value.Name, "Not plugged in", true)));
        MicPicker.ItemsSource = list;
        MicPicker.SelectedItem = list.FirstOrDefault(m => m.Id == Flow.Settings.CurrentMicId);
    }

    const string EnhancementsOffText = "MintMic can't change your sound: audio enhancements are off for this mic in Windows. Click the mic there and set Audio enhancements to Device Default Effects.";
    const string SkippedText = "Windows isn't using MintMic's sound on this mic. Click the mic in sound settings and set Audio enhancements to Device Default Effects. If it already is, restart Windows.";

    /// <summary>Looks at what Windows is doing rather than at its settings, which can be left over from before.</summary>
    async void CheckReaches(MicSettings mic)
    {
        if (Flow.Core.Engine is not null) return; // it says itself how it's doing
        bool off = Flow.Mic is { } m && ApoInfo.EnhancementsDisabled(m.Id);
        if (off != _enhancementsOff)
        {
            _enhancementsOff = off;
            _skipped = false;
            (_askIn, _misses) = (Settle, 0);
            // A recording that's already open may keep the old setting.
            Flow.ReleaseListener();
            Listen();
        }
        if (off || _asking || Flow.Core.Install is not { } install || Output is not { IsHealthy: true }
            || !mic.Enabled || Flow.Core.Bypassed || Flow.Core.Problem is not null
            || Flow.Settings.CurrentMicId is not { } id || mic.Chain(id, Flow.Settings.Extras) is not { NeedsVoice: true })
        {
            _askIn = Settle;
            return;
        }
        if (--_askIn > 0) return;
        _asking = true;
        bool? loaded = await Task.Run(() => VoicePlugin.IsLoaded(install.ConfigPath));
        _asking = false;
        if (_askIn > 0) return; // something changed meanwhile
        _misses = loaded == false ? _misses + 1 : 0;
        if (loaded is not null) _skipped = _misses >= 2;
        _askIn = _misses == 1 ? Settle : 15;
    }

    void ShowNotice(MicSettings mic, bool connected)
    {
        string? text = null;
        string button = "";
        _notice = null;
        bool problem = false;
        if (Flow.Core.Problem is { } p)
        {
            (text, button, problem) = (p, "Try again", true);
            _notice = Flow.Core.Commit;
        }
        else if (Flow.Core.Engine is { } engine)
        {
            var (what, does, help) = EngineText.Problem(engine.State, mic.Name);
            // A mic that is simply unplugged already has its line under the ring.
            if (help != EngineText.Help.None && (connected || engine.State != EngineState.MicGone))
            {
                (text, button, problem) = (what, does, true);
                _notice = help switch
                {
                    EngineText.Help.MicPrivacy => () => Flow.Open("ms-settings:privacy-microphone"),
                    EngineText.Help.VirtualMic => Flow.ShowVirtualMic,
                    _ => () => { Flow.Core.RefreshDevices(); Flow.Core.Commit(); },
                };
            }
            else if (Flow.Core.EngineRestarted)
            {
                (text, button) = (RestartedText, "OK");
                _notice = () => { Flow.Core.EngineRestarted = false; Reload(); };
            }
            else if (Flow.Core.HasOldLines)
            {
                (text, button) = ("MintMic doesn't need Equalizer APO any more, but its old line is still there. The rest of your setup stays.", "Remove it");
                _notice = () => { if (Flow.Core.RemoveOldLines() is { } why) NoticeText.Text = why; else Reload(); };
            }
        }
        else if (Flow.Core.Install is null)
        {
            (text, button, problem) = ("MintMic can't change your sound yet. It needs its virtual mic.", "Set it up", true);
            _notice = Flow.ShowVirtualMic;
        }
        else if (connected && mic.Enabled && (_enhancementsOff || _skipped))
        {
            (text, button) = (_enhancementsOff ? EnhancementsOffText : SkippedText, "Open sound settings");
            _notice = () => Flow.Open("ms-settings:sound");
        }
        NoticeText.Text = text ?? "";
        NoticeButton.Content = button;
        NoticeGlyph.Foreground = (Brush)FindResource(problem ? "B.Danger" : "B.Warning");
        Notice.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override void Connect()
    {
        var (output, input) = (Output, Input);
        LiveRing.LevelSource = output is null ? null : () => output.IsHealthy ? output.Level01 : 0;
        OutputMeter.Source = output is null ? null : output.Tap.TakePeakDb;
        InputMeter.Source = input?.Tap is { } tap ? tap.TakePeakDb : null;
        Strip.Output = output?.Tap;
        Strip.Input = input?.Tap;
        Strip.SampleRate = output?.SampleRate ?? 48000;
        NoInput.Visibility = Visibility.Collapsed;
        ShowClips();
    }

    protected override void EverySecond()
    {
        if (Flow.Core.Engine is { } engine) _engineCpu += ((engine.Process.Stats?.CpuPercent ?? 0) / Environment.ProcessorCount - _engineCpu) * 0.3;
        double cpu = _cpu.Percent() + _engineCpu;
        Cpu.Text = cpu < 0.1 ? "Under 0.1%" : cpu.ToString("0.0", CultureInfo.InvariantCulture) + "%";
        // Say so when a mic has no raw mode, but not while it's still opening.
        NoInput.Visibility = Output is { SecondsSeen: > 3 } && Input is null ? Visibility.Visible : Visibility.Collapsed;
        ShowClips();
        if (Mic is not { IsTuned: true } mic) return;
        ShowLatency(mic);
        CheckReaches(mic);
        ShowNotice(mic, Flow.Mic is not null);
    }

    void ShowClips()
    {
        int n = (Input?.Tap ?? Output?.Tap)?.Clips ?? 0;
        Clipping.Text = n switch { 0 => "None", 1 => "Once", _ => $"{n} times" };
        Clipping.Foreground = (Brush)FindResource(n > 0 ? "B.Danger" : "B.Text");
    }

    // ---------------------------------------------------------------- input

    void OnMicPicked(object sender, SelectionChangedEventArgs e)
    {
        if (Syncing || MicPicker.SelectedItem is not MicChoice c || c.Id == Flow.Settings.CurrentMicId) return;
        Flow.SelectMic(c.Id);
        if (!c.Tuned) return; // on its way to being tuned
        Reload();
        Listen();
    }

    void OnDetect(object sender, RoutedEventArgs e) => Flow.ShowDetect();

    void OnMute(object sender, RoutedEventArgs e) => Flow.Core.ToggleMute();

    void OnEnabled(object sender, RoutedEventArgs e)
    {
        if (Syncing) return;
        Flow.Core.SetBypassed(false);
        Flow.Core.SetEnabled(Enabled.IsChecked == true);
        Reload();
    }

    void OnCompare(object sender, SelectionChangedEventArgs e)
    {
        if (Syncing || !IsInitialized || Flow is null) return;
        Flow.Core.SetBypassed(Compare.SelectedIndex == 0);
        Reload();
    }

    void OnModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Syncing || Modes.SelectedItem is not ModeCard c) return;
        Flow.Core.SetMode(c.Mode);
        Reload();
    }

    void OnProfilePicked(object sender, SelectionChangedEventArgs e)
    {
        if (Syncing || ProfilePicker.SelectedItem is not ProfileChoice c) return;
        Desk.Use(c.Profile);
    }

    void OnSave(object sender, RoutedEventArgs e) => SaveOrAsk();

    void OnRetune(object sender, RoutedEventArgs e) => Flow.Retune();

    void OnNotice(object sender, RoutedEventArgs e) => _notice?.Invoke();

#if DEBUG
    internal void Demo(string state)
    {
        Reload();
        bool muted = state == "muted", before = state == "before";
        Strip.Demo();
        InputMeter.Demo(-24, -17);
        OutputMeter.Demo(muted ? -120 : -13, muted ? -120 : -7);
        LiveRing.Demo(muted ? RingMode.Error : before ? RingMode.Idle : RingMode.Live, muted ? 0 : 0.45);
        Cpu.Text = "0.6%";
        Notice.Visibility = Visibility.Collapsed;
        Syncing = true;
        if (muted)
        {
            Status.Text = "Muted. Nobody can hear you.";
            MuteText.Text = "Muted";
            MuteGlyph.Data = RingGlyph.Data = Icons.MicOff;
            RingGlyph.Foreground = (Brush)FindResource("B.Danger");
            ((FrameworkElement)MuteButton.Content).SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "B.Danger");
        }
        if (before)
        {
            Compare.SelectedIndex = 0;
            Status.Text = "This is your mic without MintMic";
        }
        if (state is "blocked" or "restarted")
        {
            bool blocked = state == "blocked";
            var (what, does, _) = EngineText.Problem(EngineState.MicBlocked, Flow.Mic?.Name);
            NoticeText.Text = blocked ? what : RestartedText;
            NoticeButton.Content = blocked ? does : "OK";
            if (blocked) NoticeGlyph.Foreground = (Brush)FindResource("B.Warning");
            Notice.Visibility = Visibility.Visible;
        }
        if (state == "notice")
        {
            NoticeText.Text = EnhancementsOffText;
            NoticeButton.Content = "Open sound settings";
            NoticeGlyph.Foreground = (Brush)FindResource("B.Warning");
            Notice.Visibility = Visibility.Visible;
        }
        if (state == "clipping")
        {
            Clipping.Text = "3 times";
            Clipping.Foreground = (Brush)FindResource("B.Danger");
        }
        Syncing = false;
    }
#endif
}
