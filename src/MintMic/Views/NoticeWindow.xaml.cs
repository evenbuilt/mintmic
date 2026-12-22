using System.Windows;
using System.Windows.Media;
using MintMic.Native;

namespace MintMic.Views;

/// <summary>MintMic's own message window, for the few things that happen outside the main window.</summary>
public partial class NoticeWindow : Window
{
    public NoticeWindow(string title, string body, string primary, string secondary, string? detail = null, bool problem = false)
    {
        InitializeComponent();
        TitleText.Text = title;
        BodyText.Text = body;
        DetailText.Text = detail ?? "";
        DetailText.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
        Primary.Content = primary;
        Secondary.Content = secondary;
        Glyph.Foreground = (Brush)FindResource(problem ? "B.Danger" : "B.TextSecondary");
        SourceInitialized += (_, _) => Dwm.Style(this);
        // Custom chrome plus SizeToContent measures once with the old frame; measure again without it.
        ContentRendered += (_, _) => InvalidateMeasure();
    }

    /// <summary>Shows the message and waits. True if the main button was pressed.</summary>
    public static bool Ask(string title, string body, string primary, string secondary, string? detail = null, bool problem = false) =>
        new NoticeWindow(title, body, primary, secondary, detail, problem).ShowDialog() == true;

    /// <summary>The same, on top of the main window.</summary>
    public static bool Ask(Window owner, string title, string body, string primary, string secondary, bool problem = false) =>
        Over(owner, new NoticeWindow(title, body, primary, secondary, problem: problem)).ShowDialog() == true;

    /// <summary>Says something that needs no decision.</summary>
    public static void Tell(Window owner, string title, string body, bool problem = false)
    {
        var w = new NoticeWindow(title, body, "OK", "", problem: problem);
        w.Secondary.Visibility = Visibility.Collapsed;
        Over(owner, w).ShowDialog();
    }

    /// <summary>Asks for a name. Null if the person changed their mind.</summary>
    public static string? AskName(Window owner, string title, string body, string primary, string suggestion)
    {
        var w = ForName(title, body, primary, suggestion);
        return Over(owner, w).ShowDialog() == true ? w.Answer.Text.Trim() : null;
    }

    internal static NoticeWindow ForName(string title, string body, string primary, string suggestion)
    {
        var w = new NoticeWindow(title, body, primary, "Cancel");
        w.Glyph.Visibility = Visibility.Collapsed;
        w.Answer.Visibility = Visibility.Visible;
        w.Answer.MaxLength = Core.Profile.MaxName;
        w.Answer.Text = suggestion;
        System.Windows.Automation.AutomationProperties.SetName(w.Answer, title);
        w.Loaded += (_, _) => { w.Answer.Focus(); w.Answer.SelectAll(); };
        return w;
    }

    static NoticeWindow Over(Window owner, NoticeWindow w)
    {
        w.Owner = owner;
        w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        w.ShowInTaskbar = false;
        return w;
    }

    void OnAnswer(object sender, System.Windows.Controls.TextChangedEventArgs e) => Primary.IsEnabled = Answer.Text.Trim().Length > 0;

    void OnPrimary(object sender, RoutedEventArgs e) => DialogResult = true;

    void OnSecondary(object sender, RoutedEventArgs e) => DialogResult = false;
}
