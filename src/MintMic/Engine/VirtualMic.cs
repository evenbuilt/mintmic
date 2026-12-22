using MintMic.Audio;
using NAudio.CoreAudioApi;

namespace MintMic.Engine;

/// <summary>A pair of endpoints that are two ends of one cable: MintMic plays into one, apps record from the other.</summary>
/// <param name="Name">What people pick in their apps.</param>
public sealed record VirtualMic(string PlayId, string RecordId, string Name);

/// <summary>
/// The driver behind the virtual mic. This is the only thing that knows which one it is, so moving to a driver of
/// MintMic's own means writing one more of these.
/// </summary>
public interface IVirtualMicDriver
{
    /// <summary>Its name, and who made it. Shown wherever people meet it.</summary>
    string Name { get; }
    string Maker { get; }
    string Website { get; }
    string DownloadUrl { get; }
    /// <summary>How to install it, for a mic called <paramref name="Name"/>.</summary>
    IReadOnlyList<string> Steps { get; }
    /// <summary>Null when it isn't installed, or switched off in Windows.</summary>
    VirtualMic? Find();
    /// <summary>One of this driver's own recording endpoints, which must never be offered as a real mic.</summary>
    bool Owns(string deviceName);
}

/// <summary>
/// VB-CABLE by VB-Audio. Its terms let it be passed along unchanged, as long as people can see that it is VB-Audio's
/// and donationware. So it keeps its own name here, and MintMic doesn't install it by itself.
/// </summary>
public sealed class VbCable : IVirtualMicDriver
{
    // The names of the device itself, not of its endpoints: those can be renamed by anyone in Windows.
    const string Device = "VB-Audio Virtual Cable";

    public string Name => "VB-CABLE";
    public string Maker => "VB-Audio";
    public string Website => "https://vb-audio.com/Cable/";
    public string DownloadUrl => Website;

    public IReadOnlyList<string> Steps { get; } = new[]
    {
        "Download the VB-CABLE driver for Windows and extract the whole zip.",
        "Right-click VBCABLE_Setup_x64, choose Run as administrator, then Install Driver.",
        "Restart your PC, then open MintMic again.",
    };

    public bool Owns(string deviceName) => deviceName.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase);

    public VirtualMic? Find()
    {
        try
        {
            using var all = new MMDeviceEnumerator();
            return End(all, DataFlow.Render) is { } play && End(all, DataFlow.Capture) is { } record
                ? new VirtualMic(play.Id, record.Id, record.Name) : null;
        }
        catch { return null; }
    }

    static (string Id, string Name)? End(MMDeviceEnumerator all, DataFlow flow)
    {
        (string Id, string Name)? found = null;
        foreach (var d in all.EnumerateAudioEndPoints(flow, DeviceState.Active))
            using (d)
                try
                {
                    if (!d.DeviceFriendlyName.Equals(Device, StringComparison.OrdinalIgnoreCase)) continue;
                    // It also has an input with 16 channels. The plain one is the right one.
                    if (found is null || found.Value.Name.Contains("16")) found = (d.ID, d.FriendlyName);
                }
                catch { /* going away right now */ }
        return found;
    }
}

public static class VirtualMics
{
#if DEBUG
    public static IVirtualMicDriver Driver { get; } = Dev.StandInCable.File is { } file ? new Dev.StandInCable(file) : new VbCable();
#else
    public static IVirtualMicDriver Driver { get; } = new VbCable();
#endif
}
