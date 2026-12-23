using System.IO;
using MintMic.Apo;

namespace MintMic.Core;

/// <summary>
/// What the installer asks of MintMic, without a window:
///   --installed startup=on|off|keep [extras=keep|none|coach,echo,studio,artist]   after the files are in place, before the virtual mic's driver
///   --uninstalling profiles=keep|remove   before the files go
/// </summary>
public static class SetupTasks
{
    public const string Installed = "--installed", Uninstalling = "--uninstalling";

    /// <summary>Null when these arguments aren't for this.</summary>
    public static int? TryRun(string[] args)
    {
        if (args.Length is not (2 or 3) || args[0] is not (Installed or Uninstalling) || args.Length == 3 && args[0] != Installed) return null;
        try
        {
            var store = new SettingsStore();
            // Settings from before the new name are moved on the first real start. Saving new ones here would hide them.
            if (args[0] == Installed && !File.Exists(store.FilePath) && Directory.Exists(ClearcutMove.OldDir)) return 0;
            var core = new AppCore(store);
            if (args[0] == Installed) AfterInstall(core, args[1] switch { "startup=on" => true, "startup=off" => false, _ => null }, args.Length == 3 ? ReadExtras(args[2]) : null);
            else BeforeUninstall(core, args[1] != "profiles=remove");
            core.Close();
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ApoWriteException) { return 1; }
    }

    /// <summary>What was ticked in the installer. Null for "keep" and anything that isn't a list of extras.</summary>
    public static Extras? ReadExtras(string arg)
    {
        if (!arg.StartsWith("extras=", StringComparison.Ordinal) || arg == "extras=keep") return null;
        var list = arg["extras=".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (list.Any(x => x is not ("none" or "coach" or "echo" or "studio" or "artist"))) return null;
        return new Extras { MicCoach = list.Contains("coach"), EchoReduction = list.Contains("echo"), StudioNoise = list.Contains("studio"), ArtistModes = list.Contains("artist") };
    }

    /// <param name="startup">Null leaves it the way the person has it.</param>
    /// <param name="extras">The same.</param>
    public static void AfterInstall(AppCore core, bool? startup, Extras? extras = null)
    {
        core.Settings.Extras = extras ?? core.Settings.Extras;
        core.Defaults.Remember();
        core.Settings.StartWithWindows = startup ?? core.Settings.StartWithWindows;
        // On starts once there's a tuning to run, as always. It also moves an entry of a copy from somewhere else.
        core.Store.SetStartup(core.Settings.StartWithWindows && core.Settings.Mics.Values.Any(m => m.IsTuned));
        core.Save();
    }

    /// <summary>Puts the PC back. With <paramref name="keep"/> the settings and profiles stay for the next time.</summary>
    public static void BeforeUninstall(AppCore core, bool keep)
    {
        core.Defaults.Restore();
        if (!keep)
        {
            core.RemoveEverything();
            return;
        }
        core.Store.SetStartup(false);
        // Without MintMic nobody could change these any more.
        if (core.Sync is { } sync && (sync.Config.IsHooked() || sync.Config.HasClearcut())) sync.Config.RemoveEverything();
        foreach (var dir in new[] { core.Store.PreviewDir, core.Store.EngineDir }) if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }
}
