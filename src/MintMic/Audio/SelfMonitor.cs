using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace MintMic.Audio;

/// <summary>
/// "Hear yourself": plays the mic, as apps hear it, through the default headphones with as little delay as shared
/// mode allows. Fades in, never goes over a safe level, and stops itself if it starts to howl.
/// </summary>
public sealed class SelfMonitor : IDisposable
{
    readonly WasapiOut _out;
    readonly MMDevice _device;
    readonly Feed _feed;
    int _disposed;

    /// <summary>Raised on a playback thread when it stopped by itself. True if that was feedback.</summary>
    public event Action<bool>? Stopped;

    /// <summary>Throws if there's nothing to play through.</summary>
    public SelfMonitor(int sampleRate)
    {
        using var enumerator = new MMDeviceEnumerator();
        _device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        int rate = _device.AudioClient.MixFormat.SampleRate;
        _feed = new Feed(sampleRate);
        ISampleProvider chain = _feed;
        if (rate != sampleRate) chain = new WdlResamplingSampleProvider(chain, rate);
        _out = new WasapiOut(_device, AudioClientShareMode.Shared, true, 20);
        _out.PlaybackStopped += (_, _) => End(feedback: false);
        _feed.Howling += () => End(feedback: true);
        _out.Init(new MonoToStereoSampleProvider(chain));
        _out.Play();
    }

    /// <summary>Called on the capture thread with each packet.</summary>
    public void Add(float[] x, int n) => _feed.Add(x, n);

    void End(bool feedback)
    {
        if (Volatile.Read(ref _disposed) == 0) Stopped?.Invoke(feedback);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _out.Stop(); } catch { }
        try { _out.Dispose(); } catch { }
        _device.Dispose();
    }

    /// <summary>A short queue between the two devices, whose clocks never quite agree.</summary>
    public sealed class Feed(int sampleRate) : ISampleProvider
    {
        readonly object _gate = new();
        readonly float[] _ring = new float[sampleRate / 5];
        readonly int _start = sampleRate / 50, _most = sampleRate * 7 / 100;
        int _read, _count, _loud;
        bool _primed;
        float _gain;

        public event Action? Howling;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1);

        public void Add(float[] x, int n)
        {
            bool howling = false;
            lock (_gate)
            {
                double sum = 0;
                for (int i = 0; i < n; i++)
                {
                    sum += x[i] * (double)x[i];
                    if (_count == _ring.Length) { _read = (_read + 1) % _ring.Length; _count--; }
                    _ring[(_read + _count++) % _ring.Length] = x[i];
                }
                // The mic's clock runs faster: skip ahead before the delay gets noticeable.
                if (_count > _most)
                {
                    _read = (_read + _count - _start) % _ring.Length;
                    _count = _start;
                }
                // Nobody talks at this level without a pause. Speakers feeding the mic do.
                _loud = sum / Math.Max(1, n) > 0.16 ? _loud + n : 0;
                if (_loud > sampleRate * 0.6) { howling = true; _loud = 0; _gain = 0; _count = 0; _primed = false; }
            }
            if (howling) Howling?.Invoke();
        }

        public int Read(float[] buffer, int offset, int count)
        {
            lock (_gate)
            {
                if (!_primed && _count >= _start) _primed = true;
                float step = 1f / (sampleRate * 0.03f);
                for (int i = 0; i < count; i++)
                {
                    float x = 0;
                    if (_primed && _count > 0)
                    {
                        x = _ring[_read];
                        _read = (_read + 1) % _ring.Length;
                        _count--;
                        _gain = Math.Min(1, _gain + step);
                    }
                    else { _primed = false; _gain = 0; }
                    float a = Math.Abs(x);
                    if (a > 0.5f) x = Math.Sign(x) * (0.5f + 0.2f * MathF.Tanh((a - 0.5f) / 0.2f));
                    buffer[offset + i] = x * _gain;
                }
            }
            return count;
        }
    }
}
