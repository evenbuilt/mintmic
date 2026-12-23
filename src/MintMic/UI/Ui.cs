using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;

namespace MintMic.UI;

/// <summary>Attached properties used by control templates.</summary>
public static class Ui
{
    public static readonly DependencyProperty IsLoadingProperty = DependencyProperty.RegisterAttached(
        "IsLoading", typeof(bool), typeof(Ui), new FrameworkPropertyMetadata(false));

    public static bool GetIsLoading(DependencyObject o) => (bool)o.GetValue(IsLoadingProperty);
    public static void SetIsLoading(DependencyObject o, bool value) => o.SetValue(IsLoadingProperty, value);

    /// <summary>
    /// Hands a template's text color on to its content. Content made of elements (an icon next to a label) inherits
    /// from the button itself, not from the template, so without this it would miss the hover, pressed and disabled colors.
    /// </summary>
    public static readonly DependencyProperty PassInkProperty = DependencyProperty.RegisterAttached(
        "PassInk", typeof(bool), typeof(Ui), new PropertyMetadata(false, (d, e) =>
        {
            if (d is ContentPresenter p && e.NewValue is true) p.Loaded += (_, _) => PassInk(p);
        }));

    public static bool GetPassInk(DependencyObject o) => (bool)o.GetValue(PassInkProperty);
    public static void SetPassInk(DependencyObject o, bool value) => o.SetValue(PassInkProperty, value);

    /// <summary>Content that was given its own color goes back to following its button.</summary>
    public static void InheritInk(FrameworkElement content)
    {
        if (BindingOperations.IsDataBound(content, TextElement.ForegroundProperty)) return;
        content.ClearValue(TextElement.ForegroundProperty);
        for (DependencyObject? o = VisualTreeHelper.GetParent(content); o is not null; o = VisualTreeHelper.GetParent(o))
            if (o is ContentPresenter p && GetPassInk(p)) { PassInk(p); return; }
    }

    static void PassInk(ContentPresenter p)
    {
        if (p.Content is not FrameworkElement content) return;
        // After a theme change the button has a new inside. Content still following the old one would turn black.
        bool stale = BindingOperations.GetBinding(content, TextElement.ForegroundProperty)?.Source is ContentPresenter old && old != p;
        if (!stale && content.ReadLocalValue(TextElement.ForegroundProperty) != DependencyProperty.UnsetValue) return;
        content.SetBinding(TextElement.ForegroundProperty, new Binding { Source = p, Path = new PropertyPath(TextElement.ForegroundProperty) });
    }
}

/// <summary>Typed access to icon geometries in Icons.xaml.</summary>
public static class Icons
{
    static Geometry Get(string key) => (Geometry)Application.Current.FindResource(key);

    public static Geometry Mic => Get("Icon.Mic");
    public static Geometry MicOff => Get("Icon.MicOff");
    public static Geometry Headphones => Get("Icon.Headphones");
    public static Geometry Lock => Get("Icon.Lock");
    public static Geometry Alert => Get("Icon.Alert");
    public static Geometry Check => Get("Icon.Check");
    public static Geometry Play => Get("Icon.Play");
    public static Geometry Pause => Get("Icon.Pause");
    public static Geometry Settings => Get("Icon.Settings");
    public static Geometry Sliders => Get("Icon.Sliders");
    public static Geometry Wave => Get("Icon.Wave");
    public static Geometry Power => Get("Icon.Power");
    public static Geometry Dashboard => Get("Icon.Dashboard");
    public static Geometry Profiles => Get("Icon.Profiles");
    public static Geometry Community => Get("Icon.Community");
    public static Geometry Maximize => Get("Icon.Maximize");
    public static Geometry Restore => Get("Icon.Restore");
    public static Geometry Stop => Get("Icon.Stop");
    public static Geometry Record => Get("Icon.Record");

    public static Geometry For(Core.Mode mode) => Get(mode switch
    {
        Core.Mode.Streaming => "Icon.Streaming",
        Core.Mode.YouTube => "Icon.YouTube",
        Core.Mode.Podcast => "Icon.Podcast",
        Core.Mode.Singing => "Icon.Singing",
        Core.Mode.Rap => "Icon.Rap",
        _ => "Icon.Gaming",
    });
}

/// <summary>How each mode is named and described in the UI.</summary>
public static class ModeText
{
    public static string Title(Core.Mode mode) => mode switch
    {
        Core.Mode.Gaming => "Gaming",
        Core.Mode.Streaming => "Streaming",
        Core.Mode.YouTube => "YouTube",
        Core.Mode.Singing => "Singing",
        Core.Mode.Rap => "Rap",
        _ => "Podcast",
    };

    /// <summary>Longer name where there's room: "Gaming & Discord".</summary>
    public static string Long(Core.Mode mode) => mode == Core.Mode.Gaming ? "Gaming & Discord" : Title(mode);

    public static string Blurb(Core.Mode mode) => mode switch
    {
        Core.Mode.Gaming => "Cuts through game audio",
        Core.Mode.Streaming => "Full and clear on stream",
        Core.Mode.YouTube => "Natural and detailed",
        Core.Mode.Singing => "Open, with a little room",
        Core.Mode.Rap => "Up front and punchy",
        _ => "Warm and rich",
    };

    public static string Hint(Core.Mode mode) => mode switch
    {
        Core.Mode.Gaming => "For games and voice chat",
        Core.Mode.Streaming => "For live streams",
        Core.Mode.YouTube => "For videos you edit",
        Core.Mode.Singing => "For singing live or on a call. Noise removal is off, it would eat held notes.",
        Core.Mode.Rap => "For rap and fast vocals",
        _ => "For long, close-up talking",
    };

    public const string DiscordNote = "Turn off Discord's own noise suppression.";
}
