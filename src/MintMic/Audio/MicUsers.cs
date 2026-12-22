using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace MintMic.Audio;

/// <summary>Which programs are recording from a device right now, by the names people know them by.</summary>
public static class MicUsers
{
    public static IReadOnlyList<string> Of(string deviceId)
    {
        var names = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        try
        {
            using var all = new MMDeviceEnumerator();
            using var device = all.GetDevice(deviceId);
            var sessions = device.AudioSessionManager.Sessions;
            for (int i = 0; i < sessions.Count; i++)
            {
                using var s = sessions[i];
                if (s.State != AudioSessionState.AudioSessionStateActive || s.IsSystemSoundsSession || s.GetProcessID == Environment.ProcessId) continue;
                if (NameOf((int)s.GetProcessID) is { } name) names.Add(name);
            }
        }
        catch { /* the device just went away */ }
        return names.ToList();
    }

    static string? NameOf(int id)
    {
        try
        {
            using var p = Process.GetProcessById(id);
            try { if (p.MainModule?.FileVersionInfo.FileDescription is { Length: > 0 and < 40 } said) return said.Trim(); }
            catch { /* a game or a protected program: its file name will do */ }
            return p.ProcessName;
        }
        catch { return null; }
    }
}
