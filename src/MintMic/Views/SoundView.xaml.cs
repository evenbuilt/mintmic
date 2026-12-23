using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MintMic.Analysis;
using MintMic.Audio;
using MintMic.Core;
using MintMic.Engine;
using MintMic.UI;
using Page = MintMic.UI.Page;

namespace MintMic.Views;

/// <summary>One stage in the list, in the order the voice goes through them.</summary>
public sealed class StageRow(StageKind kind, string name, string text, string tip) : INotifyPropertyChanged
{
    public StageKind Kind => kind;
    /// <summary>Its place among the ones shown.</summary>
    public string Number { get; set; } = "";
    public string Name => name;
    /// <summary>What it does, in full.</summary>
    public string Text => text;
    public string Tip => tip;
    public bool On { get; private set; }
    public string Summary { get; private set; } = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Set(bool on, string summary)
    {
        // Always announced: a click already flipped the switch on screen, even if nothing came of it.
        (On, Summary) = (on, summary);
        PropertyChanged?.Invoke(this, new(nameof(On)));
        PropertyChanged?.Invoke(this, new(nameof(Summary)));
    }

    public static List<StageRow> All() => new()
    {
        new(StageKind.HighPass, "High-pass", "Cuts the deep rumble under your voice: desk bumps, traffic, air conditioning. Go higher until your voice starts to sound thin, then back a little.",
            "Cuts deep rumble under your voice"),
        new(StageKind.Hum, "Hum removal", "Takes out the steady buzz that power lines leave in a recording. Turn it on only if you hear a constant low hum.",
            "Takes out the buzz from power lines"),
        new(StageKind.Noise, "Noise removal", "Learns what is voice and what isn't, and keeps the voice. Fans, keyboards and room noise go away. Stronger can make a quiet voice sound a little processed.",
            "Keeps your voice, removes fans and keyboards"),
        new(StageKind.Echo, "Echo reduction", "Pulls down what your room sends back after each word. Your words themselves stay as they are. It can't undo a very empty room; coming closer to the mic does more.",
            "Takes out some of the room"),
        new(StageKind.Gate, "Noise gate", "Turns your mic down whenever you stop talking, so small sounds between sentences stay out.",
            "Turns the mic down while you're not talking"),
        new(StageKind.Eq, "Equalizer", "Drag a point up for more of that tone, down for less. Double-click to add or remove a point, and scroll on one to make it wider or narrower.",
            "Shapes the tone of your voice"),
        new(StageKind.DeEsser, "De-esser", "Softens sharp S and SH sounds, and only those moments. The rest of your voice isn't touched.",
            "Softens sharp S sounds"),
        new(StageKind.Finish, "Studio finish", "Does what a sound engineer does last. It keeps you at one level as you lean in and out, takes out mud and harshness only in the moments they show up, and adds a little colour.",
            "One steady, polished level"),
        new(StageKind.Compressor, "Compressor", "Brings loud and quiet words closer together, so you're easy to follow without anyone touching the volume.",
            "Evens out loud and quiet words"),
        new(StageKind.Effects, "Effects", "Reverb, delay and doubling for vocals. Your own voice always stays in front, these are added behind it.",
            "Reverb, delay and doubling"),
        new(StageKind.Limiter, "Limiter", "Catches sudden shouts and laughs before they distort. It always comes last, and does nothing until something is too loud.",
            "Stops shouts from distorting. Always last"),
    };
}

/// <summary>
/// The sound in detail. Simple shows the four main sliders; Advanced shows every stage in order. Below both:
/// hearing yourself, and a ten-second recording to compare before and after.
/// </summary>
public partial class SoundView : LivePage
{
    const double TestSeconds = 10;
    internal const string HeadphonesTitle = "Put your headphones on first";
    internal const string HeadphonesText = "You'll hear your own mic, a moment late. Through speakers, the mic would pick itself up and howl loudly.";

    List<StageRow> _stages = new();
    float[] _before = Array.Empty<float>(), _after = Array.Empty<float>();
    int _beforeRate, _afterRate;
    Player? _player;
    CancellationTokenSource? _recording;

    public SoundView(Flow flow) : base(flow)
    {
        Syncing = true;
        InitializeComponent();
        Wire(Finish, Warmth, Clarity, Noise, Volume);
        ListStages(StageKind.Eq);

        HighPassHz.Moved += v => Desk.Edit(s => s with { HighPass = s.HighPass with { Hz = v } }, "high-pass");
        NoiseStrength.Format = v => NoiseName((NoiseLevel)(int)v);
        NoiseStrength.Moved += v => Desk.Edit(s => s with { Noise = s.Noise with { Strength = (NoiseLevel)(int)Math.Round(v) } }, "strength");
        EchoAmount.Moved += v => Desk.Edit(s => s with { Echo = s.Echo with { Amount = v } }, "echo");
        FinishAmount.Moved += v => Desk.Edit(s => s with { Finish = s.Finish with { Amount = v } }, "finish-amount");
        FxReverb.Moved += v => Desk.Edit(s => s with { Effects = s.Effects with { Reverb = v } }, "fx-reverb");
        FxDelay.Moved += v => Desk.Edit(s => s with { Effects = s.Effects with { Delay = v } }, "fx-delay");
        FxDelayMs.Moved += v => Desk.Edit(s => s with { Effects = s.Effects with { DelayMs = v } }, "fx-time");
        FxDouble.Moved += v => Desk.Edit(s => s with { Effects = s.Effects with { Double = v } }, "fx-double");
        GateThreshold.Moved += v => Desk.Edit(s => s with { Gate = s.Gate with { ThresholdDb = v } }, "gate-threshold");
        GateRelease.Moved += v => Desk.Edit(s => s with { Gate = s.Gate with { ReleaseMs = v } }, "gate-release");
        DeEsserAmount.Moved += v => Desk.Edit(s => s with { DeEsser = s.DeEsser with { Amount = v } }, "s-amount");
        DeEsserHz.Moved += v => Desk.Edit(s => s with { DeEsser = s.DeEsser with { Hz = v } }, "s-hz");
        CompThreshold.Moved += v => Desk.Edit(s => s with { Compressor = s.Compressor with { ThresholdDb = v } }, "c-threshold");
        CompRatio.Moved += v => Desk.Edit(s => s with { Compressor = s.Compressor with { Ratio = v } }, "c-ratio");
        CompAttack.Moved += v => Desk.Edit(s => s with { Compressor = s.Compressor with { AttackMs = v } }, "c-attack");
        CompRelease.Moved += v => Desk.Edit(s => s with { Compressor = s.Compressor with { ReleaseMs = v } }, "c-release");
        CompMakeup.Moved += v => Desk.Edit(s => s with { Compressor = s.Compressor with { MakeupDb = v } }, "c-makeup");
        LimitCeiling.Moved += v => Desk.Edit(s => s with { Limiter = s.Limiter with { CeilingDb = v } }, "ceiling");

        Editor.Edited += (points, gesture) => Desk.Edit(s => s with { Eq = s.Eq with { Points = points } }, gesture);
        Editor.SelectionChanged += ShowPoint;
        PointHz.Moved += v => Editor.Change(p => p with { Hz = v }, "p-hz");
        PointGain.Moved += v => Editor.Change(p => p with { GainDb = v }, "p-gain");
        PointQ.Moved += v => Editor.Change(p => p with { Q = v }, "p-q");
        Level.SelectedIndex = Flow.Settings.AdvancedSound ? 1 : 0;
        Syncing = false;
        ShowLevel();
        ShowStage();
    }

    public override Page Page => Page.Sound;

    StageRow Stage => (StageRow?)Stages.SelectedItem ?? _stages.First(r => r.Kind == StageKind.Eq);

    /// <summary>The stages this PC has and this sound uses. Only made again when that changed, which a profile can do.</summary>
    void ListStages(StageKind select)
    {
        var rows = StageRow.All().Where(r => Flow.Settings.Extras.Shows(r.Kind, Desk.Sound)).ToList();
        if (_stages.Select(r => r.Kind).SequenceEqual(rows.Select(r => r.Kind))) return;
        for (int i = 0; i < rows.Count; i++) rows[i].Number = (i + 1).ToString();
        _stages = rows;
        Stages.ItemsSource = rows;
        Stages.SelectedItem = rows.FirstOrDefault(r => r.Kind == select) ?? rows.First(r => r.Kind == StageKind.Eq);
    }

    public override void OnShown()
    {
        Flow.HearsSelfChanged += OnHearsSelf;
        base.OnShown();
        OnHearsSelf(null);
        ShowTest();
    }

    public override void OnLeaving()
    {
        base.OnLeaving();
        Flow.HearsSelfChanged -= OnHearsSelf;
        DropTest();
    }

    public override void OnWindowShown(bool shown)
    {
        if (!shown) DropTest();
        base.OnWindowShown(shown);
        ShowTest();
    }

    public override void Reload()
    {
        if (Mic is not { IsTuned: true })
        {
            if (Shown) Flow.ShowDetect();
            return;
        }
        base.Reload();
    }

    // ---------------------------------------------------------------- showing

    protected override void ShowState()
    {
        bool on = Mic!.Enabled && Flow.Mic is not null;
        Hear.IsEnabled = Flow.Mic is not null;
        RecordButton.IsEnabled = on || _recording is not null;
        RecordButton.ToolTip = Flow.Mic is null ? "Your mic isn't plugged in" : on ? "Records your mic with and without MintMic at the same time" : "Turn MintMic sound on first";
    }

    protected override void ShowSound()
    {
        if (Desk.Sound is not { } s) return;
        Syncing = true;
        double fs = Mic!.Measurements!.SampleRate;

        ProfileName.Text = Desk.Profile?.Name ?? $"{ProfileChoice.TunedName} · {ModeText.Title(Mic.Mode)}";
        Unsaved.Text = Desk.Unsaved ? "Unsaved changes" : Desk.Profile is null ? "As tuned" : "All changes saved";
        Unsaved.SetResourceReference(ForegroundProperty, Desk.Unsaved ? "B.Warning" : "B.TextTertiary");
        SaveButton.IsEnabled = Desk.Unsaved;
        SaveButton.Content = Desk.Profile is null ? "Save as profile" : "Save";
        ResetAllButton.IsEnabled = Desk.Unsaved;
        ResetAllButton.ToolTip = Desk.Profile is null ? "Back to how it was tuned" : "Back to the saved profile";
        UndoButton.IsEnabled = Desk.CanUndo;
        RedoButton.IsEnabled = Desk.CanRedo;

        var shown = Stage.Kind;
        ListStages(shown);
        if (Stage.Kind != shown) ShowStage();
        Fill(Finish, Warmth, Clarity, Noise, Volume);
        Curve.SetBands(s.AllBands, fs);

        foreach (var row in _stages) row.Set(row.Kind == StageKind.Noise ? s.Noise.On && Mic.NoiseAvailable : s.IsOn(row.Kind), Summary(row.Kind, s));
        ResetStage.IsEnabled = Desk.Saved is { } saved && !s.Same(Stage.Kind, saved);

        HighPassHz.Set(s.HighPass.Hz);
        HumBase.SelectedIndex = s.Hum.BaseHz == 50 ? 1 : 0;
        NoiseStrength.Set((int)s.Noise.Strength);
        NoiseStrength.IsEnabled = Mic.NoiseAvailable;
        NoiseNote.Text = Mic.NoiseAvailable
            ? Mic.Chain("", VoiceEngine.Here(Flow.Settings.Extras)) is { Studio: true } && Flow.Core.Engine is not null
                ? "Studio noise removal is on. It gets more noise out, softens the very top of your voice a little and adds about 30 ms of delay."
            : Flow.Core.Engine is not null ? "It adds about 10 ms of delay. You won't notice it."
            : "It adds 30 ms or more of delay, most of all in YouTube and Podcast mode. In games you won't notice it."
            : $"This mic runs at {fs / 1000:0.#} kHz. Noise removal needs 48 kHz.";
        EchoAmount.Set(s.Echo.Amount);
        EchoNote.Text = Mic.Measurements!.EchoMs is not { } ms ? "Retune to have your room measured."
            : ms >= Sound.EchoFromMs ? $"Your room rings for about {ms / 1000:0.0} seconds." : "Your room hardly echoes. You don't need this one.";
        FinishAmount.Set(s.Finish.Amount);
        FxReverb.Set(s.Effects.Reverb);
        FxDelay.Set(s.Effects.Delay);
        FxDelayMs.Set(s.Effects.DelayMs);
        FxDouble.Set(s.Effects.Double);
        GateThreshold.Set(s.Gate.ThresholdDb);
        GateRelease.Set(s.Gate.ReleaseMs);
        DeEsserAmount.Set(s.DeEsser.Amount);
        DeEsserHz.Set(s.DeEsser.Hz);
        CompThreshold.Set(s.Compressor.ThresholdDb);
        CompRatio.Set(s.Compressor.Ratio);
        CompAttack.Set(s.Compressor.AttackMs);
        CompRelease.Set(s.Compressor.ReleaseMs);
        CompMakeup.Set(s.Compressor.MakeupDb);
        LimitCeiling.Set(s.Limiter.CeilingDb);
        StageCurve.SetBands(Stage.Kind == StageKind.Hum ? s.Switch(StageKind.Hum, true).HumBands.ToList()
            : new[] { s.Switch(StageKind.HighPass, true).HighPassBand! }, fs);
        Meter.Mark = Stage.Kind switch
        {
            StageKind.Gate => s.Gate.ThresholdDb,
            StageKind.Limiter => s.Limiter.CeilingDb,
            _ => double.NaN,
        };
        Editor.Show(s, fs);
        if (Editor.Selected < 0 && s.Eq.Points.Count > 0) Editor.Selected = 0;
        ShowPoint();
        Syncing = false;
    }

    static string Summary(StageKind kind, Sound s)
    {
        static string T(double v, Unit u) => ParamSlider.Text(v, u);
        if (!s.IsOn(kind)) return "Off";
        return kind switch
        {
            StageKind.HighPass => "Below " + T(s.HighPass.Hz, Unit.Hz),
            StageKind.Hum => $"{s.Hum.BaseHz} Hz",
            StageKind.Noise => NoiseName(s.Noise.Strength),
            StageKind.Gate => "Opens at " + T(s.Gate.ThresholdDb, Unit.Db),
            StageKind.Eq => s.Eq.Points.Count switch { 0 => "Flat", 1 => "1 point", var n => $"{n} points" },
            StageKind.DeEsser => T(s.DeEsser.Amount, Unit.Percent),
            StageKind.Echo => T(s.Echo.Amount, Unit.Percent),
            StageKind.Finish => $"{FinishName(s.Finish.Amount)}, {T(s.Finish.Amount, Unit.Percent)}",
            StageKind.Effects => string.Join(", ", new[] { (s.Effects.Reverb, "Reverb"), (s.Effects.Delay, "Delay"), (s.Effects.Double, "Double") }
                .Where(e => e.Item1 > 0).Select(e => e.Item2)) is { Length: > 0 } fx ? fx : "Nothing turned up",
            StageKind.Compressor => T(s.Compressor.Ratio, Unit.Ratio) + " over " + T(s.Compressor.ThresholdDb, Unit.Db),
            _ => "At " + T(s.Limiter.CeilingDb, Unit.Db),
        };
    }

    void ShowLevel()
    {
        bool advanced = Level.SelectedIndex == 1;
        Simple.Visibility = advanced ? Visibility.Collapsed : Visibility.Visible;
        Advanced.Visibility = advanced ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShowStage()
    {
        var kind = Stage.Kind;
        StageTitle.Text = Stage.Name;
        StageText.Text = Stage.Text;
        static Visibility V(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
        FilterPanel.Visibility = V(kind is StageKind.HighPass or StageKind.Hum);
        HighPassHz.Visibility = V(kind == StageKind.HighPass);
        HumPick.Visibility = V(kind == StageKind.Hum);
        EqPanel.Visibility = V(kind == StageKind.Eq);
        LevelPanel.Visibility = V(kind is not (StageKind.HighPass or StageKind.Hum or StageKind.Eq));
        NoisePanel.Visibility = V(kind == StageKind.Noise);
        EchoPanel.Visibility = V(kind == StageKind.Echo);
        FinishPanel.Visibility = V(kind == StageKind.Finish);
        EffectsPanel.Visibility = V(kind == StageKind.Effects);
        GatePanel.Visibility = V(kind == StageKind.Gate);
        DeEsserPanel.Visibility = V(kind == StageKind.DeEsser);
        CompressorPanel.Visibility = V(kind == StageKind.Compressor);
        LimiterPanel.Visibility = V(kind == StageKind.Limiter);
        // The gate listens to the mic itself; everything else is judged by what comes out.
        MeterName.Text = kind == StageKind.Gate ? "Your mic" : "Output";
        ConnectMeter();
    }

    void ShowPoint()
    {
        var points = Desk.Sound?.Eq.Points;
        var p = points is not null && Editor.Selected >= 0 && Editor.Selected < points.Count ? points[Editor.Selected] : null;
        bool was = Syncing;
        Syncing = true;
        PointPanel.Visibility = PointShape.Visibility = RemovePoint.Visibility = p is null ? Visibility.Hidden : Visibility.Visible;
        PointPanel.IsEnabled = PointShape.IsEnabled = RemovePoint.IsEnabled = p is not null;
        PointHz.IsEnabled = PointGain.IsEnabled = p is not null;
        PointQ.IsEnabled = p?.Shape == EqShape.Bell;
        AddPoint.IsEnabled = Editor.CanAdd;
        AddPoint.ToolTip = Editor.CanAdd ? null : $"{Sound.MaxPoints} is the most";
        if (p is not null)
        {
            PointShape.SelectedIndex = (int)p.Shape;
            PointHz.Set(p.Hz);
            PointGain.Set(p.GainDb);
            PointQ.Set(p.Q);
        }
        Syncing = was;
    }

    protected override void Connect()
    {
        Editor.Input = Output?.Tap;
        ConnectMeter();
        ShowState();
    }

    void ConnectMeter()
    {
        var tap = Stage.Kind == StageKind.Gate ? Input?.Tap : Output?.Tap;
        Meter.Source = tap is null ? null : tap.TakePeakDb;
    }

    // ---------------------------------------------------------------- input

    void OnLevel(object sender, SelectionChangedEventArgs e)
    {
        if (Syncing) return;
        ShowLevel();
        Flow.Settings.AdvancedSound = Level.SelectedIndex == 1;
        Flow.Core.Save();
    }

    void OnStage(object sender, SelectionChangedEventArgs e)
    {
        if (Syncing || Stages.SelectedItem is null) return;
        ShowStage();
        ShowSound();
    }

    void OnStageSwitch(object sender, RoutedEventArgs e)
    {
        var box = (Switch)sender;
        if (box.DataContext is not StageRow row) return;
        bool on = box.IsChecked == true; // before selecting the row, which writes every switch again
        Stages.SelectedItem = row;
        Desk.Edit(s => s.Switch(row.Kind, on));
        ShowSound();
    }

    void OnHum(object sender, SelectionChangedEventArgs e)
    {
        if (Syncing) return;
        Desk.Edit(s => s with { Hum = s.Hum with { BaseHz = HumBase.SelectedIndex == 1 ? 50 : 60 } });
    }

    void OnShape(object sender, SelectionChangedEventArgs e)
    {
        if (Syncing || PointShape.SelectedIndex < 0) return;
        Editor.Change(p => p with { Shape = (EqShape)PointShape.SelectedIndex });
    }

    void OnAddPoint(object sender, RoutedEventArgs e) => Editor.Add();

    void OnRemovePoint(object sender, RoutedEventArgs e) => Editor.Remove(Editor.Selected);

    void OnResetStage(object sender, RoutedEventArgs e) => Desk.Reset(Stage.Kind);

    void OnResetAll(object sender, RoutedEventArgs e) => Desk.ResetAll();

    void OnUndo(object sender, RoutedEventArgs e) => Desk.Undo();

    void OnRedo(object sender, RoutedEventArgs e) => Desk.Redo();

    void OnSave(object sender, RoutedEventArgs e) => SaveOrAsk();

    // ---------------------------------------------------------------- hear yourself

    void OnHear(object sender, RoutedEventArgs e)
    {
        if (Hear.IsChecked != true)
        {
            Flow.HearYourself(false);
            return;
        }
        Hear.IsChecked = false;
        if (Flow.OpenListener is null) return;
        if (!NoticeWindow.Ask(Shell, HeadphonesTitle, HeadphonesText, "I'm wearing headphones", "Cancel")) return;
        Flow.HearYourself(true);
    }

    void OnHearsSelf(string? why)
    {
        bool on = Flow.HearsSelf;
        Hear.IsChecked = on;
        HearText.Text = why ?? (on ? "You're hearing what others hear" : "");
    }

    // ---------------------------------------------------------------- ten-second test

    async void OnRecord(object sender, RoutedEventArgs e)
    {
        if (_recording is { } running)
        {
            running.Cancel();
            return;
        }
        if (Output is not { IsHealthy: true } output) return;
        DropTest();
        Desk.Flush();
        var stop = _recording = new CancellationTokenSource();
        var input = Input;
        output.StartRecording(TestSeconds + 1);
        input?.Begin(TestSeconds + 1);
        RecordGlyph.Data = Icons.Stop;
        try
        {
            while (output.SecondsSinceCut < TestSeconds && output.IsHealthy)
            {
                RecordText.Text = $"Stop · {Math.Ceiling(TestSeconds - output.SecondsSinceCut):0} s left";
                TestText.Text = "Say something, like you normally would";
                await Task.Delay(100, stop.Token);
            }
        }
        catch (OperationCanceledException) { /* Stop keeps what was said so far. */ }
        if (_recording != stop) return; // left the page
        _recording = null;
        (_after, _afterRate) = (output.Cut(), output.SampleRate);
        output.StopRecording();
        (_before, _beforeRate) = input?.End() is { Samples.Length: > 0 } raw ? (raw.Samples, raw.SampleRate) : (Array.Empty<float>(), 0);
        ShowTest();
    }

    void ShowTest()
    {
        bool have = _after.Length > _afterRate / 2 && _afterRate > 0;
        RecordGlyph.Data = Icons.Record;
        RecordText.Text = have ? "Record again" : "Record a 10-second test";
        Takes.Visibility = have ? Visibility.Visible : Visibility.Collapsed;
        PlayBefore.IsEnabled = _before.Length > 0;
        PlayBefore.ToolTip = _before.Length > 0 ? "Your mic without MintMic, at the same loudness" : "This mic can't be recorded without MintMic";
        PlayAfter.ToolTip = "What others hear";
        TestText.Text = have ? "Never saved. Gone when you leave." : "";
    }

    void OnPlay(object sender, RoutedEventArgs e)
    {
        var button = (ToggleButton)sender;
        bool play = button.IsChecked == true;
        StopPlaying();
        if (!play) return;
        var (take, rate) = button == PlayBefore ? (_before, _beforeRate) : (_after, _afterRate);
        try
        {
            _player ??= NewPlayer();
            _player.Play(take, rate, Player.MatchGainDb(Player.Loudness(take, rate)));
            button.IsChecked = true;
        }
        catch
        {
            TestText.Text = "There's nothing to play through";
        }
    }

    Player NewPlayer()
    {
        var p = new Player();
        p.Ended += () => Dispatcher.BeginInvoke(StopPlaying);
        return p;
    }

    void StopPlaying()
    {
        _player?.Stop();
        PlayBefore.IsChecked = PlayAfter.IsChecked = false;
    }

    /// <summary>Recordings are only ever in memory, and only while this page is open.</summary>
    void DropTest()
    {
        var stop = _recording;
        _recording = null;
        stop?.Cancel();
        if (stop is not null) Output?.StopRecording();
        var p = _player;
        _player = null;
        if (p is not null) _ = Task.Run(p.Dispose);
        PlayBefore.IsChecked = PlayAfter.IsChecked = false;
        Array.Clear(_before);
        Array.Clear(_after);
        _before = _after = Array.Empty<float>();
        ShowTest();
    }

#if DEBUG
    internal void Demo(string state)
    {
        Syncing = true;
        Level.SelectedIndex = state is "" or "simple" or "tested" ? 0 : 1;
        if (Enum.TryParse<StageKind>(state, true, out var kind)) Stages.SelectedItem = _stages.FirstOrDefault(r => r.Kind == kind) ?? Stage;
        Syncing = false;
        ShowLevel();
        ShowStage();
        Reload();
        Meter.Demo(Stage.Kind == StageKind.Gate ? -38 : -14, Stage.Kind == StageKind.Gate ? -31 : -8);
        Editor.Demo(Math.Min(1, (Desk.Sound?.Eq.Points.Count ?? 0) - 1));
        if (state == "tested")
        {
            (_before, _beforeRate, _after, _afterRate) = (new float[48000], 48000, new float[48000], 48000);
            ShowTest();
        }
    }
#endif
}
