using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace MintMic.Audio;

/// <summary>
/// Plays a recording from memory through the default speakers or headphones, loudness-matched
/// so "before" and "after" are compared on tone and noise, not on volume.
/// </summary>
public sealed class Player : IDisposable
{
    /// <summary>Both takes are played with their speech at this level.</summary>
    public const double MatchedSpeechDb = -20;

    WasapiOut? _out;
    Source? _source;
    int _disposed;

    public event Action? Ended;

    public bool IsPlaying => _out?.PlaybackState == PlaybackState.Playing;
    public double Progress01 => _source?.Progress01 ?? 0;
    public double Seconds => _source?.Seconds ?? 0;

    /// <summary>Smoothed output level, 0–1, for the ring.</summary>
    public double Level01 => _source is null ? 0 : Math.Clamp((_source.LevelDb + 60) / 48.0, 0, 1);

    /// <summary>Gain that brings a take measured at <paramref name="speechDb"/> to the matched level.</summary>
    public static double MatchGainDb(double speechDb) => Math.Clamp(MatchedSpeechDb - speechDb, -30, 36);

    /// <summary>The level of the louder moments, which is speech if there was any.</summary>
    public static double Loudness(float[] x, int rate) => Levels(x, rate) is { Count: >= 10 } db ? db[(int)(db.Count * 0.85)] : MatchedSpeechDb;

    /// <summary>Speech comes and goes; a room by itself is steady. Played back at speech level, a room would just be loud noise.</summary>
    public static bool HasVoice(float[] x, int rate) =>
        Levels(x, rate) is { Count: >= 50 } db && db[(int)(db.Count * 0.95)] is var loud && loud > -65 && loud - db[(int)(db.Count * 0.1)] > 9;

    /// <summary>The level of every 20 ms, quietest first.</summary>
    static List<double> Levels(float[] x, int rate)
    {
        int n = Math.Max(1, rate / 50);
        return Enumerable.Range(0, x.Length / n).Select(f =>
        {
            double sum = 0;
            for (int i = f * n; i < (f + 1) * n; i++) sum += x[i] * (double)x[i];
            return 10 * Math.Log10(sum / n + 1e-12);
        }).Order().ToList();
    }

    /// <summary>Starts playback. Throws if there's no output device.</summary>
    public void Play(float[] mono, int sampleRate, double gainDb)
    {
        Stop();
        using var enumerator = new MMDeviceEnumerator();
        var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        int outRate = device.AudioClient.MixFormat.SampleRate;

        _source = new Source(mono, sampleRate, (float)Math.Pow(10, gainDb / 20));
        ISampleProvider chain = _source;
        if (outRate != sampleRate) chain = new WdlResamplingSampleProvider(chain, outRate);
        chain = new MonoToStereoSampleProvider(chain);

        _out = new WasapiOut(device, AudioClientShareMode.Shared, true, 60);
        _out.PlaybackStopped += OnStopped;
        _out.Init(chain);
        _out.Play();
    }

    void OnStopped(object? sender, StoppedEventArgs e)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        Ended?.Invoke();
    }

    public void Stop()
    {
        var o = _out;
        _out = null;
        if (o is null) return;
        o.PlaybackStopped -= OnStopped;
        try { o.Stop(); } catch { }
        o.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Stop();
        _source = null;
    }

    /// <summary>Reads the buffer with gain and a gentle safety limiter; tracks position and level.</summary>
    sealed class Source(float[] samples, int sampleRate, float gain) : ISampleProvider
    {
        int _pos;
        double _env = -120;
        volatile float _levelDb = -120;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 1);
        public double Progress01 => samples.Length == 0 ? 1 : Volatile.Read(ref _pos) / (double)samples.Length;
        public double Seconds => samples.Length / (double)sampleRate;
        public float LevelDb => _levelDb;

        public int Read(float[] buffer, int offset, int count)
        {
            int n = Math.Min(count, samples.Length - _pos);
            double sum = 0;
            for (int i = 0; i < n; i++)
            {
                float x = samples[_pos + i] * gain;
                // Soft knee above -3 dBFS so a loud "before" take can't clip on playback.
                float a = Math.Abs(x);
                if (a > 0.7f) x = Math.Sign(x) * (0.7f + 0.3f * (float)Math.Tanh((a - 0.7f) / 0.3f));
                buffer[offset + i] = x;
                sum += x * (double)x;
            }
            Volatile.Write(ref _pos, _pos + n);
            if (n > 0)
            {
                double db = 10 * Math.Log10(sum / n + 1e-12);
                _env = db > _env ? db : _env * 0.8 + db * 0.2;
                _levelDb = (float)_env;
            }
            return n;
        }
    }
}
