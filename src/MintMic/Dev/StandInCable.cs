#if DEBUG
using System.IO;
using MintMic.Engine;

namespace MintMic.Dev;

/// <summary>
/// Debug only: any two endpoints as the two ends of the virtual mic, so the engine can be tried on a PC without
/// VB-CABLE. MINTMIC_CABLE names a file with "play id|record id"; no file means not installed. The engine plays
/// silence then, so no real speaker ever plays the mic.
/// </summary>
sealed class StandInCable(string file) : IVirtualMicDriver
{
    readonly VbCable _real = new();

    public static string? File { get; } = Environment.GetEnvironmentVariable("MINTMIC_CABLE") is { Length: > 0 } f ? f : null;

    public string Name => _real.Name;
    public string Maker => _real.Maker;
    public string Website => _real.Website;
    public string DownloadUrl => _real.DownloadUrl;
    public IReadOnlyList<string> Steps => _real.Steps;
    public bool Owns(string deviceName) => _real.Owns(deviceName);

    public VirtualMic? Find() =>
        System.IO.File.Exists(file) && System.IO.File.ReadAllText(file).Trim().Split('|') is [var play, var record]
            ? new VirtualMic(play, record, "CABLE Output (VB-Audio Virtual Cable)") : null;
}
#endif
