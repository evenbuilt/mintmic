using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace MintMic.Core;

/// <summary>
/// The one-time move from Clearcut, MintMic's old name: settings, backups and the startup entry.
/// The Equalizer APO side of the move is in <see cref="Apo.ApoConfig"/>. Once moved, all of this does nothing.
/// </summary>
public static class ClearcutMove
{
    const string OldInstance = @"Local\Clearcut-3f6d2a71";
    const string OldName = "Clearcut";
    const string OldMarker = "config.txt.created-by-clearcut";

    public static string OldDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), OldName);

    /// <summary>Clearcut and MintMic would both write to Equalizer APO, so only one may run.</summary>
    public static bool OldAppRunning()
    {
        if (!Mutex.TryOpenExisting(OldInstance, out var m)) return false;
        m.Dispose();
        return true;
    }

    /// <summary>Closes Clearcut. Call only when the person asked for it.</summary>
    public static bool CloseOldApp()
    {
        using var self = Process.GetCurrentProcess();
        foreach (var p in Process.GetProcessesByName(OldName))
        {
            using (p)
            {
                if (p.SessionId != self.SessionId) continue;
                try
                {
                    p.Kill();
                    p.WaitForExit(5000);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        return !OldAppRunning();
    }

    /// <summary>
    /// Copies everything from the old settings folder, checks the copy, and only then deletes the old files.
    /// Does nothing if MintMic already has settings. settings.json goes last, so a move that stops halfway runs again.
    /// </summary>
    /// <exception cref="IOException">Something couldn't be copied. The old folder is untouched.</exception>
    public static bool MoveSettings(string oldDir, string newDir)
    {
        const string last = "settings.json";
        if (File.Exists(Path.Combine(newDir, last)) || !File.Exists(Path.Combine(oldDir, last))) return false;

        var files = Directory.GetFiles(oldDir, "*", SearchOption.AllDirectories)
            .Select(f => (From: f, Rel: Path.GetRelativePath(oldDir, f)))
            .OrderBy(f => f.Rel.Equals(last, StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var (from, rel) in files)
        {
            var to = Path.Combine(newDir, rel.Replace(OldMarker, Apo.ApoConfig.CreatedMarker));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            var tmp = to + ".tmp";
            File.Copy(from, tmp, overwrite: true);
            if (!File.ReadAllBytes(from).AsSpan().SequenceEqual(File.ReadAllBytes(tmp)))
                throw new IOException($"The copy of {rel} doesn't match the original.");
            File.Move(tmp, to, overwrite: true);
        }

        // Everything is safely across. Leftovers here are harmless, so failing to tidy up isn't an error.
        try
        {
            foreach (var (from, _) in files) File.Delete(from);
            Directory.Delete(oldDir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return true;
    }

    /// <summary>Removes Clearcut's "start with Windows" entry. MintMic adds its own when the setting is on.</summary>
    public static void DropStartup()
    {
        const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(run, true);
            if (key?.GetValue(OldName) is not string command || !command.Contains("Clearcut.exe", StringComparison.OrdinalIgnoreCase)) return;
            key.DeleteValue(OldName, false);
            // If it was switched off in Task Manager, keep it switched off under the new name.
            using var state = Registry.CurrentUser.OpenSubKey(approved, true);
            if (state?.GetValue(OldName) is byte[] choice)
            {
                state.SetValue(StartupEntry.Name, choice, RegistryValueKind.Binary);
                state.DeleteValue(OldName, false);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
    }
}
