using System.Windows;
using System.Windows.Media;
using MintMic.Engine;
using MintMic.UI;
using RingMode = MintMic.UI.VoiceRing.RingMode;
using Tone = MintMic.MainWindow.GlyphTone;
using Place = MintMic.MainWindow.RingPlace;

namespace MintMic.Views;

public sealed record SetupStep(int Number, string Text);

/// <summary>
/// First-run setup: gets the virtual mic in place that apps will listen to, with the exact clicks needed.
/// For a mic that still runs through Equalizer APO it checks that really works.
/// </summary>
public partial class SetupView : ScreenBase
{
    sealed record Look(
        string Title,
        string Body,
        string Primary,
        string? Secondary = null,
        string[]? Steps = null,
        bool Loading = false,
        RingMode Ring = RingMode.Idle,
        Geometry? Glyph = null,
        Tone Tone = Tone.Dim);

    SetupState _state;
    CancellationTokenSource? _probe;
    bool _shown, _waitingForReturn, _gotIt;

    readonly bool _toApps;

    /// <param name="toApps">Opened for the virtual mic alone: nothing else gets checked, and it goes on to the apps, not to tuning.</param>
    public SetupView(Flow flow, SetupState state, bool toApps = false) : base(flow)
    {
        _toApps = toApps;
        InitializeComponent();
        _state = state;
    }

    IVirtualMicDriver Driver => Flow.Core.Driver;

    const string InstalledText = "I've installed it";
    string GetText => $"Get {Driver.Name}";
    string? CancelText => Flow.CanGoHome ? "Not now" : null;

    string MicName => Flow.Mic?.Name ?? "your mic";

    Look LookFor(SetupState state) => state switch
    {
        SetupState.NeedsVirtualMic => new("Get the virtual mic",
            $"MintMic plays your finished sound into a virtual mic, and your apps listen there. It uses {Driver.Name} by {Driver.Maker}, which is donationware: free to use, and you can pay what you like.",
            _gotIt ? InstalledText : GetText, CancelText ?? (_gotIt ? GetText : InstalledText), Driver.Steps.ToArray(), Glyph: Icons.Mic),
        SetupState.FoundVirtualMic => new($"Use {Driver.Name}?",
            $"{Driver.Name} by {Driver.Maker} is on this PC. MintMic plays your finished sound into it, and your apps listen there. If you use it for something else, both would mix.",
            "Use it", CancelText, Glyph: Icons.Mic),
        _ => new("Checking Equalizer APO",
            $"Making sure it's working on {MicName}. This takes a few seconds.",
            "Checking", Loading: true, Ring: RingMode.Scanning, Glyph: Icons.Sliders),
    };

    void Apply(SetupState state, bool first = false)
    {
        _state = state;
        var look = LookFor(state);
        MoveRing(Place.Compact, look.Ring, look.Glyph ?? Icons.Sliders, look.Tone);

        _ = Swap(Header, HeaderShift, () =>
        {
            TitleText.Text = look.Title;
            BodyText.Text = look.Body.Replace("VB-", "VB\u2011"); // keeps the name on one line
        }, instant: first && !Motion.Enabled);

        Steps.ItemsSource = look.Steps?.Select((s, i) => new SetupStep(i + 1, s)).ToList();
        Steps.Visibility = look.Steps is null ? Visibility.Collapsed : Visibility.Visible;
        if (look.Steps is not null) Motion.Rise(Steps, StepsShift, Motion.Fast);

        Primary.Content = look.Primary;
        Ui.SetIsLoading(Primary, look.Loading);
        Secondary.Content = look.Secondary;
        Secondary.Visibility = look.Secondary is null ? Visibility.Collapsed : Visibility.Visible;
    }

    public override void OnShown()
    {
        _shown = true;
        Apply(_state, first: true);
        if (_state == SetupState.Checking) _ = RunProbe();
        // Its driver may take the place of the headphones. Know what was there before.
        if (_state == SetupState.NeedsVirtualMic && Flow.Core.Defaults.Remember()) Flow.Core.Save();
        Application.Current.Activated += OnAppActivated;
    }

    public override void OnLeaving()
    {
        _shown = false;
        _probe?.Cancel();
        Application.Current.Activated -= OnAppActivated;
    }

    public override void OnWindowShown(bool shown)
    {
        if (!shown) _probe?.Cancel();
        else Recheck();
    }

    // Coming back from the installer, Device Selector or Settings: check again without a click.
    void OnAppActivated(object? sender, EventArgs e)
    {
        if (!_waitingForReturn) return;
        _waitingForReturn = false;
        Recheck();
    }

    void Recheck()
    {
        if (!_shown || _state == SetupState.Checking) return;
        var next = !_toApps ? Flow.QuickCheck()
            : Driver.Find() is null ? SetupState.NeedsVirtualMic
            : Flow.Core.Engine is null ? SetupState.FoundVirtualMic : Flow.QuickCheck();
        if (next == SetupState.Ready)
        {
            if (_toApps) Flow.ShowConnect();
            else Flow.ShowChoose();
            return;
        }
        if (next == SetupState.Checking)
        {
            Apply(SetupState.Checking);
            _ = RunProbe();
            return;
        }
        // It was missing a moment ago, so it was installed for this.
        if (next == SetupState.FoundVirtualMic && _state == SetupState.NeedsVirtualMic)
        {
            UseIt();
            return;
        }
        // Nothing changed: shake nothing, just keep the steps in view.
        if (next != _state) Apply(next);
        else Motion.Rise(Steps, StepsShift, null, 4);
    }

    void UseIt()
    {
        if (Flow.UseEngine() is not { } problem) return;
        BodyText.Text = problem;
    }

    async Task RunProbe()
    {
        _probe?.Cancel();
        var cts = _probe = new CancellationTokenSource();
        var minimum = Task.Delay(Motion.Enabled ? 1200 : 0);
        Ring.LevelSource = () => Flow.OpenListener?.Level01 ?? 0;
        SetupState result;
        try
        {
            result = await Flow.ProbeAsync(cts.Token);
            await minimum;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            Ring.LevelSource = null;
        }
        if (cts.IsCancellationRequested || !_shown) return;
        if (result == SetupState.Ready) Flow.ShowChoose();
        else Apply(result);
    }

    void OnPrimary(object sender, RoutedEventArgs e)
    {
        switch (_state)
        {
            case SetupState.NeedsVirtualMic when !_gotIt:
                Get();
                break;
            case SetupState.FoundVirtualMic:
                UseIt();
                break;
            default:
                Recheck();
                break;
        }
    }

    void OnSecondary(object sender, RoutedEventArgs e)
    {
        if (CancelText is not null) Flow.ShowHome();
        else if (_gotIt) Get();
        else Recheck();
    }

    void Get()
    {
        _waitingForReturn = _gotIt = true;
        Flow.Open(Driver.DownloadUrl);
        // The next thing to press is the other one.
        Primary.Content = InstalledText;
        if (CancelText is null) Secondary.Content = GetText;
    }

#if DEBUG
    internal void Demo(SetupState state)
    {
        _shown = false;
        Apply(state, first: true);
        if (state == SetupState.Checking) Ring.Demo(RingMode.Scanning, 0.1, 0.3, 0.9);
        else Ring.Demo(RingMode.Idle, 0);
    }
#endif
}
