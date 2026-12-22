using System.Diagnostics;
using System.IO;
using MintMic.Apo;
using MintMic.Audio;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace MintMic.Diagnostics;

/// <summary>One thing outside the recordings that can cause buzzing, and whether it does here.</summary>
public sealed record Check(string Name, bool Ok, string Text);

/// <summary>Looks at the setup around the mic. Read-only.</summary>
public static class Surroundings
{
    public static IReadOnlyList<Check> Look(MicInfo mic, ApoInstall? install)
    {
        var list = new List<Check>
        {
            mic.SampleRate == 48000
                ? new("Sample rate", true, "48 kHz, what noise removal needs")
                : new("Sample rate", false, $"{mic.SampleRate / 1000.0:0.#} kHz. Noise removal needs 48 kHz."),
            ListensToItself(mic.Id)
                ? new("Playing through speakers", false, "\"Listen to this device\" is on in Windows. Turn it off.")
                : new("Playing through speakers", true, "Off"),
        };

        if (Volume(mic.Id) is { } v)
            list.Add(v.Db > 6
                ? new("Windows mic level", false, $"{v.Percent:0}%, which adds {v.Db:0} dB of gain and noise")
                : new("Windows mic level", true, $"{v.Percent:0}%"));

        int copies = OtherCopies();
        list.Add(copies == 0
            ? new("Other copies running", true, "None")
            : new("Other copies running", false, $"{copies} more MintMic running. Quit it."));

        if (install is not null && ApoInfo.StateFor(mic.Id, install) == ApoDeviceState.OnDevice)
        {
            var extra = OtherLines(install);
            list.Add(extra.Count == 0
                ? new("Other Equalizer APO lines", true, "None")
                : new("Other Equalizer APO lines", false, "Also on your mic: " + string.Join(", ", extra)));
        }

        var apps = CleaningApps();
        list.Add(apps.Count == 0
            ? new("Apps that also clean audio", true, "None running")
            : new("Apps that also clean audio", false, string.Join(", ", apps) + " running. Turn off noise suppression there."));
        return list;
    }

    static bool ListensToItself(string id)
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\{ApoInfo.EndpointGuid(id)}\Properties");
            // A serialized VT_BOOL: 8 bytes of header, then 0xFFFF for true.
            return key?.GetValue("{24dbb0fc-9311-4b3d-9cf0-18ff155639d4},1") is byte[] { Length: >= 10 } b && b[8] != 0;
        }
        catch { return false; }
    }

    static (double Percent, double Db)? Volume(string id)
    {
        try
        {
            using var e = new MMDeviceEnumerator();
            using var d = e.GetDevice(id);
            return (d.AudioEndpointVolume.MasterVolumeLevelScalar * 100, d.AudioEndpointVolume.MasterVolumeLevel);
        }
        catch { return null; }
    }

    static int OtherCopies()
    {
        using var self = Process.GetCurrentProcess();
        return Process.GetProcessesByName("MintMic").Count(p => { using (p) return p.Id != self.Id; });
    }

    static List<string> CleaningApps()
    {
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Discord"] = "Discord", ["NVIDIA Broadcast"] = "NVIDIA Broadcast", ["krisp"] = "Krisp",
            ["obs64"] = "OBS", ["voicemeeter"] = "Voicemeeter", ["voicemeeterpro"] = "Voicemeeter", ["voicemeeter8x64"] = "Voicemeeter",
            ["SteelSeriesSonar"] = "SteelSeries Sonar", ["WaveLink"] = "Wave Link",
        };
        return known.Where(k => Process.GetProcessesByName(k.Key) is { Length: > 0 } found && Dispose(found))
            .Select(k => k.Value).Distinct().ToList();

        static bool Dispose(Process[] all) { foreach (var p in all) p.Dispose(); return true; }
    }

    /// <summary>Active lines in config.txt that aren't MintMic's. Equalizer APO applies them to every device it's on.</summary>
    static List<string> OtherLines(ApoInstall install)
    {
        try
        {
            return File.ReadAllLines(install.ConfigTxt)
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith('#') && l.Contains(':'))
                .Where(l => !l.Equals(ApoConfig.IncludeLine, StringComparison.OrdinalIgnoreCase))
                .Where(l => !IsFlat(l))
                .Select(l => l.Length > 32 ? l[..32] + "…" : l)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(); }
    }

    /// <summary>A graphic EQ with every band at zero does nothing.</summary>
    static bool IsFlat(string line) =>
        line.StartsWith("GraphicEQ:", StringComparison.OrdinalIgnoreCase) &&
        line[10..].Split(';').All(p => p.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: 2 } a &&
                                       double.TryParse(a[1], System.Globalization.CultureInfo.InvariantCulture, out var g) && g == 0);
}
