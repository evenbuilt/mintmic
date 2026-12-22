using System.Windows;
using System.Windows.Media;
using MintMic.Core;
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
        var cards = Enum.GetValues<Mode>()
            .Select(m => new ModeCard(m, ModeText.Long(m), ModeText.Blurb(m), Icons.For(m))).ToList();
        Modes.ItemsSource = cards;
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

    Mode Selected => (Modes.SelectedItem as ModeCard)?.Mode ?? Mode.Gaming;

    void UpdateBody()
    {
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

    void OnContinue(object sender, RoutedEventArgs e) => Flow.BeginTuning(Selected);

    void OnBack(object sender, RoutedEventArgs e) => Flow.ShowHome();

#if DEBUG
    internal void Demo(Mode mode)
    {
        Modes.SelectedItem = ((IEnumerable<ModeCard>)Modes.ItemsSource).First(c => c.Mode == mode);
        MoveRing(Place.Compact, RingMode.Live, Icons.For(mode), Tone.Bright);
        Ring.Demo(RingMode.Live, 0.35);
    }
#endif
}
