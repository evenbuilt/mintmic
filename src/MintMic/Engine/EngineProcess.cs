using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using MintMic.Apo;

namespace MintMic.Engine;

public enum EngineState
{
    /// <summary>Nothing to do: no mic is tuned.</summary>
    Off,
    Starting,
    Running,
    MicGone,
    /// <summary>Windows' privacy settings keep apps from the mic.</summary>
    MicBlocked,
    MicBusy,
    /// <summary>The virtual mic isn't there.</summary>
    OutputGone,
    /// <summary>It can't start, or a device refuses for a reason nobody knows.</summary>
    Failed,
}

/// <summary>What the engine measured over the last second.</summary>
/// <param name="DelayMs">How much later the voice leaves MintMic. The virtual mic's driver comes on top.</param>
/// <param name="CpuPercent">Share of one processor core.</param>
/// <param name="Gaps">Times the sound broke off since the engine opened the mic.</param>
public sealed record EngineStats(double DelayMs, double CpuPercent, int Gaps, long Frames);

/// <summary>
/// The sound engine: a small separate program (native\mintmic-engine) that takes the real mic, runs MintMic's stages
/// and plays the result into the virtual mic. It is told what to do over its input, one line at a time, and ends by
/// itself when MintMic does. If it ever crashes it is started again.
/// </summary>
public sealed class EngineProcess : IDisposable
{
    const string Resource = "MintMic.Engine.mintmic-engine.exe", Licenses = "MintMic.Engine.LICENSES.txt";

    readonly string _dir;
    readonly object _gate = new();
    Process? _process;
    string? _open;
    string _sound = EngineSound.Off;
    bool _studio;
    int _crashes;
    long _startedAt;
    bool _disposed;

    public EngineProcess(string dir) => _dir = dir;

    public EngineState State { get; private set; }
    public EngineStats? Stats { get; private set; }
    public string? Detail { get; private set; }

    /// <summary>The state changed. Comes from any thread.</summary>
    public event Action? Changed;

    /// <summary>It stopped unexpectedly and is on its way back.</summary>
    public event Action? Crashed;

    static readonly Lazy<string> Sha256 = new(() =>
    {
        using var s = PluginFiles.Resource(Resource);
        return Convert.ToHexString(SHA256.HashData(s));
    });

    /// <summary>
    /// The engine with the bigger noise removal. The installer puts it next to MintMic for those who asked for it; it's
    /// too big to carry along for everyone.
    /// </summary>
    public static string StudioPath { get; } = Path.Combine(AppContext.BaseDirectory, "mintmic-engine-studio.exe");

    /// <summary>Whether studio noise removal is on this PC.</summary>
    public static bool HasStudio => File.Exists(StudioPath);

    /// <summary>Puts the program in place, checked against the copy inside MintMic, and returns its path.</summary>
    /// <exception cref="ApoWriteException">The folder can't be written.</exception>
    public static string Install(string dir)
    {
        try
        {
            string name = $"mintmic-engine-{Sha256.Value[..8].ToLowerInvariant()}.exe";
            var path = PluginFiles.Place(dir, Resource, name, Sha256.Value);
            var licenses = Path.Combine(dir, "LICENSES.txt");
            if (!File.Exists(licenses))
            {
                using var from = PluginFiles.Resource(Licenses);
                using var to = File.Create(licenses);
                from.CopyTo(to);
            }
            foreach (var old in Directory.GetFiles(dir, "mintmic-engine-*.exe").Where(f => f != path))
                try { File.Delete(old); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new ApoWriteException("Couldn't set up MintMic's sound engine.", ex);
        }
    }

    // ---------------------------------------------------------------- what it should do

    /// <summary>Takes this mic into that virtual mic with this sound, starting the engine if needed.</summary>
    /// <exception cref="ApoWriteException">The engine can't be put in place or started.</exception>
    public void Run(string micId, string playId, string sound, bool studio = false)
    {
        lock (_gate)
        {
            if (_disposed) return;
            string open = $"open {micId}\t{playId}";
            bool sameSound = _sound == sound, sameDevices = _open == open;
            (_open, _sound) = (open, sound);
            // Another program does it from here on. The voice is gone for a moment.
            if (_studio != studio) End();
            _studio = studio;
            if (_process is null)
            {
                Start();
                return;
            }
            // The sound first, so the new mic never plays with the old one's.
            if (!sameSound) Send("sound " + sound);
            if (sameDevices) return;
            Send(open);
            Set(EngineState.Starting);
        }
    }

    /// <summary>Closes the mic and ends the engine.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _open = null;
            End();
            Set(EngineState.Off);
        }
    }

    /// <summary>A device came or went: try again now instead of in a moment.</summary>
    public void Retry()
    {
        lock (_gate) if (_process is not null && State is not (EngineState.Running or EngineState.Off)) Send("retry");
    }

    // ---------------------------------------------------------------- the process

    void Start()
    {
        var path = _studio && HasStudio ? StudioPath : Install(_dir);
        try
        {
            var p = new Process
            {
                StartInfo = new ProcessStartInfo(path)
                {
                    UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _dir,
                    RedirectStandardInput = true, RedirectStandardOutput = true,
                },
                EnableRaisingEvents = true,
            };
            p.OutputDataReceived += (_, e) => { if (e.Data is { } line) Heard(p, line); };
            // .NET raises this holding a lock on the process, and End() asks the process things while holding ours.
            // Handled right here, the two could wait for each other forever.
            p.Exited += (_, _) => ThreadPool.QueueUserWorkItem(_ => OnExited(p));
            p.Start();
            _process = p;
            _startedAt = Stopwatch.GetTimestamp();
            // Sound wins over background work even when a game keeps every core busy.
            try { p.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
            p.BeginOutputReadLine();
            Set(EngineState.Starting);
#if DEBUG
            if (Dev.StandInCable.File is not null) Send("quiet on");
#endif
            Send("sound " + _sound);
            if (_open is { } open) Send(open);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            _process = null;
            Set(EngineState.Failed, ex.Message);
            throw new ApoWriteException("MintMic's sound engine couldn't start. Antivirus software may be holding it back.", ex);
        }
    }

    void Send(string line)
    {
        try
        {
            _process?.StandardInput.Write(line + "\n");
            _process?.StandardInput.Flush();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { /* it just ended; OnExited takes over */ }
    }

    void End()
    {
        if (_process is not { } p) return;
        _process = null;
        Stats = null;
        try
        {
            p.StandardInput.Close(); // its signal to stop
            if (!p.WaitForExit(1500)) p.Kill();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        p.Dispose();
    }

    async void OnExited(Process p)
    {
        int wait;
        lock (_gate)
        {
            if (p != _process) return; // ended on purpose
            _process = null;
            Stats = null;
            p.Dispose();
            // One that ran for a while gets a fresh start; one that keeps failing is tried less and less often.
            if (Stopwatch.GetElapsedTime(_startedAt).TotalSeconds > 60) _crashes = 0;
            wait = Math.Min(200 << Math.Min(_crashes++, 7), 20_000);
            Set(_crashes > 3 ? EngineState.Failed : EngineState.Starting, "It stopped unexpectedly.");
        }
        Crashed?.Invoke();
        await Task.Delay(wait);
        lock (_gate)
        {
            if (_disposed || _open is null || _process is not null) return;
            try { Start(); }
            catch (ApoWriteException) { /* the state says so */ }
        }
    }

    void Heard(Process p, string line)
    {
        lock (_gate)
        {
            if (p != _process) return;
            var words = line.Split(' ');
            switch (words[0])
            {
                case "running":
                    Set(EngineState.Running);
                    break;
                case "waiting" when words.Length >= 3:
                    Stats = null;
                    Set((words[1], words[2]) switch
                    {
                        ("mic", "gone" or "stalled") => EngineState.MicGone,
                        ("mic", "blocked") => EngineState.MicBlocked,
                        ("mic", "busy") => EngineState.MicBusy,
                        ("output", "gone") => EngineState.OutputGone,
                        _ => EngineState.Failed,
                    }, line);
                    break;
                case "stats":
                    Stats = Read(words);
                    break;
                case "error":
                    Trace.WriteLine("engine: " + line);
                    break;
            }
        }
    }

    public static EngineStats Read(string[] words)
    {
        double Get(string name)
        {
            foreach (var w in words)
                if (w.StartsWith(name + "=", StringComparison.Ordinal) && double.TryParse(w.AsSpan(name.Length + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return v;
            return 0;
        }
        return new EngineStats(Get("delay"), Get("cpu"), (int)(Get("dry") + Get("lost")), (long)Get("frames"));
    }

    void Set(EngineState state, string? detail = null)
    {
        Detail = detail;
        if (State == state) return;
        State = state;
        // Never under the lock: whoever listens may ask for something in return.
        ThreadPool.QueueUserWorkItem(_ => Changed?.Invoke());
    }

    // ---------------------------------------------------------------- without a mic

    /// <summary>Runs a recording through a sound the way the mic would go through it. Both at 48 kHz.</summary>
    public static float[] Render(string dir, float[] clip, string sound, bool studio = false)
    {
        var exe = studio && HasStudio ? StudioPath : Install(dir);
        // Through pipes, so the recording never touches the disk. The engine reads all of it before it answers.
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true };
        foreach (var a in sound.Split(' ').Prepend("--process")) start.ArgumentList.Add(a);
        using var p = Process.Start(start) ?? throw new IOException("The engine didn't start.");
        p.StandardInput.BaseStream.Write(MemoryMarshal.AsBytes<float>(clip));
        p.StandardInput.Close();
        using var answer = new MemoryStream(clip.Length * 4);
        p.StandardOutput.BaseStream.CopyTo(answer);
        p.WaitForExit();
        if (p.ExitCode != 0 || answer.Length != clip.Length * 4L) throw new IOException("The engine couldn't play this sound.");
        return MemoryMarshal.Cast<byte, float>(answer.GetBuffer().AsSpan(0, clip.Length * 4)).ToArray();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _open = null;
            End();
        }
    }
}
