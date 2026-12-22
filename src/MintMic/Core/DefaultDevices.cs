using MintMic.Engine;
using MintMic.Native;

namespace MintMic.Core;

/// <summary>What Windows used before the virtual mic came. Device ids; they stay in settings.json on this PC.</summary>
public sealed class DefaultsBefore
{
    public string? Mic { get; set; }
    public string? CallMic { get; set; }
    public string? Output { get; set; }
    public string? CallOutput { get; set; }
    /// <summary>The virtual mic has shown up since, and the output has been put right.</summary>
    public bool Settled { get; set; }
}

/// <summary>
/// A new audio driver can make itself Windows' default. For the mic that is what people want, for the headphones it
/// isn't: they would hear nothing. This remembers what was there, and puts it back.
/// </summary>
public sealed class DefaultDevices(Func<AppSettings> current, IWindowsDefaults windows, Func<VirtualMic?> find)
{
    AppSettings settings => current(); // "Remove everything" starts new ones

    static readonly (bool Mic, bool Calls)[] All = { (true, false), (true, true), (false, false), (false, true) };

    static string? Kept(DefaultsBefore b, bool mic, bool calls) => (mic, calls) switch
    {
        (true, false) => b.Mic,
        (true, true) => b.CallMic,
        (false, false) => b.Output,
        _ => b.CallOutput,
    };

    static void Keep(DefaultsBefore b, bool mic, bool calls, string id)
    {
        switch (mic, calls)
        {
            case (true, false): b.Mic = id; break;
            case (true, true): b.CallMic = id; break;
            case (false, false): b.Output = id; break;
            default: b.CallOutput = id; break;
        }
    }

    /// <summary>Takes down what Windows uses now, except for the virtual mic itself. True if anything is new.</summary>
    public bool Remember()
    {
        var there = find();
        var b = settings.DefaultsBefore ??= new();
        bool changed = false;
        foreach (var (mic, calls) in All)
        {
            if (windows.Get(mic, calls) is not { } id || id == (mic ? there?.RecordId : there?.PlayId) || id == Kept(b, mic, calls)) continue;
            Keep(b, mic, calls, id);
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// Once, when the virtual mic is first seen: gives people their headphones back if its driver took their place.
    /// Later on it's their choice. True if the settings changed.
    /// </summary>
    public bool Settle()
    {
        if (settings.DefaultsBefore is not { Settled: false } b || find() is not { } there) return false;
        b.Settled = true;
        foreach (bool calls in new[] { false, true })
            if (windows.Get(false, calls) == there.PlayId && Kept(b, false, calls) is { } id) windows.Set(id, calls);
        return true;
    }

    public bool IsDefaultMic => find() is { } there && windows.Get(true, false) == there.RecordId && windows.Get(true, true) == there.RecordId;

    /// <summary>Apps that use the default mic get MintMic's sound from now on.</summary>
    public bool UseVirtualMic()
    {
        if (find() is not { } there) return false;
        Remember();
        return windows.Set(there.RecordId, false) & windows.Set(there.RecordId, true);
    }

    /// <summary>MintMic goes: no default may point at the virtual mic any more, because nothing plays into it.</summary>
    public void Restore()
    {
        if (find() is not { } there) return;
        foreach (var (mic, calls) in All)
        {
            string own = mic ? there.RecordId : there.PlayId;
            if (windows.Get(mic, calls) != own) continue;
            var back = settings.DefaultsBefore is { } b && Kept(b, mic, calls) is { } id && windows.IsThere(id) ? id : windows.Another(mic, own);
            if (back is not null) windows.Set(back, calls);
        }
    }
}
