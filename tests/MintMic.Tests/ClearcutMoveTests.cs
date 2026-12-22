using System.IO;
using System.Text;
using MintMic.Analysis;
using MintMic.Apo;
using MintMic.Core;
using static MintMic.Tests.Synth;

namespace MintMic.Tests;

/// <summary>Moving from Clearcut, MintMic's old name, must lose nothing and touch nothing else.</summary>
public sealed class ClearcutMoveTests : IDisposable
{
    const string OldLine = "Include: clearcut.txt";
    const string Mic = "{0.0.1.00000000}.{00000000-0000-0000-0000-000000000001}";
    static readonly string Rest = "Preamp: -6 dB\r\nInclude: example.txt\r\nGraphicEQ: 25 0; 40 0\r\n";

    readonly string _root = Path.Combine(Path.GetTempPath(), "mintmic-tests-" + Guid.NewGuid().ToString("N"));
    readonly string _apo, _old, _new;

    public ClearcutMoveTests()
    {
        _apo = Directory.CreateDirectory(Path.Combine(_root, "apo")).FullName;
        _old = Directory.CreateDirectory(Path.Combine(_root, "Clearcut")).FullName;
        _new = Path.Combine(_root, "MintMic");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    string ConfigTxt => Path.Combine(_apo, "config.txt");
    ApoConfig Config() => new(_apo, Path.Combine(_new, "backup"));

    /// <summary>What Clearcut leaves in Equalizer APO's folder.</summary>
    void OldApoFiles(string? config = null)
    {
        File.WriteAllText(ConfigTxt, config ?? OldLine + "\r\n" + Rest);
        File.WriteAllText(Path.Combine(_apo, "clearcut.txt"), "Preamp: 1.0 dB\r\n");
        File.WriteAllText(Path.Combine(_apo, "config.txt.clearcut-backup"), Rest);
        Directory.CreateDirectory(Path.Combine(_apo, "Clearcut"));
        File.WriteAllText(Path.Combine(_apo, "Clearcut", "rnnoise.dll"), "x");
    }

    [Theory]
    [InlineData("Include: clearcut.txt\r\nPreamp: -6 dB\r\n", "Include: mintmic.txt\r\nPreamp: -6 dB\r\n")]
    [InlineData("Preamp: -6 dB\n  include: CLEARCUT.txt \nInclude: example.txt\n", "Preamp: -6 dB\nInclude: mintmic.txt\nInclude: example.txt\n")]
    [InlineData("Preamp: -6 dB\r\nInclude: clearcut.txt", "Preamp: -6 dB\r\nInclude: mintmic.txt")]
    [InlineData("Include: mintmic.txt\r\nInclude: clearcut.txt\r\nPreamp: -6 dB\r\n", "Include: mintmic.txt\r\nPreamp: -6 dB\r\n")]
    [InlineData("# Include: clearcut.txt is old\r\nInclude: clearcut.txt\r\n", "# Include: clearcut.txt is old\r\nInclude: mintmic.txt\r\n")]
    public void Only_the_old_line_changes(string before, string after)
    {
        OldApoFiles(before);
        Assert.False(Config().IsHooked());
        Config().Hook();
        Assert.Equal(after, File.ReadAllText(ConfigTxt));
        Assert.True(Config().IsHooked());
        Assert.False(Config().HasClearcut());
    }

    [Fact]
    public void Old_files_stay_until_the_line_is_gone()
    {
        OldApoFiles();
        Config().DropClearcut();
        Assert.True(File.Exists(Path.Combine(_apo, "clearcut.txt")));
        Config().Hook();
        Config().DropClearcut();
        Assert.False(File.Exists(Path.Combine(_apo, "clearcut.txt")));
        Assert.False(Directory.Exists(Path.Combine(_apo, "Clearcut")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Remove_everything_still_restores_the_file_from_before_Clearcut(bool moved)
    {
        OldApoFiles();
        if (moved) Config().Hook();
        var result = Config().RemoveEverything();
        Assert.True(result.Restored);
        Assert.Empty(result.LeftBehind);
        Assert.Equal(Rest, File.ReadAllText(ConfigTxt));
        Assert.Equal(new[] { ConfigTxt }, Directory.GetFileSystemEntries(_apo));
    }

    [Fact]
    public void Every_settings_file_comes_along()
    {
        Directory.CreateDirectory(Path.Combine(_old, "backup"));
        Directory.CreateDirectory(Path.Combine(_old, "diagnostics"));
        File.WriteAllText(Path.Combine(_old, "settings.json"), "{\"Version\":1}");
        File.WriteAllText(Path.Combine(_old, "backup", "config.txt"), Rest);
        File.WriteAllText(Path.Combine(_old, "backup", "config.txt.created-by-clearcut"), "");
        File.WriteAllText(Path.Combine(_old, "diagnostics", "last-report.json"), "{}");

        Assert.True(ClearcutMove.MoveSettings(_old, _new));

        Assert.Equal("{\"Version\":1}", File.ReadAllText(Path.Combine(_new, "settings.json")));
        Assert.Equal(Rest, File.ReadAllText(Path.Combine(_new, "backup", "config.txt")));
        Assert.True(File.Exists(Path.Combine(_new, "backup", "config.txt.created-by-mintmic")));
        Assert.True(File.Exists(Path.Combine(_new, "diagnostics", "last-report.json")));
        Assert.False(Directory.Exists(_old));
        Assert.False(ClearcutMove.MoveSettings(_old, _new));
    }

    [Fact]
    public void Existing_MintMic_settings_are_never_overwritten()
    {
        Directory.CreateDirectory(_new);
        File.WriteAllText(Path.Combine(_new, "settings.json"), "new");
        File.WriteAllText(Path.Combine(_old, "settings.json"), "old");
        Assert.False(ClearcutMove.MoveSettings(_old, _new));
        Assert.Equal("new", File.ReadAllText(Path.Combine(_new, "settings.json")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(_old, "settings.json")));
    }

    [Fact]
    public void A_failed_copy_leaves_the_old_settings_and_can_run_again()
    {
        Directory.CreateDirectory(Path.Combine(_old, "backup"));
        File.WriteAllText(Path.Combine(_old, "settings.json"), "old");
        var locked = Path.Combine(_old, "backup", "config.txt");
        File.WriteAllText(locked, Rest);
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.ThrowsAny<IOException>(() => ClearcutMove.MoveSettings(_old, _new));
        Assert.Equal("old", File.ReadAllText(Path.Combine(_old, "settings.json")));
        Assert.False(File.Exists(Path.Combine(_new, "settings.json")));
        Assert.True(ClearcutMove.MoveSettings(_old, _new));
        Assert.Equal("old", File.ReadAllText(Path.Combine(_new, "settings.json")));
    }

    [Fact]
    public void The_whole_move_ends_with_the_same_sound()
    {
        OldApoFiles();
        var s = new AppSettings();
        var mic = s.Mic(Mic, "Studio Mic");
        mic.Measurements = Analyzer.Analyze(Pink(4, -45), Mix(Voice(10, -30), Pink(10, -45)), Fs);
        mic.For(Mode.Gaming).Sound = mic.Tuned(Mode.Gaming)! with { Clarity = 2 };
        s.CurrentMicId = Mic;
        new SettingsStore(_old).Save(s);
        string expected = MintMicFile.FilterLine(mic.Result()!.Bands[0]);

        ClearcutMove.MoveSettings(_old, _new);
        var core = new AppCore(new SettingsStore(_new), () => new ApoInstall(_apo, _apo, "test"));
        Assert.True(core.Apply(), core.Problem);

        Assert.Equal(2, core.Current!.SoundFor(Mode.Gaming)!.Clarity);
        Assert.Contains(expected, File.ReadAllText(Path.Combine(_apo, "mintmic.txt")));
        Assert.Equal("Include: mintmic.txt\r\n" + Rest, File.ReadAllText(ConfigTxt));
        Assert.Equal(Rest, File.ReadAllText(Path.Combine(_apo, "config.txt.mintmic-backup")));
        Assert.False(File.Exists(Path.Combine(_apo, "clearcut.txt")));
    }
}
