using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MintMic.Audio;
using MintMic.Engine;
using MintMic.UI;
using RingMode = MintMic.UI.VoiceRing.RingMode;
using Tone = MintMic.MainWindow.GlyphTone;
using Place = MintMic.MainWindow.RingPlace;

namespace MintMic.Views;

/// <summary>
/// How to choose the virtual mic in Discord, OBS and Windows, next to a live check: it listens where those apps will
/// listen, and names the ones that already do.
/// </summary>
public partial class ConnectView : ScreenBase
{
    readonly DispatcherTimer _look = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
    MicListener? _listener;
    int _loud, _tick;
    bool _arrived, _shown, _opening, _asking;
    IReadOnlyList<string> _users = Array.Empty<string>();

    public ConnectView(Flow flow) : base(flow)
    {
        InitializeComponent();
        _look.Tick += (_, _) => Look();
        BodyText.Text = $"There it's called {Name}.";
        Apps.SelectedIndex = 0;
    }

    // Windows adds the device in brackets. The part before it is what tells it apart in a list.
    new string Name => (Flow.Core.Engine?.VirtualMic ?? Flow.Core.Driver.Find())?.Name.Split(" (")[0] ?? "CABLE Output";

    public override void OnShown()
    {
        _shown = true;
        Flow.Settings.SawConnect = true;
        Flow.Core.Save();
        MoveRing(Place.Compact, RingMode.Live, Icons.Mic, Tone.Bright);
        Ring.LevelSource = () => _listener is { IsHealthy: true } l ? l.Level01 : 0;
        _look.Start();
        Look();
    }

    public override void OnLeaving()
    {
        _shown = false;
        _look.Stop();
        Ring.LevelSource = null;
    }

    public override void OnWindowShown(bool shown)
    {
        _listener = null;
        if (shown) _look.Start();
        else _look.Stop();
    }

    async void Look()
    {
        if (_listener is not { IsHealthy: true } && !_opening)
        {
            _opening = true;
            _listener = await Flow.ListenerAsync();
            _opening = false;
            if (!_shown) return;
        }
        // Speech, not a click: loud for most of a second.
        if (_listener is { IsHealthy: true } l) _loud = l.LevelDb > -42 ? _loud + 1 : Math.Max(0, _loud - 1);
        _arrived |= _loud >= 3;
        if (_tick++ % 4 == 0 && !_asking && Flow.Core.Engine?.VirtualMic is { } to)
        {
            _asking = true;
            _users = await Task.Run(() => MicUsers.Of(to.RecordId));
            _asking = false;
            if (!_shown) return;
        }
        ShowCheck(Flow.Core.Engine?.State ?? EngineState.Off, _arrived, _users);
    }

    void ShowCheck(EngineState state, bool arrived, IReadOnlyList<string> users)
    {
        bool trouble = state is not (EngineState.Running or EngineState.Starting);
        CheckGlyph.Data = trouble ? Icons.Alert : arrived ? Icons.Check : Icons.Mic;
        CheckGlyph.Foreground = (Brush)FindResource(trouble ? "B.Warning" : arrived ? "B.Accent" : "B.TextSecondary");
        CheckText.Text = trouble ? EngineText.Problem(state, Flow.Mic?.Name).Text : arrived ? "Your sound arrives" : "Say something to check it arrives";
        string who = users.Count switch { 0 => "", 1 => users[0], _ => string.Join(", ", users.SkipLast(1)) + " and " + users[^1] };
        CheckHint.Visibility = trouble ? Visibility.Collapsed : Visibility.Visible;
        CheckHint.Text = users.Count > 0 ? $"{who} {(users.Count == 1 ? "is" : "are")} listening to it now"
            : arrived ? "No app is listening to it yet" : "MintMic listens where your apps will";
    }

    void OnApp(object sender, SelectionChangedEventArgs e)
    {
        string[] steps = Apps.SelectedIndex switch
        {
            0 => new[]
            {
                "Open User Settings, then Voice & Video.",
                $"Set Input Device to {Name}.",
                "Set Noise Suppression to None. MintMic already does that.",
            },
            1 => new[]
            {
                "Open Settings, then Audio.",
                $"Set Mic/Auxiliary Audio to {Name}.",
                "Remove any noise filters from the mic in OBS.",
            },
            _ => new[]
            {
                $"Make {Name} the default mic. Apps and games set to Default then use it.",
                "Keep Output on your headphones.",
            },
        };
        ShowDefault();
        Steps.ItemsSource = steps.Select((s, i) => new SetupStep(i + 1, s)).ToList();
    }

    void ShowDefault()
    {
        DefaultButton.Visibility = Apps.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        if (Apps.SelectedIndex != 2) return;
        bool done = Flow.Core.Defaults.IsDefaultMic;
        DefaultButton.IsEnabled = !done;
        DefaultButton.Content = done ? "It's your default mic" : "Make it my default mic";
    }

    void OnDefault(object sender, RoutedEventArgs e)
    {
        bool ok = Flow.Core.Defaults.UseVirtualMic();
        Flow.Core.Save();
        ShowDefault();
        // Windows said no: its own page always can.
        if (!ok) Flow.Open("ms-settings:sound");
    }

    void OnDone(object sender, RoutedEventArgs e) => Flow.ShowHome();

#if DEBUG
    internal void Demo(string state)
    {
        MoveRing(Place.Compact, RingMode.Live, Icons.Mic, Tone.Bright);
        Ring.Demo(RingMode.Live, 0.4);
        Apps.SelectedIndex = state switch { "obs" => 1, "windows" => 2, _ => 0 };
        ShowCheck(state == "trouble" ? EngineState.MicBlocked : EngineState.Running, state is "arrived" or "obs",
            state == "arrived" ? new[] { "Discord" } : Array.Empty<string>());
    }
#endif
}
