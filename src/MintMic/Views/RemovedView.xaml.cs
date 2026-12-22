using System.Windows;
using MintMic.Apo;
using MintMic.UI;
using RingMode = MintMic.UI.VoiceRing.RingMode;
using Tone = MintMic.MainWindow.GlyphTone;
using Place = MintMic.MainWindow.RingPlace;

namespace MintMic.Views;

/// <summary>The end of "Remove everything". Not a page: there is nothing left for the sidebar to show.</summary>
public partial class RemovedView : ScreenBase
{
    public RemovedView(Flow flow, RemoveResult result) : base(flow)
    {
        InitializeComponent();
        BodyText.Text = !result.TouchedApo ? "MintMic's sound engine is stopped, and its settings are gone. Pick your real mic again in your apps."
            : result.Restored
            ? "Equalizer APO's config is back the way it was, and MintMic's settings are gone."
            : "MintMic's lines and files are gone from Equalizer APO's config, and its settings are deleted.";
        if (result.LeftBehind.Count > 0)
            SetText(LeftBehind, "Still in use, delete these after a restart:\n" + string.Join("\n", result.LeftBehind));
    }

    public override void OnShown()
    {
        MoveRing(Place.Compact, RingMode.Idle, Icons.Check, Tone.Bright);
        Ring.LevelSource = null;
    }

    void OnStartOver(object sender, RoutedEventArgs e) => Flow.ShowDetect();

    void OnQuit(object sender, RoutedEventArgs e) => Application.Current.Shutdown();

#if DEBUG
    internal void Demo()
    {
        MoveRing(Place.Compact, RingMode.Idle, Icons.Check, Tone.Bright);
        Ring.Demo(RingMode.Idle, 0);
    }
#endif
}
