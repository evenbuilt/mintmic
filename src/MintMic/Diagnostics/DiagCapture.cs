using System.Diagnostics;
using MintMic.Audio;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MintMic.Diagnostics;

/// <summary>A finished recording plus what Windows said about the stream while it ran.</summary>
public sealed record DiagTake(float[] Samples, int SampleRate, int Dropouts, double LongestStallMs);

/// <summary>
/// Event-driven capture that keeps every packet's flags. The normal listener hides them, and they are
/// how Windows reports lost samples. Raw mode asks Windows for the mic before any enhancements,
/// Equalizer APO included. Audio stays in memory.
/// </summary>
public sealed class DiagCapture : IDisposable
{
    readonly MMDeviceEnumerator _enumerator = new();
    readonly MMDevice _device;
    readonly AudioClient _client;
    readonly WaveFormat _format;
    readonly EventWaitHandle _ready = new(false, EventResetMode.AutoReset);
    readonly Thread _thread;
    readonly object _gate = new();
    volatile bool _stop;
    float[]? _rec;
    int _len, _dropouts;
    long _lastPacket;
    double _longestStall;

    public int SampleRate => _format.SampleRate;
    public bool Raw { get; }
    public Exception? Error { get; private set; }
    /// <summary>Meters for the live stream, if someone wants them.</summary>
    public LevelTap? Tap { get; init; }
    public double Seconds { get { lock (_gate) return _len / (double)SampleRate; } }

    public DiagCapture(string micId, bool raw)
    {
        Raw = raw;
        _device = _enumerator.GetDevice(micId);
        _client = raw ? RawMode.Open(micId) : _device.AudioClient;
        try
        {
            _format = _client.MixFormat;
            _client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.EventCallback, 100 * 10_000, 0, _format, Guid.Empty);
            _client.SetEventHandle(_ready.SafeWaitHandle.DangerousGetHandle());
        }
        catch
        {
            _client.Dispose();
            _device.Dispose();
            _enumerator.Dispose();
            throw;
        }
        _thread = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Diagnostics capture" };
        _thread.Start();
    }

    /// <summary>Starts keeping samples from now.</summary>
    public void Begin(double maxSeconds)
    {
        lock (_gate)
        {
            _rec = new float[(int)(SampleRate * maxSeconds)];
            _len = _dropouts = 0;
            _longestStall = 0;
            _lastPacket = 0;
        }
    }

    public DiagTake End()
    {
        lock (_gate)
        {
            var take = new DiagTake(_rec is null ? Array.Empty<float>() : _rec[.._len], SampleRate, _dropouts, Math.Round(_longestStall, 1));
            _rec = null;
            return take;
        }
    }

    void Loop()
    {
        byte[] buffer = Array.Empty<byte>();
        float[] mono = Array.Empty<float>();
        try
        {
            var capture = _client.AudioCaptureClient;
            _client.Start();
            while (!_stop)
            {
                _ready.WaitOne(200);
                while (!_stop && capture.GetNextPacketSize() > 0)
                {
                    var data = capture.GetBuffer(out int frames, out var flags, out _, out _);
                    int bytes = frames * _format.BlockAlign;
                    if (buffer.Length < bytes) buffer = new byte[bytes];
                    if (flags.HasFlag(AudioClientBufferFlags.Silent)) Array.Clear(buffer, 0, bytes);
                    else System.Runtime.InteropServices.Marshal.Copy(data, buffer, 0, bytes);
                    capture.ReleaseBuffer(frames);

                    int n = PcmReader.ToMono(buffer, bytes, _format, ref mono);
                    Tap?.Add(mono, n, SampleRate);
                    long now = Stopwatch.GetTimestamp();
                    lock (_gate)
                    {
                        if (_rec is null) continue;
                        // The first packet after a start is always flagged; only later ones are real losses.
                        if (_lastPacket != 0)
                        {
                            if (flags.HasFlag(AudioClientBufferFlags.DataDiscontinuity)) _dropouts++;
                            _longestStall = Math.Max(_longestStall, Stopwatch.GetElapsedTime(_lastPacket, now).TotalMilliseconds);
                        }
                        _lastPacket = now;
                        int take = Math.Min(n, _rec.Length - _len);
                        Array.Copy(mono, 0, _rec, _len, take);
                        _len += take;
                    }
                }
            }
            _client.Stop();
        }
        catch (Exception ex)
        {
            Error = ex;
        }
    }

    public void Dispose()
    {
        if (_stop) return;
        _stop = true;
        _ready.Set();
        _thread.Join(1000);
        _client.Dispose();
        _device.Dispose();
        _enumerator.Dispose();
        _ready.Dispose();
        lock (_gate) if (_rec is not null) { Array.Clear(_rec); _rec = null; }
    }
}
