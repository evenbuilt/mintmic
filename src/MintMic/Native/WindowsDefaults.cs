using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace MintMic.Native;

/// <summary>The devices Windows uses when an app doesn't ask for one: a pair for sound, a pair for calls.</summary>
public interface IWindowsDefaults
{
    /// <summary>Null when there is none.</summary>
    string? Get(bool mic, bool calls);
    /// <summary>False when Windows refuses, or the device isn't there.</summary>
    bool Set(string id, bool calls);
    bool IsThere(string id);
    /// <summary>Any connected device of that kind apart from this one.</summary>
    string? Another(bool mic, string butNot);
}

/// <summary>Knows nothing and changes nothing: for tests and dev runs.</summary>
public sealed class NoDefaults : IWindowsDefaults
{
    public string? Get(bool mic, bool calls) => null;
    public bool Set(string id, bool calls) => false;
    public bool IsThere(string id) => false;
    public string? Another(bool mic, string butNot) => null;
}

/// <summary>
/// The real ones, for this user. Windows has no official call to change them; this is the one its own sound settings
/// use, unchanged since Windows 7.
/// </summary>
public sealed class WindowsDefaults : IWindowsDefaults
{
    static T? With<T>(Func<MMDeviceEnumerator, T?> ask)
    {
        try
        {
            using var all = new MMDeviceEnumerator();
            return ask(all);
        }
        catch { return default; }
    }

    static DataFlow Flow(bool mic) => mic ? DataFlow.Capture : DataFlow.Render;

    public string? Get(bool mic, bool calls) => With(all =>
    {
        var role = calls ? Role.Communications : Role.Multimedia;
        if (!all.HasDefaultAudioEndpoint(Flow(mic), role)) return null;
        using var d = all.GetDefaultAudioEndpoint(Flow(mic), role);
        return d.ID;
    });

    public bool IsThere(string id) => With(all =>
    {
        using var d = all.GetDevice(id);
        return d.State == DeviceState.Active;
    });

    public string? Another(bool mic, string butNot) => With(all =>
    {
        string? found = null;
        foreach (var d in all.EnumerateAudioEndPoints(Flow(mic), DeviceState.Active))
            using (d) if (d.ID != butNot) found ??= d.ID;
        return found;
    });

    public bool Set(string id, bool calls)
    {
        if (!IsThere(id)) return false;
        object? o = null;
        try
        {
            o = new PolicyConfigClient();
            var policy = (IPolicyConfig)o;
            // "Default device" is two roles in Windows, always set together.
            return calls ? policy.SetDefaultEndpoint(id, Role.Communications) == 0
                : policy.SetDefaultEndpoint(id, Role.Console) == 0 && policy.SetDefaultEndpoint(id, Role.Multimedia) == 0;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { return false; }
        finally { if (o is not null) Marshal.ReleaseComObject(o); }
    }

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    class PolicyConfigClient { }

    // Only the last one is used; the others keep its place in the table.
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat();
        [PreserveSig] int GetDeviceFormat();
        [PreserveSig] int ResetDeviceFormat();
        [PreserveSig] int SetDeviceFormat();
        [PreserveSig] int GetProcessingPeriod();
        [PreserveSig] int SetProcessingPeriod();
        [PreserveSig] int GetShareMode();
        [PreserveSig] int SetShareMode();
        [PreserveSig] int GetPropertyValue();
        [PreserveSig] int SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, Role role);
    }
}
