using NAudio.Wave;

namespace MintMic.Audio;

/// <summary>Turns raw WASAPI buffers in any common format into mono float samples.</summary>
public static class PcmReader
{
    static readonly Guid FloatSubtype = new("00000003-0000-0010-8000-00aa00389b71");

    public static bool IsFloat(WaveFormat f) =>
        f.Encoding == WaveFormatEncoding.IeeeFloat ||
        (f.Encoding == WaveFormatEncoding.Extensible && f is WaveFormatExtensible x && x.SubFormat == FloatSubtype);

    /// <summary>
    /// Mixes to mono. Channels that are effectively dead (common on audio interfaces
    /// where the mic is on input 1 only) are left out, so they don't halve the level.
    /// </summary>
    public static int ToMono(byte[] src, int bytes, WaveFormat f, ref float[] dst)
    {
        int ch = Math.Max(1, f.Channels);
        int bps = f.BitsPerSample / 8;
        int frameBytes = ch * bps;
        if (bps == 0) return 0;
        int frames = bytes / frameBytes;
        if (dst.Length < frames) dst = new float[Math.Max(frames, dst.Length * 2)];
        bool isFloat = IsFloat(f);

        if (ch == 1)
        {
            for (int i = 0; i < frames; i++) dst[i] = Read(src, i * bps, bps, isFloat);
            return frames;
        }

        Span<double> energy = stackalloc double[Math.Min(ch, 32)];
        int counted = Math.Min(ch, 32);
        for (int i = 0; i < frames; i++)
        {
            int o = i * frameBytes;
            for (int c = 0; c < counted; c++)
            {
                float s = Read(src, o + c * bps, bps, isFloat);
                energy[c] += s * s;
            }
        }
        double strongest = 0;
        for (int c = 0; c < counted; c++) strongest = Math.Max(strongest, energy[c]);
        Span<bool> use = stackalloc bool[counted];
        int used = 0;
        for (int c = 0; c < counted; c++)
        {
            use[c] = strongest == 0 || energy[c] >= strongest * 0.01;
            if (use[c]) used++;
        }
        float inv = 1f / Math.Max(1, used);
        for (int i = 0; i < frames; i++)
        {
            int o = i * frameBytes;
            float sum = 0;
            for (int c = 0; c < counted; c++)
                if (use[c]) sum += Read(src, o + c * bps, bps, isFloat);
            dst[i] = sum * inv;
        }
        return frames;
    }

    static float Read(byte[] b, int o, int bps, bool isFloat) => bps switch
    {
        4 when isFloat => BitConverter.ToSingle(b, o),
        8 when isFloat => (float)BitConverter.ToDouble(b, o),
        2 => (short)(b[o] | (b[o + 1] << 8)) / 32768f,
        3 => ((b[o] << 8) | (b[o + 1] << 16) | (b[o + 2] << 24)) / 2147483648f,
        4 => BitConverter.ToInt32(b, o) / 2147483648f,
        1 => (b[o] - 128) / 128f,
        _ => 0f,
    };
}
