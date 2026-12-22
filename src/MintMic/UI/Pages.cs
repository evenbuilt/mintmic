using System.Windows.Media;

namespace MintMic.UI;

/// <summary>What the sidebar leads to.</summary>
public enum Page { Dashboard, Sound, Profiles, Community, Settings }

/// <summary>A screen that is one of the sidebar's pages. Everything else is a set-up step.</summary>
public interface IPage : IScreen
{
    Page Page { get; }
}

public sealed record NavItem(Page Page, string Title, Geometry Icon)
{
    public static IReadOnlyList<NavItem> Top { get; } = Build();

    public static IReadOnlyList<NavItem> Bottom { get; } = new NavItem[] { new(Page.Settings, "Settings", Icons.Settings) };

    static List<NavItem> Build()
    {
        var list = new List<NavItem>
        {
            new(Page.Dashboard, "Dashboard", Icons.Dashboard),
            new(Page.Sound, "Sound", Icons.Sliders),
            new(Page.Profiles, "Profiles", Icons.Profiles),
        };
#if COMMUNITY
        // Hidden until there is a real server with real profiles behind it.
        if (Community.CommunityServer.Address is not null) list.Add(new(Page.Community, "Community", Icons.Community));
#endif
        return list;
    }
}

/// <summary>A page about the current mic: it follows when mics come and go.</summary>
public interface ILivePage : IPage
{
    /// <summary>Shows everything again from settings.</summary>
    void Reload();

    /// <summary>Connects meters to the mic, opening it if needed.</summary>
    void Listen();
}
