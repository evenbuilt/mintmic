namespace MintMic.Diagnostics;

/// <summary>One state's numbers. Raw is the untouched mic recorded at the same moment.</summary>
public sealed record StageNumbers(string Key, string Title, SignalReport Quiet, SignalReport? RawQuiet, SignalReport? Speech, int Dropouts, int VoiceCuts = 0);

public enum Cause { MicSilent, StageAdds, AlreadyThere, NoiseRaised, Dropouts, SwitchClicks, Clean }

/// <summary>What a stage does to the background compared with MintMic being off.</summary>
public sealed record StageEffect(string Key, double RaisedDb, IReadOnlyList<Tone> NewTones, int NewClicks, int VoiceCuts);

public sealed record Verdict(Cause Cause, string Headline, string Detail, IReadOnlyList<string> Notes, IReadOnlyList<StageEffect> Effects)
{
    const double AudibleDb = -90;      // quieter tones than this can't be heard at any sane volume
    const double NewToneProminence = 13;

    public static StageEffect Effect(StageNumbers off, StageNumbers s)
    {
        // The room changes between recordings; the raw mic at the same moment says by how much.
        double room = s.RawQuiet is not null && off.RawQuiet is not null ? s.RawQuiet.FloorDb - off.RawQuiet.FloorDb : 0;
        var tones = SignalCheck.NewTones(off.Quiet, s.Quiet)
            .Where(t => t.LevelDb > AudibleDb && t.ProminenceDb >= NewToneProminence)
            .Where(t => s.RawQuiet is null || !s.RawQuiet.Tones.Any(r => Math.Abs(r.Hz - t.Hz) < Math.Max(2.5, t.Hz * 0.002)))
            .ToList();
        int clicks = Math.Max(0, s.Quiet.Clicks - (s.RawQuiet?.Clicks ?? off.Quiet.Clicks));
        return new StageEffect(s.Key, Math.Round(s.Quiet.FloorDb - off.Quiet.FloorDb - room, 1), tones, clicks, s.VoiceCuts);
    }

    /// <param name="stages">Must include "off"; "full" is the chain as the user has it.</param>
    /// <param name="switchClicks">Clicks heard while settings were being changed, beyond the raw mic's own.</param>
    public static Verdict For(IReadOnlyList<StageNumbers> stages, int switchClicks = 0)
    {
        var off = stages.First(s => s.Key == "off");
        var effects = stages.Where(s => s.Key != "off").Select(s => Effect(off, s)).ToList();
        string Title(string key) => stages.First(s => s.Key == key).Title;
        var notes = new List<string>();

        if (off.Quiet.DigitalSilence > 0.99)
            return new(Cause.MicSilent, "Your mic is sending pure silence",
                "It's probably muted with its own button. Unmute it and run this again.", notes, effects);

        var full = effects.FirstOrDefault(e => e.Key == "full");
        double raised = full?.RaisedDb ?? 0;
        var adders = effects.Where(e => e.NewTones.Count > 0).ToList();
        var there = off.Quiet.Tones.Where(t => t.LevelDb > AudibleDb).ToList();
        int drops = stages.Sum(s => s.Dropouts);
        // Exact freezes while no noise gate is running mean samples went missing.
        int freezes = stages.Where(s => s.Key is not ("noise" or "full")).Sum(s => s.Quiet.Gaps);

        foreach (var e in effects.Where(e => e.VoiceCuts > 0))
            notes.Add($"{Title(e.Key)}: went silent {e.VoiceCuts} {(e.VoiceCuts == 1 ? "time" : "times")} while you were talking. That sounds choppy.");
        if (switchClicks > 0) notes.Add($"Changing settings clicked {switchClicks} {(switchClicks == 1 ? "time" : "times")}.");
        if (drops > 0) notes.Add($"Windows lost audio {drops} {(drops == 1 ? "time" : "times")} while recording.");

        if (adders.Count > 0)
        {
            // The full chain contains the guilty stage, so name the single stage when there is one.
            var worst = adders.OrderBy(e => e.Key == "full").ThenByDescending(e => e.NewTones.Max(t => t.LevelDb)).First();
            var loudest = worst.NewTones.OrderByDescending(t => t.LevelDb).First();
            return new(Cause.StageAdds, "MintMic adds the buzz",
                $"{Title(worst.Key)} creates a tone at {loudest.Hz:0} Hz that isn't in your mic.", notes, effects);
        }

        if (drops + freezes >= 3)
            return new(Cause.Dropouts, "Audio is dropping out",
                $"{drops + freezes} breaks in the recordings, some with MintMic off. Try another USB port, without a hub.", notes, effects);

        if (there.Count > 0)
        {
            var family = off.Quiet.Families.FirstOrDefault();
            double level = family?.LevelDb ?? there.Max(t => t.LevelDb);
            string what = family is not null ? family.Source : $"a tone at {there.MaxBy(t => t.LevelDb)!.Hz:0} Hz";
            string louder = raised >= 3 ? $" MintMic then makes it {raised:0} dB louder." : "";
            notes.AddRange(Advice(family));
            return new(Cause.AlreadyThere, "The buzz is there with MintMic off", $"Your mic picks up {what} at {level:0} dB.{louder}", notes, effects);
        }

        if (raised >= 6)
        {
            var by = effects.Where(e => e.Key != "full").MaxBy(e => e.RaisedDb);
            string who = by is not null && by.RaisedDb >= raised / 2 ? Title(by.Key) : "The full chain";
            return new(Cause.NoiseRaised, "MintMic turns up your background noise",
                $"No steady tone, but {who} makes the noise between words {raised:0} dB louder.", notes, effects);
        }

        if (switchClicks > 0)
            return new(Cause.SwitchClicks, "Clicks when settings change", "The sound itself is clean. Changing a setting makes it click.", notes, effects);

        return new(Cause.Clean, "No buzz in these recordings", "Nothing stood out in any state. If you still hear it, run this again while it's happening.", notes, effects);
    }

    static IEnumerable<string> Advice(ToneFamily? family)
    {
        if (family?.BaseHz is 50 or 60)
        {
            yield return "Gain: turn down the knob on the mic and move closer.";
            yield return "Cable: keep it away from power bricks, or swap it.";
            yield return "USB port: use one on the back of the PC, not a hub.";
            yield return "Power: on a laptop, unplug the charger and listen again.";
        }
        else
        {
            yield return "USB port: use one on the back of the PC, not a hub.";
            yield return "Cable: try a shorter, shielded one.";
            yield return "Gain: turn down the knob on the mic and move closer.";
        }
    }
}
