using System.IO;
using System.Text.Json;
using MintMic.Apo;
using MintMic.Audio;
using MintMic.Core;
using MintMic.Engine;

namespace MintMic.Diagnostics;

/// <summary>
/// Records the mic in every state, quiet first, then reading aloud. Recordings live in memory and are
/// wiped on Dispose; only the numbers are written to disk. Always puts the saved tuning back.
/// </summary>
public sealed class DiagnosticsSession : IDisposable
{
    public static double TakeSeconds { get; } =
#if DEBUG
        // Lets a dev build walk the whole page quickly.
        double.TryParse(Environment.GetEnvironmentVariable("MINTMIC_DIAG_SECONDS"), out var s) ? s :
#endif
        10;
    const double SwitchSeconds = 6;

    readonly AppSettings _settings;
    readonly ISoundOutput _sync;
    readonly MicInfo _mic;
    readonly DiagCapture _live;
    readonly DiagCapture? _raw;
    readonly Dictionary<string, DiagTake> _quiet = new(), _rawQuiet = new(), _speech = new(), _rawSpeech = new();
    int _switchClicks;
    readonly object _writes = new();
    bool _dirty, _disposed;

    public IReadOnlyList<ChainStage> Stages { get; }

    /// <summary>Opens the mic twice: as apps hear it, and untouched where the driver allows it.</summary>
    /// <param name="heardAt">The virtual mic, when the engine does the work.</param>
    public DiagnosticsSession(AppSettings settings, ISoundOutput sync, MicInfo mic, string? heardAt = null)
    {
        _settings = settings;
        _sync = sync;
        _mic = mic;
        Stages = ChainStage.For(mic.Id, settings.Mics[mic.Id], VoiceEngine.Here(settings.Extras));
        _live = new DiagCapture(heardAt ?? mic.Id, raw: false);
        try { _raw = new DiagCapture(mic.Id, raw: heardAt is null); } // the engine leaves the mic itself untouched
        catch { /* Not every driver has a raw mode. The comparison with "App off" still works. */ }
    }

    public DiagTake? Quiet(string key) => _quiet.GetValueOrDefault(key);
    public DiagTake? Speech(string key) => _speech.GetValueOrDefault(key);

    /// <summary>False while the mic sends nothing but zeros, which is what a mute button on the mic does.</summary>
    public async Task<bool> HearsAnythingAsync(CancellationToken ct)
    {
        await ApplyAsync(null, ct);
        _live.Begin(1);
        await Task.Delay(700, ct);
        var take = _live.End();
        if (_live.Error is { } ex) throw ex;
        return take.Samples.Any(v => v != 0);
    }

    public async Task RecordQuietAsync(Action<int, ChainStage?> step, CancellationToken ct)
    {
        for (int i = 0; i < Stages.Count; i++)
        {
            step(i, Stages[i]);
            await ApplyAsync(Stages[i].Chain, ct);
            _raw?.Begin(TakeSeconds + 1);
            _quiet[Stages[i].Key] = await TakeAsync(TakeSeconds, ct);
            if (_raw?.End() is { Samples.Length: > 0 } raw) _rawQuiet[Stages[i].Key] = raw;
        }

        // Flip between off and the full chain while recording: does changing settings click?
        step(Stages.Count, null);
        await ApplyAsync(null, ct);
        _raw?.Begin(SwitchSeconds + 1);
        _live.Begin(SwitchSeconds + 1);
        for (int i = 0; i < 5; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(SwitchSeconds / 5), ct);
            var chain = i % 2 == 0 ? Stages[^1].Chain : null;
            await Task.Run(() => Write(chain), ct);
        }
        await Task.Delay(300, ct);
        var switching = _live.End();
        int own = _raw?.End() is { } r ? SignalCheck.CountClicks(r.Samples, r.SampleRate) : 0;
        _switchClicks = Math.Max(0, SignalCheck.CountClicks(switching.Samples, switching.SampleRate) - own);
        Restore();
    }

    public async Task RecordSpeechAsync(Action<int, ChainStage?> step, CancellationToken ct)
    {
        for (int i = 0; i < Stages.Count; i++)
        {
            step(i, Stages[i]);
            await ApplyAsync(Stages[i].Chain, ct);
            _raw?.Begin(TakeSeconds + 1);
            _speech[Stages[i].Key] = await TakeAsync(TakeSeconds, ct);
            if (_raw?.End() is { Samples.Length: > 0 } raw) _rawSpeech[Stages[i].Key] = raw;
        }
        Restore();
    }

    async Task ApplyAsync(MicChain? chain, CancellationToken ct)
    {
        await Task.Run(() => Write(chain), ct);
        await ConfigSync.SettleAsync(ct);
        await Task.Delay(400, ct); // filters and noise removal need a moment to settle on the room
    }

    /// <summary>Never writes after Dispose, so a stage can't land on top of the restored tuning.</summary>
    void Write(MicChain? chain)
    {
        lock (_writes)
        {
            if (_disposed) return;
            _dirty = true;
            _sync.ApplyStage(_settings, _mic.Id, chain);
        }
    }

    async Task<DiagTake> TakeAsync(double seconds, CancellationToken ct)
    {
        _live.Begin(seconds + 1);
        while (_live.Seconds < seconds)
        {
            await Task.Delay(50, ct);
            if (_live.Error is { } ex) throw ex;
        }
        return _live.End();
    }

    public (Verdict Verdict, IReadOnlyList<StageNumbers> Stages) Analyze()
    {
        static SignalReport? R(DiagTake? t) => t is null ? null : SignalCheck.Analyze(t.Samples, t.SampleRate);
        var numbers = Stages.Where(s => _quiet.ContainsKey(s.Key)).AsParallel().AsOrdered().Select(s => new StageNumbers(
            s.Key, s.Title, R(_quiet[s.Key])!, R(_rawQuiet.GetValueOrDefault(s.Key)), R(Speech(s.Key)),
            _quiet[s.Key].Dropouts + (Speech(s.Key)?.Dropouts ?? 0),
            Speech(s.Key) is { } spoken && _rawSpeech.GetValueOrDefault(s.Key) is { } alongside
                ? SignalCheck.VoiceCuts(alongside.Samples, spoken.Samples, spoken.SampleRate) : 0)).ToList();
        return (Verdict.For(numbers, _switchClicks), numbers);
    }

    /// <summary>Saves the measurements, never the audio. Returns the file's path.</summary>
    public string SaveReport(string settingsDir, Verdict verdict, IReadOnlyList<StageNumbers> stages, IReadOnlyList<Check> checks)
    {
        var dir = Path.Combine(settingsDir, "diagnostics");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "last-report.json");
        File.WriteAllText(path, JsonSerializer.Serialize(
            new { Taken = DateTimeOffset.Now, Mic = _mic.Name, _mic.SampleRate, RawMode = _raw is not null, SwitchClicks = _switchClicks, verdict, checks, stages },
            new JsonSerializerOptions { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));
        return path;
    }

    /// <summary>Puts the saved tuning back on the mic.</summary>
    public void Restore()
    {
        lock (_writes)
        {
            if (!_dirty) return;
            _sync.Apply(_settings);
            _dirty = false;
        }
    }

    public void Dispose()
    {
        lock (_writes)
        {
            if (_disposed) return;
            _disposed = true;
        }
        try { Restore(); }
        catch (ApoWriteException) { /* The next start repairs it from saved settings. */ }
        _live.Dispose();
        _raw?.Dispose();
        foreach (var t in _quiet.Values.Concat(_rawQuiet.Values).Concat(_speech.Values).Concat(_rawSpeech.Values)) Array.Clear(t.Samples);
    }
}
