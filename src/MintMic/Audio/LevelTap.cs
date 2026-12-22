namespace MintMic.Audio;

/// <summary>
/// Watches a live stream: how loud it is, how often it clipped, and the last moment of sound for the spectrum.
/// The capture thread writes, the screen reads.
/// </summary>
public sealed class LevelTap
{
    public const int Window = 4096;
    const float ClipAt = 0.999f;

    readonly object _gate = new();
    readonly float[] _ring = new float[Window];
    int _at, _quiet;
    float _peak;
    int _clips;

    /// <summary>Times the stream hit its limit. Samples close together count once.</summary>
    public int Clips => Volatile.Read(ref _clips);

    public void ResetClips() => Volatile.Write(ref _clips, 0);

    public void Add(float[] x, int n, int sampleRate)
    {
        lock (_gate)
        {
            for (int i = 0; i < n; i++)
            {
                float a = Math.Abs(x[i]);
                if (a > _peak) _peak = a;
                if (a >= ClipAt)
                {
                    if (_quiet <= 0) _clips++;
                    _quiet = sampleRate / 10;
                }
                else _quiet--;
                _ring[_at] = x[i];
                _at = (_at + 1) % Window;
            }
        }
    }

    /// <summary>The loudest moment since the last call, in dBFS.</summary>
    public double TakePeakDb()
    {
        lock (_gate)
        {
            double p = _peak;
            _peak = 0;
            return 20 * Math.Log10(p + 1e-6);
        }
    }

    /// <summary>The last <see cref="Window"/> samples, oldest first.</summary>
    public void Copy(double[] into)
    {
        lock (_gate)
            for (int i = 0; i < Window; i++) into[i] = _ring[(_at + i) % Window];
    }
}
