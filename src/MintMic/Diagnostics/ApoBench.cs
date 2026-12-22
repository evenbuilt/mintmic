using System.Diagnostics;
using System.IO;
using System.Text;
using MintMic.Apo;

namespace MintMic.Diagnostics;

/// <summary>
/// Runs samples through Equalizer APO's own engine offline, using the Benchmark.exe it installs.
/// The chain is written under a made-up mic id, so no real device hears it.
/// </summary>
public sealed class ApoBench : IDisposable
{
    public const string FakeId = "{0.0.1.00000000}.{c1ea2c07-0000-4000-8000-00000000d1a6}";
    readonly ApoInstall _install;
    readonly string _mintMicTxt;
    readonly string? _original;
    string? _written;

    public static bool Available => ApoInfo.FindInstall() is { } i && File.Exists(Exe(i)) && ApoInfo.CanWrite(i)
                                    && new ApoConfig(i, Path.GetTempPath()).IsHooked();

    static string Exe(ApoInstall i) => Path.Combine(i.InstallPath, "Benchmark.exe");

    public ApoBench()
    {
        _install = ApoInfo.FindInstall() ?? throw new InvalidOperationException("Equalizer APO isn't installed.");
        _mintMicTxt = Path.Combine(_install.ConfigPath, MintMicFile.FileName);
        _original = File.Exists(_mintMicTxt) ? File.ReadAllText(_mintMicTxt) : null;
    }

    /// <summary>
    /// Processes mono samples in 10 ms blocks, as Windows does live. Benchmark.exe writes 16-bit files, which
    /// would round quiet sound to zero, so the result is turned up on the way out and back down here.
    /// </summary>
    public float[] Run(float[] mono, int fs, MicChain? chain, int block = 480)
    {
        double peak = 20 * Math.Log10(mono.Length == 0 ? 1e-9 : mono.Max(Math.Abs) + 1e-9);
        for (double up = Math.Clamp(Math.Floor(-peak), 0, 60); ; up -= 12)
        {
            var y = RunOnce(mono, fs, chain, block, up);
            if (up > -24 && y.Any(v => Math.Abs(v) > 0.99f)) continue; // too much: it clipped
            float down = (float)Math.Pow(10, -up / 20);
            for (int i = 0; i < y.Length; i++) y[i] *= down;
            return y;
        }
    }

    float[] RunOnce(float[] mono, int fs, MicChain? chain, int block, double upDb)
    {
        var use = (chain ?? new MicChain(FakeId, "Bench", Array.Empty<Analysis.EqBand>(), 0, null)) with { EndpointId = FakeId };
        var section = MintMicFile.Render(new[] { (use, ChainUse.Active) }, PluginPaths.Install(_install.ConfigPath, new[] { use }))
                      + FormattableString.Invariant($"Preamp: {upDb:0.0} dB\r\n");
        // The user's own sections stay first and unchanged, so their mic keeps its sound throughout.
        _written = (_original ?? "") + "\r\n" + section;
        File.WriteAllText(_mintMicTxt, _written);

        var dir = Directory.CreateTempSubdirectory("mintmic-bench").FullName;
        try
        {
            string input = Path.Combine(dir, "in.wav"), output = Path.Combine(dir, "out.wav");
            WriteWav(input, mono, fs);
            var info = new ProcessStartInfo(Exe(_install))
            {
                RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, WorkingDirectory = dir,
            };
            foreach (var a in new[] { "-i", input, "-o", output, "--batchsize", block.ToString(), "--guid", ApoInfo.EndpointGuid(FakeId), "--nopause", "-v" })
                info.ArgumentList.Add(a);
            using var p = Process.Start(info)!;
            var error = p.StandardError.ReadToEndAsync();
            LastLog = p.StandardOutput.ReadToEnd() + error.Result;
            p.WaitForExit();
            if (!File.Exists(output)) throw new InvalidOperationException("Benchmark.exe wrote no output:\n" + LastLog);
            return ReadWav(output);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    public string LastLog { get; private set; } = "";

    public void Dispose()
    {
        // If MintMic itself wrote in the meantime, its version is the right one to keep.
        if (_written is null || !File.Exists(_mintMicTxt) || File.ReadAllText(_mintMicTxt) != _written) return;
        if (_original is null) File.Delete(_mintMicTxt);
        else File.WriteAllText(_mintMicTxt, _original);
    }

    public static void WriteWav(string path, float[] x, int fs)
    {
        using var w = new BinaryWriter(File.Create(path));
        int bytes = x.Length * 4;
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)3); w.Write((short)1);
        w.Write(fs); w.Write(fs * 4); w.Write((short)4); w.Write((short)32);
        w.Write("data"u8); w.Write(bytes);
        foreach (var v in x) w.Write(v);
    }

    /// <summary>First channel of a PCM or float WAV.</summary>
    public static float[] ReadWav(string path)
    {
        var b = File.ReadAllBytes(path);
        int at = 12, ch = 1, bits = 32, format = 3;
        while (at + 8 <= b.Length)
        {
            var id = Encoding.ASCII.GetString(b, at, 4);
            int len = BitConverter.ToInt32(b, at + 4);
            int body = at + 8;
            if (id == "fmt ")
            {
                format = BitConverter.ToUInt16(b, body);
                ch = BitConverter.ToInt16(b, body + 2);
                bits = BitConverter.ToInt16(b, body + 14);
                if (format == 0xFFFE) format = BitConverter.ToUInt16(b, body + 24);
            }
            else if (id == "data")
            {
                if (len < 0 || body + len > b.Length) len = b.Length - body;
                int bps = bits / 8, n = len / (bps * ch);
                var x = new float[n];
                for (int i = 0; i < n; i++)
                {
                    int o = body + i * bps * ch;
                    x[i] = format == 3 && bps == 4 ? BitConverter.ToSingle(b, o)
                        : bps == 2 ? BitConverter.ToInt16(b, o) / 32768f
                        : bps == 3 ? ((b[o] << 8) | (b[o + 1] << 16) | (b[o + 2] << 24)) / 2147483648f
                        : BitConverter.ToInt32(b, o) / 2147483648f;
                }
                return x;
            }
            at = body + len + (len & 1);
        }
        throw new InvalidDataException("No audio in " + path);
    }
}
