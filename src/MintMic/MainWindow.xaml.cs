using System.Windows;
using System.Windows.Media;
using MintMic.Native;
using MintMic.UI;
using MintMic.Views;

namespace MintMic;

public partial class MainWindow : Window
{
    /// <summary>True while the window is on screen (not minimized or hidden).</summary>
    public bool IsShown { get; private set; }

    /// <summary>Raised when the window appears or disappears. Capture and animation stop while hidden.</summary>
    public event Action<bool>? ShownChanged;

    // Glyph size inside the mini ring badge, relative to the full-size glyph.
    const double MiniGlyph = 20.0 / 28.0;

    public MainWindow()
    {
        InitializeComponent();
        double heroY = Motion.Token("Ring.HeroY"), box = Motion.Token("Ring.Box");
        RingRig.Margin = new Thickness(0, heroY - box / 2, 0, 0);

        Nav.ItemsSource = NavItem.Top;
        NavEnd.ItemsSource = NavItem.Bottom;
        // A window taller than the screen would hide its own controls.
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);

        SourceInitialized += (_, _) => Dwm.Style(this);
        StateChanged += (_, _) => UpdateFrame();
        StageArea.SizeChanged += (_, _) => ScaleSteps();
        IsVisibleChanged += (_, _) => UpdateShown();
        StateChanged += (_, _) => UpdateShown();
    }

    /// <summary>Opens the way it was left, if that still fits the screen.</summary>
    internal void Restore(Core.AppSettings s)
    {
        if (s.WindowWidth is { } w && s.WindowHeight is { } h && double.IsFinite(w) && double.IsFinite(h))
        {
            var area = SystemParameters.WorkArea;
            Width = Math.Clamp(w, MinWidth, Math.Max(MinWidth, area.Width));
            Height = Math.Clamp(h, MinHeight, Math.Max(MinHeight, area.Height));
        }
        if (s.WindowMaximized) WindowState = WindowState.Maximized;
    }

    internal void Remember(Core.AppSettings s)
    {
        var size = RestoreBounds;
        if (size.IsEmpty) return;
        (s.WindowWidth, s.WindowHeight) = (Math.Round(size.Width), Math.Round(size.Height));
        s.WindowMaximized = WindowState == WindowState.Maximized;
    }

    public VoiceRing RingView => Ring;

    /// <summary>The theme changed. What the window draws itself follows on its own; these two don't.</summary>
    internal void Restyle()
    {
        Dwm.Style(this);
        Ring.Restyle();
    }

    /// <summary>The screen currently shown.</summary>
    public FrameworkElement? Screen => ScreenHost.Content as FrameworkElement;

    int _navVersion;
    bool _syncingNav;

    /// <summary>Someone picked a page in the sidebar.</summary>
    public event Action<Page>? PageChosen;

    /// <summary>Set-up steps get one narrow column with the ring; pages get the whole window and the sidebar.</summary>
    void Fit(FrameworkElement screen)
    {
        var page = (screen as IPage)?.Page;
        Stage.MaxWidth = page is null ? Motion.Token(screen is Views.ScreenBase { IsWide: true } ? "Step.WideWidth" : "Step.Width") : double.PositiveInfinity;
        Stage.MaxHeight = page is null ? Motion.Token("Step.Height") : double.PositiveInfinity;
        ScaleSteps();
        RingRig.Visibility = page is null ? Visibility.Visible : Visibility.Collapsed;
        Sidebar.Visibility = page is null ? Visibility.Collapsed : Visibility.Visible;
        if (page is { } p) SelectNav(p);
    }

    /// <summary>Set-up steps are laid out for one height. In a shorter window they shrink a little instead of losing their end.</summary>
    void ScaleSteps()
    {
        double room = StageArea.ActualHeight, needs = Motion.Token("Step.Height");
        bool step = !double.IsInfinity(Stage.MaxHeight) && room > 0 && room < needs;
        Stage.LayoutTransform = step ? new ScaleTransform(room / needs, room / needs) : Transform.Identity;
    }

    /// <summary>Marks a page in the sidebar without going there.</summary>
    void SelectNav(Page page)
    {
        _syncingNav = true;
        Nav.SelectedItem = Nav.Items.Cast<NavItem>().FirstOrDefault(i => i.Page == page);
        NavEnd.SelectedItem = NavEnd.Items.Cast<NavItem>().FirstOrDefault(i => i.Page == page);
        _syncingNav = false;
    }

    void OnNav(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_syncingNav || ((System.Windows.Controls.ListBox)sender).SelectedItem is not NavItem item) return;
        SelectNav(item.Page);
        PageChosen?.Invoke(item.Page);
    }

    /// <summary>
    /// Swaps screens: the old one fades out quickly, the new one fades in and settles
    /// upward. The ring is not part of the screen, so it carries across and moves on its own.
    /// </summary>
    public async void Navigate(FrameworkElement next)
    {
        int v = ++_navVersion;
        var old = Screen;
        if (old is IScreen leaving) leaving.OnLeaving();

        if (old is not null && Motion.Enabled)
        {
            ScreenHost.IsHitTestVisible = false;
            Motion.To(ScreenHost, OpacityProperty, 0, Motion.Fast);
            Motion.To(ScreenShift, TranslateTransform.YProperty, -Motion.Token("Screen.Slide") / 2, Motion.Fast);
            await Task.Delay(Motion.Fast);
            if (v != _navVersion) return;
        }

        ScreenHost.Content = next;
        Fit(next);
        ScreenHost.IsHitTestVisible = true;
        Motion.Set(ScreenShift, TranslateTransform.YProperty, Motion.Token("Screen.Slide"));
        Motion.Set(ScreenHost, OpacityProperty, 0);
        Motion.To(ScreenHost, OpacityProperty, 1, Motion.Screen, Motion.Emphasized);
        Motion.To(ScreenShift, TranslateTransform.YProperty, 0, Motion.Screen, Motion.Emphasized);
        if (next is IScreen arriving) arriving.OnShown();
    }

    /// <summary>Puts a screen in place with no transition (startup, snapshots).</summary>
    public void Show(FrameworkElement screen)
    {
        // A page still on its way in must not replace this one.
        _navVersion++;
        ScreenHost.IsHitTestVisible = true;
        if (Screen is IScreen leaving) leaving.OnLeaving();
        ScreenHost.Content = screen;
        Fit(screen);
        Motion.Set(ScreenShift, TranslateTransform.YProperty, 0);
        Motion.Set(ScreenHost, OpacityProperty, 1);
        if (screen is IScreen arriving) arriving.OnShown();
    }

#if DEBUG
    /// <summary>Puts a screen in place without starting it (no capture, no playback), for snapshots.</summary>
    internal void StageScreen(FrameworkElement screen)
    {
        ScreenHost.Content = screen;
        Fit(screen);
        Motion.Set(ScreenShift, TranslateTransform.YProperty, 0);
        Motion.Set(ScreenHost, OpacityProperty, 1);
        screen.UpdateLayout();
    }
#endif

    void UpdateShown()
    {
        bool shown = IsVisible && WindowState != WindowState.Minimized;
        if (shown == IsShown) return;
        IsShown = shown;
        FrameClock.Paused = !shown;
        ShownChanged?.Invoke(shown);
    }

    public enum GlyphTone { Dim, Bright, Problem }

    /// <summary>Where the ring sits: big in the middle, smaller above content, or a small badge.</summary>
    public enum RingPlace { Hero, Compact, Mini }

    public static double SpaceFor(RingPlace place) => Motion.Token(place switch
    {
        RingPlace.Compact => "Ring.CompactSpace",
        RingPlace.Mini => "Ring.MiniSpace",
        _ => "Ring.HeroSpace",
    });

    public void SetRing(bool compact, VoiceRing.RingMode mode, Geometry glyph, GlyphTone tone) =>
        SetRing(compact ? RingPlace.Compact : RingPlace.Hero, mode, glyph, tone);

    /// <summary>Moves the ring to its spot for this screen and sets what it shows.</summary>
    public void SetRing(RingPlace place, VoiceRing.RingMode mode, Geometry glyph, GlyphTone tone)
    {
        double heroY = Motion.Token("Ring.HeroY");
        double y = place switch
        {
            RingPlace.Compact => Motion.Token("Ring.CompactY") - heroY,
            RingPlace.Mini => Motion.Token("Ring.MiniY") - heroY,
            _ => 0,
        };
        double s = place switch
        {
            RingPlace.Compact => Motion.Token("Ring.CompactScale"),
            RingPlace.Mini => Motion.Token("Ring.MiniScale"),
            _ => 1,
        };
        Motion.To(RingGlyphScale, ScaleTransform.ScaleXProperty, place == RingPlace.Mini ? MiniGlyph / s : 1, Motion.Screen, Motion.Emphasized);
        Motion.To(RingGlyphScale, ScaleTransform.ScaleYProperty, place == RingPlace.Mini ? MiniGlyph / s : 1, Motion.Screen, Motion.Emphasized);
        Motion.To(RingShift, System.Windows.Media.TranslateTransform.YProperty, y, Motion.Screen, Motion.Emphasized);
        Motion.To(RingScale, ScaleTransform.ScaleXProperty, s, Motion.Screen, Motion.Emphasized);
        Motion.To(RingScale, ScaleTransform.ScaleYProperty, s, Motion.Screen, Motion.Emphasized);

        Ring.Mode = mode;

        string brush = tone switch { GlyphTone.Bright => "B.Text", GlyphTone.Problem => "B.Danger", _ => "B.TextSecondary" };
        if (!ReferenceEquals(RingGlyph.Data, glyph))
        {
            _ = SwapGlyph(glyph, brush);
        }
        else
        {
            RingGlyph.SetResourceReference(IconView.ForegroundProperty, brush);
        }
    }

    int _glyphVersion;

    async Task SwapGlyph(Geometry glyph, string brush)
    {
        int v = ++_glyphVersion;
        if (Motion.Enabled)
        {
            Motion.To(RingGlyph, OpacityProperty, 0, Motion.Fast);
            await Task.Delay(Motion.Fast);
            if (v != _glyphVersion) return;
        }
        RingGlyph.Data = glyph;
        RingGlyph.SetResourceReference(IconView.ForegroundProperty, brush);
        Motion.To(RingGlyph, OpacityProperty, 1, Motion.Slow);
    }

    /// <summary>A maximized window reaches past the screen's edges by its resize border; keep the content inside.</summary>
    void UpdateFrame()
    {
        bool max = WindowState == WindowState.Maximized;
        Root.Margin = max ? Dwm.MaximizedOverhang(this) : default;
        MaximizeGlyph.Data = max ? Icons.Restore : Icons.Maximize;
        MaximizeButton.ToolTip = max ? "Restore" : "Maximize";
        System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, max ? "Restore" : "Maximize");
    }

    void OnMaximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    /// <summary>The close button was pressed. The app decides: tray or quit. Without a handler, it closes.</summary>
    public event Action? CloseRequested;

    void OnClose(object sender, RoutedEventArgs e)
    {
        if (CloseRequested is { } handler) handler();
        else Close();
    }
}
