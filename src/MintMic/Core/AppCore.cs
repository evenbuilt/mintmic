using System.IO;
using MintMic.Apo;
using MintMic.Audio;
using MintMic.Engine;

namespace MintMic.Core;

/// <summary>
/// What MintMic is while it runs, window or not: settings, the Equalizer APO link,
/// and the few actions the tray and hotkey can take. The window adds screens on top.
/// </summary>
public sealed class AppCore
{
    public SettingsStore Store { get; }
    public AppSettings Settings { get; private set; }
    public ApoInstall? Install { get; private set; }
    public ConfigSync? Sync { get; private set; }

    /// <summary>MintMic's own engine. Null for those whose sound still runs through Equalizer APO.</summary>
    public VoiceEngine? Engine { get; private set; }

    public IVirtualMicDriver Driver { get; }

    /// <summary>Newer versions of MintMic. Goes online only when it is told to look.</summary>
    public Updates Updates { get; } = new();

    /// <summary>Windows' default mic and output, around the virtual mic.</summary>
    public DefaultDevices Defaults { get; }

    /// <summary>What puts the sound on the mic right now. Null when nothing can yet.</summary>
    public ISoundOutput? Output => (ISoundOutput?)Engine ?? Sync;

    /// <summary>The engine crashed and is on its way back.</summary>
    public event Action? EngineCrashed;

    /// <summary>That happened, and nobody has seen it yet.</summary>
    public bool EngineRestarted { get; set; }

    /// <summary>The last problem writing Equalizer APO's config or settings.json; null when fine.</summary>
    public string? Problem { get; private set; }

    /// <summary>Mode, on/off, mute, current mic or a problem changed.</summary>
    public event Action? Changed;

    /// <summary>Changes to the sound go through here, so they can be undone.</summary>
    public SoundDesk Desk { get; }

    /// <summary>"Before" on the dashboard: the current mic without MintMic, until it's switched back. Never saved.</summary>
    public bool Bypassed { get; private set; }

    readonly Func<ApoInstall?> _findInstall;

    /// <param name="findInstall">Where to look for Equalizer APO. Tests point it at a throwaway folder.</param>
    public AppCore(SettingsStore store, Func<ApoInstall?>? findInstall = null, IVirtualMicDriver? driver = null, Native.IWindowsDefaults? defaults = null)
    {
        Driver = driver ?? VirtualMics.Driver;
        Store = store;
        _findInstall = findInstall ?? ApoInfo.FindInstall;
        Settings = store.Load();
        Defaults = new DefaultDevices(() => Settings, defaults ?? (store.IsReal ? new Native.WindowsDefaults() : new Native.NoDefaults()), Driver.Find);
        RefreshInstall();
        Desk = new SoundDesk(this);
        if (Settings.UseEngine) StartEngine();
    }

    // ---------------------------------------------------------------- the engine

    void StartEngine()
    {
        Engine = new VoiceEngine(Store.EngineDir, Driver);
        Engine.Process.Changed += () => Changed?.Invoke();
        Engine.Process.Crashed += () =>
        {
            EngineRestarted = true;
            EngineCrashed?.Invoke();
        };
    }

    /// <summary>
    /// From now on MintMic's own engine does the work. Whatever MintMic put into Equalizer APO is silenced at once,
    /// or the voice would go through everything twice. Its line there stays until the person says it can go.
    /// </summary>
    public void SwitchToEngine()
    {
        if (Engine is null) StartEngine();
        Settings.UseEngine = true;
        QuietOldLines();
        Defaults.Settle();
        Commit();
    }

    /// <summary>Equalizer APO still has MintMic's line, although the engine does the work now.</summary>
    public bool HasOldLines
    {
        get
        {
            try { return Engine is not null && Sync is { } s && (s.Config.IsHooked() || s.Config.HasClearcut()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    void QuietOldLines()
    {
        if (!HasOldLines) return;
        try { Sync!.Config.WriteMintMic(MintMicFile.Render(Array.Empty<(MicChain, ChainUse)>(), new PluginPaths())); }
        catch (ApoWriteException ex) { SetProblem(ex.Message); }
    }

    /// <summary>Takes MintMic out of Equalizer APO and leaves everything else there alone. Returns what's in the way, if anything.</summary>
    public string? RemoveOldLines()
    {
        try
        {
            Sync?.Config.RemoveEverything();
            Changed?.Invoke();
            return null;
        }
        catch (ApoWriteException ex) { return ex.Message; }
    }

    /// <summary>The mic a screen is about, or null for the current one.</summary>
    public void FocusOn(string? micId)
    {
        if (Engine is null || Engine.Focus == micId) return;
        Engine.Focus = micId;
        Apply();
    }

    /// <summary>Devices came or went.</summary>
    public void RefreshDevices()
    {
        if (Defaults.Settle()) Save();
        if (Engine is null) return;
        var before = Engine.VirtualMic;
        Engine.Refresh();
        if (before != Engine.VirtualMic) Apply();
    }

    public void RefreshInstall()
    {
        Install = _findInstall();
        Sync = Install is null ? null : new ConfigSync(Install, Store.BackupDir);
    }

    public MicSettings? Current => Settings.Current;

    /// <summary>Writes mintmic.txt from the settings. False (and <see cref="Problem"/> set) if it couldn't.</summary>
    public bool Apply()
    {
        if (Output is null) return false;
        try
        {
            var bypass = Bypassed && Settings.CurrentMicId is { } current ? new Dictionary<string, ChainUse> { [current] = ChainUse.Bypass } : null;
            if (Engine is not null)
            {
                Engine.Apply(Settings, bypass);
                SetProblem(null);
                return true;
            }
            // Never touch config.txt for someone who hasn't tuned a mic yet.
            if (!Settings.Mics.Values.Any(m => m.IsTuned) && !Sync!.Config.IsHooked() && !Sync.Config.HasClearcut()) return true;
            Sync!.Apply(Settings, bypass);
            SetProblem(null);
            return true;
        }
        catch (ApoWriteException ex)
        {
            SetProblem(ex.Message);
            return false;
        }
    }

    public bool Save()
    {
        try
        {
            Store.Save(Settings);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetProblem("Couldn't save your settings in AppData.");
            return false;
        }
    }

    /// <summary>Apply, save, and tell the tray.</summary>
    public void Commit()
    {
        bool ok = Apply();
        if (Save() && ok) SetProblem(null);
        Changed?.Invoke();
    }

    /// <summary>Something outside changed (mute from Windows, a mic plugged in): tell the tray and Home.</summary>
    public void NotifyChanged() => Changed?.Invoke();

    void SetProblem(string? problem)
    {
        if (Problem == problem) return;
        Problem = problem;
        Changed?.Invoke();
    }

    // ---------------------------------------------------------------- actions

    public void SetBypassed(bool on)
    {
        if (Bypassed == on) return;
        Bypassed = on;
        Apply();
        Changed?.Invoke();
    }

    public void SetEnabled(bool on)
    {
        if (Current is not { } mic || mic.Enabled == on) return;
        mic.Enabled = on;
        Commit();
    }

    public void SetMode(Mode mode)
    {
        if (Current is not { } mic || mic.Mode == mode) return;
        mic.Mode = mode;
        Commit();
    }

    public void SetExtras(Extras extras)
    {
        if (Settings.Extras == extras) return;
        Settings.Extras = extras;
        Commit();
    }

    public void SetCurrentMic(string id)
    {
        if (Settings.CurrentMicId == id) return;
        SetBypassed(false);
        Settings.CurrentMicId = id;
        Save();
        if (Engine is not null) Apply(); // it runs one mic, this one
        Changed?.Invoke();
    }

    /// <summary>Set by the app once the hidden hotkey window exists.</summary>
    public Native.HotkeyService? Hotkeys { get; set; }

    /// <summary>Profiles whose shortcut can't be used, because another app has it.</summary>
    public IReadOnlySet<string> TakenHotkeys { get; private set; } = new HashSet<string>();

    /// <summary>Saves the mute shortcut and registers it. Returns what's in the way, and then keeps the old one.</summary>
    public string? SetMuteHotkey(Hotkey? hotkey)
    {
        string? problem = InUse(hotkey, null);
        if (problem is null && Hotkeys?.Set(hotkey) == false) problem = $"{hotkey} is taken by another app";
        if (problem is null) Settings.MuteHotkey = hotkey;
        return Finish(problem);
    }

    /// <summary>The same for a profile's shortcut.</summary>
    public string? SetProfileHotkey(Profile profile, Hotkey? hotkey)
    {
        var old = profile.Hotkey;
        string? problem = InUse(hotkey, profile);
        if (problem is null)
        {
            profile.Hotkey = hotkey;
            RegisterProfiles();
            if (TakenHotkeys.Contains(profile.Id)) problem = $"{hotkey} is taken by another app";
        }
        if (problem is not null) profile.Hotkey = old;
        return Finish(problem);
    }

    string? Finish(string? problem)
    {
        ResumeHotkeys();
        if (problem is not null) return problem;
        Save();
        Changed?.Invoke();
        return null;
    }

    string? InUse(Hotkey? hotkey, Profile? by)
    {
        if (hotkey is null) return null;
        if (by is not null && hotkey == Settings.MuteHotkey) return $"{hotkey} already mutes your mic";
        return Settings.Profiles.FirstOrDefault(p => p != by && p.Hotkey == hotkey) is { } other ? $"{hotkey} already switches to {other.Name}" : null;
    }

    void RegisterProfiles() => TakenHotkeys = Hotkeys?.SetProfiles(Settings.Profiles.Where(p => p.Hotkey is not null).Select(p => (p.Id, p.Hotkey!))) ?? new();

    /// <summary>Stops the shortcuts from firing while a new one is being typed.</summary>
    public void PauseHotkeys()
    {
        Hotkeys?.Set(null);
        Hotkeys?.SetProfiles(Array.Empty<(string, Hotkey)>());
    }

    public void ResumeHotkeys()
    {
        Hotkeys?.Set(Settings.MuteHotkey);
        RegisterProfiles();
    }

    public bool SetStartWithWindows(bool on)
    {
        if (!Store.SetStartup(on)) return false;
        Settings.StartWithWindows = on;
        Save();
        return true;
    }

    /// <summary>True/false when the current mic is connected, null when it isn't.</summary>
    public bool? IsMuted => Settings.CurrentMicId is { } id ? MicCatalog.GetMute(id) : null;

    public void ToggleMute()
    {
        if (Settings.CurrentMicId is not { } id || MicCatalog.GetMute(id) is not { } muted) return;
        try { MicCatalog.SetMute(id, !muted); }
        catch { return; /* unplugged between the two calls */ }
        Changed?.Invoke();
    }

    /// <summary>The tuned mic to show: the current one if connected, else any connected tuned mic.</summary>
    public MicInfo? ConnectedTunedMic(IReadOnlyList<MicInfo> mics)
    {
        bool Tuned(MicInfo m) => Settings.Mics.TryGetValue(m.Id, out var s) && s.IsTuned;
        return mics.FirstOrDefault(m => m.Id == Settings.CurrentMicId && Tuned(m))
               ?? mics.Where(Tuned).OrderByDescending(m => m.IsDefault).FirstOrDefault();
    }

    /// <summary>MintMic is closing.</summary>
    public void Close() => Engine?.Dispose();

    /// <summary>Puts Equalizer APO's config back, removes every MintMic file, and forgets all settings.</summary>
    public RemoveResult RemoveEverything()
    {
        bool hadLines = HasOldLines;
        Engine?.Dispose();
        Engine = null;
        bool engine = Settings.UseEngine;
        var result = Sync is null || engine && !hadLines
            ? new RemoveResult(true, Array.Empty<string>()) { TouchedApo = false }
            : Sync.Config.RemoveEverything();
        Store.SetStartup(false);
        try
        {
            foreach (var file in Store.OwnFiles()) File.Delete(file);
            var reports = Path.Combine(Store.Dir, "diagnostics");
            if (Directory.Exists(reports)) Directory.Delete(reports, true);
            foreach (var dir in new[] { Store.PreviewDir, Store.EngineDir }) if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result = result with { LeftBehind = result.LeftBehind.Append(Store.FilePath).ToList() };
        }
        Settings = new AppSettings { StartWithWindows = false };
        Bypassed = false;
        Problem = null;
        Changed?.Invoke();
        return result;
    }
}
