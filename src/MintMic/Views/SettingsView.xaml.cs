using System.Windows;
using MintMic.Apo;
using MintMic.Core;
using MintMic.Engine;
using MintMic.UI;

namespace MintMic.Views;

/// <summary>Shortcut, startup, Equalizer APO status, credits, and the way out.</summary>
public partial class SettingsView : ScreenBase, IPage
{
    const string PluginUrl = "https://github.com/werman/noise-suppression-for-voice", LibraryUrl = "https://github.com/jneem/nnnoiseless";

    bool _filling;

    public SettingsView(Flow flow) : base(flow)
    {
        InitializeComponent();
        MuteKey.Connect(flow.Core, () => Flow.Settings.MuteHotkey, Flow.Core.SetMuteHotkey, HotkeyHint);
        VersionText.Text = "Version " + (typeof(App).Assembly.GetName().Version?.ToString(3) ?? "");
    }

    public Page Page => Page.Settings;

    public override void OnShown() => Fill();

    public override void OnLeaving() => MuteKey.Cancel();

    void Fill()
    {
        _filling = true;
        ThemePick.SelectedIndex = (int)Flow.Settings.Theme;
        _filling = false;
        MuteKey.Show();
        Startup.IsChecked = Flow.Settings.StartWithWindows && StartupEntry.IsSet();

        var driver = Flow.Core.Driver;
        DriverName.Text = $"{driver.Name} by {driver.Maker}";
        ShowEngine();
        bool old = Flow.Core.HasOldLines;
        bool apo = Flow.Core.Engine is null ? Flow.Core.Install is not null && Flow.Settings.Mics.Values.Any(m => m.IsTuned) : old;
        ApoRow.Visibility = ApoRule.Visibility = apo ? Visibility.Visible : Visibility.Collapsed;
        if (Flow.Core.Engine is not null) NoiseHint.Text = "Through nnnoiseless, BSD";
        if (old)
        {
            ApoButtonText.Text = "Remove";
            ApoHint.Text = "MintMic's old line is still in there";
            return;
        }

        var install = Flow.Core.Install;
        ApoButtonText.Text = install?.DeviceToolName ?? "Download";
        if (install is null) ApoHint.Text = "Not installed";
        else if (Flow.Mic is { } mic)
            ApoHint.Text = ApoInfo.StateFor(mic.Id, install) == ApoDeviceState.OnDevice
                ? $"On for {mic.Name}"
                : $"Not on {mic.Name}";
        else ApoHint.Text = install.Version is { } v ? $"Version {v}" : "Installed";
    }

    void ShowEngine()
    {
        var engine = Flow.Core.Engine;
        VirtualHint.Text = engine is null ? "Lets MintMic work without Equalizer APO"
            : engine.State == EngineState.Running ? engine.VirtualMic?.Name
            : EngineText.Problem(engine.State, Flow.Settings.Current?.Name).Text is { Length: > 0 } text ? text : "Ready when a mic is tuned";
        if (engine is null && Flow.Core.Install is null) VirtualHint.Text = "Not set up yet";
        VirtualButton.Content = engine?.VirtualMic is null ? "Set it up" : "Use it in your apps";
    }

    void OnVirtual(object sender, RoutedEventArgs e) => Flow.ShowVirtualMic();

    void OnDriver(object sender, RoutedEventArgs e) => Flow.Open(Flow.Core.Driver.Website);

    // ------------------------------------------------------------- rows

    void OnTheme(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        // Afterwards: this page is replaced, and the click that got here isn't finished with it yet.
        if (!_filling && ThemePick.SelectedIndex >= 0) Dispatcher.BeginInvoke(() => Flow.SetTheme((Theme)ThemePick.SelectedIndex));
    }

    /// <summary>The page is new after a change of theme; whoever used the keyboard is still where they were.</summary>
    internal void FocusTheme()
    {
        UpdateLayout();
        (ThemePick.ItemContainerGenerator.ContainerFromIndex(ThemePick.SelectedIndex) as UIElement)?.Focus();
    }

    void OnStartup(object sender, RoutedEventArgs e)
    {
        bool on = Startup.IsChecked == true;
        if (Flow.Core.SetStartWithWindows(on))
        {
            StartupHint.ClearValue(System.Windows.Controls.TextBlock.ForegroundProperty);
            StartupHint.Text = "Opens quietly in the tray";
            return;
        }
        Startup.IsChecked = !on;
        StartupHint.Text = "Windows didn't allow the change";
        StartupHint.Foreground = (System.Windows.Media.Brush)FindResource("B.Danger");
    }

    void OnApo(object sender, RoutedEventArgs e)
    {
        if (Flow.Core.HasOldLines)
        {
            if (Flow.Core.RemoveOldLines() is { } why) ApoHint.Text = why;
            else Fill();
        }
        else if (Flow.Core.Install is { } install) Flow.Open(install.DeviceToolExe);
    }

    void OnSource(object sender, RoutedEventArgs e) => Flow.Open(Flow.Core.Engine is null ? PluginUrl : LibraryUrl);

    // ------------------------------------------------------------- remove

    async void OnRemove(object sender, RoutedEventArgs e)
    {
        if (!NoticeWindow.Ask(Shell, "Remove everything?",
                Flow.Core.Engine is null || Flow.Core.HasOldLines
                    ? "This puts Equalizer APO's config back the way it was and deletes your tunings, profiles and settings."
                    : $"This stops the sound engine and deletes your tunings, profiles and settings. {Flow.Core.Driver.Name} stays; you can uninstall it in Windows.",
                "Remove", "Cancel", problem: true)) return;
        Remove.IsEnabled = false;
        try
        {
            var result = await Task.Run(Flow.Core.RemoveEverything);
            Flow.Core.Hotkeys?.Set(null);
            Shell.Navigate(new RemovedView(Flow, result));
        }
        catch (ApoWriteException ex)
        {
            Remove.IsEnabled = true;
            RemoveHint.Text = ex.Message;
            RemoveHint.Foreground = (System.Windows.Media.Brush)FindResource("B.Danger");
        }
    }

#if DEBUG
    internal void Demo(string state)
    {
        Fill();
        switch (state)
        {
            case "engine":
                VirtualHint.Text = "CABLE Output (VB-Audio Virtual Cable)";
                VirtualButton.Content = "Use it in your apps";
                NoiseHint.Text = "Through nnnoiseless, BSD";
                ApoRow.Visibility = ApoRule.Visibility = Visibility.Collapsed;
                break;
            case "capturing":
                MuteKey.Demo();
                break;
        }
    }
#endif
}
