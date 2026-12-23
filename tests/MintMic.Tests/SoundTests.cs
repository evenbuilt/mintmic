using System.Buffers.Binary;
using System.IO;
using MintMic.Analysis;
using MintMic.Apo;
using MintMic.Audio;
using MintMic.Core;
using MintMic.Diagnostics;
using MintMic.Engine;
using static MintMic.Tests.Synth;

namespace MintMic.Tests;

/// <summary>One sound: where it comes from, what it may contain, what it turns into.</summary>
public class SoundTests
{
    internal static readonly Measurements Room = Analyzer.Analyze(
        Mix(Pink(4, -50), Hum(4, 60, -48)), Mix(Voice(8, -30), Pink(8, -50), Hum(8, 60, -48)), Fs);

    [Theory]
    [InlineData(Mode.Gaming)]
    [InlineData(Mode.Streaming)]
    [InlineData(Mode.YouTube)]
    [InlineData(Mode.Podcast)]
    public void A_tuning_becomes_a_sound_that_draws_the_same_curve(Mode mode)
    {
        var tuning = Tuner.Tune(Room, mode);
        var s = Sound.FromTuning(Room, mode);
        Assert.Equal(tuning.PreampDb, s.LevelDb);
        Assert.Equal(tuning.Noise != NoiseLevel.Off, s.Noise.On);
        // Everything but the hum notches, which the sound sets itself, is the tuning's own.
        double Curve(IEnumerable<EqBand> bands, double hz) => bands.Where(b => b.Purpose != Tuner.HumPurpose).Sum(b => b.ToBiquad(Fs).ResponseDb(hz, Fs));
        foreach (var hz in new[] { 80.0, 200, 350, 1000, 3000, 6000, 12000 })
            Assert.Equal(Curve(tuning.Bands, hz), Curve(s.AllBands, hz), 0.05);
    }

    [Fact]
    public void A_tuning_comes_finished_and_the_gate_waits()
    {
        var s = Sound.FromTuning(Room, Mode.Gaming);
        Assert.False(s.Gate.On || s.Effects.On);
        Assert.True(s.Limiter.On && s.Finish.On && s.DeEsser.On && s.Compressor.On);
        // The finish hands the voice over as loud as it came. The compressor must not add to that.
        Assert.Equal(0, s.Compressor.MakeupDb);
        Assert.InRange(s.DeEsser.Amount, 20, 75);
        Assert.InRange(s.Gate.ThresholdDb, Room.NoiseFloorDb, Room.SpeechDb - 10);
        Assert.Equal(60, s.Hum.BaseHz);
    }

    [Fact]
    public void The_finish_slider_moves_everything_that_belongs_to_it_and_zero_is_without()
    {
        var s = Sound.FromTuning(Room, Mode.Podcast);
        var off = s.WithFinish(0);
        Assert.False(off.Finish.On || off.Compressor.On || off.DeEsser.On);
        Assert.Equal(s.Eq, off.Eq);
        Assert.Equal(s, off.WithFinish(s.Finish.Amount));
        Assert.True(s.WithFinish(100).Compressor.Ratio > s.WithFinish(10).Compressor.Ratio);
        // Switched off by hand, it stays off while the slider moves.
        var byHand = s.Switch(StageKind.DeEsser, false).WithFinish(80);
        Assert.False(byHand.DeEsser.On);
        Assert.Equal(off, s.WithFinish(double.NaN));
    }

    [Fact]
    public void Extras_only_run_where_they_were_asked_for()
    {
        var s = Sound.FromTuning(Room, Mode.Streaming) with { Echo = new(true, 60), Noise = new(true, NoiseLevel.High) };
        MicChain For(Mode mode, Extras? extras) => MicChain.For("mic", "Mic", s, mode, true, extras);
        var core = For(Mode.Streaming, new());
        Assert.False(core.Studio);
        Assert.Null(core.StudioNoiseDb);
        Assert.True(core.Before!.DoesNothing);

        var full = For(Mode.Streaming, Extras.Full);
        Assert.True(full.Studio);
        Assert.Equal(100, full.StudioNoiseDb);
        Assert.False(full.Before!.DoesNothing);
        Assert.Contains(" deep=100 ", EngineSound.For(full));
        Assert.DoesNotContain(" noise=", EngineSound.For(full));

        // A game never shares the processor with the big network, whatever is ticked.
        var game = For(Mode.Gaming, Extras.Full);
        Assert.False(game.Studio);
        Assert.Contains(" noise=", EngineSound.For(game));
    }

    [Fact]
    public void Artist_modes_are_offered_with_the_extra_or_while_in_use()
    {
        Assert.Equal(4, new Extras().Modes().Count());
        Assert.Contains(Mode.Rap, new Extras().Modes(Mode.Rap));
        Assert.Equal(6, Extras.Full.Modes().Count());
        Assert.False(Sound.FromTuning(Room, Mode.Singing).Noise.On);
        Assert.True(Sound.FromTuning(Room, Mode.Singing).Effects.On);
    }

    [Fact]
    public void Any_number_from_anywhere_ends_up_safe()
    {
        var rng = new Random(4);
        double Wild() => rng.Next(6) switch { 0 => double.NaN, 1 => double.PositiveInfinity, 2 => double.NegativeInfinity, 3 => 0, 4 => -1e9 * rng.NextDouble(), _ => 1e9 * rng.NextDouble() };
        for (int n = 0; n < 500; n++)
        {
            var s = new Sound
            {
                HighPass = new(true, Wild()), Hum = new(true, rng.Next()), Noise = new(true, (NoiseLevel)rng.Next(-5, 50)),
                Gate = new(true, Wild(), Wild()),
                Eq = new(true, Enumerable.Range(0, 30).Select(_ => new EqPoint((EqShape)rng.Next(-3, 9), Wild(), Wild(), Wild())).ToList()),
                DeEsser = new(true, Wild(), Wild()), Compressor = new(true, Wild(), Wild(), Wild(), Wild(), Wild()), Limiter = new(true, Wild()),
                Echo = new(true, Wild()), Finish = new(true, Wild()), Effects = new(true, Wild(), Wild(), Wild(), Wild()),
                LevelDb = Wild(), VolumeDb = Wild(), Warmth = Wild(), Clarity = Wild(),
            }.Clean();
            Assert.Equal(s, s.Clean());
            Assert.Equal(Sound.MaxPoints, s.Eq.Points.Count);
            Assert.InRange(s.HighPass.Hz, 20, 300);
            Assert.InRange(s.Limiter.CeilingDb, -12, 0);
            Assert.InRange(s.Echo.Amount, 0, 100);
            Assert.InRange(s.Finish.Amount, 0, 100);
            Assert.InRange(s.Effects.DelayMs, 40, 800);
            Assert.InRange(s.VolumeDb, -Sound.VolumeRange, Sound.VolumeRange);
            Assert.All(s.AllBands, b => Assert.True(double.IsFinite(b.FreqHz + b.GainDb + b.Q)));
            // And every line of it is something Equalizer APO reads back as meant.
            Assert.All(s.AllBands, b => Assert.NotNull(ApoParser.ParseFilter(MintMicFile.FilterLine(b))));
        }
    }

    [Fact]
    public void A_stage_that_is_off_leaves_nothing_behind()
    {
        var s = Sound.FromTuning(Room, Mode.Gaming) with { Warmth = 0, Clarity = 0 };
        foreach (var k in Enum.GetValues<StageKind>())
        {
            s = s.Switch(k, false);
            Assert.False(s.IsOn(k));
        }
        Assert.Empty(s.AllBands);
        var chain = MicChain.For("mic", "Mic", s, Mode.Gaming, true);
        Assert.False(chain.NeedsVoice);
        Assert.Null(chain.Noise);
        Assert.Equal(0, chain.LatencyMs);
    }

    [Fact]
    public void Resetting_one_stage_leaves_the_others()
    {
        var tuned = Sound.FromTuning(Room, Mode.Gaming);
        var changed = tuned with { Gate = new(true, -40, 100), Limiter = new(true, -3), Warmth = 2 };
        var reset = changed.Reset(StageKind.Gate, tuned);
        Assert.Equal(changed with { Gate = tuned.Gate }, reset);
        Assert.True(reset.Same(StageKind.Gate, tuned));
        Assert.False(reset.Same(StageKind.Limiter, tuned));
    }

    [Fact]
    public void Voice_settings_are_written_the_way_the_plugin_reads_them()
    {
        var chunk = VoicePlugin.Chunk(new(new(true, -45, 300), new(true, 70, 7000), new(true, -20, 4, 5, 120, 6), 3, new(true, -2),
            new(true, 60), new(true, 40), new(true, 20, 30, 450, 10)) { TargetDb = -22, Style = VoiceStyle.Rap });
        Assert.Equal("MMV2"u8.ToArray(), chunk[..4]);
        Assert.Equal(4 + 25 * 4, chunk.Length);
        var values = Enumerable.Range(0, 25).Select(i => BinaryPrimitives.ReadSingleLittleEndian(chunk.AsSpan(4 + i * 4))).ToArray();
        Assert.Equal(new[] { 1, -45, 300, 1, 0.7f, 7000, 1, -20, 4, 5, 120, 6, 3, 1, -2, 1, 0.6f, 1, 0.4f, -22, 2, 0.2f, 0.3f, 450, 0.1f }, values);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "LoadLibraryW")]
    static extern IntPtr Load(string path);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "FreeLibrary")]
    static extern bool Unload(IntPtr module);

    [Fact]
    public void Knows_whether_the_voice_plugin_is_running()
    {
        var dir = Directory.CreateTempSubdirectory("mintmic-tests-").FullName;
        try
        {
            Assert.Null(VoicePlugin.IsLoaded(dir));
            var dll = VoicePlugin.Install(dir);
            Assert.False(VoicePlugin.IsLoaded(dir));
            var module = Load(dll);
            Assert.NotEqual(IntPtr.Zero, module);
            Assert.True(VoicePlugin.IsLoaded(dir));
            Unload(module);
            Assert.False(VoicePlugin.IsLoaded(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Voice_plugin_installs_once_and_old_versions_go()
    {
        var dir = Directory.CreateTempSubdirectory("mintmic-tests-").FullName;
        try
        {
            var dll = VoicePlugin.Install(dir);
            var stamp = File.GetLastWriteTimeUtc(dll);
            var old = Path.Combine(Path.GetDirectoryName(dll)!, "mintmic-voice-00000000.dll");
            var other = Path.Combine(Path.GetDirectoryName(dll)!, "someone-elses.dll");
            File.WriteAllText(old, "x");
            File.WriteAllText(other, "x");
            VoicePlugin.DropOld(dir);
            Assert.False(File.Exists(old));
            Assert.True(File.Exists(other));
            Assert.Equal(dll, VoicePlugin.Install(dir));
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(dll));
            // A damaged copy is put right.
            File.WriteAllText(dll, "x");
            VoicePlugin.Install(dir);
            Assert.True(new FileInfo(dll).Length > 100_000);
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class HistoryTests
{
    [Fact]
    public void A_drag_is_one_step_and_a_pause_starts_another()
    {
        var h = new History<string>();
        var t = DateTime.UnixEpoch;
        h.Add("a", "warmth", t);
        h.Add("b", "warmth", t.AddMilliseconds(100));
        h.Add("c", "warmth", t.AddMilliseconds(900));
        Assert.Equal("a", h.Undo("d"));
        Assert.False(h.CanUndo);
        Assert.Equal("d", h.Redo("a"));

        h.Add("d", "warmth", t.AddSeconds(1)); // after an undo or redo a drag is always new
        h.Add("e", "warmth", t.AddSeconds(5));
        h.Add("f", "clarity", t.AddSeconds(5.1));
        Assert.Equal("f", h.Undo("g"));
        Assert.Equal("e", h.Undo("f"));
        Assert.Equal("d", h.Undo("e"));
    }

    [Fact]
    public void A_new_change_drops_what_was_undone_and_the_past_is_limited()
    {
        var h = new History<string>();
        for (int i = 0; i < 150; i++) h.Add(i.ToString());
        Assert.Equal("149", h.Undo("now"));
        Assert.True(h.CanRedo);
        h.Add("other");
        Assert.False(h.CanRedo);
        int steps = 0;
        while (h.Undo("x") is not null) steps++;
        Assert.InRange(steps, 90, 100);
    }
}

public sealed class SoundDeskTests : IDisposable
{
    const string Mic = "{0.0.1.00000000}.{00000000-0000-0000-0000-000000000001}";
    readonly string _root = Directory.CreateTempSubdirectory("mintmic-tests-").FullName;
    readonly AppCore _core;
    SoundDesk Desk => _core.Desk;

    public SoundDeskTests()
    {
        var apo = Directory.CreateDirectory(Path.Combine(_root, "apo")).FullName;
        _core = new AppCore(new SettingsStore(Path.Combine(_root, "settings")), () => new ApoInstall(apo, apo, "test"));
        var mic = _core.Settings.Mic(Mic, "Test mic");
        mic.Measurements = SoundTests.Room;
        mic.Mode = Mode.Gaming;
        _core.Settings.CurrentMicId = Mic;
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    string Written => File.ReadAllText(Path.Combine(_root, "apo", "mintmic.txt"));

    [Fact]
    public void Edits_reach_the_mic_and_can_be_undone_and_redone()
    {
        var tuned = Desk.Sound!;
        Assert.False(Desk.Unsaved || Desk.CanUndo);
        Desk.Edit(s => s with { HighPass = s.HighPass with { Hz = 141 } });
        Assert.True(Desk.Unsaved && Desk.CanUndo);
        Desk.Flush();
        Assert.Contains("Fc 141 Hz", Written);

        Desk.Undo();
        Desk.Flush();
        Assert.Equal(tuned, Desk.Sound);
        Assert.False(Desk.Unsaved);
        Assert.Null(_core.Current!.For(Mode.Gaming).Sound); // follows the tuning again
        Assert.DoesNotContain("Fc 141 Hz", Written);
        Desk.Redo();
        Assert.Equal(141, Desk.Sound!.HighPass.Hz);
    }

    [Fact]
    public void An_edit_that_changes_nothing_is_no_step()
    {
        Desk.Edit(s => s with { Warmth = 0 });
        Desk.Edit(s => s with { VolumeDb = double.NaN });
        Assert.False(Desk.CanUndo);
    }

    [Fact]
    public void Each_mode_keeps_its_own_changes_and_its_own_undo()
    {
        Desk.Edit(s => s with { Warmth = 3 });
        _core.SetMode(Mode.Podcast);
        Assert.Equal(0, Desk.Sound!.Warmth);
        Assert.False(Desk.CanUndo);
        _core.SetMode(Mode.Gaming);
        Assert.Equal(3, Desk.Sound!.Warmth);
        Assert.True(Desk.CanUndo);
    }

    [Fact]
    public void Profiles_save_switch_reset_and_delete()
    {
        Desk.Edit(s => s with { Clarity = 2 });
        var p = Desk.SaveAs("  Late\nnight ")!;
        Assert.Equal("Latenight", p.Name);
        Assert.False(Desk.Unsaved);
        Assert.Equal(p, Desk.Profile);

        Desk.Edit(s => s with { Clarity = 4 });
        Assert.True(Desk.Unsaved);
        Assert.Equal(2, p.Sound!.Clarity); // the profile only changes when saved
        Desk.ResetAll();
        Assert.Equal(2, Desk.Sound!.Clarity);
        Desk.Undo();
        Desk.Save();
        Assert.Equal(4, p.Sound!.Clarity);

        Desk.Use(null);
        Assert.Equal(0, Desk.Sound!.Clarity);
        Desk.Undo(); // switching is a step too
        Assert.Equal(p, Desk.Profile);

        Assert.Equal("Latenight 2", Desk.SaveAs("latenight")!.Name.Replace("latenight", "Latenight"));
        Desk.Use(p);
        Desk.Delete(p);
        Assert.Null(Desk.Profile);
        Assert.Equal(4, Desk.Sound!.Clarity); // the mic keeps its sound
        Assert.Null(Desk.SaveAs("   "));
    }

    [Fact]
    public void A_profile_brings_its_mode_along_and_survives_a_restart()
    {
        _core.SetMode(Mode.Podcast);
        Desk.Edit(s => s with { Warmth = 2 });
        var p = Desk.SaveAs("Show")!;
        _core.SetMode(Mode.Gaming);
        Desk.Use(p);
        Assert.Equal(Mode.Podcast, _core.Current!.Mode);

        var again = new AppCore(new SettingsStore(Path.Combine(_root, "settings")), () => null);
        Assert.Equal("Show", again.Desk.Profile!.Name);
        Assert.Equal(2, again.Desk.Sound!.Warmth);
        Assert.False(again.Desk.Unsaved);
    }

    [Fact]
    public void Before_is_the_bare_mic_and_never_gets_saved()
    {
        _core.Commit();
        Assert.Contains("Device:", Written);
        _core.SetBypassed(true);
        Assert.DoesNotContain("Device:", Written);
        _core.Commit(); // a slider moved meanwhile must not end it
        Assert.DoesNotContain("Device:", Written);
        Assert.True(new SettingsStore(Path.Combine(_root, "settings")).Load().Current!.Enabled);
        _core.SetBypassed(false);
        Assert.Contains("Device:", Written);
    }

    [Fact]
    public void Remove_everything_takes_every_copy_of_the_settings_and_the_plugins()
    {
        Desk.Edit(s => s with { Gate = s.Gate with { On = true } });
        Desk.SaveAs("Gone");
        _core.Commit();
        File.WriteAllText(Path.Combine(_root, "settings", "settings.v1.json"), "{}");
        Assert.True(Directory.Exists(Path.Combine(_root, "apo", "MintMic")));
        // Not RemoveEverything itself: it would also clear this PC's real start-with-Windows entry.
        var result = _core.Sync!.Config.RemoveEverything();
        Assert.Empty(result.LeftBehind);
        Assert.False(Directory.Exists(Path.Combine(_root, "apo", "MintMic")));
        Assert.Equal(new[] { "settings.json", "settings.v1.json" }, _core.Store.OwnFiles().Select(Path.GetFileName).Order());
    }
}

public class LevelTapTests
{
    [Fact]
    public void Peak_is_taken_once_and_a_burst_of_clipping_counts_once()
    {
        var tap = new LevelTap();
        var x = new float[4800];
        x[100] = 0.5f;
        tap.Add(x, x.Length, 48000);
        Assert.Equal(-6.02, tap.TakePeakDb(), 0.01);
        Assert.True(tap.TakePeakDb() < -100);
        for (int i = 200; i < 260; i++) x[i] = 1;
        tap.Add(x, x.Length, 48000);
        Assert.Equal(1, tap.Clips);
        Array.Clear(x);
        for (int i = 0; i < 5; i++) tap.Add(x, x.Length, 48000);
        x[0] = -1;
        tap.Add(x, x.Length, 48000);
        Assert.Equal(2, tap.Clips);
    }

    [Fact]
    public void Copy_gives_the_newest_samples_in_order()
    {
        var tap = new LevelTap();
        var x = Enumerable.Range(0, 6000).Select(i => i / 6001f).ToArray();
        tap.Add(x, 6000, 48000);
        var y = new double[LevelTap.Window];
        tap.Copy(y);
        Assert.Equal(x[^1], y[^1], 1e-6);
        Assert.Equal(x[6000 - LevelTap.Window], y[0], 1e-6);
    }
}

public class SelfMonitorTests
{
    static float[] Block(double amp, int at, int n = 480) =>
        Enumerable.Range(at, n).Select(i => (float)(amp * Math.Sin(2 * Math.PI * 300 * i / 48000))).ToArray();

    [Fact]
    public void Plays_smoothly_with_little_delay_and_never_too_loud()
    {
        var feed = new SelfMonitor.Feed(48000);
        var y = new List<float>();
        var buffer = new float[480];
        for (int b = 0; b < 200; b++)
        {
            feed.Add(Block(b % 50 < 3 ? 1 : 0.2, b * 480), 480);
            feed.Read(buffer, 0, 480);
            y.AddRange(buffer);
        }
        Assert.True(y.Max(Math.Abs) <= 0.71f);
        int first = y.FindIndex(v => v != 0);
        Assert.InRange(first, 0, 48000 * 30 / 1000);
        Assert.Equal(0, SignalCheck.CountGaps(y.Skip(4800).ToArray(), 48000));
    }

    [Fact]
    public void Howling_stops_it_but_loud_talking_does_not()
    {
        int stopped = 0;
        var feed = new SelfMonitor.Feed(48000);
        feed.Howling += () => stopped++;
        for (int b = 0; b < 300; b++) feed.Add(Block(b % 40 < 30 ? 0.8 : 0.05, b * 480), 480); // 300 ms words
        Assert.Equal(0, stopped);
        for (int b = 0; b < 70; b++) feed.Add(Block(0.9, b * 480), 480);
        Assert.Equal(1, stopped);
    }

    [Fact]
    public void A_faster_mic_clock_never_piles_up_delay()
    {
        var feed = new SelfMonitor.Feed(48000);
        var buffer = new float[480];
        int added = 0;
        for (int b = 0; b < 2000; b++)
        {
            feed.Add(Block(0.1, added, 485), 485);
            added += 485;
            feed.Read(buffer, 0, 480);
        }
        int left = 0;
        while (left < 48000)
        {
            feed.Read(buffer, 0, 480);
            if (buffer.All(v => v == 0)) break;
            left += 480;
        }
        Assert.InRange(left / 48.0, 0, 80);
    }
}
