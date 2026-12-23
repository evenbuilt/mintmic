using MintMic.Apo;
using MintMic.Engine;

namespace MintMic.Core;

/// <summary>
/// Turns settings into mintmic.txt. mintmic.txt always holds every tuned mic (each behind its
/// own Device line), so Equalizer APO applies the right sound when a mic is plugged in, even
/// with MintMic closed. Running this at startup also repairs anything a crash left behind,
/// such as a mic still bypassed for a recording.
/// </summary>
public sealed class ConfigSync : ISoundOutput
{
    public ApoInstall Install { get; }
    public ApoConfig Config { get; }

    public ConfigSync(ApoInstall install, string appBackupDir)
    {
        Install = install;
        Config = new ApoConfig(install, appBackupDir);
    }

    /// <summary>Writes mintmic.txt. <paramref name="overrides"/> temporarily changes how listed mics are written.</summary>
    /// <exception cref="ApoWriteException">The config folder can't be written.</exception>
    public void Apply(AppSettings settings, IReadOnlyDictionary<string, ChainUse>? overrides = null)
    {
        // Writes come from the UI and from tuning steps on worker threads; one at a time.
        lock (_gate) ApplyCore(settings, overrides);
    }

    readonly object _gate = new();

    /// <summary>
    /// Diagnostics: runs exactly this chain on one mic (null for nothing at all) and leaves every other
    /// mic as saved. Temporary; <see cref="Apply"/> puts the saved tuning back.
    /// </summary>
    /// <exception cref="ApoWriteException">The config folder can't be written.</exception>
    public void ApplyStage(AppSettings settings, string micId, MicChain? chain)
    {
        lock (_gate) ApplyCore(settings, new Dictionary<string, ChainUse> { [micId] = ChainUse.Bypass }, chain);
    }

    void ApplyCore(AppSettings settings, IReadOnlyDictionary<string, ChainUse>? overrides, MicChain? stage = null)
    {
        var sections = new List<(MicChain, ChainUse)>();

        foreach (var (id, mic) in settings.Mics.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var use = overrides is not null && overrides.TryGetValue(id, out var o) ? o
                : mic.Enabled && mic.IsTuned ? ChainUse.Active : ChainUse.Bypass;
            if (use == ChainUse.Bypass) continue;

            if (use == ChainUse.Probe)
            {
                sections.Add((new MicChain(id, mic.Name, Array.Empty<Analysis.EqBand>(), 0, null), use));
                continue;
            }

            if (mic.Chain(id, settings.Extras) is { } chain) sections.Add((chain, use));
        }

        // Probe sections are for mics that may not be tuned yet.
        if (overrides is not null)
        {
            foreach (var (id, use) in overrides)
            {
                if (use != ChainUse.Probe || settings.Mics.ContainsKey(id)) continue;
                sections.Add((new MicChain(id, "Microphone", Array.Empty<Analysis.EqBand>(), 0, null), use));
            }
        }

        if (stage is not null) sections.Add((stage, ChainUse.Active));

        var plugins = PluginPaths.Install(Install.ConfigPath, sections.Select(s => s.Item1));
        Config.WriteMintMic(MintMicFile.Render(sections, plugins));
        if (!Config.IsHooked()) Config.Hook();
        Config.DropClearcut();
    }

    /// <summary>Equalizer APO notices file changes and reloads; give it a moment before recording.</summary>
    public static Task SettleAsync(CancellationToken ct = default) => Task.Delay(600, ct);
}
