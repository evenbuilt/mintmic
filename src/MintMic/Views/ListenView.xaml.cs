using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using MintMic.Apo;
using MintMic.Audio;
using MintMic.Core;
using MintMic.UI;
using RingMode = MintMic.UI.VoiceRing.RingMode;
using Tone = MintMic.MainWindow.GlyphTone;
using Place = MintMic.MainWindow.RingPlace;

namespace MintMic.Views;

/// <summary>
/// Records one take: a few seconds of quiet for the background, then a line read aloud.
/// The "before" take runs with MintMic off for this mic; the "after" take runs through the new sound.
/// The ring follows the real input and an arc around it shows the time left.
/// </summary>
public partial class ListenView : ScreenBase
{
    enum Phase { Preparing, Quiet, Read, Finishing, Interrupted, Problem }
    enum Trouble { CantOpen, Unplugged, Busy, Blocked, CantWrite, Stalled }

    readonly bool _after;
    Phase _phase;
    Trouble _trouble;
    string? _troubleDetail;
    CancellationTokenSource? _run;
    MicListener? _listener;
    bool _shown;

    public ListenView(Flow flow, bool after) : base(flow)
    {
        InitializeComponent();
        _after = after;
        LineText.Text = Lines.For(flow.Mode, after);
    }

    // ---------------------------------------------------------------- looks

    void Show(Phase phase)
    {
        _phase = phase;
        string title, body;
        switch (phase)
        {
            case Phase.Preparing:
                MoveRing(Place.Hero, RingMode.Live, Icons.Mic, Tone.Bright);
                title = _after ? "Applying your new sound" : "Get ready";
                body = _after ? "One moment." : "First we'll listen to the room, then to you.";
                break;
            case Phase.Quiet:
                MoveRing(Place.Hero, RingMode.Live, Icons.Mic, Tone.Bright);
                title = "Stay quiet";
                body = "Listening to the background noise around you.";
                break;
            case Phase.Read:
                MoveRing(Place.Compact, RingMode.Live, Icons.Mic, Tone.Bright);
                title = _after ? "Now read this" : "Read this out loud";
                body = Flow.Mode switch
                {
                    Mode.Singing => "Sing it, any tune, as loud as you normally would.",
                    Mode.Rap => "Rap it, as loud as you normally would.",
                    _ => "Talk the way you normally would.",
                };
                break;
            case Phase.Finishing:
                title = "Got it";
                body = _after ? "Comparing the two takes." : "Working out your sound.";
                break;
            case Phase.Interrupted:
                MoveRing(Place.Hero, RingMode.Idle, Icons.Mic, Tone.Dim);
                title = "Recording stopped";
                body = "MintMic stops listening while it's hidden. Start over when you're ready.";
                break;
            default:
                MoveRing(Place.Hero, RingMode.Error, _trouble == Trouble.Blocked ? Icons.Lock : Icons.MicOff, Tone.Problem);
                (title, body) = TroubleText();
                break;
        }

        _ = Swap(Header, HeaderShift, () =>
        {
            TitleText.Text = title;
            BodyText.Text = body;
        });

        bool reading = phase is Phase.Read;
        if (reading) Motion.Rise(LineCard, LineShift, Motion.Fast);
        LineCard.Visibility = reading || phase == Phase.Finishing && LineCard.IsVisible ? Visibility.Visible : Visibility.Collapsed;
        if (phase == Phase.Finishing) Motion.To(LineCard, OpacityProperty, 0.4, Motion.Slow);

        Timer.Visibility = phase is Phase.Quiet or Phase.Read ? Visibility.Visible : Visibility.Collapsed;
        if (phase is not (Phase.Quiet or Phase.Read)) Ring.Progress = double.NaN;

        bool action = phase is Phase.Interrupted or Phase.Problem;
        Primary.Visibility = action ? Visibility.Visible : Visibility.Collapsed;
        Primary.Content = phase == Phase.Interrupted ? "Start over" : PrimaryForTrouble();
        Secondary.Content = phase == Phase.Problem && _trouble is not (Trouble.CantWrite or Trouble.Stalled) ? "Use a different mic" : "Cancel";
    }

    (string, string) TroubleText()
    {
        string name = Flow.Mic?.Name ?? "Your mic";
        return _trouble switch
        {
            Trouble.Unplugged => ("Your mic was unplugged", "Plug it back in, then try again."),
            Trouble.Busy => ("Your mic is busy", "Another app took it over. Close that app, then try again."),
            Trouble.Blocked => ("Windows is blocking your mic", "Turn on microphone access for desktop apps in Privacy settings, then try again."),
            Trouble.CantWrite => ("Can't apply your sound", _troubleDetail ?? "MintMic couldn't change the sound of your mic."),
            Trouble.Stalled => ("Your mic stopped sending sound", $"{name} went quiet in the middle of recording. Check its cable, then try again."),
            _ => ("Couldn't open your mic", $"Windows wouldn't let MintMic open {name}. Plug it in again, then try again."),
        };
    }

    string PrimaryForTrouble() => _trouble == Trouble.Blocked ? "Open privacy settings" : "Try again";

    // ------------------------------------------------------------ recording

    public override void OnShown()
    {
        _shown = true;
        _ = Run();
    }

    public override void OnLeaving()
    {
        _shown = false;
        StopRun();
        Ring.LevelSource = null;
        Ring.Progress = double.NaN;
    }

    public override async void OnWindowShown(bool shown)
    {
        if (shown || _phase is Phase.Interrupted or Phase.Problem) return;
        StopRun();
        Show(Phase.Interrupted);
        await Flow.DiscardAsync();
    }

    void StopRun()
    {
        _run?.Cancel();
        _run = null;
        if (_listener is not null) _listener.Faulted -= OnFaulted;
        _listener = null;
    }

    async Task Run()
    {
        StopRun();
        var cts = _run = new CancellationTokenSource();
        var ct = cts.Token;
        Show(Phase.Preparing);
        var prepared = Task.Delay(Motion.Enabled ? 900 : 0, ct);

        try
        {
            var l = _after ? Flow.Session?.Listener : await Flow.ListenerAsync();
            ct.ThrowIfCancellationRequested();
            if (_after && (l is null || Flow.OpenListener != l))
            {
                // The window was hidden since the first take, which closed the mic: both takes must match.
                Show(Phase.Interrupted);
                await Flow.DiscardAsync();
                return;
            }
            if (l is null || !l.IsHealthy)
            {
                Fail(l is null ? Trouble.CantOpen : TroubleFor(l.Fault));
                return;
            }
            _listener = l;
            l.Faulted += OnFaulted;
            Ring.LevelSource = () => l.Level01;

            var session = _after ? Flow.Session! : Flow.NewSession(l);
            if (_after) await session.ApplyCandidateAsync(ct);
            else await session.BeginBeforeAsync(ct);
            await prepared;
            if (_after) session.BeginAfter();

            Show(Phase.Quiet);
            await Record(l, _after ? TuningSession.AfterQuietSeconds : TuningSession.QuietSeconds, ct);
            if (_after) session.EndAfterQuiet();
            else session.EndBeforeQuiet();

            Show(Phase.Read);
            await Record(l, _after ? TuningSession.AfterReadSeconds : TuningSession.ReadSeconds, ct);

            Show(Phase.Finishing);
            l.Faulted -= OnFaulted;
            var finishing = Task.Delay(Motion.Enabled ? 500 : 0, ct);
            if (_after) await Task.Run(session.EndAfterSpeech, ct);
            else session.EndBeforeSpeech();
            await finishing;
            if (!_shown || ct.IsCancellationRequested) return;

            if (_after) Flow.ShowReveal();
            else Flow.ShowTune();
        }
        catch (OperationCanceledException)
        {
            // Cancelled, hidden or faulted: whoever cancelled has already moved on.
        }
        catch (ApoWriteException ex)
        {
            _troubleDetail = ex.Message;
            Fail(Trouble.CantWrite);
        }
        catch (TimeoutException)
        {
            Fail(Trouble.Stalled);
        }
    }

    /// <summary>Waits until the take holds this many seconds of real audio, moving the arc and timer as it goes.</summary>
    async Task Record(MicListener l, double seconds, CancellationToken ct)
    {
        var wall = Stopwatch.StartNew();
        Ring.Progress = 0;
        while (true)
        {
            double got = l.SecondsSinceCut;
            Ring.Progress = got / seconds;
            Timer.Text = $"{Math.Max(0, Math.Ceiling(seconds - got)):0} s";
            if (got >= seconds) break;
            if (wall.Elapsed.TotalSeconds > seconds + 3) throw new TimeoutException();
            await Task.Delay(40, ct);
        }
        Ring.Progress = 1;
    }

    void OnFaulted(MicListener l) => Dispatcher.BeginInvoke(() =>
    {
        if (l != _listener || _phase is Phase.Problem or Phase.Interrupted) return;
        StopRun();
        Fail(TroubleFor(l.Fault));
    });

    static Trouble TroubleFor(MicFault fault) => fault switch
    {
        MicFault.Busy => Trouble.Busy,
        MicFault.Blocked => Trouble.Blocked,
        MicFault.Unplugged => Trouble.Unplugged,
        _ => Trouble.CantOpen,
    };

    async void Fail(Trouble trouble)
    {
        _trouble = trouble;
        Ring.LevelSource = null;
        Show(Phase.Problem);
        Flow.ReleaseListener();
        await Flow.DiscardAsync();
    }

    // ------------------------------------------------------------ actions

    void OnPrimary(object sender, RoutedEventArgs e)
    {
        if (_phase == Phase.Problem && _trouble == Trouble.Blocked)
        {
            Flow.Open("ms-settings:privacy-microphone");
            return;
        }
        // Any retry is a fresh run from the "before" take.
        if (_after) Flow.RetryTuning();
        else _ = Run();
    }

    void OnSecondary(object sender, RoutedEventArgs e)
    {
        StopRun();
        if (_phase == Phase.Problem && Secondary.Content is "Use a different mic")
        {
            _ = Flow.DiscardAsync();
            Flow.ShowDetect();
            return;
        }
        Flow.CancelTuning();
    }

#if DEBUG
    internal void Demo(string state)
    {
        _shown = false;
        switch (state)
        {
            case "quiet":
                Show(Phase.Quiet);
                Timer.Text = "2 s";
                Ring.Demo(RingMode.Live, 0.08);
                Ring.DemoProgress(0.45);
                break;
            case "read":
                Show(Phase.Read);
                Timer.Text = "7 s";
                Ring.Demo(RingMode.Live, 0.62);
                Ring.DemoProgress(0.3);
                break;
            case "unplugged":
                _trouble = Trouble.Unplugged;
                Show(Phase.Problem);
                Ring.Demo(RingMode.Error, 0);
                Ring.DemoProgress(double.NaN);
                break;
            case "interrupted":
                Show(Phase.Interrupted);
                Ring.Demo(RingMode.Idle, 0);
                Ring.DemoProgress(double.NaN);
                break;
        }
        Motion.Set(LineCard, OpacityProperty, 1);
    }
#endif
}

/// <summary>Lines to read. Each mode gets words that sound like how the mic will be used.</summary>
static class Lines
{
    public static string For(Mode mode, bool after) => (mode, after) switch
    {
        (Mode.Gaming, false) => "Enemy on the left, behind the blue truck. Stick together, grab the flag, and push on my call.",
        (Mode.Gaming, true) => "Nice shot! Watch the bridge, they'll rotate soon. Reload, heal up, and meet me by the tower.",
        (Mode.Streaming, false) => "Hey chat, welcome back! Today we're trying something fresh, so get comfy and tell me where you're watching from.",
        (Mode.Streaming, true) => "Thanks so much for the follow. Drop your questions in chat and I'll answer a few before the next match.",
        (Mode.YouTube, false) => "In this video I'll show you three simple fixes that make a big difference, so stick around until the end.",
        (Mode.YouTube, true) => "If this helped, you know what to do. Leave a comment with your setup and I'll see you in the next one.",
        (Mode.Singing, false) => "Lights are low and the night is long, carry me home on a quiet song, hold every word till the morning's gone.",
        (Mode.Singing, true) => "Rain on the window, slow and low, sing me the only tune I know, follow the river and let it go.",
        (Mode.Rap, false) => "Step to the mic with a pocket full of rhymes, quick on the kick and I'm keeping all the time, back to the track, put it all on the line.",
        (Mode.Rap, true) => "Count to the beat, I got rhythm in the room, sharp on the snare and I'm heavy on the boom, stop, drop, run it from the top, resume.",
        (Mode.Podcast, false) => "Welcome to the show. This week we're talking about the small habits that shape our days, and why they matter.",
        _ => "That's all for this episode. Thanks for listening, and share it with a friend who'd enjoy it too.",
    };
}
