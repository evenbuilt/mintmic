using Microsoft.Win32;

namespace MintMic.Audio;

public enum MicPrivacy { Allowed, BlockedForDevice, BlockedForApps, BlockedForDesktopApps }

/// <summary>Reads the Windows microphone privacy switches.</summary>
public static class MicAccess
{
    const string Path = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    public static MicPrivacy Check()
    {
        if (Read(Registry.LocalMachine, Path) == "Deny") return MicPrivacy.BlockedForDevice;
        if (Read(Registry.CurrentUser, Path) == "Deny") return MicPrivacy.BlockedForApps;
        if (Read(Registry.CurrentUser, Path + @"\NonPackaged") == "Deny") return MicPrivacy.BlockedForDesktopApps;
        return MicPrivacy.Allowed;
    }

    static string? Read(RegistryKey root, string path)
    {
        try
        {
            using var key = root.OpenSubKey(path);
            return key?.GetValue("Value") as string;
        }
        catch
        {
            return null;
        }
    }
}
