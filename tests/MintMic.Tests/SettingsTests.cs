using System.IO;
using System.Text.Json;
using System.Windows.Input;
using MintMic.Analysis;
using MintMic.Core;
using static MintMic.Tests.Synth;

namespace MintMic.Tests;

public class SettingsTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "mintmic-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    static Measurements Measure(int fs)
    {
        var noise = Pink(4, -60, fs: fs);
        var speech = Mix(Voice(10, -22, fs: fs), Pink(10, -60, fs: fs));
        return Analyzer.Analyze(noise, speech, fs);
    }

    [Fact]
    public void RoundTripKeepsTuningHotkeyAndNaNBands()
    {
        var store = new SettingsStore(_dir);
        var s = new AppSettings { StartWithWindows = false, MuteHotkey = new Hotkey(ModifierKeys.Control | ModifierKeys.Shift, Key.F13) };
        var mic = s.Mic("mic-1", "Studio Mic");
        mic.Measurements = Measure(16000); // a 16 kHz headset: bands above 8 kHz are NaN
        mic.Mode = Mode.Podcast;
        mic.Enabled = false;
        mic.TunedAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var sound = mic.Tuned(Mode.Podcast)! with { Warmth = 1.5, Gate = new(true, -47, 300) };
        mic.For(Mode.Podcast).Sound = sound;
        mic.For(Mode.Podcast).ProfileId = "p1";
        s.Profiles.Add(new Profile { Id = "p1", Name = "Late night", Mode = Mode.Podcast, Sound = sound });
        s.CurrentMicId = "mic-1";
        store.Save(s);

        var back = store.Load();
        Assert.False(back.StartWithWindows);
        Assert.Equal(s.MuteHotkey, back.MuteHotkey);
        Assert.Equal("mic-1", back.CurrentMicId);
        var m = back.Current!;
        Assert.True(m.IsTuned);
        Assert.Equal(Mode.Podcast, m.Mode);
        Assert.False(m.Enabled);
        Assert.Equal(mic.TunedAt, m.TunedAt);
        Assert.Equal(sound, m.SoundFor(Mode.Podcast));
        Assert.Equal("p1", m.For(Mode.Podcast).ProfileId);
        Assert.Equal(sound, Assert.Single(back.Profiles).Sound);

        // The tuning rebuilt from the stored numbers is the same one.
        var a = mic.Result()!;
        var b = m.Result()!;
        Assert.Equal(a.PreampDb, b.PreampDb);
        Assert.Equal(a.Bands.Count, b.Bands.Count);
        for (int i = 0; i < a.Bands.Count; i++) Assert.Equal(a.Bands[i], b.Bands[i]);
    }

    /// <summary>What version 1 wrote: three sliders per mode, no sound.</summary>
    [Fact]
    public void Version1SlidersBecomeTheSameSound()
    {
        var store = new SettingsStore(_dir);
        var s = new AppSettings { CurrentMicId = "mic-1" };
        s.Mic("mic-1", "Studio Mic").Measurements = Measure(48000);
        store.Save(s);
        var old = File.ReadAllText(store.FilePath).Replace("\"Version\": 2", "\"Version\": 1")
            .Replace("\"Modes\": {}", "\"Modes\": { \"Gaming\": { \"Warmth\": 2, \"Clarity\": -1.5, \"Noise\": \"Off\" }, \"Podcast\": {} }");
        Assert.Contains("\"Clarity\": -1.5", old);
        File.WriteAllText(store.FilePath, old);

        var back = store.Load();
        var m = back.Current!;
        var tuned = m.Tuned(Mode.Gaming)!;
        Assert.Equal(AppSettings.CurrentVersion, back.Version);
        Assert.Equal(tuned with { Warmth = 2, Clarity = -1.5, Noise = tuned.Noise with { On = false } }, m.SoundFor(Mode.Gaming));
        Assert.Null(m.For(Mode.Podcast).Sound); // untouched modes keep following the tuning
        Assert.Equal(old, File.ReadAllText(Path.Combine(_dir, "settings.v1.json")));

        store.Save(back);
        Assert.Equal(m.SoundFor(Mode.Gaming), store.Load().Current!.SoundFor(Mode.Gaming));
        Assert.Equal(2, store.OwnFiles().Count);
    }

    [Fact]
    public void AHandEditedSoundIsPulledBackIntoRangeOrDropped()
    {
        var store = new SettingsStore(_dir);
        var s = new AppSettings { CurrentMicId = "mic-1" };
        var mic = s.Mic("mic-1", "Studio Mic");
        mic.Measurements = Measure(48000);
        mic.For(Mode.Gaming).Sound = mic.Tuned(Mode.Gaming)! with { VolumeDb = 9000 };
        mic.For(Mode.Podcast).ProfileId = "gone";
        s.Profiles.Add(new Profile { Name = "Empty" });
        store.Save(s);
        var back = store.Load();
        Assert.Equal(Sound.VolumeRange, back.Current!.SoundFor(Mode.Gaming)!.VolumeDb);
        Assert.Null(back.Current.For(Mode.Podcast).ProfileId);
        Assert.Empty(back.Profiles);
    }

    [Fact]
    public void ClearedHotkeyStaysCleared()
    {
        var store = new SettingsStore(_dir);
        store.Save(new AppSettings { MuteHotkey = null });
        Assert.Null(store.Load().MuteHotkey);
    }

    [Fact]
    public void ComputedPropertiesAreNotWritten()
    {
        var store = new SettingsStore(_dir);
        var s = new AppSettings { CurrentMicId = "mic-1" };
        s.Mic("mic-1", "Studio Mic").Measurements = Measure(48000);
        store.Save(s);

        using var doc = JsonDocument.Parse(File.ReadAllText(store.FilePath));
        Assert.False(doc.RootElement.TryGetProperty("Current", out _));
        Assert.False(doc.RootElement.GetProperty("Mics").GetProperty("mic-1").TryGetProperty("IsTuned", out _));
    }

    [Fact]
    public void UnreadableFileGivesDefaultsAndIsKeptAside()
    {
        var store = new SettingsStore(_dir);
        Directory.CreateDirectory(_dir);
        File.WriteAllText(store.FilePath, "{ not json");
        var s = store.Load();
        Assert.Empty(s.Mics);
        Assert.True(File.Exists(store.FilePath + ".unreadable"));
    }
}
