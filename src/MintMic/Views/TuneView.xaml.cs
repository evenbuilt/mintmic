using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MintMic.Analysis;
using MintMic.UI;
using RingMode = MintMic.UI.VoiceRing.RingMode;
using Tone = MintMic.MainWindow.GlyphTone;
using Place = MintMic.MainWindow.RingPlace;

namespace MintMic.Views;

public sealed record FindingRow(string Text, Geometry Icon, Brush Tint, Brush Ink);

/// <summary>
/// Step 4. Measures the "before" take and builds the tuning. A flat line grows into the real
/// EQ curve while what was found appears line by line. Under five seconds, and skippable.
/// </summary>
public partial class TuneView : ScreenBase
{
    const int MaxFindings = 5;
    static readonly TimeSpan MorphTime = TimeSpan.FromSeconds(1.6);
    const double FirstFinding = 0.35, FindingGap = 0.45;

    TuneResult? _result;
    List<FrameworkElement> _rows = new();
    CancellationTokenSource? _show;
    bool _done, _advice;

    public TuneView(Flow flow) : base(flow)
    {
        InitializeComponent();
    }

    string ModeName => ModeText.Title(Flow.Mode);

    public override async void OnShown()
    {
        MoveRing(Place.Mini, RingMode.Live, Icons.Sliders, Tone.Bright);
        Ring.LevelSource = null;
        Header.Opacity = 0;
        SetHeader($"Tuning for {ModeName}", "Measuring your voice and your room.");
        Primary.Content = "Tuning";
        Ui.SetIsLoading(Primary, true);
        Secondary.Content = "Skip";
        Secondary.Visibility = Visibility.Hidden;

        var session = Flow.Session;
        if (session is null)
        {
            Flow.CancelTuning();
            return;
        }
        var result = await Task.Run(() => session.Analyze());
        if (Shell.Screen != this) return;
        _result = result;

        if (result.Issue != GainIssue.None) ShowIssue(result.Issue);
        else if (Flow.Settings.Extras is { MicCoach: true } x && Coach.For(session.Before!, x.EchoReduction) is { } advice) ShowAdvice(advice);
        else await Play(result);
    }

    /// <summary>The mic coach has something to say. Unlike with a real problem, going on is fine.</summary>
    void ShowAdvice(Advice advice)
    {
        _advice = _done = true;
        MoveRing(Place.Compact, RingMode.Live, Icons.Mic, Tone.Bright);
        Result.Visibility = Visibility.Collapsed;
        Space(Place.Compact);
        SetHeader(advice.Title, advice.Text);
        Ui.SetIsLoading(Primary, false);
        Primary.Content = "Try again";
        Secondary.Content = "Keep going";
        Secondary.Visibility = Visibility.Visible;
        Footnote.Visibility = Visibility.Collapsed;
    }

    async void KeepGoing()
    {
        _advice = _done = false;
        MoveRing(Place.Mini, RingMode.Live, Icons.Sliders, Tone.Bright);
        Space(Place.Mini);
        Result.Visibility = Visibility.Visible;
        SetHeader($"Tuning for {ModeName}", "Making the best of this mic and room.");
        Primary.Content = "Tuning";
        Ui.SetIsLoading(Primary, true);
        Secondary.Content = "Skip";
        await Play(_result!);
    }

    void Space(Place place)
    {
        if (FindName("RingSpace") is FrameworkElement space)
            Motion.To(space, HeightProperty, MainWindow.SpaceFor(place), Motion.Screen, Motion.Emphasized);
    }

    public override void OnLeaving()
    {
        _show?.Cancel();
    }

    // ------------------------------------------------------------- result

    async Task Play(TuneResult result)
    {
        Curve.SetBands(result.Bands, Flow.Session?.SampleRate ?? 48000);
        Findings.ItemsSource = Pick(result.Findings).Select(ToRow).ToList();
        Findings.UpdateLayout();
        _rows = FindRows();

        var cts = _show = new CancellationTokenSource();
        Secondary.Visibility = Motion.Enabled ? Visibility.Visible : Visibility.Hidden;
        Motion.To(Curve, EqCurveView.MorphProperty, 1, MorphTime, Motion.Emphasized);
        for (int i = 0; i < _rows.Count; i++)
            ShowRow(_rows[i], TimeSpan.FromSeconds(FirstFinding + FindingGap * i));

        double total = Math.Max(MorphTime.TotalSeconds, FirstFinding + FindingGap * Math.Max(0, _rows.Count - 1) + 0.4);
        try
        {
            if (Motion.Enabled) await Task.Delay(TimeSpan.FromSeconds(total), cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        Finish();
    }

    void ShowRow(FrameworkElement row, TimeSpan delay)
    {
        if (row.RenderTransform is TranslateTransform shift) Motion.Rise(row, shift, delay, 6);
        else Motion.To(row, OpacityProperty, 1, Motion.Screen, Motion.Emphasized, delay);
    }

    void Finish()
    {
        if (_done || _result is null) return;
        _done = true;
        _show?.Cancel();
        Motion.Set(Curve, EqCurveView.MorphProperty, 1);
        foreach (var row in _rows)
        {
            Motion.Set(row, OpacityProperty, 1);
            if (row.RenderTransform is TranslateTransform t) Motion.Set(t, TranslateTransform.YProperty, 0);
        }
        Ring.Lock();
        SetHeader($"Tuned for {ModeName}", "Now read one more line so you can compare.");
        Ui.SetIsLoading(Primary, false);
        Primary.Content = "Continue";
        Secondary.Visibility = Visibility.Collapsed;
        Primary.Focus();
    }

    void ShowIssue(GainIssue issue)
    {
        _done = true;
        MoveRing(Place.Compact, RingMode.Error, Icons.Alert, Tone.Problem);
        Result.Visibility = Visibility.Collapsed;
        var m = Flow.Session?.Before;
        var (title, body) = issue switch
        {
            GainIssue.Clipping => ("Your mic is too loud",
                (m?.ClipEvents ?? 0) > 0
                    ? $"Your voice hit the ceiling {m!.ClipEvents} times, which distorts it. Turn the mic's gain down or sit a little further back, then try again."
                    : "Your voice is close to distorting. Turn the mic's gain down or sit a little further back, then try again."),
            GainIssue.TooQuiet => ("Your mic is too quiet",
                "MintMic can't lift it enough without adding noise. Turn the mic's input level up or move closer, then try again."),
            _ => ("We didn't hear you",
                "Read the line out loud at your normal volume. Check the right mic is selected and not muted."),
        };
        Space(Place.Compact);
        SetHeader(title, body);
        Ui.SetIsLoading(Primary, false);
        Primary.Content = "Try again";
        Secondary.Content = "Open sound settings";
        Secondary.Visibility = issue == GainIssue.NoSpeech ? Visibility.Collapsed : Visibility.Visible;
    }

    void SetHeader(string title, string body) => _ = Swap(Header, HeaderShift, () =>
    {
        TitleText.Text = title;
        SetText(BodyText, body);
    });

    // ------------------------------------------------------------- findings

    /// <summary>What was found first, then what was fixed, then notes; at most five, in the tuner's order.</summary>
    static IEnumerable<Finding> Pick(IReadOnlyList<Finding> all) =>
        all.Select((f, i) => (f, i))
           .OrderBy(x => x.f.Kind switch { FindingKind.Found => 0, FindingKind.Fixed => 1, _ => 2 })
           .ThenBy(x => x.i)
           .Take(MaxFindings)
           .OrderBy(x => x.i)
           .Select(x => x.f);

    FindingRow ToRow(Finding f)
    {
        Brush B(string k) => (Brush)FindResource(k);
        return f.Kind switch
        {
            FindingKind.Fixed => new FindingRow(f.Text, Icons.Check, B("B.Accent"), B("B.Text")),
            FindingKind.Found => new FindingRow(f.Text, Icons.Wave, B("B.TextSecondary"), B("B.Text")),
            _ => new FindingRow(f.Text, Icons.Alert, B("B.TextTertiary"), B("B.TextSecondary")),
        };
    }

    List<FrameworkElement> FindRows()
    {
        var rows = new List<FrameworkElement>();
        for (int i = 0; i < Findings.Items.Count; i++)
        {
            if (Findings.ItemContainerGenerator.ContainerFromIndex(i) is ContentPresenter cp && VisualTreeHelper.GetChildrenCount(cp) > 0
                && VisualTreeHelper.GetChild(cp, 0) is FrameworkElement row)
            {
                row.RenderTransform = new TranslateTransform();
                rows.Add(row);
            }
        }
        return rows;
    }

    // ------------------------------------------------------------- actions

    void OnPrimary(object sender, RoutedEventArgs e)
    {
        if (!_done) return;
        if (_result?.Issue is GainIssue.None && !_advice) Flow.ShowAfterTake();
        else Flow.RetryTuning();
    }

    void OnSecondary(object sender, RoutedEventArgs e)
    {
        if (!_done)
        {
            Finish();
            return;
        }
        if (_advice)
        {
            KeepGoing();
            return;
        }
        Flow.Open("ms-settings:sound");
    }

#if DEBUG
    internal void Demo(TuneResult result, double morph, int shownFindings, bool done)
    {
        _result = result;
        MoveRing(Place.Mini, RingMode.Live, Icons.Sliders, Tone.Bright);
        Ring.Demo(RingMode.Live, 0.2);
        if (result.Issue != GainIssue.None)
        {
            ShowIssue(result.Issue);
            Ring.Demo(RingMode.Error, 0);
            return;
        }
        if (morph < 0)
        {
            ShowAdvice(Coach.For(new Measurements { SnrDb = 30, EchoMs = 700 }, removesEcho: true)!);
            return;
        }
        Curve.SetBands(result.Bands);
        Findings.ItemsSource = Pick(result.Findings).Select(ToRow).ToList();
        Findings.UpdateLayout();
        _rows = FindRows();
        Motion.Set(Curve, EqCurveView.MorphProperty, morph);
        for (int i = 0; i < _rows.Count; i++) Motion.Set(_rows[i], OpacityProperty, i < shownFindings ? 1 : 0);
        if (done)
        {
            Finish();
        }
        else
        {
            SetHeader($"Tuning for {ModeName}", "Measuring your voice and your room.");
            Primary.Content = "Tuning";
            Ui.SetIsLoading(Primary, true);
            Secondary.Content = "Skip";
            Secondary.Visibility = Visibility.Visible;
        }
    }
#endif
}
