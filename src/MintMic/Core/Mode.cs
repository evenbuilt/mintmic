namespace MintMic.Core;

public enum Mode { Gaming, Streaming, YouTube, Podcast, Singing, Rap }

/// <summary>What the finish listens for. The numbers are the ones params.rs reads.</summary>
public enum VoiceStyle { Speech, Singing, Rap }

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
    /// <summary>Where the finish starts, in percent.</summary>
    public double Finish { get; init; } = 50;
    public VoiceStyle Style { get; init; }
    public EffectsStage Effects { get; init; } = Sound.NoEffects;

    /// <summary>The modes for artists, which are an extra.</summary>
    public static bool IsArtist(Mode mode) => mode is Mode.Singing or Mode.Rap;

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
            new double[] { -4, -3, -2, -1, 0, 1, 3, 3, 1, 0, -2 }) { Finish = 40 },
        // Full and clear.
        Mode.Streaming => new(mode, "Streaming", "Full and clear", 80, -20, -3, 0.5, NoiseLevel.Low, NoiseLevel.High, 0,
            new double[] { -1, 0, -1, -1, 0, 0.5, 2, 2, 1, 1.5, 1 }) { Finish = 60 },
        // Natural and detailed.
        Mode.YouTube => new(mode, "YouTube", "Natural and detailed", 75, -20, -3, 0, NoiseLevel.Off, NoiseLevel.High, 1,
            new double[] { -1, 0, -1, -0.5, 0, 0, 1, 1.5, 1, 1.5, 1 }) { Finish = 45 },
        // Open and airy. Noise removal hears held notes as noise, so it stays off.
        Mode.Singing => new(mode, "Singing", "Open, with a little room", 80, -22, -3, 0, NoiseLevel.Off, NoiseLevel.Off, 0,
            new double[] { -1, 0, -1, -0.5, 0, 0.5, 1.5, 1.5, 0.5, 2.5, 2 }) { Finish = 35, Style = VoiceStyle.Singing, Effects = new(true, 20, 0, 300, 0) },
        // Up front and steady.
        Mode.Rap => new(mode, "Rap", "Up front and punchy", 90, -19, -3, -1.0, NoiseLevel.Off, NoiseLevel.Low, 0,
            new double[] { 0, 0, -1.5, -1, 0, 1, 2.5, 2.5, 0.5, 1.5, 1 }) { Finish = 65, Style = VoiceStyle.Rap, Effects = new(true, 8, 0, 300, 20) },
        // Warm and rich, lightest touch on noise.
        _ => new(Mode.Podcast, "Podcast", "Warm and rich", 70, -22, -4, -1.0, NoiseLevel.Off, NoiseLevel.Medium, 2,
            new double[] { 1, 1, -0.5, -0.5, 0, 0, 0.5, 0.5, -0.5, 0.5, 0 }) { Finish = 60 },
    };

    public static IReadOnlyList<ModeTarget> All { get; } =
        Enum.GetValues<Mode>().Select(For).ToList();
}
