using System.Runtime.InteropServices;
using MintMic.Audio.Dsp;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MintMic.Audio;

public enum MicFault { None, Blocked, Busy, Unplugged, Failed }

/// <summary>
/// Live shared-mode capture from one mic for metering: a smoothed level for the UI
/// and a short history of 20 ms frame levels to tell speech from background.
/// Nothing is stored beyond a few seconds of level numbers.
/// </summary>
public sealed class MicListener : IDisposable
{
    const int HistoryFrames = 400; // 8 s of 20 ms frames

    public MicInfo Mic { get; }

    MMDeviceEnumerator? _enumerator;
    MMDevice? _device;
    WasapiCapture? _capture;
    WaveFormat? _format;
    Biquad? _highPass;
    float[] _mono = Array.Empty<float>();
    double _acc;
    int _accN, _frameLen;

    readonly object _gate = new();
    readonly float[] _history = new float[HistoryFrames];
    int _historyCount, _historyHead;

    // Recording: mono samples at the device rate, kept in memory only.
    float[]? _rec;
    int _recLen, _recCut;

    volatile float _levelDb = -120f;
    volatile bool _heardSignal;
    long _samples;
    int _disposed;

    public Exception? Error { get; private set; }
    public MicFault Fault { get; private set; }

    /// <summary>Raised on a capture thread when the stream dies (unplugged, taken over).</summary>
    public event Action<MicListener>? Faulted;

    readonly string _heardAt;

    MicListener(MicInfo mic, string? heardAt) => (Mic, _heardAt) = (mic, heardAt ?? mic.Id);

    /// <summary>Opens the mic and starts metering. Never throws; check <see cref="Fault"/>.</summary>
    /// <param name="heardAt">Where apps hear this mic, if that's another device: the virtual mic.</param>
    public static MicListener Start(MicInfo mic, string? heardAt = null)
    {
        var l = new MicListener(mic, heardAt);
        try
        {
            l.Open();
        }
        catch (Exception ex)
        {
            l.SetError(ex);
            l.Release();
        }
        return l;
    }

    void Open()
    {
        _enumerator = new MMDeviceEnumerator();
        _device = _enumerator.GetDevice(_heardAt);
        _capture = new WasapiCapture(_device, true, 20);
        _format = _capture.WaveFormat;
        _frameLen = Math.Max(1, _format.SampleRate / 50);
        _highPass = Biquad.HighPass(_format.SampleRate, 90, 0.707);
        _capture.DataAvailable += OnData;
        _capture.RecordingStopped += OnStopped;
        _capture.StartRecording();
    }

    /// <summary>Meters and spectrum of what apps hear.</summary>
    public LevelTap Tap { get; } = new();

    /// <summary>Plays the mic back while set. Whoever sets it disposes it.</summary>
    public SelfMonitor? Monitor { get => Volatile.Read(ref _monitor); set => Volatile.Write(ref _monitor, value); }
    SelfMonitor? _monitor;

    public bool IsHealthy => Fault == MicFault.None;

    /// <summary>True once any non-zero sample arrived. Real mics are never digitally silent.</summary>
    public bool HeardSignal => _heardSignal;

    public long SamplesSeen => Interlocked.Read(ref _samples);
    public double SecondsSeen => _format is null ? 0 : SamplesSeen / (double)_format.SampleRate;

    public float LevelDb => _levelDb;

    public int SampleRate => _format?.SampleRate ?? Mic.SampleRate;

    /// <summary>Starts keeping samples (up to <paramref name="maxSeconds"/>) for analysis and playback.</summary>
    public void StartRecording(double maxSeconds = 30)
    {
        lock (_gate)
        {
            _rec = new float[(int)(SampleRate * maxSeconds)];
            _recLen = 0;
            _recCut = 0;
        }
    }

    /// <summary>Returns everything recorded since the last cut. Recording continues.</summary>
    public float[] Cut()
    {
        lock (_gate)
        {
            if (_rec is null) return Array.Empty<float>();
            var part = _rec.AsSpan(_recCut, _recLen - _recCut).ToArray();
            _recCut = _recLen;
            return part;
        }
    }

    /// <summary>Seconds recorded since the last cut.</summary>
    public double SecondsSinceCut
    {
        get { lock (_gate) return _rec is null ? 0 : (_recLen - _recCut) / (double)SampleRate; }
    }

    /// <summary>Stops keeping samples and wipes the buffer.</summary>
    public void StopRecording()
    {
        lock (_gate)
        {
            if (_rec is not null) Array.Clear(_rec);
            _rec = null;
            _recLen = _recCut = 0;
        }
    }

    /// <summary>Level mapped for display: -60 dBFS → 0, -12 dBFS → 1.</summary>
    public double Level01 => Math.Clamp((_levelDb + 60) / 48.0, 0, 1);

    /// <summary>Background floor (15th percentile) and speech level (90th) over recent frames.</summary>
    public (double FloorDb, double SpeechDb) Stats(int recentFrames = 300)
    {
        float[] tmp;
        lock (_gate)
        {
            int n = Math.Min(_historyCount, recentFrames);
            tmp = new float[n];
            for (int i = 0; i < n; i++)
                tmp[i] = _history[(_historyHead - 1 - i + HistoryFrames) % HistoryFrames];
        }
        if (tmp.Length < 25) return (-120, -120);
        Array.Sort(tmp);
        return (tmp[(int)(tmp.Length * 0.15)], tmp[(int)(tmp.Length * 0.90)]);
    }

    void OnData(object? sender, WaveInEventArgs e)
    {
        if (_format is null || _highPass is null) return;
        int n = PcmReader.ToMono(e.Buffer, e.BytesRecorded, _format, ref _mono);
        Interlocked.Add(ref _samples, n);
        Tap.Add(_mono, n, _format.SampleRate);
        Monitor?.Add(_mono, n);
        if (_rec is not null)
        {
            lock (_gate)
            {
                if (_rec is not null)
                {
                    int take = Math.Min(n, _rec.Length - _recLen);
                    if (take > 0)
                    {
                        Array.Copy(_mono, 0, _rec, _recLen, take);
                        _recLen += take;
                    }
                }
            }
        }
        for (int i = 0; i < n; i++)
        {
            float x = _mono[i];
            if (x != 0f) _heardSignal = true;
            float y = _highPass.Process(x);
            _acc += y * y;
            if (++_accN < _frameLen) continue;

            float db = (float)(10 * Math.Log10(_acc / _accN + 1e-12));
            _acc = 0;
            _accN = 0;
            _levelDb = db;
            lock (_gate)
            {
                _history[_historyHead] = db;
                _historyHead = (_historyHead + 1) % HistoryFrames;
                if (_historyCount < HistoryFrames) _historyCount++;
            }
        }
    }

    void OnStopped(object? sender, StoppedEventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0 || e.Exception is null) return;
        SetError(e.Exception);
        Faulted?.Invoke(this);
    }

    void SetError(Exception ex)
    {
        Error = ex;
        Fault = Classify(ex);
    }

    public static MicFault Classify(Exception ex)
    {
        int hr = ex is COMException c ? c.HResult : ex.HResult;
        return unchecked((uint)hr) switch
        {
            0x80070005 => MicFault.Blocked,          // E_ACCESSDENIED: privacy settings
            0x8889000A => MicFault.Busy,             // AUDCLNT_E_DEVICE_IN_USE: exclusive mode elsewhere
            0x88890004 => MicFault.Unplugged,        // AUDCLNT_E_DEVICE_INVALIDATED
            0x80070490 => MicFault.Unplugged,        // E_NOTFOUND
            _ when ex is UnauthorizedAccessException => MicFault.Blocked,
            _ => MicFault.Failed,
        };
    }

    void Release()
    {
        try { _capture?.Dispose(); } catch { }
        try { _device?.Dispose(); } catch { }
        try { _enumerator?.Dispose(); } catch { }
        _capture = null;
        _device = null;
        _enumerator = null;
    }

    /// <summary>Stops capture. Blocks until the capture thread exits, so call off the UI thread.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _capture?.StopRecording(); } catch { }
        Release();
        StopRecording();
    }
}
