using System.IO;
using Microsoft.Win32;

namespace MintMic.Apo;

/// <summary>Where Equalizer APO is installed and where its config lives.</summary>
public sealed record ApoInstall(string InstallPath, string ConfigPath, string? Version)
{
    public string ConfigTxt => Path.Combine(ConfigPath, "config.txt");

    /// <summary>Equalizer APO's own window for picking devices. 1.4 renamed it from Configurator to Device Selector.</summary>
    public string DeviceToolExe => Path.Combine(InstallPath, HasDeviceSelector ? "DeviceSelector.exe" : "Configurator.exe");
    public string DeviceToolName => HasDeviceSelector ? "Device Selector" : "Configurator";
    bool HasDeviceSelector => File.Exists(Path.Combine(InstallPath, "DeviceSelector.exe"));
}

public enum ApoDeviceState
{
    /// <summary>Equalizer APO isn't installed on this PC.</summary>
    NotInstalled,
    /// <summary>Installed, but not enabled for this mic in the Configurator.</summary>
    NotOnDevice,
    /// <summary>Enabled for this mic in the registry. Windows may still need a restart to load it.</summary>
    OnDevice,
}

/// <summary>
/// Reads Equalizer APO's own registry records. Everything here is read-only.
/// The value names and GUIDs come from Equalizer APO's source (DeviceAPOInfo.cpp,
/// helpers/RegistryHelper.h, Setup.nsi).
/// </summary>
public static class ApoInfo
{
    const string AppKey = @"SOFTWARE\EqualizerAPO";
    const string CaptureKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture";

    static readonly Guid PreMixGuid = new("EACD2258-FCAC-4FF4-B36D-419E924A6D79");
    static readonly Guid PostMixGuid = new("EC1CC9CE-FAED-4822-828A-82A81A6F018F");

    // FxProperties slots where an audio processing object can be registered.
    static readonly string[] FxSlots =
    {
        "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},1",  // LFX
        "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},2",  // GFX
        "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},5",  // SFX
        "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},6",  // MFX
        "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},7",  // EFX
        "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},13", // SFX list
        "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},14", // MFX list
        "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},15", // EFX list
    };

    const string DisableEnhancements = "{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5";

    static RegistryKey Hklm() => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

    public static ApoInstall? FindInstall()
    {
#if DEBUG
        // Dev runs write to a throwaway copy of the config folder instead of the real one.
        if (Environment.GetEnvironmentVariable("MINTMIC_APO_DIR") is { Length: > 0 } dev) return new ApoInstall(dev, dev, "dev");
#endif
        try
        {
            using var key = Hklm().OpenSubKey(AppKey);
            if (key?.GetValue("InstallPath") is not string install || !Directory.Exists(install)) return null;
            var config = key.GetValue("ConfigPath") as string;
            if (string.IsNullOrWhiteSpace(config)) config = Path.Combine(install, "config");
            if (!Directory.Exists(config)) return null;
            var version = key.GetValue("Version") as string ?? ReadFileVersion(Path.Combine(install, "EqualizerAPO.dll"));
            return new ApoInstall(install, config, version);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    static string? ReadFileVersion(string path)
    {
        try { return File.Exists(path) ? System.Diagnostics.FileVersionInfo.GetVersionInfo(path).ProductVersion : null; }
        catch { return null; }
    }

    /// <summary>The "{guid}" part of an MMDevice endpoint id such as "{0.0.1.00000000}.{guid}".</summary>
    public static string EndpointGuid(string endpointId)
    {
        int dot = endpointId.LastIndexOf('.');
        var tail = dot >= 0 ? endpointId[(dot + 1)..] : endpointId;
        return tail.Trim().ToLowerInvariant();
    }

    public static ApoDeviceState StateFor(string endpointId, ApoInstall? install = null)
    {
        install ??= FindInstall();
        if (install is null) return ApoDeviceState.NotInstalled;
        try
        {
            using var fx = Hklm().OpenSubKey($@"{CaptureKey}\{EndpointGuid(endpointId)}\FxProperties");
            if (fx is null) return ApoDeviceState.NotOnDevice;
            foreach (var slot in FxSlots)
            {
                foreach (var text in Values(fx.GetValue(slot)))
                {
                    if (Guid.TryParse(text, out var g) && (g == PreMixGuid || g == PostMixGuid))
                        return ApoDeviceState.OnDevice;
                }
            }
            return ApoDeviceState.NotOnDevice;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return ApoDeviceState.NotOnDevice;
        }
    }

    /// <summary>"Disable all enhancements" is ticked for this mic, which stops Equalizer APO too.</summary>
    public static bool EnhancementsDisabled(string endpointId)
    {
        try
        {
            using var fx = Hklm().OpenSubKey($@"{CaptureKey}\{EndpointGuid(endpointId)}\FxProperties");
            return fx?.GetValue(DisableEnhancements) is int v && v != 0;
        }
        catch { return false; }
    }

    static IEnumerable<string> Values(object? v) => v switch
    {
        string s => new[] { s },
        string[] list => list,
        _ => Array.Empty<string>(),
    };

    /// <summary>Equalizer APO's config folder is writable by normal users after a standard install.</summary>
    public static bool CanWrite(ApoInstall install)
    {
        var probe = Path.Combine(install.ConfigPath, $".mintmic-{Environment.ProcessId}.tmp");
        try
        {
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}
