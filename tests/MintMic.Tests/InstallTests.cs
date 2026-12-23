using System.IO;
using MintMic.Apo;
using MintMic.Core;
using MintMic.Engine;
using MintMic.Native;

namespace MintMic.Tests;

sealed class FakeDefaults : IWindowsDefaults
{
    public readonly Dictionary<(bool Mic, bool Calls), string> Now = new()
    {
        [(true, false)] = "desk mic", [(true, true)] = "headset mic", [(false, false)] = "speakers", [(false, true)] = "headset",
    };
    public readonly HashSet<string> There = new() { "desk mic", "headset mic", "speakers", "headset", "cable in", "cable out" };
    public string? Get(bool mic, bool calls) => Now.GetValueOrDefault((mic, calls));
    public bool IsThere(string id) => There.Contains(id);
    public string? Another(bool mic, string butNot) => There.FirstOrDefault(d => d != butNot && d.Contains("mic") == mic && !d.StartsWith("cable"));
    public bool Set(string id, bool calls)
    {
        if (!There.Contains(id)) return false;
        Now[(id.Contains("mic") || id == "cable out", calls)] = id;
        return true;
    }
    public void DriverTakesOver()
    {
        foreach (bool calls in new[] { false, true }) (Now[(true, calls)], Now[(false, calls)]) = ("cable out", "cable in");
    }
}

public sealed class InstallTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "mintmic-install-tests-" + Guid.NewGuid().ToString("N"));
    readonly FakeDriver _driver = new() { There = null };
    readonly FakeDefaults _windows = new();
    static readonly VirtualMic Cable = new("cable in", "cable out", "CABLE Output (VB-Audio Virtual Cable)");

    public void Dispose()
    {
        for (int i = 0; i < 20 && Directory.Exists(_root); i++)
            try { Directory.Delete(_root, true); } catch { Thread.Sleep(100); }
    }

    AppCore Core(ApoInstall? apo = null) => new(new SettingsStore(Path.Combine(_root, "settings")), () => apo, _driver, _windows);

    [Fact]
    public void Headphones_come_back_after_the_driver_took_their_place_but_the_mic_stays()
    {
        SetupTasks.AfterInstall(Core(), startup: true);
        _driver.There = Cable;
        _windows.DriverTakesOver();

        var core = Core(); // the first start after the restart
        core.RefreshDevices();
        Assert.Equal("speakers", _windows.Now[(false, false)]);
        Assert.Equal("headset", _windows.Now[(false, true)]);
        Assert.True(core.Defaults.IsDefaultMic);

        // Only once: from here on it's the person's choice.
        _windows.Now[(false, false)] = "cable in";
        core.RefreshDevices();
        Core().RefreshDevices();
        Assert.Equal("cable in", _windows.Now[(false, false)]);
    }

    [Fact]
    public void What_was_ticked_in_the_installer_arrives_and_an_update_keeps_it()
    {
        Assert.Equal(new Extras(), Core().Settings.Extras);
        SetupTasks.AfterInstall(Core(), null, SetupTasks.ReadExtras("extras=coach,echo,studio,artist"));
        Assert.Equal(Extras.Full, Core().Settings.Extras);
        SetupTasks.AfterInstall(Core(), null, SetupTasks.ReadExtras("extras=keep"));
        Assert.Equal(Extras.Full, Core().Settings.Extras);
        SetupTasks.AfterInstall(Core(), null, SetupTasks.ReadExtras("extras=none"));
        Assert.Equal(new Extras { MicCoach = false }, Core().Settings.Extras);
        foreach (var nonsense in new[] { "", "echo", "extras=echo,virus", "extras=Echo" }) Assert.Null(SetupTasks.ReadExtras(nonsense));
        Assert.Null(SetupTasks.TryRun(new[] { "--uninstalling", "profiles=keep", "extras=echo" }));
        Assert.Null(SetupTasks.TryRun(new[] { "--installed", "a", "b", "c" }));
    }

    [Fact]
    public void Uninstalling_puts_the_old_mics_back_and_can_keep_profiles()
    {
        var core = Core();
        SetupTasks.AfterInstall(core, startup: false);
        Assert.False(core.Settings.StartWithWindows);
        _driver.There = Cable;
        Assert.True(core.Defaults.UseVirtualMic());
        core.Settings.Profiles.Add(new Profile { Id = "a", Name = "Mine", Sound = Sound.FromTuning(SoundTests.Room, Mode.Gaming) });
        core.Save();

        SetupTasks.BeforeUninstall(Core(), keep: true);
        Assert.Equal("desk mic", _windows.Now[(true, false)]);
        Assert.Equal("headset mic", _windows.Now[(true, true)]);
        Assert.Equal("Mine", Assert.Single(Core().Settings.Profiles).Name);

        SetupTasks.BeforeUninstall(Core(), keep: false);
        Assert.False(File.Exists(Path.Combine(_root, "settings", "settings.json")));
    }

    [Fact]
    public void A_mic_that_is_gone_is_replaced_by_one_that_is_there()
    {
        var core = Core();
        core.Defaults.Remember();
        _driver.There = Cable;
        core.Defaults.UseVirtualMic();
        _windows.There.Remove("desk mic");
        core.Defaults.Restore();
        Assert.Equal("headset mic", _windows.Now[(true, false)]);
    }

    [Fact]
    public void Remembering_never_takes_the_cable_for_the_old_device()
    {
        var core = Core();
        core.Defaults.Remember();
        _driver.There = Cable;
        _windows.DriverTakesOver();
        Assert.False(core.Defaults.Remember());
        Assert.Equal("desk mic", core.Settings.DefaultsBefore!.Mic);
    }

    [Fact]
    public void Uninstalling_takes_MintMic_out_of_Equalizer_APO_and_leaves_the_rest()
    {
        var config = Directory.CreateDirectory(Path.Combine(_root, "EqualizerAPO", "config")).FullName;
        var txt = Path.Combine(config, "config.txt");
        File.WriteAllText(txt, "Preamp: -6 dB\r\n");
        var core = Core(new ApoInstall(Path.GetDirectoryName(config)!, config, "1.4"));
        core.Sync!.Config.Hook();
        SetupTasks.BeforeUninstall(core, keep: true);
        Assert.Equal("Preamp: -6 dB\r\n", File.ReadAllText(txt));
    }

    [Fact]
    public void A_throwaway_folder_never_reaches_Windows_own_settings()
    {
        var store = new SettingsStore(Path.Combine(_root, "settings"));
        Assert.False(store.IsReal);
        Assert.Null(new NoDefaults().Get(true, true));
    }

    [Fact]
    public void Only_profile_files_are_handed_over()
    {
        Directory.CreateDirectory(_root);
        string good = Path.Combine(_root, "a.mintmic"), other = Path.Combine(_root, "b.exe");
        File.WriteAllText(good, "x");
        File.WriteAllText(other, "x");
        Assert.Equal(new[] { good }, HandOver.Files(new[] { good, other, "c.mintmic", Path.Combine(_root, "gone.mintmic"), "--tray" }));

        var name = "mintmic-test-" + Guid.NewGuid().ToString("N");
        var got = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var pipe = new HandOver(name, f => { foreach (var x in f) got.Enqueue(x); });
        Assert.True(HandOver.Send(name, new[] { good, other }));
        Assert.True(HandOver.Send(name, new[] { good }));
        for (int i = 0; i < 100 && got.Count < 2; i++) Thread.Sleep(20);
        Assert.Equal(new[] { good, good }, got);
    }
}
