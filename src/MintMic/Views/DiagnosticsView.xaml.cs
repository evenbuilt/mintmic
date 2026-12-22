using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using MintMic.Apo;
using MintMic.Audio;
using MintMic.Diagnostics;
using MintMic.UI;
using RingMode = MintMic.UI.VoiceRing.RingMode;
using Tone = MintMic.MainWindow.GlyphTone;
using Place = MintMic.MainWindow.RingPlace;

namespace MintMic.Views;

/// <summary>
/// Hidden page (Ctrl+Shift+D on Home). Records the mic in every state, says where a buzz comes from,
/// and lets you play each recording. Audio stays in memory and is wiped when the page closes.
/// </summary>
public partial class DiagnosticsView : ScreenBase
{
    /// <summary>Quiet clips are played this much louder, the same for every state, so they can be compared by ear.</summary>
    const double QuietBoostDb = 20;

    enum Phase { Intro, Muted, Quiet, ReadyToRead, Speech, Working, Done, Failed }

    public sealed record CheckRow(string Name, string Text, Geometry Glyph, Brush Ink);

    Phase _phase;
    DiagnosticsSession? _session;
    CancellationTokenSource? _cts;
    Player? _player;
    ToggleButton? _playing;
    IReadOnlyList<StageNumbers> _numbers = Array.Empty<StageNumbers>();

    public DiagnosticsView(Flow flow) : base(flow)
    {
        InitializeComponent();
    }

    public override void OnShown()
    {
        Ring.LevelSource = null;
        Show(Phase.Intro);
    }

    public override void OnLeaving() => Stop();

    public override void OnWindowShown(bool shown)
    {
        if (shown) return;
        StopPlayback();
        if (_phase is Phase.Quiet or Phase.Speech or Phase.Muted or Phase.ReadyToRead) Fail("MintMic stops listening while it's hidden. Run it again when you're ready.");
    }

    void Stop()
    {
        _cts?.Cancel();
        _cts = null;
        StopPlayback();
        _player?.Dispose();
        _player = null;
        _session?.Dispose();
        _session = null;
    }

    // ------------------------------------------------------------ phases

    void Show(Phase phase)
    {
        _phase = phase;
        var (title, body, button) = phase switch
        {
            Phase.Intro => ("Find the buzz", "Records your mic with each part of MintMic on and off. About a minute and a half of quiet, then the same reading aloud. Nothing is saved except the measurements.", "Start"),
            Phase.Muted => ("Your mic is sending pure silence", "It's probably muted with its own button. Unmute it and this carries on by itself.", null),
            Phase.Quiet => ("Stay quiet", "Let the room be as it normally is.", null),
            Phase.ReadyToRead => ("Now your voice", "Read this out loud in your normal voice, over and over until it stops.", "Start reading"),
            Phase.Speech => ("Keep reading", "", null),
            Phase.Working => ("Comparing", "", null),
            Phase.Done => ("", "", "Run again"),
            _ => ("Couldn't finish", "", "Try again"),
        };
        MoveRing(phase == Phase.Done ? Place.Mini : phase is Phase.ReadyToRead or Phase.Speech ? Place.Compact : Place.Hero,
            phase switch { Phase.Quiet or Phase.Speech or Phase.Working => RingMode.Scanning, Phase.Muted or Phase.Failed => RingMode.Error, _ => RingMode.Idle },
            phase switch { Phase.Muted => Icons.MicOff, Phase.Failed => Icons.Alert, Phase.Done => Icons.Wave, _ => Icons.Mic },
            phase is Phase.Muted or Phase.Failed ? Tone.Problem : Tone.Bright);
        TitleText.Text = title;
        SetText(BodyText, body);
        Primary.Content = button;
        Primary.Visibility = button is null ? Visibility.Collapsed : Visibility.Visible;
        StepText.Visibility = phase is Phase.Quiet or Phase.Speech ? Visibility.Visible : Visibility.Collapsed;
        LineCard.Visibility = phase is Phase.ReadyToRead or Phase.Speech ? Visibility.Visible : Visibility.Collapsed;
        LineText.Text = Lines.For(Flow.Settings.Current?.Mode ?? Core.Mode.Gaming, after: false);
        Results.Visibility = phase == Phase.Done ? Visibility.Visible : Visibility.Collapsed;
    }

    void Fail(string why)
    {
        Stop();
        Show(Phase.Failed);
        SetText(BodyText, why);
    }

    void OnPrimary(object sender, RoutedEventArgs e)
    {
        if (_phase == Phase.ReadyToRead)
        {
            _ = Run(ReadAsync);
            return;
        }
        Stop(); // a fresh run: wipe the last one first
        _ = Run(QuietAsync);
    }

    void OnBack(object sender, RoutedEventArgs e) => Flow.ShowHome();

    async Task Run(Func<CancellationToken, Task> part)
    {
        var cts = _cts ??= new CancellationTokenSource();
        try { await part(cts.Token); }
        catch (OperationCanceledException) { /* Whoever cancelled has already moved on. */ }
        catch (Exception) when (cts.IsCancellationRequested) { }
        catch (ApoWriteException ex) { Fail(ex.Message); }
        catch (Exception ex) { Fail(MicListener.Classify(ex) switch
        {
            MicFault.Unplugged => "The mic was unplugged.",
            MicFault.Busy => "Another app has taken over the mic. Close it and try again.",
            MicFault.Blocked => "Windows is blocking the mic. Allow it in Settings, Privacy, Microphone.",
            _ => ex.Message,
        }); }
    }

    async Task QuietAsync(CancellationToken ct)
    {
        if (Flow.Mic is not { } mic || Flow.Core.Output is not { } sync || Flow.Settings.Current is not { IsTuned: true })
        {
            Fail("Tune a connected mic first, then come back.");
            return;
        }
        Show(Phase.Quiet);
        StepText.Text = "Opening your mic";
        var session = await Task.Run(() => new DiagnosticsSession(Flow.Settings, sync, mic, Flow.Core.Engine?.VirtualMic?.RecordId));
        if (ct.IsCancellationRequested)
        {
            session.Dispose();
            return;
        }
        _session = session;
        while (!await session.HearsAnythingAsync(ct))
            if (_phase != Phase.Muted) Show(Phase.Muted);
        if (_phase != Phase.Quiet) Show(Phase.Quiet);
        await session.RecordQuietAsync(Step, ct);
        Show(Phase.ReadyToRead);
    }

    async Task ReadAsync(CancellationToken ct)
    {
        if (_session is not { } session) return;
        Show(Phase.Speech);
        await session.RecordSpeechAsync(Step, ct);
        Show(Phase.Working);
        var mic = Flow.Mic!;
        var ((verdict, numbers), checks) = await Task.Run(() => (session.Analyze(), Surroundings.Look(mic, Flow.Core.Install)), ct);
        ct.ThrowIfCancellationRequested();
        string saved;
        try { saved = "Measurements saved to " + session.SaveReport(Flow.Core.Store.Dir, verdict, numbers, checks); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { saved = "Couldn't save the measurements."; }
        Fill(verdict, numbers, checks, saved);
    }

    void Step(int index, ChainStage? stage)
    {
        int total = (_session?.Stages.Count ?? 0) + (_phase == Phase.Quiet ? 1 : 0);
        StepText.Text = $"{index + 1} of {total}  ·  {stage?.Title ?? "Switching settings"}";
    }

    // ------------------------------------------------------------ results

    void Fill(Verdict verdict, IReadOnlyList<StageNumbers> numbers, IReadOnlyList<Check> checks, string saved)
    {
        _numbers = numbers;
        Show(Phase.Done);
        TitleText.Text = verdict.Headline;
        SetText(BodyText, verdict.Detail);

        StageRows.Children.Clear();
        foreach (var n in numbers)
            StageRows.Children.Add(Row(n, verdict.Effects.FirstOrDefault(x => x.Key == n.Key)));

        Notes.ItemsSource = verdict.Notes;
        NotesPanel.Visibility = verdict.Notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Checks.ItemsSource = checks.Select(c => new CheckRow(c.Name, c.Text, c.Ok ? Icons.Check : Icons.Alert,
            (Brush)FindResource(c.Ok ? "B.TextTertiary" : "B.Warning"))).ToList();
        SavedText.Text = saved;
        ShowOnChart(numbers[^1]);
        Results.ScrollToTop();
    }

    FrameworkElement Row(StageNumbers n, StageEffect? effect)
    {
        var grid = new Grid { Height = Motion.Token("Row.Height") };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        string text = $"Noise {n.Quiet.FloorDb:0} dB";
        if (effect is not null)
        {
            text += Math.Abs(effect.RaisedDb) < 1 ? ", no change" : $", {Math.Abs(effect.RaisedDb):0} dB {(effect.RaisedDb > 0 ? "louder" : "quieter")}";
            if (effect.NewTones.Count > 0) text += $", adds {effect.NewTones.Count} {(effect.NewTones.Count == 1 ? "tone" : "tones")}";
            if (effect.NewClicks > 0) text += $", {effect.NewClicks} {(effect.NewClicks == 1 ? "click" : "clicks")}";
        }
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = n.Title, Style = (Style)FindResource("Text.Body"), Foreground = (Brush)FindResource("B.Text"), TextTrimming = TextTrimming.CharacterEllipsis });
        words.Children.Add(new TextBlock { Text = text, Style = (Style)FindResource("Text.Caption"), FontWeight = FontWeights.Regular, TextTrimming = TextTrimming.CharacterEllipsis });
        grid.Children.Add(words);

        AddPlay(grid, 1, "Quiet", n, () => _session?.Quiet(n.Key), QuietBoostDb);
        AddPlay(grid, 2, "Voice", n, () => _session?.Speech(n.Key), 0);

        var border = new Border { Child = grid, BorderBrush = (Brush)FindResource("B.Border"), BorderThickness = new Thickness(0, 0, 0, 1) };
        return border;
    }

    void AddPlay(Grid grid, int column, string what, StageNumbers n, Func<DiagTake?> take, double gainDb)
    {
        var toggle = new MintMic.UI.PressButton
        {
            Style = (Style)FindResource("Toggle.Play"),
            Content = new IconView { Data = column == 1 ? Icons.Wave : Icons.Mic, Size = Motion.Token("Icon.Sm") },
            Margin = new Thickness(8, 0, 0, 0),
            ToolTip = column == 1 ? "Play the quiet part" : "Play your voice",
            VerticalAlignment = VerticalAlignment.Center,
        };
        System.Windows.Automation.AutomationProperties.SetName(toggle, $"Play {what.ToLowerInvariant()}, {n.Title}");
        toggle.Click += (_, _) =>
        {
            bool play = toggle.IsChecked == true;
            StopPlayback();
            ShowOnChart(n);
            if (!play || take() is not { } t) return;
            try
            {
                if (_player is null)
                {
                    _player = new Player();
                    _player.Ended += () => Dispatcher.BeginInvoke(StopPlayback);
                }
                _player.Play(t.Samples, t.SampleRate, gainDb);
                toggle.IsChecked = true;
                _playing = toggle;
            }
            catch
            {
                SetText(BodyText, "Couldn't play sound. Check your speakers or headphones.");
            }
        };
        Grid.SetColumn(toggle, column);
        grid.Children.Add(toggle);
    }

    void ShowOnChart(StageNumbers n)
    {
        var off = _numbers.First(s => s.Key == "off");
        Chart.Set(off.Quiet.BandHz, off.Quiet.BandDb, n.Key == "off" ? null : n.Quiet.BandDb);
        ChartCaption.Text = n.Key == "off"
            ? "Background noise with MintMic off."
            : $"Background noise: grey is MintMic off, mint is {char.ToLowerInvariant(n.Title[0])}{n.Title[1..]}. Quiet clips play {QuietBoostDb:0} dB louder.";
    }

    void StopPlayback()
    {
        _player?.Stop();
        if (_playing is not null) _playing.IsChecked = false;
        _playing = null;
    }

#if DEBUG
    internal void Demo(string state)
    {
        Ring.LevelSource = null;
        switch (state)
        {
            case "muted": Show(Phase.Muted); break;
            case "quiet": Show(Phase.Quiet); StepText.Text = "3 of 9  ·  High-pass only"; break;
            case "read": Show(Phase.ReadyToRead); break;
            case "done":
                var (v, n, c) = Dev.DevTools.DemoDiagnostics();
                Fill(v, n, c, "Measurements saved to settings folder");
                break;
            default: Show(Phase.Intro); break;
        }
        Ring.Demo(_phase is Phase.Quiet ? RingMode.Scanning : _phase is Phase.Muted ? RingMode.Error : RingMode.Idle, 0);
    }
#endif
}
