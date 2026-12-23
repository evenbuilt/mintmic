using System.Diagnostics;
using System.IO;
using System.Text;
using MintMic.Analysis;
using MintMic.Apo;
using MintMic.Audio;
using MintMic.Core;
using MintMic.Engine;
using static MintMic.Tests.Synth;

namespace MintMic.Tests;

sealed class FakeDriver : IVirtualMicDriver
{
    public VirtualMic? There = new("{0.0.0.00000000}.{nobody-play}", "{0.0.1.00000000}.{nobody-record}", "Test Cable");
    public string Name => "Test";
    public string Maker => "Test";
    public string Website => "";
    public string DownloadUrl => "";
    public IReadOnlyList<string> Steps => Array.Empty<string>();
    public VirtualMic? Find() => There;
    public bool Owns(string deviceName) => false;
}

/// <summary>The real engine program, talked to the way MintMic does. No test opens a real mic: the ids lead nowhere.</summary>
public sealed class EngineTests : IDisposable
{
    const string NoMic = "{0.0.1.00000000}.{nobody}";
    readonly string _root = Path.Combine(Path.GetTempPath(), "mintmic-engine-tests-" + Guid.NewGuid().ToString("N"));
    string Dir => Path.Combine(_root, "engine");
    string Apo => Path.Combine(_root, "EqualizerAPO", "config");

    public void Dispose()
    {
        for (int i = 0; i < 20 && Directory.Exists(_root); i++)
            try { Directory.Delete(_root, true); } catch { Thread.Sleep(100); }
    }

    static void Until(Func<bool> ok, string what, int ms = 8000)
    {
        var sw = Stopwatch.StartNew();
        while (!ok())
        {
            Assert.True(sw.ElapsedMilliseconds < ms, what);
            Thread.Sleep(20);
        }
    }

    Process[] Engines() => Process.GetProcessesByName(Path.GetFileNameWithoutExtension(EngineProcess.Install(Dir)))
        .Where(p => { try { return p.MainModule!.FileName.StartsWith(Dir, StringComparison.OrdinalIgnoreCase); } catch { return false; } }).ToArray();

    AppCore Core(FakeDriver driver, bool apo = false)
    {
        ApoInstall? install = null;
        if (apo)
        {
            Directory.CreateDirectory(Apo);
            install = new ApoInstall(Path.GetDirectoryName(Apo)!, Apo, "1.4");
        }
        return new AppCore(new SettingsStore(Path.Combine(_root, "settings")), () => install, driver);
    }

    static MicSettings Tuned(AppCore core, string id = NoMic)
    {
        var mic = core.Settings.Mic(id, "Desk mic");
        mic.Measurements = SoundTests.Room;
        mic.TunedAt = DateTimeOffset.Now;
        core.Settings.CurrentMicId = id;
        return mic;
    }

    [Fact]
    public void A_sound_is_written_in_the_engines_words()
    {
        var chain = new MicChain("x", "Desk mic", new EqBand[]
        {
            new(FilterKind.HighPass, 80, 0, 0.707, ""), new(FilterKind.Peak, 60, -12, 16, Tuner.HumPurpose), new(FilterKind.Peak, 3500, 3, 0.9, ""),
        }, -3.25, null);
        Assert.Equal("on clean=hp:80:0:0.707 clean=pk:60:-12:16 tone=pk:3500:3:0.9 gain=-3.25", EngineSound.For(chain));
    }

    [Theory]
    [InlineData(Mode.Gaming)]
    [InlineData(Mode.Podcast)]
    [InlineData(Mode.Singing)]
    [InlineData(Mode.Rap)]
    public void Every_tuning_is_a_sound_the_engine_accepts_and_stays_below_full_scale(Mode mode)
    {
        var core = Core(new FakeDriver());
        var mic = Tuned(core);
        mic.Mode = mode;
        var clip = Mix(Voice(4, -20), Fan(4, -50));
        foreach (var chain in new[] { mic.Chain(NoMic)!, mic.Chain(NoMic, VoiceEngine.Here(Extras.Full))! })
        {
            var heard = EngineProcess.Render(Dir, clip, EngineSound.For(chain), chain.Studio);
            Assert.Equal(clip.Length, heard.Length);
            Assert.All(heard, v => Assert.True(float.IsFinite(v) && Math.Abs(v) < 1));
            Assert.Contains(heard, v => Math.Abs(v) > 0.02);
        }
    }

    /// <summary>The point of the finish: leaning in and out no longer matters, and it isn't simply louder.</summary>
    [Fact]
    public void The_finish_brings_near_and_far_together()
    {
        var core = Core(new FakeDriver());
        var mic = Tuned(core);
        mic.Mode = Mode.Podcast;
        double level = SoundTests.Room.SpeechDb;
        // Said close, then with the head turned away.
        var clip = Voice(16, level);
        for (int i = clip.Length / 2; i < clip.Length; i++) clip[i] *= 0.4f;
        (double Near, double Far) Hear(Sound s)
        {
            var y = EngineProcess.Render(Dir, clip, EngineSound.For(MicChain.For(NoMic, "Mic", s with { Noise = s.Noise with { On = false } }, Mode.Podcast, true)));
            double Loud(int from, int to) => Player.Loudness(y[from..to], Fs);
            return (Loud(3 * Fs, 8 * Fs), Loud(11 * Fs, 16 * Fs));
        }
        var tuned = Sound.FromTuning(SoundTests.Room, Mode.Podcast);
        var (plainNear, plainFar) = Hear(tuned.WithFinish(0));
        var (near, far) = Hear(tuned);
        Assert.InRange(plainNear - plainFar, 6, 10);
        // How far it reaches depends on the slider, so a natural sound keeps some of the difference.
        Assert.InRange(near - far, -2, (plainNear - plainFar) / 2);
        var (fullNear, fullFar) = Hear(tuned.WithFinish(100));
        Assert.InRange(fullNear - fullFar, -2, near - far - 0.5);
        Assert.InRange(near - plainNear, -3, 3);
    }

    [Fact]
    public void Off_is_the_mic_itself()
    {
        var clip = Voice(1, -20);
        var heard = EngineProcess.Render(Dir, clip, EngineSound.Off);
        for (int i = 4800; i < clip.Length - 4800; i++) Assert.Equal(clip[i], heard[i], 4);
    }

    [Fact]
    public void Nonsense_is_refused_not_played() =>
        Assert.Throws<IOException>(() => EngineProcess.Render(Dir, Voice(0.2, -20), "on tone=pk:what:3:1"));

    [Fact]
    public void Says_when_the_mic_is_missing_and_ends_when_told()
    {
        using var engine = new EngineProcess(Dir);
        engine.Run(NoMic, "{0.0.0.00000000}.{nobody}", EngineSound.Off);
        Until(() => engine.State is EngineState.MicGone or EngineState.OutputGone, "never said what's missing: " + engine.State);
        Assert.Single(Engines());
        engine.Stop();
        Assert.Equal(EngineState.Off, engine.State);
        Assert.Empty(Engines());
    }

    [Fact]
    public void Comes_back_after_a_crash_and_tells()
    {
        using var engine = new EngineProcess(Dir);
        int crashes = 0;
        engine.Crashed += () => Interlocked.Increment(ref crashes);
        engine.Run(NoMic, "{0.0.0.00000000}.{nobody}", EngineSound.Off);
        Until(() => Engines().Length == 1, "never started");
        int first = Engines()[0].Id;
        Engines()[0].Kill();
        Until(() => Engines() is [var p] && p.Id != first, "never came back");
        Assert.Equal(1, crashes);
        engine.Stop();
        Thread.Sleep(600);
        Assert.Empty(Engines()); // stopping on purpose is no crash
        Assert.Equal(1, crashes);
    }

    [Fact]
    public async Task Stopping_right_when_it_ends_by_itself_never_locks_up()
    {
        // It exits on its own while MintMic stops it: the two used to wait for each other.
        var work = Task.Run(() => Parallel.For(0, 40, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            using var engine = new EngineProcess(Path.Combine(Dir, (i % 4).ToString()));
            engine.Run(NoMic, "{0.0.0.00000000}.{nobody}", EngineSound.Off);
            Thread.Sleep(i * 3 % 50);
            engine.Stop();
        }));
        await work.WaitAsync(TimeSpan.FromSeconds(20)); // or it is locked up
    }

    [Fact]
    public void A_changed_program_file_is_put_right()
    {
        var path = EngineProcess.Install(Dir);
        File.WriteAllText(path, "not the engine");
        Assert.Equal(path, EngineProcess.Install(Dir));
        Assert.True(new FileInfo(path).Length > 100_000);
        Assert.True(File.Exists(Path.Combine(Dir, "LICENSES.txt")));
    }

    [Fact]
    public void Reads_what_the_engine_measured()
    {
        var s = EngineProcess.Read("stats frames=48000 dry=1 lost=2 delay=24.8 busiest=3 cpu=0.7 in=-20 out=-18".Split(' '));
        Assert.Equal(new EngineStats(24.8, 0.7, 3, 48000), s);
    }

    [Fact]
    public void Runs_only_for_a_tuned_mic_and_only_with_a_virtual_mic()
    {
        var driver = new FakeDriver();
        var core = Core(driver);
        core.SwitchToEngine();
        Assert.Equal(EngineState.Off, core.Engine!.State); // nothing tuned, so the mic stays closed
        Tuned(core);
        core.Commit();
        Assert.NotEqual(EngineState.Off, core.Engine.State);

        driver.There = null;
        core.RefreshDevices();
        Assert.Equal(EngineState.OutputGone, core.Engine.State);
        Assert.Empty(Engines(Path.Combine(_root, "settings")));
        driver.There = new("a", "b", "Test Cable");
        core.RefreshDevices();
        Assert.NotEqual(EngineState.Off, core.Engine.Process.State);
        core.Close();
        Assert.Empty(Engines(Path.Combine(_root, "settings")));
    }

    static Process[] Engines(string under) => Process.GetProcesses().Where(p => p.ProcessName.StartsWith("mintmic-engine"))
        .Where(p => { try { return p.MainModule!.FileName.StartsWith(under, StringComparison.OrdinalIgnoreCase); } catch { return false; } }).ToArray();

    [Fact]
    public void Moving_over_silences_the_old_lines_and_removing_them_leaves_the_rest()
    {
        var mine = Encoding.ASCII.GetBytes("Preamp: -6 dB\r\nInclude: example.txt\r\n");
        var core = Core(new FakeDriver(), apo: true);
        var txt = Path.Combine(Apo, "config.txt");
        File.WriteAllBytes(txt, mine);
        Tuned(core);
        core.Commit();
        Assert.True(core.Sync!.Config.IsHooked());
        Assert.False(core.HasOldLines); // they are in use

        core.SwitchToEngine();
        Assert.True(core.HasOldLines);
        var left = File.ReadAllLines(Path.Combine(Apo, "mintmic.txt")).Where(l => l.Length > 0 && l[0] != '#');
        Assert.DoesNotContain(left, l => l.StartsWith("Filter") || l.StartsWith("Preamp") || l.StartsWith("VSTPlugin"));

        Assert.Null(core.RemoveOldLines());
        Assert.False(core.HasOldLines);
        Assert.Equal(mine, File.ReadAllBytes(txt));
        core.Commit();
        Assert.Equal(mine, File.ReadAllBytes(txt)); // and nothing puts them back
        core.Close();
    }

    [Fact]
    public void Remembers_the_engine_and_removes_it_with_everything()
    {
        var core = Core(new FakeDriver());
        Tuned(core);
        core.SwitchToEngine();
        core.Close();

        var next = Core(new FakeDriver());
        Assert.NotNull(next.Engine);
        next.Apply();
        var result = next.RemoveEverything();
        Assert.False(result.TouchedApo);
        Assert.Null(next.Engine);
        Assert.False(Directory.Exists(next.Store.EngineDir));
    }
}
