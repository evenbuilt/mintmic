using Microsoft.Win32;

namespace MintMic.Core;

/// <summary>The per-user "start with Windows" entry. Starts minimized to the tray.</summary>
public static class StartupEntry
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string Name = "MintMic";
    public const string TrayArg = "--tray";

    static string Command => $"\"{Environment.ProcessPath}\" {TrayArg}";

    public static bool IsSet()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(Name) is string v && v.Equals(Command, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Adds or removes the entry. Returns false if the registry refused.</summary>
    public static bool Set(bool on)
    {
#if DEBUG
        if (SettingsStore.IsDevRun) return true; // a dev run never changes the real startup entry
#endif
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
            if (on) key.SetValue(Name, Command);
            else key.DeleteValue(Name, false);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            return false;
        }
    }
}
