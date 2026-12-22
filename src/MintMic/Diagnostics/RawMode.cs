using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace MintMic.Diagnostics;

/// <summary>Opens an audio client in Windows' raw mode, which NAudio has no call for.</summary>
static class RawMode
{
    static readonly Guid AudioClient2 = new("726778CD-F60A-4EDA-82DE-E47610CD78AA");

    public static AudioClient Open(string deviceId)
    {
        var enumerator = (IEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
        try
        {
            Marshal.ThrowExceptionForHR(enumerator.GetDevice(deviceId, out var device));
            try
            {
                var iid = AudioClient2;
                Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var o));
                var p = new Properties { Size = Marshal.SizeOf<Properties>(), Options = 1 /* AUDCLNT_STREAMOPTIONS_RAW */ };
                Marshal.ThrowExceptionForHR(((IClient2)o).SetClientProperties(ref p));
                return new AudioClient((IAudioClient)o);
            }
            finally { Marshal.ReleaseComObject(device); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Properties { public int Size, Offload, Category, Options; }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IntPtr device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }

    // IAudioClient's twelve methods come first; only SetClientProperties is ever called here.
    [ComImport, Guid("726778CD-F60A-4EDA-82DE-E47610CD78AA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IClient2
    {
        void _1(); void _2(); void _3(); void _4(); void _5(); void _6();
        void _7(); void _8(); void _9(); void _10(); void _11(); void _12();
        [PreserveSig] int IsOffloadCapable(int category, out int capable);
        [PreserveSig] int SetClientProperties(ref Properties properties);
    }
}
