using System.Windows;
using System.Windows.Media;
using MintMic.Core;

namespace MintMic.UI;

/// <summary>
/// Puts the dark or the light look in place. Styles look their colors up once, when they load, so a change loads
/// them again; the window follows by itself and the page on screen has to be made anew (see Flow.SetTheme).
/// </summary>
public static class Themes
{
    static readonly ResourceDictionary Palettes = Load("Colors");

    public static Theme Current { get; private set; }

    static ResourceDictionary Load(string name) => new() { Source = new Uri($"/MintMic;component/Theme/{name}.xaml", UriKind.Relative) };

    static ResourceDictionary Palette(Theme t) => (ResourceDictionary)Palettes[t.ToString()];

    public static void Use(Theme theme)
    {
        var loaded = Application.Current.Resources.MergedDictionaries;
        int old = loaded.Count;
        if (old > 0 && theme == Current) return;
        Current = theme;
        // The last one added wins, so the new styles already find the new colors while the old ones are still here.
        loaded.Add(Palette(theme));
        loaded.Add(Load("Controls"));
        for (; old > 0; old--) loaded.RemoveAt(0);
    }

    /// <summary>The app and tray icons look the same in both themes: Windows decides what is behind them.</summary>
    public static Color ForIcon(string key) => (Color)Palette(Theme.Dark)[key];
}
