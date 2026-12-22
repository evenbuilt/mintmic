using MintMic.Native;

namespace MintMic.Core;

/// <summary>
/// Switches to a profile when the app it belongs to opens, and back when that app closes. It only ever looks at the
/// names in Windows' list of running programs. A change made by hand in between wins: then nothing is switched back.
/// </summary>
public sealed class AutoSwitch(SoundDesk desk)
{
    sealed record Active(string App, Setup Before, Setup After);

    /// <summary>Apps with a profile that are open, in the order they were opened.</summary>
    readonly List<string> _open = new();
    HashSet<string>? _watched;
    Active? _active;

    public static IReadOnlyList<string> Watched(AppSettings s) => s.Profiles.Select(p => p.App).OfType<string>().ToList();

    /// <param name="running">Which of the watched apps are running now.</param>
    public void See(IReadOnlySet<string> running)
    {
        var watched = desk.Profiles.Select(p => p.App).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        // The app was taken off its profile: whatever is in use now is meant to stay.
        if (_active is { } gone && !watched.Contains(gone.App)) _active = null;
        // An app that was already open when it was picked didn't just open. When MintMic starts, everything counts.
        if (_watched is not null) _open.AddRange(watched.Where(a => !_watched.Contains(a) && running.Contains(a)));
        _watched = watched;

        _open.RemoveAll(a => !running.Contains(a) || !watched.Contains(a));
        var opened = running.Where(a => watched.Contains(a) && !_open.Contains(a, StringComparer.OrdinalIgnoreCase)).ToList();
        _open.AddRange(opened);

        bool closed = _active is { } was && !_open.Contains(was.App, StringComparer.OrdinalIgnoreCase);
        if (!closed && opened.Count == 0) return;
        bool untouched = GoBack();
        // Closed by hand-made changes: they stay, even if another app with a profile is still open.
        if (opened.Count > 0 || closed && untouched) Switch(_open.LastOrDefault());
    }

    /// <summary>Puts back what was there before, unless it was changed since. True if there was nothing in the way.</summary>
    bool GoBack()
    {
        if (_active is not { } a) return true;
        _active = null;
        if (desk.Take(a.After.Slot, a.After.MicId) != a.After) return false;
        desk.Return(a.Before);
        return true;
    }

    void Switch(string? app)
    {
        if (app is null || desk.Profiles.FirstOrDefault(p => app.Equals(p.App, StringComparison.OrdinalIgnoreCase)) is not { } profile) return;
        if (desk.Take(profile.Mode) is not { } before) return;
        desk.Use(profile);
        if (desk.Take(profile.Mode) is { } after) _active = new(app, before, after);
    }
}

/// <summary>Looks at the list of running programs every few seconds, but only while a profile has an app.</summary>
public sealed class AppWatcher : IDisposable
{
    static readonly TimeSpan Every = TimeSpan.FromSeconds(3);
    readonly Timer _timer;
    readonly Action<IReadOnlySet<string>> _seen;
    string[] _apps = Array.Empty<string>();

    /// <param name="seen">Called on a pool thread with the watched apps that are running.</param>
    public AppWatcher(Action<IReadOnlySet<string>> seen)
    {
        _seen = seen;
        _timer = new Timer(_ => Look());
    }

    public void Watch(IReadOnlyList<string> apps)
    {
        if (_apps.SequenceEqual(apps)) return;
        _apps = apps.ToArray();
        if (_apps.Length == 0) _timer.Change(Timeout.Infinite, Timeout.Infinite);
        else _timer.Change(TimeSpan.Zero, Every);
        if (_apps.Length == 0) _seen(new HashSet<string>());
    }

    void Look()
    {
        var apps = _apps;
        if (apps.Length > 0) _seen(RunningApps.Which(apps));
    }

    public void Dispose() => _timer.Dispose();
}
