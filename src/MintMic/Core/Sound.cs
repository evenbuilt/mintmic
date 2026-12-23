using MintMic.Analysis;

namespace MintMic.Core;

// Every stage of the sound, in the order it runs. Values only: a sound can never name a file or run anything.

public sealed record HighPassStage(bool On, double Hz);

/// <summary>Notches at the mains frequency and its first overtones.</summary>
public sealed record HumStage(bool On, int BaseHz);

public sealed record NoiseStage(bool On, NoiseLevel Strength);

/// <summary>The threshold is the level of the mic itself, before MintMic turns it up.</summary>
public sealed record GateStage(bool On, double ThresholdDb, double ReleaseMs);

public enum EqShape { Bell, LowShelf, HighShelf }

public sealed record EqPoint(EqShape Shape, double Hz, double GainDb, double Q)
{
    public EqBand ToBand() => Shape switch
    {
        EqShape.LowShelf => new EqBand(FilterKind.LowShelf, Hz, GainDb, Sound.ShelfQ, "EQ"),
        EqShape.HighShelf => new EqBand(FilterKind.HighShelf, Hz, GainDb, Sound.ShelfQ, "EQ"),
        _ => new EqBand(FilterKind.Peak, Hz, GainDb, Q, "EQ"),
    };
}

public sealed record EqStage(bool On, IReadOnlyList<EqPoint> Points)
{
    public bool Equals(EqStage? o) => o is not null && On == o.On && Points.SequenceEqual(o.Points);
    public override int GetHashCode() => Points.Aggregate(On.GetHashCode(), HashCode.Combine);
}

public sealed record DeEsserStage(bool On, double Amount, double Hz);

public sealed record CompressorStage(bool On, double ThresholdDb, double Ratio, double AttackMs, double ReleaseMs, double MakeupDb);

public sealed record LimiterStage(bool On, double CeilingDb);

/// <summary>Pulls down what a room sends back after each word. Amount in percent.</summary>
public sealed record EchoStage(bool On, double Amount);

/// <summary>
/// What a sound engineer does last: one steady level, mud and harshness taken out when they show up, a little colour.
/// 0 is natural, 100 is broadcast. It never makes the voice louder than the mode asks for.
/// </summary>
public sealed record FinishStage(bool On, double Amount);

/// <summary>Reverb, delay and doubling for artists, each in percent. 0 leaves that one out.</summary>
public sealed record EffectsStage(bool On, double Reverb, double Delay, double DelayMs, double Double);

/// <summary>The stages in the order they run, for lists and resets.</summary>
public enum StageKind { HighPass, Hum, Noise, Echo, Gate, Eq, DeEsser, Finish, Compressor, Effects, Limiter }

/// <summary>
/// One complete sound: every stage plus the four simple sliders. Immutable, so undo is just keeping the old one.
/// <see cref="Clean"/> pulls any value, from anywhere, into its safe range.
/// </summary>
public sealed record Sound
{
    public required HighPassStage HighPass { get; init; }
    public required HumStage Hum { get; init; }
    public required NoiseStage Noise { get; init; }
    public required GateStage Gate { get; init; }
    public required EqStage Eq { get; init; }
    public required DeEsserStage DeEsser { get; init; }
    public required CompressorStage Compressor { get; init; }
    public required LimiterStage Limiter { get; init; }

    // Newer than some saved sounds. Off, so those keep sounding the way they did.
    public EchoStage Echo { get; init; } = NoEcho;
    public FinishStage Finish { get; init; } = NoFinish;
    public EffectsStage Effects { get; init; } = NoEffects;

    public static readonly EchoStage NoEcho = new(false, 50);
    public static readonly FinishStage NoFinish = new(false, 50);
    public static readonly EffectsStage NoEffects = new(false, 20, 0, 300, 0);

    /// <summary>What tuning found this mic needs to reach a healthy level.</summary>
    public double LevelDb { get; init; }
    /// <summary>The Volume slider, on top of <see cref="LevelDb"/>.</summary>
    public double VolumeDb { get; init; }
    public double Warmth { get; init; }
    public double Clarity { get; init; }

    public const int MaxPoints = 10;
    public const double ShelfQ = 0.707, ToneRange = 6, VolumeRange = 12, EqRange = 12;
    public const double HumDepthDb = -12, HumQ = 16;
    public const int HumNotches = 4;

    // ---------------------------------------------------------------- from a tuning

    /// <summary>
    /// The sound a tuning asks for. The studio finish is on, with the de-esser and compressor set for this voice. The gate
    /// waits, set to suit the room, so switching it on is all it takes. The limiter only acts when something would clip.
    /// </summary>
    public static Sound FromTuning(Measurements m, Mode mode)
    {
        var r = Tuner.Tune(m, mode);
        var highPass = r.Bands.First(b => b.Kind == FilterKind.HighPass);
        var points = r.Bands.Where(b => b.Kind != FilterKind.HighPass && b.Purpose != Tuner.HumPurpose)
            .Select(b => new EqPoint(b.Kind switch
            {
                FilterKind.LowShelf => EqShape.LowShelf,
                FilterKind.HighShelf => EqShape.HighShelf,
                _ => EqShape.Bell,
            }, b.FreqHz, b.GainDb, b.Q)).ToList();
        bool cleans = r.Noise != NoiseLevel.Off;
        var target = ModeTarget.For(mode);
        return new Sound
        {
            HighPass = new(true, highPass.FreqHz),
            Hum = new(m.Hum is not null && r.Bands.Any(b => b.Purpose == Tuner.HumPurpose), m.Hum is { BaseHz: < 55 } ? 50 : 60),
            Noise = new(cleans, cleans ? r.Noise : NoiseLevel.Medium),
            // Above the room, but always well under the voice.
            Gate = new(false, Math.Round(Math.Min(m.NoiseFloorDb + 10, m.SpeechDb - 14)), 250),
            Eq = new(true, points),
            DeEsser = new(false, Sibilance(m), 6500),
            // The finish brings the voice to the mode's level first, so that's what this is measured from.
            Compressor = new(false, target.TargetSpeechDb - 4, 3, 10, 150, 3),
            Limiter = new(true, -1),
            Echo = Room(m),
            Effects = target.Effects,
            LevelDb = r.PreampDb,
        }.WithFinish(target.Finish).Clean();
    }

    /// <summary>How far to soften S sounds: more the more this voice and mic have above an average voice.</summary>
    static double Sibilance(Measurements m)
    {
        int band = Array.IndexOf(ModeTarget.Bands, 6300.0);
        double over = band < m.VoiceRelativeDb.Length && double.IsFinite(m.VoiceRelativeDb[band]) ? m.VoiceRelativeDb[band] - ModeTarget.Neutral[band] : 0;
        return Math.Round(Math.Clamp(35 + 5 * over, 20, 75) / 5) * 5;
    }

    static EchoStage Room(Measurements m) => m.EchoMs is > EchoFromMs
        ? new(true, Math.Round(Math.Clamp(40 + (m.EchoMs.Value - EchoFromMs) / 8, 40, 90) / 5) * 5) : NoEcho;

    /// <summary>A room that rings longer than this is heard as echo.</summary>
    public const double EchoFromMs = 400;

    /// <summary>
    /// Moves the finish, and the compressor with it. At 0 the finish, compressor and de-esser are off, which is the sound
    /// without any of it. Switching it on brings all three; while it's on, one switched off by hand stays off.
    /// </summary>
    public Sound WithFinish(double amount)
    {
        if (!(amount > 0))
            return this with { Finish = Finish with { On = false }, Compressor = Compressor with { On = false }, DeEsser = DeEsser with { On = false } };
        amount = Math.Min(amount, 100);
        bool starts = !Finish.On;
        return this with
        {
            Finish = new(true, amount),
            // The finish gives back the loudness this takes.
            Compressor = Compressor with { On = Compressor.On || starts, Ratio = Math.Round(1.5 + amount / 50, 1), MakeupDb = 0 },
            DeEsser = DeEsser with { On = DeEsser.On || starts },
        };
    }

    /// <summary>
    /// This sound's style on another voice. What depends on the mic, the voice and the room comes from that voice's own
    /// measurements: tone correction, rumble, hum, echo, level, and where the gate and compressor start. The rest is style and stays.
    /// </summary>
    public Sound FittedTo(Measurements m, Mode mode)
    {
        var own = FromTuning(m, mode);
        return (this with
        {
            HighPass = own.HighPass, Hum = own.Hum, Eq = own.Eq, LevelDb = own.LevelDb,
            Echo = own.Echo, Gate = Gate with { ThresholdDb = own.Gate.ThresholdDb },
            Compressor = Compressor with { ThresholdDb = own.Compressor.ThresholdDb },
        }).Clean();
    }

    // ---------------------------------------------------------------- safe ranges

    /// <summary>The same sound with every number finite and in range.</summary>
    public Sound Clean()
    {
        static double In(double v, double lo, double hi, double other) => double.IsFinite(v) ? Math.Clamp(v, lo, hi) : other;
        static T Known<T>(T v, T other) where T : struct, Enum => Enum.IsDefined(v) ? v : other;
        return this with
        {
            HighPass = HighPass with { Hz = In(HighPass.Hz, 20, 300, 80) },
            Hum = Hum with { BaseHz = Hum.BaseHz == 50 ? 50 : 60 },
            Noise = Noise with { Strength = Noise.Strength is NoiseLevel.Low or NoiseLevel.High ? Noise.Strength : NoiseLevel.Medium },
            Gate = new(Gate.On, In(Gate.ThresholdDb, -80, -10, -50), In(Gate.ReleaseMs, 50, 1000, 250)),
            Eq = Eq with
            {
                Points = Eq.Points.Take(MaxPoints).Select(p => new EqPoint(Known(p.Shape, EqShape.Bell),
                    In(p.Hz, 20, 20000, 1000), In(p.GainDb, -EqRange, EqRange, 0), In(p.Q, 0.3, 10, 1))).ToList(),
            },
            DeEsser = new(DeEsser.On, In(DeEsser.Amount, 0, 100, 50), In(DeEsser.Hz, 4000, 10000, 6500)),
            Compressor = new(Compressor.On, In(Compressor.ThresholdDb, -50, 0, -24), In(Compressor.Ratio, 1, 10, 3),
                In(Compressor.AttackMs, 1, 100, 10), In(Compressor.ReleaseMs, 30, 1000, 150), In(Compressor.MakeupDb, 0, 18, 0)),
            Limiter = new(Limiter.On, In(Limiter.CeilingDb, -12, 0, -1)),
            Echo = new(Echo.On, In(Echo.Amount, 0, 100, 50)),
            Finish = new(Finish.On, In(Finish.Amount, 0, 100, 50)),
            Effects = new(Effects.On, In(Effects.Reverb, 0, 100, 0), In(Effects.Delay, 0, 100, 0), In(Effects.DelayMs, 40, 800, 300), In(Effects.Double, 0, 100, 0)),
            LevelDb = In(LevelDb, -12, Tuner.MaxPreampDb, 0),
            VolumeDb = In(VolumeDb, -VolumeRange, VolumeRange, 0),
            Warmth = In(Warmth, -ToneRange, ToneRange, 0),
            Clarity = In(Clarity, -ToneRange, ToneRange, 0),
        };
    }

    // ---------------------------------------------------------------- parts

    public bool IsOn(StageKind k) => k switch
    {
        StageKind.HighPass => HighPass.On,
        StageKind.Hum => Hum.On,
        StageKind.Noise => Noise.On,
        StageKind.Gate => Gate.On,
        StageKind.Eq => Eq.On,
        StageKind.DeEsser => DeEsser.On,
        StageKind.Compressor => Compressor.On,
        StageKind.Echo => Echo.On,
        StageKind.Finish => Finish.On,
        StageKind.Effects => Effects.On,
        _ => Limiter.On,
    };

    public Sound Switch(StageKind k, bool on) => k switch
    {
        StageKind.HighPass => this with { HighPass = HighPass with { On = on } },
        StageKind.Hum => this with { Hum = Hum with { On = on } },
        StageKind.Noise => this with { Noise = Noise with { On = on } },
        StageKind.Gate => this with { Gate = Gate with { On = on } },
        StageKind.Eq => this with { Eq = Eq with { On = on } },
        StageKind.DeEsser => this with { DeEsser = DeEsser with { On = on } },
        StageKind.Compressor => this with { Compressor = Compressor with { On = on } },
        StageKind.Echo => this with { Echo = Echo with { On = on } },
        StageKind.Finish => this with { Finish = Finish with { On = on } },
        StageKind.Effects => this with { Effects = Effects with { On = on } },
        _ => this with { Limiter = Limiter with { On = on } },
    };

    /// <summary>One stage put back to how it is in <paramref name="from"/>, the rest left alone.</summary>
    public Sound Reset(StageKind k, Sound from) => k switch
    {
        StageKind.HighPass => this with { HighPass = from.HighPass },
        StageKind.Hum => this with { Hum = from.Hum },
        StageKind.Noise => this with { Noise = from.Noise },
        StageKind.Gate => this with { Gate = from.Gate },
        StageKind.Eq => this with { Eq = from.Eq },
        StageKind.DeEsser => this with { DeEsser = from.DeEsser },
        StageKind.Compressor => this with { Compressor = from.Compressor },
        StageKind.Echo => this with { Echo = from.Echo },
        StageKind.Finish => this with { Finish = from.Finish },
        StageKind.Effects => this with { Effects = from.Effects },
        _ => this with { Limiter = from.Limiter },
    };

    public bool Same(StageKind k, Sound other) => Reset(k, other) == this;

    public EqBand? HighPassBand => HighPass.On ? new(FilterKind.HighPass, HighPass.Hz, 0, 0.707, "Cuts rumble below the voice") : null;

    public IEnumerable<EqBand> HumBands => Hum.On
        ? Enumerable.Range(1, HumNotches).Select(i => new EqBand(FilterKind.Peak, Hum.BaseHz * i, HumDepthDb, HumQ, Tuner.HumPurpose))
        : Enumerable.Empty<EqBand>();

    /// <summary>The EQ points, then Warmth and Clarity.</summary>
    public IEnumerable<EqBand> ToneBands
    {
        get
        {
            if (Eq.On)
                foreach (var p in Eq.Points.Where(p => Math.Abs(p.GainDb) >= 0.05))
                    yield return p.ToBand();
            if (Math.Abs(Warmth) >= 0.05) yield return new(FilterKind.LowShelf, 200, Warmth, ShelfQ, "Warmth");
            if (Math.Abs(Clarity) >= 0.05) yield return new(FilterKind.Peak, 3500, Clarity, 0.9, "Clarity");
        }
    }

    /// <summary>Everything that shapes tone, for drawing the curve.</summary>
    public IReadOnlyList<EqBand> AllBands
    {
        get
        {
            var list = new List<EqBand>();
            if (HighPassBand is { } h) list.Add(h);
            list.AddRange(HumBands);
            list.AddRange(ToneBands);
            return list;
        }
    }
}
