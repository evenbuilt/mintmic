using System.Text;
using NAudio.CoreAudioApi;

namespace MintMic.Audio;

public enum MicKind { Mic, Headset, LineIn }

/// <summary>A connected capture device, described in human terms.</summary>
public sealed record MicInfo(
    string Id,
    string Name,
    string FullName,
    MicKind Kind,
    string Bus,
    int SampleRate,
    int Channels,
    bool IsDefault,
    bool IsMuted)
{
    /// <summary>For example "USB mic · 48 kHz" or "Bluetooth headset · 16 kHz".</summary>
    public string Detail
    {
        get
        {
            string kind = Kind switch { MicKind.Headset => "headset", MicKind.LineIn => "line in", _ => "mic" };
            string what = Bus.Length > 0 ? $"{Bus} {kind}" : char.ToUpperInvariant(kind[0]) + kind[1..];
            return SampleRate > 0 ? $"{what} · {SampleRate / 1000.0:0.#} kHz" : what;
        }
    }
}

/// <summary>Enumerates active Windows capture endpoints.</summary>
public static class MicCatalog
{
    // PKEY_AudioEndpoint_FormFactor
    static readonly PropertyKey FormFactorKey = new(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0);
    // PKEY_Device_EnumeratorName
    static readonly PropertyKey EnumeratorKey = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 24);
    // PKEY_Device_InstanceId of the endpoint's audio device
    static readonly PropertyKey ContainerDeviceKey = new(new Guid("b3f8fa53-0004-438e-9003-51a46e139bfc"), 2);

    public static List<MicInfo> GetActive()
    {
        using var enumerator = new MMDeviceEnumerator();
        string? defaultId = null;
        try
        {
            if (enumerator.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications))
            {
                using var def = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                defaultId = def.ID;
            }
        }
        catch
        {
            // No default is fine.
        }

        var list = new List<MicInfo>();
        var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
        foreach (var d in devices)
        {
            using (d)
            {
                try
                {
                    // The virtual mic is where MintMic's sound comes out. It must never go back in.
                    var mic = Describe(d, defaultId);
                    if (!Engine.VirtualMics.Driver.Owns(mic.FullName)) list.Add(mic);
                }
                catch { /* An endpoint that vanishes mid-enumeration is skipped. */ }
            }
        }

#if DEBUG
        // MINTMIC_DEMO_MICS=1 keeps the names of real mics out of screenshots.
        if (Environment.GetEnvironmentVariable("MINTMIC_DEMO_MICS") is not null)
            list = list.Select(m => m with { Name = m.IsDefault ? "Studio Mic" : "Wireless Headset" }).ToList();
#endif
        // If two endpoints share a device name (one interface, two inputs), use the full names.
        foreach (var group in list.GroupBy(m => m.Name).Where(g => g.Count() > 1).ToList())
            foreach (var m in group.ToList())
                list[list.IndexOf(m)] = m with { Name = m.FullName };

        return list
            .OrderByDescending(m => m.IsDefault)
            .ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    static MicInfo Describe(MMDevice d, string? defaultId)
    {
        string full = Safe(() => d.FriendlyName) ?? "Microphone";
        string name = Safe(() => d.DeviceFriendlyName) is { Length: > 0 } n ? n : full;

        var kind = MicKind.Mic;
        if (TryGet(d, FormFactorKey) is uint ff)
            kind = ff switch { 5 or 6 => MicKind.Headset, 2 => MicKind.LineIn, _ => MicKind.Mic };
        else if (TryGet(d, FormFactorKey) is int ffi)
            kind = ffi switch { 5 or 6 => MicKind.Headset, 2 => MicKind.LineIn, _ => MicKind.Mic };

        // Many USB headsets report a plain "Microphone" form factor; their name gives them away.
        if (kind == MicKind.Mic && (name.Contains("headset", StringComparison.OrdinalIgnoreCase)
                                    || name.Contains("headphone", StringComparison.OrdinalIgnoreCase)))
            kind = MicKind.Headset;

        string bus = BusOf(TryGet(d, EnumeratorKey) as string, TryGet(d, ContainerDeviceKey) as string);

        int rate = 0, channels = 0;
        try
        {
            var mix = d.AudioClient.MixFormat;
            rate = mix.SampleRate;
            channels = mix.Channels;
        }
        catch { }

        bool muted = false;
        try { muted = d.AudioEndpointVolume.Mute; } catch { }

        return new MicInfo(d.ID, name, full, kind, bus, rate, channels, d.ID == defaultId, muted);
    }

    static string BusOf(string? enumerator, string? instance)
    {
        string probe = ((enumerator ?? "") + "|" + (instance ?? "")).ToUpperInvariant();
        if (probe.Contains("BTH")) return "Bluetooth";
        if (probe.Contains("USB")) return "USB";
        if (probe.Contains("HDAUDIO") || probe.Contains("INTELAUDIO") || probe.Contains("ACPI")) return "Built-in";
        return "";
    }

    static object? TryGet(MMDevice d, PropertyKey key)
    {
        try
        {
            var props = d.Properties;
            return props.Contains(key) ? props[key].Value : null;
        }
        catch
        {
            return null;
        }
    }

    static string? Safe(Func<string> f)
    {
        try { return f(); } catch { return null; }
    }

    public static void SetMute(string id, bool mute)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var d = enumerator.GetDevice(id);
        d.AudioEndpointVolume.Mute = mute;
    }

    /// <summary>Null when the mic isn't there.</summary>
    public static bool? GetMute(string id)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var d = enumerator.GetDevice(id);
            if (d.State != DeviceState.Active) return null;
            return d.AudioEndpointVolume.Mute;
        }
        catch
        {
            return null;
        }
    }

#if DEBUG
    /// <summary>Every property of every active capture endpoint, for diagnostics.</summary>
    public static string Dump()
    {
        var sb = new StringBuilder();
        using var enumerator = new MMDeviceEnumerator();
        foreach (var d in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            using (d)
            {
                sb.AppendLine($"== {d.FriendlyName} | {d.DeviceFriendlyName} | {d.ID}");
                var ps = d.Properties;
                for (int i = 0; i < ps.Count; i++)
                {
                    var k = ps.Get(i);
                    string v;
                    try { v = ps.GetValue(i).Value?.ToString() ?? "null"; }
                    catch (Exception ex) { v = "<" + ex.GetType().Name + ">"; }
                    sb.AppendLine($"  {k.formatId},{k.propertyId} = {v}");
                }
            }
        }
        sb.AppendLine();
        foreach (var m in GetActive()) sb.AppendLine(m.ToString() + "  ->  " + m.Detail);
        return sb.ToString();
    }
#endif
}
