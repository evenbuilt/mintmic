using System.Runtime.InteropServices;
using MintMic.Analysis;
using MintMic.Apo;

namespace MintMic.Audio;

/// <summary>
/// Runs a recording in memory through a chain exactly as Equalizer APO would run it live, with the same two plugins,
/// so a profile can be heard on a voice before it's used. Nothing on the mic changes and nothing is written.
/// </summary>
public static class OfflineChain
{
    const int Block = 480;

    /// <param name="pluginDir">Where MintMic keeps its own copies of the plugins for this. Never the ones Windows runs.</param>
    /// <param name="chain">Noise removal is only in it when the clip is at 48 kHz.</param>
    public static float[] Run(float[] clip, int sampleRate, MicChain chain, string pluginDir)
    {
        // Room at the end for what the plugins hold back, which is then taken off the start.
        int late = (int)Math.Round(chain.LatencyMs * sampleRate / 1000);
        var x = new float[(clip.Length + late + Block - 1) / Block * Block];
        clip.CopyTo(x, 0);

        bool Cleanup(EqBand b) => b.Kind == FilterKind.HighPass || b.Purpose == Tuner.HumPurpose;
        Filter(x, chain.Bands.Where(Cleanup), sampleRate, 0);
        if (chain.Noise is { } n) Plugin(x, sampleRate, RnNoise.Install(pluginDir), RnNoise.Chunk(n));
        if (chain.Before is { DoesNothing: false } before) Plugin(x, sampleRate, VoicePlugin.Install(pluginDir), VoicePlugin.Chunk(before));
        Filter(x, chain.Bands.Where(b => !Cleanup(b)), sampleRate, chain.PreampDb);
        if (chain.After is { DoesNothing: false } after) Plugin(x, sampleRate, VoicePlugin.Install(pluginDir), VoicePlugin.Chunk(after));
        return x.AsSpan(late, clip.Length).ToArray();
    }

    static void Filter(float[] x, IEnumerable<EqBand> bands, int fs, double gainDb)
    {
        var filters = bands.Select(b => b.ToBiquad(fs)).ToList();
        float gain = (float)Math.Pow(10, gainDb / 20);
        for (int i = 0; i < x.Length; i++)
        {
            float v = x[i];
            foreach (var f in filters) v = f.Process(v);
            x[i] = v * gain;
        }
    }

    // ---------------------------------------------------------------- the smallest possible VST 2 host

    // Only ever given the two plugins inside MintMic, checked against their hashes just before.
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate nint Host(nint effect, int op, int index, nint value, nint data, float opt);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate nint Main(Host host);

    const int Open = 0, Close = 1, SetRate = 10, SetBlock = 11, Mains = 12, SetChunk = 24;
    const int Dispatcher = 8, ProcessReplacing = 120, Magic = 0x56737450;

    static readonly object OneAtATime = new();

    static unsafe void Plugin(float[] x, int fs, string dll, byte[] settings)
    {
        lock (OneAtATime)
        {
            Host host = (_, op, _, _, _, _) => op switch { 1 => 2400, 16 => fs, 17 => Block, _ => 0 };
            nint module = NativeLibrary.Load(dll);
            nint e = 0;
            try
            {
                e = Marshal.GetDelegateForFunctionPointer<Main>(NativeLibrary.GetExport(module, "VSTPluginMain"))(host);
                if (e == 0 || *(int*)e != Magic) throw new InvalidOperationException("The plugin didn't start.");
                var dispatch = (delegate* unmanaged[Cdecl]<nint, int, int, nint, nint, float, nint>)*(nint*)(e + Dispatcher);
                var process = (delegate* unmanaged[Cdecl]<nint, float**, float**, int, void>)*(nint*)(e + ProcessReplacing);
                dispatch(e, Open, 0, 0, 0, 0);
                dispatch(e, SetRate, 0, 0, 0, fs);
                dispatch(e, SetBlock, 0, Block, 0, 0);
                fixed (byte* p = settings) dispatch(e, SetChunk, 0, settings.Length, (nint)p, 0);
                dispatch(e, Mains, 0, 1, 0, 0);
                var y = new float[Block];
                fixed (float* input = x)
                fixed (float* output = y)
                {
                    for (int i = 0; i + Block <= x.Length; i += Block)
                    {
                        float* a = input + i, b = output;
                        process(e, &a, &b, Block);
                        y.CopyTo(x, i);
                    }
                }
                dispatch(e, Mains, 0, 0, 0, 0);
                dispatch(e, Close, 0, 0, 0, 0);
            }
            finally
            {
                NativeLibrary.Free(module);
                GC.KeepAlive(host);
            }
        }
    }
}
