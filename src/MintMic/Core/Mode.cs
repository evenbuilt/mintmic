namespace MintMic.Core;

public enum Mode { Gaming, Streaming, YouTube, Podcast }

public enum NoiseLevel { Off, Low, Medium, High }

/// <summary>
/// What each mode aims for. Target offsets are added to a neutral speech spectrum
/// (relative to the 1 kHz band) and say how the voice should lean.
/// </summary>
public sealed record ModeTarget(
    Mode Mode,
    string Title,
    string Blurb,
    double HighPassHz,
    double TargetSpeechDb,
    double PeakCeilingDb,
    double NoiseBias,
    NoiseLevel MinNoise,
    NoiseLevel MaxNoise,
    int RetroGraceUnits,
    double[] Offsets)
{
    // Analysis bands (constant-Q, two-thirds of an octave apart).
    public static readonly double[] Bands = { 160, 250, 400, 630, 1000, 1600, 2500, 4000, 6300, 10000, 16000 };

    /// <summary>
    /// Neutral long-term speech spectrum relative to 1 kHz, after Byrne et al. (1994),
    /// "An international comparison of long-term average speech spectra".
    /// </summary>
    public static readonly double[] Neutral = { 9, 10, 7, 5, 0, -3.5, -6, -7.5, -10.5, -13, -18 };

    public double TargetAt(int band) => Neutral[band] + Offsets[band];

    public static ModeTarget For(Mode mode) => mode switch
    {
        // Voice has to cut through game audio: lean low end, forward presence, lowest latency.
        Mode.Gaming => new(mode, "Gaming", "Cut through game audio", 100, -18, -3, 1.0, NoiseLevel.Medium, NoiseLevel.High, 0,
            new double[] { -4, -3, -2, -1, 0, 1, 3, 3, 1, 0, -2 }),
        // Full and clear.
        Mode.Streaming => new(mode, "Streaming", "Full and clear", 80, -20, -3, 0.5, NoiseLevel.Low, NoiseLevel.High, 0,
            new double[] { -1, 0, -1, -1, 0, 0.5, 2, 2, 1, 1.5, 1 }),
        // Natural and detailed.
        Mode.YouTube => new(mode, "YouTube", "Natural and detailed", 75, -20, -3, 0, NoiseLevel.Off, NoiseLevel.High, 1,
            new double[] { -1, 0, -1, -0.5, 0, 0, 1, 1.5, 1, 1.5, 1 }),
        // Warm and rich, lightest touch on noise.
        _ => new(Mode.Podcast, "Podcast", "Warm and rich", 70, -22, -4, -1.0, NoiseLevel.Off, NoiseLevel.Medium, 2,
            new double[] { 1, 1, -0.5, -0.5, 0, 0, 0.5, 0.5, -0.5, 0.5, 0 }),
    };

    public static IReadOnlyList<ModeTarget> All { get; } =
        new[] { Mode.Gaming, Mode.Streaming, Mode.YouTube, Mode.Podcast }.Select(For).ToList();
}
