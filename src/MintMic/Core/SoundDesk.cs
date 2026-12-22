using System.Windows.Threading;

namespace MintMic.Core;

/// <summary>Undo and redo for one thing. A slider being dragged counts as one step, however many values it passes.</summary>
public sealed class History<T> where T : class
{
    const int Limit = 100;
    static readonly TimeSpan SameGesture = TimeSpan.FromSeconds(1);

    readonly LinkedList<T> _back = new();
    readonly Stack<T> _forward = new();
    string? _gesture;
    DateTime _at;

    public bool CanUndo => _back.Count > 0;
    public bool CanRedo => _forward.Count > 0;

    /// <summary>Remembers <paramref name="before"/>, unless this continues the last gesture.</summary>
    public void Add(T before, string? gesture = null, DateTime? now = null)
    {
        var at = now ?? DateTime.UtcNow;
        bool goesOn = gesture is not null && gesture == _gesture && at - _at < SameGesture && CanUndo;
        (_gesture, _at) = (gesture, at);
        _forward.Clear();
        if (goesOn) return;
        _back.AddLast(before);
        if (_back.Count > Limit) _back.RemoveFirst();
    }

    public T? Undo(T now)
    {
        if (_back.Last is not { } last) return null;
        _back.RemoveLast();
        _forward.Push(now);
        _gesture = null;
        return last.Value;
    }

    public T? Redo(T now)
    {
        if (!_forward.TryPop(out var next)) return null;
        _back.AddLast(now);
        _gesture = null;
        return next;
    }
}

/// <summary>Which sound a mic had, to be able to go back to it: its mode, and what one of its modes was set to.</summary>
public sealed record Setup(string MicId, Mode Mode, Mode Slot, Sound? Sound, string? ProfileId);

/// <summary>
/// Where the current mic's sound is changed: every slider, switch, reset and profile. Changes are heard right after
/// the slider rests, always kept, and can be undone; "unsaved" only means they aren't in the profile yet.
/// </summary>
public sealed class SoundDesk
{
    sealed record Step(Sound? Sound, string? ProfileId);

    readonly AppCore _core;
    readonly DispatcherTimer _commit;
    readonly Dictionary<(string Mic, Mode Mode), History<Step>> _histories = new();

    /// <summary>The sound, the profile or what can be undone changed. Comes before the change is on the mic.</summary>
    public event Action? Changed;

    public SoundDesk(AppCore core)
    {
        _core = core;
        _commit = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(180) };
        _commit.Tick += (_, _) => Flush();
    }

    MicSettings? Mic => _core.Current;
    ModeSettings? Slot => Mic is { IsTuned: true } m ? m.For(m.Mode) : null;

    /// <summary>What the mic sounds like now. Null until it's tuned.</summary>
    public Sound? Sound => Mic?.SoundFor(Mic.Mode);

    public Sound? Tuned => Mic?.Tuned(Mic.Mode);

    public IReadOnlyList<Profile> Profiles => _core.Settings.Profiles;

    /// <summary>The profile in use. Null means the tuning.</summary>
    public Profile? Profile => Slot?.ProfileId is { } id ? Profiles.FirstOrDefault(p => p.Id == id) : null;

    /// <summary>What the profile (or the tuning) says, which is what resets go back to.</summary>
    public Sound? Saved => Profile?.Sound ?? Tuned;

    public bool Unsaved => Sound is { } s && s != Saved;

    History<Step>? History
    {
        get
        {
            if (Slot is null || _core.Settings.CurrentMicId is not { } id) return null;
            return HistoryOf(id, Mic!.Mode);
        }
    }

    History<Step> HistoryOf(string micId, Mode mode)
    {
        if (!_histories.TryGetValue((micId, mode), out var h)) _histories[(micId, mode)] = h = new();
        return h;
    }

    public bool CanUndo => History?.CanUndo == true;
    public bool CanRedo => History?.CanRedo == true;

    // ---------------------------------------------------------------- changes

    /// <param name="gesture">Names a control being dragged, so the whole drag is one undo step.</param>
    public void Edit(Func<Sound, Sound> change, string? gesture = null)
    {
        if (Slot is not { } slot || Sound is not { } now) return;
        var next = change(now).Clean();
        if (next == now) return;
        History!.Add(new Step(slot.Sound, slot.ProfileId), gesture);
        Put(slot, new Step(next, slot.ProfileId));
    }

    public void Reset(StageKind stage)
    {
        if (Saved is { } saved) Edit(s => s.Reset(stage, saved));
    }

    public void ResetAll()
    {
        if (Saved is { } saved) Edit(_ => saved);
    }

    public void Undo() => Move(h => h.Undo);

    public void Redo() => Move(h => h.Redo);

    void Move(Func<History<Step>, Func<Step, Step?>> which)
    {
        if (Slot is not { } slot || History is not { } h) return;
        if (which(h)(new Step(slot.Sound, slot.ProfileId)) is { } step) Put(slot, step);
    }

    void Put(ModeSettings slot, Step step)
    {
        // A sound equal to the tuning is stored as "as tuned", so it follows the next tuning.
        slot.ProfileId = step.ProfileId is { } id && Profiles.Any(p => p.Id == id) ? id : null;
        slot.Sound = slot.ProfileId is null && step.Sound == Tuned ? null : step.Sound;
        Changed?.Invoke();
        _commit.Stop();
        _commit.Start();
    }

    /// <summary>After a new tuning there's nothing sensible to undo to.</summary>
    public void Forget(string? micId)
    {
        foreach (var key in _histories.Keys.Where(k => k.Mic == micId).ToList()) _histories.Remove(key);
        Changed?.Invoke();
    }

    /// <summary>Puts a pending change on the mic now.</summary>
    public void Flush()
    {
        if (!_commit.IsEnabled) return;
        _commit.Stop();
        _core.Commit();
    }

    // ---------------------------------------------------------------- profiles

    /// <summary>Favorites first, then in the order they were saved.</summary>
    public IEnumerable<Profile> Ordered => Profiles.OrderByDescending(p => p.Favorite);

    /// <summary>Switches to a profile, or back to the tuning (null). Changes to the sound before it can be undone.</summary>
    /// <param name="instead">The profile's sound, adapted. Null uses it as it is.</param>
    public void Use(Profile? profile, Sound? instead = null)
    {
        if (Mic is not { IsTuned: true } mic) return;
        if (profile is not null) mic.Mode = profile.Mode;
        var slot = Slot!;
        var next = new Step(profile is null ? null : instead ?? profile.Sound, profile?.Id);
        if (new Step(slot.Sound, slot.ProfileId) != next) History!.Add(new Step(slot.Sound, slot.ProfileId));
        Put(slot, next);
        Flush();
    }

    /// <summary>How a mic (the current one by default) is set up now, as far as switching to a profile for <paramref name="slot"/> would change it.</summary>
    public Setup? Take(Mode slot, string? micId = null)
    {
        micId ??= _core.Settings.CurrentMicId;
        if (micId is null || !_core.Settings.Mics.TryGetValue(micId, out var mic) || !mic.IsTuned) return null;
        var s = mic.For(slot);
        return new Setup(micId, mic.Mode, slot, s.Sound, s.ProfileId);
    }

    /// <summary>Goes back to an earlier setup. That can be undone too.</summary>
    public void Return(Setup to)
    {
        if (!_core.Settings.Mics.TryGetValue(to.MicId, out var mic) || !mic.IsTuned) return;
        var slot = mic.For(to.Slot);
        HistoryOf(to.MicId, to.Slot).Add(new Step(slot.Sound, slot.ProfileId));
        slot.ProfileId = to.ProfileId is { } id && Profiles.Any(p => p.Id == id) ? id : null;
        slot.Sound = to.Sound;
        mic.Mode = to.Mode;
        _commit.Stop();
        _core.Commit();
        Changed?.Invoke();
    }

    /// <summary>Writes the sound into the profile in use.</summary>
    public void Save()
    {
        if (Profile is not { } p || Sound is not { } s) return;
        p.Sound = s;
        Stored();
    }

    /// <summary>Saves the sound as a new profile and switches to it. Null if the name is empty.</summary>
    public Profile? SaveAs(string name)
    {
        name = CleanName(name);
        if (name.Length == 0 || Slot is not { } slot || Sound is not { } s) return null;
        var p = new Profile { Name = Free(name), Mode = Mic!.Mode, Sound = s, Mic = ProfileFile.Clean(Mic.Name, ProfileFile.MaxMic), Creator = _core.Settings.Creator };
        _core.Settings.Profiles.Add(p);
        (slot.Sound, slot.ProfileId) = (s, p.Id);
        Stored();
        return p;
    }

    /// <summary>Puts a profile from a file or the community in the list. It isn't used until it's picked.</summary>
    public Profile Add(SharedProfile shared)
    {
        var p = Profile.From(shared);
        p.Name = Free(p.Name);
        _core.Settings.Profiles.Add(p);
        Stored();
        return p;
    }

    /// <summary>A copy to change. It gets no shortcut or app of its own.</summary>
    public Profile Duplicate(Profile of)
    {
        var p = new Profile
        {
            Name = Free(of.Name), Mode = of.Mode, Sound = of.Sound, Creator = of.Creator, Description = of.Description, Mic = of.Mic, FromOthers = of.FromOthers,
        };
        _core.Settings.Profiles.Insert(_core.Settings.Profiles.IndexOf(of) + 1, p);
        Stored();
        return p;
    }

    /// <summary>False if there's nothing left of the name.</summary>
    public bool Rename(Profile p, string name)
    {
        name = CleanName(name);
        if (name.Length == 0) return false;
        if (name == p.Name) return true;
        p.Name = Free(name, p);
        Stored();
        return true;
    }

    /// <summary>Who made it, what it's for and with which mic. The name is remembered for the next profile.</summary>
    public void Describe(Profile p, string creator, string description, string? mic = null)
    {
        mic = p.FromOthers || mic is null ? p.Mic : ProfileFile.Clean(mic, ProfileFile.MaxMic);
        creator = p.FromOthers ? p.Creator : ProfileFile.Clean(creator, ProfileFile.MaxCreator);
        description = ProfileFile.Clean(description, ProfileFile.MaxDescription, lines: true);
        if ((creator, description, mic) == (p.Creator, p.Description, p.Mic)) return;
        (p.Creator, p.Description, p.Mic) = (creator, description, mic);
        if (!p.FromOthers) _core.Settings.Creator = creator;
        Stored();
    }

    public void SetFavorite(Profile p, bool on)
    {
        if (p.Favorite == on) return;
        p.Favorite = on;
        Stored();
    }

    /// <summary>Picks the program that brings this profile along. One program has one profile, so another one lets go of it.</summary>
    public void SetApp(Profile p, string? app)
    {
        app = Native.RunningApps.Clean(app);
        if (app is not null)
            foreach (var other in Profiles.Where(o => o != p && app.Equals(o.App, StringComparison.OrdinalIgnoreCase))) other.App = null;
        if (p.App == app) return;
        p.App = app;
        Stored();
    }

    /// <summary>Removes a profile. Mics using it keep their sound.</summary>
    public void Delete(Profile p)
    {
        _core.Settings.Profiles.Remove(p);
        foreach (var m in _core.Settings.Mics.Values.SelectMany(m => m.Modes.Values).Where(m => m.ProfileId == p.Id)) m.ProfileId = null;
        if (p.Hotkey is not null) _core.ResumeHotkeys();
        Stored();
    }

    void Stored()
    {
        _core.Save();
        Changed?.Invoke();
        _core.NotifyChanged();
    }

    static string CleanName(string name) => ProfileFile.Clean(name, Profile.MaxName);

    /// <summary>The name, with a number after it if another profile has it already.</summary>
    string Free(string name, Profile? except = null)
    {
        for (int i = 1; ; i++)
        {
            string number = i == 1 ? "" : $" {i}";
            var t = ProfileFile.Clean(name, Profile.MaxName - number.Length) + number;
            if (Profiles.All(p => p == except || !p.Name.Equals(t, StringComparison.CurrentCultureIgnoreCase))) return t;
        }
    }
}
