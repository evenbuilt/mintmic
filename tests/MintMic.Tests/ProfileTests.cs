using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Input;
using System.Windows.Interop;
using MintMic.Analysis;
using MintMic.Apo;
using MintMic.Audio;
using MintMic.Core;
using MintMic.Diagnostics;
using MintMic.Native;

namespace MintMic.Tests;

/// <summary>.mintmic files come from strangers. Exactly right, or refused.</summary>
public class ProfileFileTests
{
    internal static readonly SharedProfile Example = new("Late night", "Sam", "Close to the mic.\nSoft voice.", "Test mic", Mode.Podcast,
        Sound.FromTuning(SoundTests.Room, Mode.Podcast) with { Warmth = 1.5, Gate = new(true, -48, 200), Compressor = new(true, -22, 3, 10, 150, 4) });

    /// <summary>One that uses nothing newer than version 1.</summary>
    static readonly SharedProfile Plain = Example with { Sound = Example.Sound with { Finish = Sound.NoFinish, Echo = Sound.NoEcho, Effects = Sound.NoEffects } };

    static JsonNode Json(SharedProfile? p = null) => JsonNode.Parse(ProfileFile.Write(p ?? Example))!;
    static byte[] Bytes(JsonNode n) => Encoding.UTF8.GetBytes(n.ToJsonString());
    static ProfileFileException Refused(byte[] data) => Assert.Throws<ProfileFileException>(() => ProfileFile.Read(data));

    /// <summary>Every place in the file: the way there, as a function from a fresh copy.</summary>
    static List<string[]> Paths(JsonNode n, params string[] at)
    {
        var list = new List<string[]>();
        if (n is JsonObject o)
            foreach (var (k, v) in o) { list.Add(at.Append(k).ToArray()); list.AddRange(Paths(v!, at.Append(k).ToArray())); }
        else if (n is JsonArray a && a.Count > 0) list.AddRange(Paths(a[0]!, at.Append("0").ToArray()));
        return list;
    }

    static JsonNode Go(JsonNode n, IEnumerable<string> path) => path.Aggregate(n, (x, k) => x is JsonArray a ? a[int.Parse(k)]! : x[k]!);

    [Fact]
    public void Comes_back_the_way_it_was_written()
    {
        Assert.Equal(Example, ProfileFile.Read(ProfileFile.Write(Example)));
        Assert.Equal(Example, ProfileFile.Read(Encoding.UTF8.GetPreamble().Concat(ProfileFile.Write(Example)).ToArray()));
    }

    [Fact]
    public void Older_mintmics_can_read_whatever_they_could_play()
    {
        Assert.Equal(1, (int)Json(Plain)["version"]!);
        Assert.Null(Json(Plain)["sound"]!["finish"]);
        Assert.Equal(Plain, ProfileFile.Read(ProfileFile.Write(Plain)));
        Assert.Equal(2, (int)Json()["version"]!);
        var song = Plain with { Mode = Mode.Singing };
        Assert.Equal(2, (int)Json(song)["version"]!);
        Assert.Equal(song, ProfileFile.Read(ProfileFile.Write(song)));

        // Neither version borrows from the other.
        var n = Json(Plain);
        n["mode"] = "singing";
        Refused(Bytes(n));
        n = Json(Plain);
        n["sound"]!["finish"] = Json()["sound"]!["finish"]!.DeepClone();
        Refused(Bytes(n));
        n = Json();
        n["version"] = 1;
        Refused(Bytes(n));
        n = Json(Plain);
        n["version"] = 2;
        Refused(Bytes(n));
    }

    [Fact]
    public void Says_nothing_about_this_pc()
    {
        var p = Profile.From(Example);
        (p.App, p.Hotkey, p.Favorite) = ("secretgame.exe", new Hotkey(ModifierKeys.Control, Key.F9), true);
        var text = Encoding.UTF8.GetString(ProfileFile.Write(p.Share()));
        foreach (var no in new[] { "secretgame", "F9", p.Id, "{", ":\\", "avorite" }.Where(x => x != "{")) Assert.DoesNotContain(no, text);
        Assert.Equal(new[] { "format", "version", "name", "creator", "description", "mic", "mode", "sound" }, Json().AsObject().Select(k => k.Key));
    }

    [Fact]
    public void Every_field_has_to_be_there_once_with_the_right_type()
    {
        foreach (var example in new[] { Example, Plain }) EveryField(() => Json(example));
    }

    static void EveryField(Func<JsonNode> Json)
    {
        var paths = Paths(Json());
        Assert.True(paths.Count > 40);
        foreach (var path in paths)
        {
            var where = string.Join(".", path);
            var gone = Json();
            ((JsonObject)Go(gone, path[..^1])).Remove(path[^1]);
            Refused(Bytes(gone));

            foreach (var wrong in new JsonNode?[] { null, "text", new JsonArray(), new JsonObject(), true, 1e300, -1e300 })
            {
                var n = Json();
                var parent = Go(n, path[..^1]);
                bool fits = where is "name" or "creator" or "description" or "mic" && wrong?.GetValueKind() == JsonValueKind.String
                            || path[^1] == "on" && wrong?.GetValueKind() == JsonValueKind.True;
                parent[path[^1]] = wrong?.DeepClone();
                if (where == "sound.eq.points" && wrong is JsonArray) continue; // no points is a flat EQ
                if (fits) ProfileFile.Read(Bytes(n));
                else try { Refused(Bytes(n)); } catch (Xunit.Sdk.XunitException) { Assert.Fail($"{where} = {wrong?.ToJsonString() ?? "null"} was let in"); }
            }
        }
    }

    [Fact]
    public void Nothing_unknown_and_nothing_twice()
    {
        foreach (var path in Paths(Json()).Select(p => p[..^1]).DistinctBy(p => string.Join(".", p)))
        {
            var n = Json();
            ((JsonObject)Go(n, path))["plugin"] = "C:\\evil.dll";
            Refused(Bytes(n));
        }
        var text = Encoding.UTF8.GetString(ProfileFile.Write(Example));
        Refused(Encoding.UTF8.GetBytes(text.Replace("\"warmth\"", "\"warmth\": 0, \"warmth\"")));
        Refused(Encoding.UTF8.GetBytes(text.Replace("\"warmth\"", "\"Warmth\"")));
        Refused(Encoding.UTF8.GetBytes(text + "{}"));
        Refused(Encoding.UTF8.GetBytes("// hello\n" + text));
        Refused(Encoding.UTF8.GetBytes(text.Replace("\"podcast\"", "3")));
        Refused(Encoding.UTF8.GetBytes(text.Replace("\"podcast\"", "\"3\"")));
        Refused(Encoding.UTF8.GetBytes(text.Replace("1.5", "NaN")));
        Refused(Encoding.UTF8.GetBytes(text.Replace("1.5", "\"NaN\"")));
    }

    [Fact]
    public void Too_big_too_deep_too_many_too_new()
    {
        Assert.Contains("too big", Refused(new byte[ProfileFile.MaxBytes + 1]).Message);
        Refused(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("[", 10000))));
        var many = Json();
        var points = (JsonArray)many["sound"]!["eq"]!["points"]!;
        while (points.Count <= Sound.MaxPoints) points.Add(points[0]!.DeepClone());
        Refused(Bytes(many));
        var next = Json();
        next["version"] = 3;
        next["sound"]!["autotune"] = 1;
        Assert.Contains("newer MintMic", Refused(Bytes(next)).Message);
        Assert.Contains("isn't a MintMic profile", Refused("{}"u8.ToArray()).Message);
        Assert.Contains("isn't a MintMic profile", Refused("[1]"u8.ToArray()).Message);
        Refused(Array.Empty<byte>());
    }

    [Theory]
    [InlineData("evil\u202Egpj.exe")]
    [InlineData("zero\u200Bwidth")]
    [InlineData("two\nlines")]
    [InlineData("nul\0")]
    [InlineData(" padded ")]
    [InlineData("")]
    [InlineData("this name is much longer than the forty letters that fit")]
    public void A_name_is_plain_text(string name)
    {
        var n = Json();
        n["name"] = name;
        Refused(Bytes(n));
        Assert.Equal(ProfileFile.Clean(name, 40), ProfileFile.Clean(ProfileFile.Clean(name, 40), 40));
    }

    [Fact]
    public void Ordinary_names_from_anywhere_are_fine()
    {
        foreach (var name in new[] { "Müller's Ton", "深夜ラジオ", "ليل", "🎙 Radio", "<b>&\"quoted\"</b>" })
            Assert.Equal(name, ProfileFile.Read(ProfileFile.Write(Example with { Name = name })).Name);
    }

    [Fact]
    public void Damage_anywhere_never_gets_through_as_something_unsafe()
    {
        var good = ProfileFile.Write(Example);
        var rng = new Random(11);
        int accepted = 0;
        for (int i = 0; i < 20000; i++)
        {
            var b = (byte[])good.Clone();
            for (int k = rng.Next(1, 4); k > 0; k--) b[rng.Next(b.Length)] = (byte)rng.Next(256);
            try
            {
                var p = ProfileFile.Read(b);
                accepted++;
                Assert.Equal(p.Sound, p.Sound.Clean());
                Assert.Equal(p.Name, ProfileFile.Clean(p.Name, Profile.MaxName));
            }
            catch (ProfileFileException) { }
        }
        Assert.InRange(accepted, 1, 19000);
    }

    [Theory]
    [InlineData("..\\..\\Windows\\x", "-..-Windows-x.mintmic")]
    [InlineData("CON", "Profile CON.mintmic")]
    [InlineData("com1", "Profile com1.mintmic")]
    [InlineData("a:b*c?", "a-b-c-.mintmic")]
    [InlineData("...", "Profile.mintmic")]
    [InlineData("Late night", "Late night.mintmic")]
    public void File_names_are_safe(string name, string file) => Assert.Equal(file, ProfileFile.FileName(name));

    [Fact]
    public void Fitting_to_a_voice_keeps_the_style_and_takes_the_rest_from_the_voice()
    {
        var own = Sound.FromTuning(SoundTests.Room, Mode.Podcast);
        var theirs = Example.Sound with { LevelDb = 25, Eq = new(true, new[] { new EqPoint(EqShape.Bell, 500, -9, 2) }), Gate = new(true, -20, 120), VolumeDb = 2 };
        var fit = theirs.FittedTo(SoundTests.Room, Mode.Podcast);
        Assert.Equal((own.LevelDb, own.Eq, own.Hum, own.HighPass), (fit.LevelDb, fit.Eq, fit.Hum, fit.HighPass));
        Assert.Equal((1.5, 2, theirs.Noise), (fit.Warmth, fit.VolumeDb, fit.Noise));
        Assert.Equal(new GateStage(true, own.Gate.ThresholdDb, 120), fit.Gate);
        Assert.Equal((true, 3.0, 4.0, own.Compressor.ThresholdDb), (fit.Compressor.On, fit.Compressor.Ratio, fit.Compressor.MakeupDb, fit.Compressor.ThresholdDb));
    }
}

/// <summary>Everything that can be done with the list of profiles, and the ways a profile comes along by itself.</summary>
public sealed class ProfileListTests : IDisposable
{
    const string Mic = "{0.0.1.00000000}.{00000000-0000-0000-0000-000000000001}";
    readonly string _root = Directory.CreateTempSubdirectory("mintmic-tests-").FullName;
    readonly AppCore _core;
    SoundDesk Desk => _core.Desk;

    public ProfileListTests()
    {
        var apo = Directory.CreateDirectory(Path.Combine(_root, "apo")).FullName;
        _core = new AppCore(new SettingsStore(Path.Combine(_root, "settings")), () => new ApoInstall(apo, apo, "test"));
        var mic = _core.Settings.Mic(Mic, "Test mic");
        mic.Measurements = SoundTests.Room;
        _core.Settings.CurrentMicId = Mic;
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    Profile Make(string name, Mode mode, double warmth)
    {
        var before = Desk.Take(mode)!;
        _core.SetMode(mode);
        Desk.Edit(s => s with { Warmth = warmth });
        var p = Desk.SaveAs(name)!;
        Desk.Return(before);
        return p;
    }

    [Fact]
    public void Rename_duplicate_favorite_describe()
    {
        var a = Make("One", Mode.Gaming, 1);
        var b = Make("Two", Mode.Podcast, 2);
        Assert.Equal("Test mic", a.Mic);
        Assert.True(Desk.Rename(a, "two"));
        Assert.Equal("two 2", a.Name);
        Assert.True(Desk.Rename(a, "TWO 2")); // its own name in other letters isn't taken
        Assert.Equal("TWO 2", a.Name);
        Assert.False(Desk.Rename(a, " \u200B "));

        (b.Hotkey, b.App) = (new(ModifierKeys.Control, Key.F13), "game.exe");
        var c = Desk.Duplicate(b);
        Assert.Equal(("Two 3", b.Sound, Mode.Podcast), (c.Name, c.Sound, c.Mode));
        Assert.True(c.Hotkey is null && c.App is null && c.Id != b.Id);
        Assert.Equal(new[] { a, b, c }, Desk.Ordered);
        Desk.SetFavorite(c, true);
        Assert.Equal(new[] { c, a, b }, Desk.Ordered);

        Desk.Describe(a, "Sam\u202E", "Line\r\nother");
        Assert.Equal(("Sam", "Line\nother"), (a.Creator, a.Description));
        Assert.Equal("Sam", Make("Next", Mode.Gaming, 3).Creator);

        // And all of it is still there after a restart.
        var again = new AppCore(new SettingsStore(Path.Combine(_root, "settings")), () => null).Settings;
        Assert.Equal(new[] { "TWO 2", "Two", "Two 3", "Next" }, again.Profiles.Select(p => p.Name));
        Assert.Equal((new Hotkey(ModifierKeys.Control, Key.F13), "game.exe"), (again.Profiles[1].Hotkey, again.Profiles[1].App));
        Assert.True(again.Profiles[2].Favorite);
    }

    [Fact]
    public async Task Saving_gets_past_a_program_that_looks_into_the_file()
    {
        Make("One", Mode.Gaming, 1);
        var held = new FileStream(_core.Store.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var let = Task.Run(async () => { await Task.Delay(50); held.Dispose(); });
        Make("Two", Mode.Gaming, 2);
        await let;
        Assert.Null(_core.Problem);
        Assert.Equal(2, _core.Store.Load().Profiles.Count);
    }

    [Fact]
    public void A_long_name_still_gets_its_number()
    {
        var a = Make(new string('x', 40), Mode.Gaming, 1);
        Assert.Equal(new string('x', 38) + " 2", Desk.Duplicate(a).Name);
    }

    [Fact]
    public void An_imported_profile_waits_and_stays_its_makers()
    {
        var before = Desk.Sound;
        var p = Desk.Add(ProfileFileTests.Example);
        Assert.Equal(before, Desk.Sound);
        Assert.True(p.FromOthers);
        Desk.Describe(p, "Someone else", "Mine now");
        Assert.Equal(("Sam", "Mine now"), (p.Creator, p.Description));
        Assert.Equal("", _core.Settings.Creator);

        Desk.Use(p, p.Sound!.FittedTo(SoundTests.Room, p.Mode));
        Assert.True(Desk.Profile == p && Desk.Unsaved);
        Assert.Equal(1.5, Desk.Sound!.Warmth);
    }

    [Fact]
    public void Going_back_brings_the_mode_and_unsaved_changes_with_it()
    {
        var show = Make("Show", Mode.Podcast, 4);
        _core.SetMode(Mode.Podcast);
        Desk.Edit(s => s with { Clarity = 3 }); // never saved anywhere
        _core.SetMode(Mode.Gaming);
        Desk.Edit(s => s with { Warmth = -2 });
        var before = Desk.Take(show.Mode)!;
        Desk.Use(show);
        Assert.Equal((Mode.Podcast, 4.0), (_core.Current!.Mode, Desk.Sound!.Warmth));
        Desk.Return(before);
        Assert.Equal((Mode.Gaming, -2.0), (_core.Current!.Mode, Desk.Sound!.Warmth));
        _core.SetMode(Mode.Podcast);
        Assert.Equal(3, Desk.Sound!.Clarity);
        Assert.Null(Desk.Profile);
    }

    static HashSet<string> Running(params string[] apps) => new(apps, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void An_app_brings_its_profile_and_takes_it_away_again()
    {
        var game = Make("Game", Mode.Gaming, 1);
        var show = Make("Show", Mode.Podcast, 2);
        Desk.SetApp(game, @"C:\Games\Game.exe");
        Desk.SetApp(show, "obs64");
        Assert.Equal(("Game.exe", "obs64.exe"), (game.App, show.App));
        var auto = new AutoSwitch(Desk);
        auto.See(Running());
        Desk.Edit(s => s with { Warmth = 5 });

        auto.See(Running("game.exe"));
        Assert.Equal(game, Desk.Profile);
        auto.See(Running("game.exe")); // nothing new
        auto.See(Running("game.exe", "obs64.exe"));
        Assert.Equal(show, Desk.Profile);
        auto.See(Running("game.exe")); // back to the one that's still open
        Assert.Equal((game, Mode.Gaming), (Desk.Profile, _core.Current!.Mode));
        auto.See(Running());
        Assert.Equal((null, 5.0), (Desk.Profile, Desk.Sound!.Warmth));
        _core.SetMode(Mode.Podcast);
        Assert.Null(Desk.Profile); // and the other mode wasn't left on the show's sound
    }

    [Fact]
    public void What_was_changed_by_hand_stays()
    {
        var game = Make("Game", Mode.Gaming, 1);
        Desk.SetApp(game, "game.exe");
        var auto = new AutoSwitch(Desk);
        auto.See(Running("game.exe")); // already open when MintMic starts
        Assert.Equal(game, Desk.Profile);
        Desk.Edit(s => s with { Clarity = 2 });
        auto.See(Running());
        Assert.Equal((game, 2.0), (Desk.Profile, Desk.Sound!.Clarity));
    }

    [Fact]
    public void Picking_or_dropping_an_app_that_is_open_changes_nothing()
    {
        var game = Make("Game", Mode.Gaming, 1);
        var auto = new AutoSwitch(Desk);
        auto.See(Running());
        Desk.SetApp(game, "game.exe");
        auto.See(Running("game.exe"));
        Assert.Null(Desk.Profile);
        auto.See(Running());
        auto.See(Running("game.exe"));
        Assert.Equal(game, Desk.Profile);
        Desk.SetApp(game, null);
        auto.See(Running());
        Assert.Equal(game, Desk.Profile);
    }

    [Fact]
    public void One_app_has_one_profile()
    {
        var a = Make("A", Mode.Gaming, 1);
        var b = Make("B", Mode.Gaming, 2);
        Desk.SetApp(a, "game.exe");
        Desk.SetApp(b, "GAME.EXE");
        Assert.Equal((null, "GAME.EXE"), (a.App, b.App));
    }

    [Fact]
    public void Running_programs_are_found_by_name_only()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var me = self.ProcessName + ".exe";
        Assert.Equal(new[] { me }, RunningApps.Which(new[] { me, "surely-not-running.exe" }));
        Assert.Null(RunningApps.Clean("  "));
        Assert.Null(RunningApps.Clean("a|b"));
        Assert.Null(RunningApps.Clean(".exe"));
        Assert.Equal("my.game.exe", RunningApps.Clean("\"D:\\My Games\\my.game\""));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string? type, string? title);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr SendMessageW(IntPtr h, int msg, IntPtr w, IntPtr l);

    [Fact]
    public void Shortcuts_reach_the_right_profile_and_never_collide()
    {
        var a = Make("A", Mode.Gaming, 1);
        var b = Make("B", Mode.Podcast, 2);
        Exception? failed = null;
        var t = new Thread(() =>
        {
            try
            {
                using var keys = new HotkeyService();
                using var elsewhere = new HotkeyService(); // stands in for another app
                _core.Hotkeys = keys;
                const ModifierKeys mods = ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift;
                Hotkey K(Key k) => new(mods, k);
                Assert.Null(_core.SetMuteHotkey(K(Key.F21)));
                Assert.Null(_core.SetProfileHotkey(a, K(Key.F22)));
                Assert.Null(_core.SetProfileHotkey(b, K(Key.F23)));
                Assert.Contains("mutes", _core.SetProfileHotkey(b, K(Key.F21)));
                Assert.Contains("A", _core.SetProfileHotkey(b, K(Key.F22)));
                Assert.Contains("switches to B", _core.SetMuteHotkey(K(Key.F23)));
                Assert.True(elsewhere.Set(K(Key.F24)));
                Assert.Contains("another app", _core.SetProfileHotkey(b, K(Key.F24)));
                Assert.Contains("another app", _core.SetMuteHotkey(K(Key.F24)));
                Assert.Equal((K(Key.F21), K(Key.F22), K(Key.F23)), (_core.Settings.MuteHotkey, a.Hotkey, b.Hotkey));
                Assert.Empty(_core.TakenHotkeys);

                var pressed = new List<string>();
                keys.Pressed += () => pressed.Add("mute");
                keys.ProfilePressed += id => pressed.Add(_core.Settings.Profiles.Single(p => p.Id == id).Name);
                // The way Windows delivers it, without pressing keys on whoever's PC this runs on.
                var h = IntPtr.Zero;
                while ((h = FindWindowExW(new IntPtr(-3), h, null, "MintMic hotkey")) != IntPtr.Zero && HwndSource.FromHwnd(h) is null) { }
                foreach (var w in new[] { h, FindWindowExW(new IntPtr(-3), h, null, "MintMic hotkey") })
                    if (w != IntPtr.Zero && HwndSource.FromHwnd(w) is not null)
                        for (int i = 0; i < 4; i++) SendMessageW(w, 0x0312, 0xC1C7 + i, 0);
                Assert.Equal(new[] { "mute", "A", "B" }, pressed);

                Desk.Delete(a);
                Assert.Null(_core.SetProfileHotkey(b, K(Key.F22))); // free again
                _core.PauseHotkeys();
                Assert.True(elsewhere.Set(K(Key.F22)));
                _core.ResumeHotkeys();
                Assert.Equal(new[] { b.Id }, _core.TakenHotkeys);
            }
            catch (Exception ex) { failed = ex; }
            finally { _core.Hotkeys = null; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (failed is not null) throw new Xunit.Sdk.XunitException(failed.ToString());
    }
}

/// <summary>Hearing a profile before using it has to sound like using it.</summary>
public sealed class OfflineChainTests : IDisposable
{
    const int Fs = Synth.Fs;
    readonly string _dir = Directory.CreateTempSubdirectory("mintmic-tests-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    static readonly float[] Voice = Synth.Mix(Synth.Voice(5, -32), Synth.Pink(5, -56));

    static MicChain Everything(Mode mode)
    {
        var s = Sound.FromTuning(SoundTests.Room, mode);
        return MicChain.For("mic", "Mic", s with
        {
            Noise = new(true, NoiseLevel.High), Gate = s.Gate with { On = true }, DeEsser = s.DeEsser with { On = true },
            Compressor = s.Compressor with { On = true }, Warmth = 2, VolumeDb = 2,
        }, mode, true);
    }

    [Theory]
    [InlineData(Mode.Gaming)]
    [InlineData(Mode.Podcast)]
    public void The_clip_keeps_its_length_and_its_words_stay_in_place(Mode mode)
    {
        var y = OfflineChain.Run(Voice, Fs, Everything(mode), _dir);
        Assert.Equal(Voice.Length, y.Length);
        Assert.True(y.All(float.IsFinite));
        Assert.InRange(y.Max(Math.Abs), 0.05, 0.9);
        // Where the envelope of the result lines up with the original best.
        double[] Env(float[] x) => Enumerable.Range(0, x.Length / 480).Select(f => Math.Sqrt(x.Skip(f * 480).Take(480).Sum(v => v * (double)v))).ToArray();
        var (a, b) = (Env(Voice), Env(y));
        int best = Enumerable.Range(-8, 17).MaxBy(d => Enumerable.Range(20, a.Length - 40).Sum(i => a[i] * b[i + d]));
        Assert.InRange(best, -1, 1);
    }

    [Fact]
    public void Doing_nothing_changes_nothing_and_silence_stays_silent()
    {
        var none = new MicChain("mic", "Mic", Array.Empty<EqBand>(), 0, null);
        Assert.Equal(Voice, OfflineChain.Run(Voice, Fs, none, _dir));
        Assert.True(OfflineChain.Run(new float[Fs], Fs, Everything(Mode.Gaming), _dir).All(v => Math.Abs(v) < 1e-5));
        Assert.Empty(OfflineChain.Run(Array.Empty<float>(), Fs, none, _dir));
    }

    [Fact]
    public void Only_a_voice_counts_as_something_to_hear()
    {
        Assert.True(Player.HasVoice(Voice, Fs));
        Assert.True(Player.HasVoice(Synth.Mix(Synth.Voice(5, -48), Synth.Pink(5, -66)), Fs));
        Assert.False(Player.HasVoice(Synth.Pink(5, -40), Fs)); // a fan, however loud
        Assert.False(Player.HasVoice(new float[Fs * 5], Fs));
        Assert.False(Player.HasVoice(Voice[..1000], Fs));
    }

    [Fact]
    public void Can_be_used_again_and_again()
    {
        var clip = Voice[..Fs];
        var first = OfflineChain.Run(clip, Fs, Everything(Mode.Gaming), _dir);
        for (int i = 0; i < 15; i++) Assert.Equal(first, OfflineChain.Run(clip, Fs, Everything(Mode.Gaming), _dir));
        // Nothing holds on to the plugins afterwards, so they can be updated and removed.
        Directory.Delete(_dir, true);
    }
}

[Collection("Engine")]
public class ChainPreviewTests
{
    [EngineFact]
    public void Sounds_the_same_as_the_real_engine()
    {
        const int fs = Synth.Fs;
        var dir = Directory.CreateTempSubdirectory("mintmic-tests-").FullName;
        try
        {
            var x = Synth.Mix(Synth.Voice(5, -32), Synth.Pink(5, -56));
            var s = Sound.FromTuning(SoundTests.Room, Mode.Gaming);
            var chain = MicChain.For("mic", "Mic", s with
            {
                Noise = new(true, NoiseLevel.High), Gate = s.Gate with { On = true }, DeEsser = s.DeEsser with { On = true },
                Compressor = s.Compressor with { On = true }, Warmth = 2,
            }, Mode.Gaming, true);
            using var bench = new ApoBench();
            var live = bench.Run(x, fs, chain);
            // The user's own lines after MintMic's run on the live side, so the preview goes through them too.
            var preview = bench.Run(OfflineChain.Run(x, fs, chain, dir), fs, null);
            int late = (int)Math.Round(chain.LatencyMs * fs / 1000);
            double Off(int at)
            {
                double off = 0, all = 0;
                for (int i = fs / 2; i < x.Length - late - 960; i++)
                {
                    off += Math.Pow(live[i + at] - preview[i], 2);
                    all += live[i + at] * (double)live[i + at];
                }
                return 10 * Math.Log10(off / all + 1e-20);
            }
            double db = Off(late);
            var best = Enumerable.Range(Math.Max(0, late - 960), 1900).MinBy(Off);
            Assert.True(db < -40, $"The preview is off by {db:0.0} dB at {late}, {Off(best):0.0} dB at {best}");
        }
        finally { Directory.Delete(dir, true); }
    }
}
