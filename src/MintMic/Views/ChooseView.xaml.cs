using System.Windows;
using System.Windows.Media;
using MintMic.Core;
using MintMic.Engine;
using MintMic.UI;
using RingMode = MintMic.UI.VoiceRing.RingMode;
using Tone = MintMic.MainWindow.GlyphTone;
using Place = MintMic.MainWindow.RingPlace;

namespace MintMic.Views;

public sealed record ModeCard(Mode Mode, string Title, string Blurb, Geometry Icon);

/// <summary>Step 2. Pick what the mic is for. Each card is a different target sound.</summary>
public partial class ChooseView : ScreenBase
{
    public ChooseView(Flow flow) : base(flow)
    {
        InitializeComponent();
        var cards = flow.Settings.Extras.Modes(flow.Mode)
            .Select(m => new ModeCard(m, ModeText.Long(m), ModeText.Blurb(m), Icons.For(m))).ToList();
        Modes.ItemsSource = cards;
        // Two rows, however many there are.
        Modes.Tag = (cards.Count + 1) / 2;
        Modes.SelectedItem = cards.First(c => c.Mode == flow.Mode);
        Modes.SelectionChanged += (_, _) => UpdateBody();
        Modes.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is FrameworkElement { DataContext: ModeCard }) OnContinue(this, e);
        };

        bool back = flow.CanGoHome;
        Back.Visibility = back ? Visibility.Visible : Visibility.Collapsed;
        Footnote.Visibility = back ? Visibility.Collapsed : Visibility.Visible;
        UpdateBody();
    }

    public override bool IsWide => true;

    bool DemoStudio { get; set; }

    Mode Selected => (Modes.SelectedItem as ModeCard)?.Mode ?? Mode.Gaming;

    void UpdateBody()
    {
        bool gaming = Selected == Mode.Gaming;
        // Hidden, not collapsed: the page stays still while someone tries the modes.
        Light.Visibility = gaming ? Visibility.Visible : Visibility.Hidden;
        More.Visibility = gaming ? Visibility.Hidden : Visibility.Visible;
        // Singing runs without noise removal, and Equalizer APO can't run the studio one.
        bool studio = (EngineProcess.HasStudio && (Flow.Core.Engine is not null || Flow.Core.Install is null) || DemoStudio) && Selected != Mode.Singing;
        StudioRow.Visibility = studio ? Visibility.Visible : Visibility.Collapsed;
        More.Columns = studio ? 2 : 1;
        Studio.IsChecked = Flow.Settings.Extras.StudioNoise;
        Echo.IsChecked = Flow.Settings.Extras.EchoReduction;
        BodyText.Text = Flow.Mic is { } mic ? $"We'll tune {mic.Name} for it." : "We'll tune your mic for it.";
        if (Shell.Screen == this && Modes.SelectedItem is ModeCard c) Shell.SetRing(Place.Compact, RingMode.Live, c.Icon, Tone.Bright);
    }

    public override async void OnShown()
    {
        MoveRing(Place.Compact, RingMode.Live, Icons.For(Selected), Tone.Bright);
        Modes.Focus();
        if (Modes.ItemContainerGenerator.ContainerFromItem(Modes.SelectedItem) is UIElement c) c.Focus();
        var l = await Flow.ListenerAsync();
        if (l is not null && Shell.Screen == this) Ring.LevelSource = () => l.Level01;
    }

    public override void OnLeaving() => Ring.LevelSource = null;

    public override async void OnWindowShown(bool shown)
    {
        if (!shown) return;
        var l = await Flow.ListenerAsync();
        if (l is not null && Shell.Screen == this) Ring.LevelSource = () => l.Level01;
    }

    void OnExtra(object sender, RoutedEventArgs e) => Flow.Core.SetExtras(Flow.Settings.Extras with
    {
        StudioNoise = StudioRow.Visibility == Visibility.Visible ? Studio.IsChecked == true : Flow.Settings.Extras.StudioNoise,
        EchoReduction = Echo.IsChecked == true,
    });

    void OnContinue(object sender, RoutedEventArgs e) => Flow.BeginTuning(Selected);

    void OnBack(object sender, RoutedEventArgs e) => Flow.ShowHome();

#if DEBUG
    internal void Demo(Mode mode, bool studio = false)
    {
        DemoStudio = studio;
        Modes.SelectedItem = ((IEnumerable<ModeCard>)Modes.ItemsSource).First(c => c.Mode == mode);
        MoveRing(Place.Compact, RingMode.Live, Icons.For(mode), Tone.Bright);
        Ring.Demo(RingMode.Live, 0.35);
    }
#endif
}
