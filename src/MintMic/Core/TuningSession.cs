using System.Text.Json;
using MintMic.Analysis;
using MintMic.Apo;
using MintMic.Audio;
using MintMic.Engine;

namespace MintMic.Core;

/// <summary>Before and after, measured the same way.</summary>
public sealed record Comparison(
    Measurements Before,
    Measurements After,
    double NoiseReductionDb,
    double ToneOffBeforeDb,
    double ToneOffAfterDb)
{
    /// <summary>Background noise relative to the voice, dB. Positive means quieter background.</summary>
    public static Comparison Of(Measurements before, Measurements after, Mode mode)
    {
        var t = ModeTarget.For(mode);
        return new Comparison(before, after,
            Math.Round(after.SnrDb - before.SnrDb, 1),
            Math.Round(Tuner.ShapeDistance(before, t), 1),
            Math.Round(Tuner.ShapeDistance(after, t), 1));
    }
}

/// <summary>
/// One run of Listen → Tune → Reveal for one mic. The UI drives the timing; this class
/// owns the recordings (memory only) and the config changes, and puts everything back
/// if the result isn't kept.
/// </summary>
public sealed class TuningSession : IDisposable
{
    public const double QuietSeconds = 4, ReadSeconds = 10;
    public const double AfterQuietSeconds = 3, AfterReadSeconds = 8;

    readonly AppSettings _settings;
    readonly ISoundOutput? _sync;
    readonly string _micId;
    readonly MicSettings? _previous;

    public MicListener Listener { get; }
    public Mode Mode { get; }
    public float[] BeforeNoise { get; private set; } = Array.Empty<float>();
    public float[] BeforeSpeech { get; private set; } = Array.Empty<float>();
    public float[] AfterNoise { get; private set; } = Array.Empty<float>();
    public float[] AfterSpeech { get; private set; } = Array.Empty<float>();
    public Measurements? Before { get; private set; }
    public Measurements? After { get; private set; }
    public TuneResult? Result { get; private set; }
    public Comparison? Comparison { get; private set; }

    /// <param name="sync">Null when nothing can change the sound yet (analysis only).</param>
    public TuningSession(AppSettings settings, ISoundOutput? sync, MicListener listener, Mode mode)
    {
        _settings = settings;
        _sync = sync;
        Listener = listener;
        Mode = mode;
        _micId = listener.Mic.Id;
        if (settings.Mics.TryGetValue(_micId, out var existing)) _previous = Clone(existing);
    }

    public int SampleRate => Listener.SampleRate;

    /// <summary>Takes MintMic off this mic so the "before" take is the mic as it is today.</summary>
    public async Task BeginBeforeAsync(CancellationToken ct)
    {
        if (_sync is not null)
        {
            await Task.Run(() => _sync.Apply(_settings, new Dictionary<string, ChainUse> { [_micId] = ChainUse.Bypass }), ct);
            await ConfigSync.SettleAsync(ct);
        }
        Listener.StartRecording(QuietSeconds + ReadSeconds + 6);
        Listener.Cut();
    }

    public void EndBeforeQuiet() => BeforeNoise = Listener.Cut();

    public void EndBeforeSpeech()
    {
        BeforeSpeech = Listener.Cut();
        Listener.StopRecording();
    }

    /// <summary>Measures the "before" take and builds the tuning.</summary>
    public TuneResult Analyze()
    {
        Before = Analyzer.Analyze(BeforeNoise, BeforeSpeech, SampleRate);
        Result = Tuner.Tune(Before, Mode);
        return Result;
    }

    /// <summary>Puts the new tuning on the mic (not saved yet) so the "after" take goes through it.</summary>
    public async Task ApplyCandidateAsync(CancellationToken ct)
    {
        if (Before is null) throw new InvalidOperationException("Analyze first.");
        var mic = _settings.Mic(_micId, Listener.Mic.Name);
        mic.Measurements = Before;
        mic.Mode = Mode;
        mic.Enabled = true;
        mic.TunedAt = DateTimeOffset.Now;
        // This mode starts clean from the new tuning. Other modes keep what the user made of them, at the new level.
        foreach (var (mode, m) in mic.Modes)
        {
            if (mode == Mode) (m.Sound, m.ProfileId) = (null, null);
            else if (m.Sound is not null) m.Sound = m.Sound with { LevelDb = mic.Tuned(mode)!.LevelDb };
        }
        if (_sync is not null)
        {
            await Task.Run(() => _sync.Apply(_settings), ct);
            await ConfigSync.SettleAsync(ct);
        }
    }

    public void BeginAfter()
    {
        Listener.StartRecording(AfterQuietSeconds + AfterReadSeconds + 6);
        Listener.Cut();
    }

    public void EndAfterQuiet() => AfterNoise = Listener.Cut();

    public Comparison EndAfterSpeech()
    {
        AfterSpeech = Listener.Cut();
        Listener.StopRecording();
        After = Analyzer.Analyze(AfterNoise, AfterSpeech, SampleRate);
        Comparison = Comparison.Of(Before!, After, Mode);
        return Comparison;
    }

    /// <summary>Keeps the new tuning.</summary>
    public void Accept(SettingsStore store)
    {
        _settings.CurrentMicId = _micId;
        store.Save(_settings);
        ClearAudio();
    }

    /// <summary>Puts back whatever the mic had before this run.</summary>
    public async Task RevertAsync()
    {
        RestoreSettings();
        if (_sync is not null) await Task.Run(() => _sync.Apply(_settings));
        ClearAudio();
    }

    /// <summary>The same, blocking: for when the app is closing and can't wait.</summary>
    public void Revert()
    {
        RestoreSettings();
        try { _sync?.Apply(_settings); }
        finally { ClearAudio(); }
    }

    void RestoreSettings()
    {
        if (_previous is not null) _settings.Mics[_micId] = _previous;
        else _settings.Mics.Remove(_micId);
    }

    /// <summary>Recordings exist only in memory and are wiped when tuning ends.</summary>
    public void ClearAudio()
    {
        Array.Clear(BeforeNoise);
        Array.Clear(BeforeSpeech);
        Array.Clear(AfterNoise);
        Array.Clear(AfterSpeech);
        BeforeNoise = BeforeSpeech = AfterNoise = AfterSpeech = Array.Empty<float>();
        Listener.StopRecording();
    }

    public void Dispose() => ClearAudio();

#if DEBUG
    /// <summary>Loads both takes directly, for design snapshots.</summary>
    internal void DemoTakes(float[] beforeNoise, float[] beforeSpeech, float[] afterNoise, float[] afterSpeech)
    {
        BeforeNoise = beforeNoise;
        BeforeSpeech = beforeSpeech;
        Analyze();
        AfterNoise = afterNoise;
        AfterSpeech = afterSpeech;
        After = Analyzer.Analyze(AfterNoise, AfterSpeech, SampleRate);
        Comparison = Comparison.Of(Before!, After, Mode);
    }
#endif

    static MicSettings Clone(MicSettings m) =>
        JsonSerializer.Deserialize<MicSettings>(JsonSerializer.Serialize(m, CloneOptions), CloneOptions)!;

    static readonly JsonSerializerOptions CloneOptions = new()
    {
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    // ---------- is Equalizer APO really running on this mic?

    public enum ProbeResult { Active, NotActive, Inconclusive }

    /// <summary>
    /// Briefly drops the mic by 30 dB through Equalizer APO and checks the background level
    /// falls with it. Needs no speech; takes about three seconds.
    /// </summary>
    public static async Task<ProbeResult> ProbeAsync(AppSettings settings, ISoundOutput sync, MicListener listener, CancellationToken ct)
    {
        var id = listener.Mic.Id;
        try
        {
            await Task.Run(() => sync.Apply(settings, new Dictionary<string, ChainUse> { [id] = ChainUse.Bypass }), ct);
            await ConfigSync.SettleAsync(ct);
            await Task.Delay(700, ct);
            double open = listener.Stats(35).FloorDb;

            await Task.Run(() => sync.Apply(settings, new Dictionary<string, ChainUse> { [id] = ChainUse.Probe }), ct);
            await ConfigSync.SettleAsync(ct);
            await Task.Delay(700, ct);
            double probed = listener.Stats(35).FloorDb;

            if (open < -110) return ProbeResult.Inconclusive; // digital silence: nothing to compare
            return open - probed >= 20 ? ProbeResult.Active : ProbeResult.NotActive;
        }
        finally
        {
            await Task.Run(() => sync.Apply(settings));
        }
    }
}
