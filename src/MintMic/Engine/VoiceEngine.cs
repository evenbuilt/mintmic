using MintMic.Apo;
using MintMic.Core;

namespace MintMic.Engine;

/// <summary>Whatever puts the sound on the mic: MintMic's own engine, or Equalizer APO for those still using it.</summary>
public interface ISoundOutput
{
    /// <summary>Makes the mics sound the way the settings say. <paramref name="overrides"/> changes that for a moment.</summary>
    /// <exception cref="ApoWriteException">It didn't work.</exception>
    void Apply(AppSettings settings, IReadOnlyDictionary<string, ChainUse>? overrides = null);

    /// <summary>Runs exactly this chain on one mic (null for nothing at all). <see cref="Apply"/> puts the saved sound back.</summary>
    /// <exception cref="ApoWriteException">It didn't work.</exception>
    void ApplyStage(AppSettings settings, string micId, MicChain? chain);
}

/// <summary>Turns settings into what the engine does: one mic at a time, the one in use, into the virtual mic.</summary>
public sealed class VoiceEngine : ISoundOutput, IDisposable
{
    readonly IVirtualMicDriver _driver;
    readonly object _gate = new();
    VirtualMic? _virtual;

    public EngineProcess Process { get; }

    public VoiceEngine(string dir, IVirtualMicDriver driver)
    {
        _driver = driver;
        Process = new EngineProcess(dir);
        _virtual = driver.Find();
    }

    /// <summary>What apps record from. Null when its driver isn't there.</summary>
    public VirtualMic? VirtualMic { get { lock (_gate) return _virtual; } }

    public EngineState State => VirtualMic is null ? EngineState.OutputGone : Process.State;

    /// <summary>A mic being set up. It comes through untouched before it's the current one or has a tuning.</summary>
    public string? Focus { get; set; }

    /// <summary>Devices came or went.</summary>
    public void Refresh()
    {
        var found = _driver.Find();
        lock (_gate) _virtual = found;
        Process.Retry();
    }

    public void Apply(AppSettings settings, IReadOnlyDictionary<string, ChainUse>? overrides = null)
    {
        lock (_gate)
        {
            var id = Focus ?? settings.CurrentMicId;
            var mic = id is not null && settings.Mics.TryGetValue(id, out var m) ? m : null;
            if (id is null || _virtual is not { } to || Focus is null && mic is not { IsTuned: true })
            {
                Process.Stop();
                return;
            }
            var use = overrides is not null && overrides.TryGetValue(id, out var o) ? o
                : mic is { Enabled: true, IsTuned: true } ? ChainUse.Active : ChainUse.Bypass;
            // Switched off still carries the voice: apps are listening to the virtual mic, not to the real one.
            var chain = mic?.Chain(id, Here(settings.Extras));
            // Before and after run in the same engine, so comparing them never interrupts the voice.
            Process.Run(id, to.PlayId, use == ChainUse.Active && chain is not null ? EngineSound.For(chain) : EngineSound.Off, chain is { Studio: true });
        }
    }

    public void ApplyStage(AppSettings settings, string micId, MicChain? chain)
    {
        lock (_gate)
            if (_virtual is { } to) Process.Run(micId, to.PlayId, chain is null ? EngineSound.Off : EngineSound.For(chain),
                settings.Mics.TryGetValue(micId, out var mic) && mic.Chain(micId, Here(settings.Extras)) is { Studio: true });
    }

    /// <summary>The extras this PC can really run.</summary>
    public static Extras Here(Extras extras) => extras with { StudioNoise = extras.StudioNoise && EngineProcess.HasStudio };

    public void Dispose() => Process.Dispose();
}
