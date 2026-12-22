using System.IO;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MintMic.Analysis;
using MintMic.Apo;
using MintMic.Core;

namespace MintMic.Tests;

public sealed class ConfigTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "mintmic-tests-" + Guid.NewGuid().ToString("N"));
    readonly string _apo, _app;

    public ConfigTests()
    {
        _apo = Directory.CreateDirectory(Path.Combine(_root, "EqualizerAPO", "config")).FullName;
        _app = Path.Combine(_root, "AppData", "backup");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    ApoConfig Config() => new(_apo, _app);
    string ConfigTxt => Path.Combine(_apo, "config.txt");

    // Equalizer APO's shipped default config.txt.
    static readonly byte[] DefaultConfig = Encoding.ASCII.GetBytes(
        "Preamp: -6 dB\r\nInclude: example.txt\r\n# GraphicEQ: 25 0; 40 0; 63 0; 100 0; 160 0; 250 0; 400 0; 630 0; 1000 0; 1600 0; 2500 0; 4000 0; 6300 0; 10000 0; 16000 0\r\n");

    // ---------- config.txt: one line in, one line out, nothing else touched

    [Fact]
    public void Hook_adds_one_include_line_at_the_top_and_keeps_the_rest_byte_for_byte()
    {
        File.WriteAllBytes(ConfigTxt, DefaultConfig);
        Config().Hook();

        var after = File.ReadAllBytes(ConfigTxt);
        var line = Encoding.ASCII.GetBytes(ApoConfig.IncludeLine + "\r\n");
        Assert.Equal(line, after[..line.Length]);
        Assert.Equal(DefaultConfig, after[line.Length..]);
        Assert.True(Config().IsHooked());

        // Backups hold the original, in both places.
        Assert.Equal(DefaultConfig, File.ReadAllBytes(Path.Combine(_apo, "config.txt.mintmic-backup")));
        Assert.Equal(DefaultConfig, File.ReadAllBytes(Path.Combine(_app, "config.txt")));
    }

    [Fact]
    public void Hook_twice_changes_nothing()
    {
        File.WriteAllBytes(ConfigTxt, DefaultConfig);
        Config().Hook();
        var once = File.ReadAllBytes(ConfigTxt);
        Config().Hook();
        Assert.Equal(once, File.ReadAllBytes(ConfigTxt));
        // And the backup is still the original, not the hooked file.
        Assert.Equal(DefaultConfig, File.ReadAllBytes(Path.Combine(_apo, "config.txt.mintmic-backup")));
    }

    [Fact]
    public void Remove_everything_restores_the_original_exactly_and_cleans_up()
    {
        File.WriteAllBytes(ConfigTxt, DefaultConfig);
        var cfg = Config();
        cfg.Hook();
        cfg.WriteMintMic("Device: {x}\r\nPreamp: 1.0 dB\r\n");
        Directory.CreateDirectory(cfg.PluginDir);
        File.WriteAllText(Path.Combine(cfg.PluginDir, "plugin.dll"), "x");

        var result = cfg.RemoveEverything();

        Assert.True(result.Restored);
        Assert.Empty(result.LeftBehind);
        Assert.Equal(DefaultConfig, File.ReadAllBytes(ConfigTxt));
        Assert.False(File.Exists(cfg.MintMicTxt));
        Assert.False(Directory.Exists(cfg.PluginDir));
        Assert.False(File.Exists(Path.Combine(_apo, "config.txt.mintmic-backup")));
    }

    [Fact]
    public void Remove_keeps_changes_the_user_made_since_and_keeps_the_backup()
    {
        File.WriteAllBytes(ConfigTxt, DefaultConfig);
        var cfg = Config();
        cfg.Hook();
        File.AppendAllText(ConfigTxt, "Filter: ON PK Fc 100 Hz Gain 2.0 dB Q 1.0\r\n");

        var result = cfg.RemoveEverything();

        var text = File.ReadAllText(ConfigTxt);
        Assert.DoesNotContain(ApoConfig.IncludeLine, text);
        Assert.EndsWith("Filter: ON PK Fc 100 Hz Gain 2.0 dB Q 1.0\r\n", text);
        Assert.StartsWith("Preamp: -6 dB\r\n", text);
        Assert.False(result.Restored);
        Assert.True(File.Exists(Path.Combine(_apo, "config.txt.mintmic-backup")), "backup kept when files differ");
    }

    [Theory]
    [InlineData("utf8bom")]
    [InlineData("utf16le")]
    [InlineData("utf16be")]
    [InlineData("ansi")]
    [InlineData("lf")]
    [InlineData("nonewline")]
    public void Any_encoding_round_trips_exactly(string kind)
    {
        byte[] original = kind switch
        {
            "utf8bom" => new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("# Kopfhörer\r\nPreamp: -3 dB\r\n")).ToArray(),
            "utf16le" => new byte[] { 0xFF, 0xFE }.Concat(Encoding.Unicode.GetBytes("# Micro\u00e9\r\nPreamp: -3 dB\r\n")).ToArray(),
            "utf16be" => new byte[] { 0xFE, 0xFF }.Concat(Encoding.BigEndianUnicode.GetBytes("Preamp: -3 dB\r\n")).ToArray(),
            "ansi" => new byte[] { (byte)'#', (byte)' ', 0xE9, 0xE8, 0x0D, 0x0A }.Concat(Encoding.ASCII.GetBytes("Preamp: -3 dB\r\n")).ToArray(),
            "lf" => Encoding.ASCII.GetBytes("Preamp: -3 dB\nInclude: example.txt\n"),
            _ => Encoding.ASCII.GetBytes("Preamp: -3 dB"),
        };
        File.WriteAllBytes(ConfigTxt, original);
        var cfg = Config();
        cfg.Hook();

        // The hooked file must still decode in its own encoding and start with our line.
        var hooked = File.ReadAllBytes(ConfigTxt);
        string text = kind switch
        {
            "utf16le" => Encoding.Unicode.GetString(hooked, 2, hooked.Length - 2),
            "utf16be" => Encoding.BigEndianUnicode.GetString(hooked, 2, hooked.Length - 2),
            "utf8bom" => Encoding.UTF8.GetString(hooked, 3, hooked.Length - 3),
            _ => Encoding.Latin1.GetString(hooked),
        };
        Assert.StartsWith(ApoConfig.IncludeLine + (kind == "lf" ? "\n" : "\r\n"), text);
        int bom = kind switch { "utf8bom" => 3, "utf16le" or "utf16be" => 2, _ => 0 };
        Assert.Equal(original[..bom], hooked[..bom]); // byte order mark kept in front

        cfg.RemoveEverything();
        Assert.Equal(original, File.ReadAllBytes(ConfigTxt));
    }

    [Fact]
    public void Missing_config_txt_is_created_and_removed_again()
    {
        var cfg = Config();
        cfg.Hook();
        Assert.Equal(ApoConfig.IncludeLine + "\r\n", File.ReadAllText(ConfigTxt));
        var result = cfg.RemoveEverything();
        Assert.False(File.Exists(ConfigTxt));
        Assert.Empty(result.LeftBehind);
    }

    [Fact]
    public void Read_only_config_gives_a_clear_error()
    {
        File.WriteAllBytes(ConfigTxt, DefaultConfig);
        File.SetAttributes(ConfigTxt, FileAttributes.ReadOnly);
        try
        {
            var ex = Assert.Throws<ApoWriteException>(() => Config().Hook());
            Assert.Contains("config.txt", ex.Message);
            Assert.Equal(DefaultConfig, File.ReadAllBytes(ConfigTxt));
        }
        finally
        {
            File.SetAttributes(ConfigTxt, FileAttributes.Normal);
        }
    }

    [Fact]
    public void MintMic_txt_is_replaced_whole()
    {
        var cfg = Config();
        cfg.WriteMintMic("first\r\n");
        cfg.WriteMintMic("second\r\n");
        Assert.Equal("second\r\n", File.ReadAllText(cfg.MintMicTxt));
        Assert.Empty(Directory.GetFiles(_apo, "*.mintmic-tmp"));
    }

    // ---------- mintmic.txt as Equalizer APO will read it

    const string MicId = "{0.0.1.00000000}.{5c6b0b8e-3d1a-4b7e-9f0e-1a2b3c4d5e6f}";
    const string OtherMicId = "{0.0.1.00000000}.{aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee}";

    static MicChain SampleChain(string id = MicId, string name = "Example Microphone") => new(id, name, new List<EqBand>
        {
            new(FilterKind.HighPass, 100, 0, 0.707, "Cuts rumble below the voice"),
            new(FilterKind.Peak, 1000, -2.4, 1.2, "Mud cut"),
            new(FilterKind.LowShelf, 180, 2.5, 0.707, "Warmth"),
            new(FilterKind.Peak, 62.5, -6, 8, Tuner.HumPurpose),
            new(FilterKind.HighShelf, 10000, 3.2, 0.707, "Air"),
            new(FilterKind.Peak, 6300, -1.86, 2, "Harshness control"),
        }, 4.5, RnNoise.For(NoiseLevel.High, ModeTarget.For(Mode.Gaming)),
        new VoicePlugin.Settings(Gate: new(true, -50, 250)),
        new VoicePlugin.Settings(DeEsser: new(true, 50, 6500), VolumeDb: 2, Limiter: new(true, -1)));

    static readonly PluginPaths Plugins = new(
        @"C:\Program Files\EqualizerAPO\config\MintMic\rnnoise_mono-v1.22.dll",
        @"C:\Program Files\EqualizerAPO\config\MintMic\mintmic-voice.dll");

    [Fact]
    public void Each_line_parses_in_Equalizer_APO_to_exactly_the_intended_filter()
    {
        var prev = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE"); // comma decimal locale must not leak in
        try
        {
            foreach (var band in SampleChain().Bands)
            {
                var line = MintMicFile.FilterLine(band);
                var f = ApoParser.ParseFilter(line);
                Assert.True(f is not null, $"Equalizer APO wouldn't parse: {line}");
                Assert.Equal(band.FreqHz, f!.Freq, 1);
                Assert.Equal(band.Kind is FilterKind.HighPass ? 0 : Math.Round(band.GainDb, 1), f.Gain, 3);
                Assert.Equal(band.Q, f.Q, 2);
                Assert.False(f.CornerFreq, $"shelf would be read as corner frequency: {line}");
                Assert.Equal(band.Kind switch
                {
                    FilterKind.HighPass => "HIGH_PASS",
                    FilterKind.LowShelf => "LOW_SHELF",
                    FilterKind.HighShelf => "HIGH_SHELF",
                    _ => "PEAKING",
                }, f.Type);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = prev;
        }
    }

    [Theory]
    [InlineData(1000.0)]
    [InlineData(16000.0)]
    [InlineData(62.5)]
    [InlineData(1234.56)]
    [InlineData(100.04)]
    public void Frequencies_never_hit_the_thousands_separator_quirk(double hz)
    {
        var line = MintMicFile.FilterLine(new EqBand(FilterKind.Peak, hz, -1, 1, "x"));
        Assert.Equal(Math.Round(hz, 1), ApoParser.ParseFilter(line)!.Freq, 3);
    }

    [Fact]
    public void Sections_apply_only_to_their_own_mic()
    {
        var text = MintMicFile.Render(new[]
        {
            (SampleChain(), ChainUse.Active),
            (SampleChain(OtherMicId, "USB Headset"), ChainUse.Active),
        }, Plugins);

        string mic = "Microphone Example Microphone {5c6b0b8e-3d1a-4b7e-9f0e-1a2b3c4d5e6f}";
        string other = "Microphone USB Headset {aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee}";
        string speakers = "Speakers Realtek High Definition Audio {11111111-2222-3333-4444-555555555555}";

        var forMic = ApoParser.ActiveLines(text, mic);
        var forOther = ApoParser.ActiveLines(text, other);
        var forSpeakers = ApoParser.ActiveLines(text, speakers);

        Assert.Empty(forSpeakers);
        Assert.Equal(10, forMic.Count); // HP, notch, noise removal, gate, 4 tone filters, preamp, the last stages
        Assert.Equal(10, forOther.Count);
        Assert.StartsWith("Filter: ON HP", forMic[0]);
        Assert.Contains("Fc 62.5 Hz", forMic[1]);
        Assert.Contains("rnnoise", forMic[2]);
        Assert.Contains("mintmic-voice", forMic[3]);
        Assert.Equal("Preamp: 4.5 dB", forMic[^2]);
        // Nothing may come after the limiter, or it couldn't promise anything.
        Assert.Contains("mintmic-voice", forMic[^1]);
        Assert.Contains(Convert.ToBase64String(VoicePlugin.Chunk(SampleChain().After!)), forMic[^1]);
    }

    [Fact]
    public void Bypass_writes_nothing_for_the_mic_and_probe_only_drops_the_level()
    {
        var text = MintMicFile.Render(new[] { (SampleChain(), ChainUse.Bypass) }, Plugins);
        Assert.Empty(ApoParser.ActiveLines(text, "x Example {5c6b0b8e-3d1a-4b7e-9f0e-1a2b3c4d5e6f}"));

        text = MintMicFile.Render(new[] { (SampleChain(), ChainUse.Probe) }, Plugins);
        Assert.Equal(new[] { "Preamp: -30.0 dB" }, ApoParser.ActiveLines(text, "x Example {5c6b0b8e-3d1a-4b7e-9f0e-1a2b3c4d5e6f}"));
    }

    [Fact]
    public void Plugin_line_carries_path_with_spaces_and_chunk_intact()
    {
        var text = MintMicFile.Render(new[] { (SampleChain(), ChainUse.Active) }, Plugins);
        var line = text.Split("\r\n").First(l => l.StartsWith("VSTPlugin:"));
        var parts = ApoParser.SplitQuoted(line["VSTPlugin:".Length..], ' ');
        Assert.Equal("Library", parts[0]);
        Assert.Equal(Plugins.Noise, parts[1]);
        Assert.Equal("ChunkData", parts[2]);
        Assert.Equal(RnNoise.Chunk(SampleChain().Noise!), Convert.FromBase64String(parts[3]));
    }

    // ---------- RNNoise state chunk, as JUCE's getXmlFromBinary reads it

    [Theory]
    [InlineData(NoiseLevel.Low, Mode.Streaming)]
    [InlineData(NoiseLevel.Medium, Mode.YouTube)]
    [InlineData(NoiseLevel.High, Mode.Gaming)]
    [InlineData(NoiseLevel.High, Mode.Podcast)]
    public void Chunk_is_valid_JUCE_state_with_all_four_parameters(NoiseLevel level, Mode mode)
    {
        var s = RnNoise.For(level, ModeTarget.For(mode))!;
        var chunk = RnNoise.Chunk(s);

        Assert.Equal(0x21324356, BinaryPrimitives.ReadInt32LittleEndian(chunk));
        int len = BinaryPrimitives.ReadInt32LittleEndian(chunk.AsSpan(4));
        Assert.Equal(chunk.Length - 9, len);
        Assert.Equal(0, chunk[^1]);

        var xml = XElement.Parse(Encoding.UTF8.GetString(chunk, 8, len));
        Assert.Equal("RNNoise", xml.Name.LocalName);
        var p = xml.Elements("PARAM").ToDictionary(e => (string)e.Attribute("id")!, e => double.Parse((string)e.Attribute("value")!, CultureInfo.InvariantCulture));
        Assert.Equal(new[] { "mix", "vad_grace_period", "vad_retroactive_grace_period", "vad_threshold" }, p.Keys.Order());
        Assert.InRange(p["vad_threshold"], 0, 1);
        Assert.InRange(p["vad_grace_period"], 0, 500);
        Assert.InRange(p["vad_retroactive_grace_period"], 0, 10);
        Assert.InRange(p["mix"], 0, 1);
        Assert.Equal(s.VadThreshold, p["vad_threshold"], 3);
    }

    [Fact]
    public void Levels_get_stronger_and_gaming_never_adds_lookahead_latency()
    {
        var g = ModeTarget.For(Mode.Gaming);
        Assert.Null(RnNoise.For(NoiseLevel.Off, g));
        var low = RnNoise.For(NoiseLevel.Low, g)!;
        var med = RnNoise.For(NoiseLevel.Medium, g)!;
        var high = RnNoise.For(NoiseLevel.High, g)!;
        Assert.True(low.VadThreshold < med.VadThreshold && med.VadThreshold < high.VadThreshold);
        Assert.True(low.Mix < 1);
        Assert.Equal(30, RnNoise.LatencyMs(high));
        Assert.True(RnNoise.LatencyMs(RnNoise.For(NoiseLevel.High, ModeTarget.For(Mode.Podcast))!) > 30);
    }

    [Fact]
    public void Plugin_installs_with_the_expected_hash_and_is_reused()
    {
        var dll = RnNoise.Install(_apo);
        Assert.Equal(Path.Combine(_apo, "MintMic", RnNoise.DllName), dll);
        Assert.Equal(5076480, new FileInfo(dll).Length);
        var stamp = File.GetLastWriteTimeUtc(dll);
        Thread.Sleep(50);
        RnNoise.Install(_apo);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(dll));
        Assert.True(File.Exists(Path.Combine(_apo, "MintMic", "RNNOISE-LICENSE.txt")));
    }

    [Theory]
    [InlineData("{0.0.1.00000000}.{5C6B0B8E-3D1A-4B7E-9F0E-1A2B3C4D5E6F}", "{5c6b0b8e-3d1a-4b7e-9f0e-1a2b3c4d5e6f}")]
    [InlineData("{5c6b0b8e-3d1a-4b7e-9f0e-1a2b3c4d5e6f}", "{5c6b0b8e-3d1a-4b7e-9f0e-1a2b3c4d5e6f}")]
    public void Endpoint_guid_is_extracted(string id, string guid) => Assert.Equal(guid, ApoInfo.EndpointGuid(id));
}

/// <summary>
/// The parts of Equalizer APO's config parsing that mintmic.txt depends on, ported line
/// for line from its source (BiQuadFilterFactory.cpp, DeviceFilterFactory.cpp,
/// StringHelper::splitQuoted) so the tests check what Equalizer APO will actually do.
/// </summary>
static class ApoParser
{
    public sealed record Filter(string Type, double Freq, double Gain, double Q, bool CornerFreq);

    static readonly Regex Type = new(@"^\s*ON\s+([A-Za-z]+)");
    static readonly Regex Freq = new(@"\s+Fc\s*([-+0-9.eE\u00A0]+)\s*H\s*z");
    static readonly Regex Gain = new(@"\s+Gain\s*([-+0-9.eE]+)\s*dB");
    static readonly Regex Q = new(@"\s+Q\s*([-+0-9.eE]+)");
    static readonly Regex Slope = new(@"^\s*([-+0-9.eE]+)\s*dB");

    static readonly Dictionary<string, string> Types = new()
    {
        ["PK"] = "PEAKING", ["HP"] = "HIGH_PASS", ["HPQ"] = "HIGH_PASS", ["LP"] = "LOW_PASS", ["LPQ"] = "LOW_PASS",
        ["LS"] = "LOW_SHELF", ["HS"] = "HIGH_SHELF", ["LSC"] = "LOW_SHELF", ["HSC"] = "HIGH_SHELF", ["NO"] = "NOTCH",
    };

    public static Filter? ParseFilter(string line)
    {
        int colon = line.IndexOf(':');
        var command = line[..colon];
        if (!command.StartsWith("Filter")) return null;
        var parameters = line[(colon + 1)..].Replace(',', '.');
        var m = Type.Match(parameters);
        if (!m.Success || !Types.TryGetValue(m.Groups[1].Value, out var type)) return null;
        string typeString = m.Groups[1].Value;
        parameters = parameters[(m.Index + m.Length)..];

        var fm = Freq.Match(parameters);
        if (!fm.Success) return null;
        double freq = GetFreq(fm.Groups[1].Value);
        var gm = Gain.Match(parameters);
        double gain = gm.Success ? double.Parse(gm.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        if (!gm.Success && type is "PEAKING" or "LOW_SHELF" or "HIGH_SHELF") return null;
        var qm = Q.Match(parameters);
        double q = qm.Success ? double.Parse(qm.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        bool isBwOrS = false, corner = false;
        var sm = Slope.Match(parameters);
        if (sm.Success && type is "LOW_SHELF" or "HIGH_SHELF") { q = double.Parse(sm.Groups[1].Value, CultureInfo.InvariantCulture); isBwOrS = true; }

        if (q == 0)
        {
            if (type == "PEAKING") return null;
            q = type is "HIGH_PASS" or "LOW_PASS" ? Math.Sqrt(0.5) : type is "LOW_SHELF" or "HIGH_SHELF" ? 0.9 : 30;
        }
        else if (type is "LOW_SHELF" or "HIGH_SHELF")
        {
            if (isBwOrS) q /= 12.0;
            if (!typeString.EndsWith('C')) corner = true;
        }
        return new Filter(type, freq, gain, q, corner);
    }

    static double GetFreq(string s)
    {
        s = s.Replace("\u00A0", "");
        var num = Regex.Match(s, @"^[-+]?[0-9]*\.?[0-9]+([eE][-+]?[0-9]+)?").Value;
        double result = double.Parse(num, CultureInfo.InvariantCulture);
        if (s.Length >= 5 && s.IndexOfAny(new[] { 'e', 'E' }) < 0 && s[^4] == '.') result *= 1000.0;
        return result;
    }

    /// <summary>Lines that reach the filters for a given device string, after Device selection.</summary>
    public static List<string> ActiveLines(string text, string deviceString)
    {
        var result = new List<string>();
        bool matches = true;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.TrimStart().StartsWith('#') || !line.Contains(':')) continue;
            int colon = line.IndexOf(':');
            var command = line[..colon].Trim();
            if (command == "Device") { matches = MatchDevice(deviceString, line[(colon + 1)..]); continue; }
            if (matches) result.Add(line);
        }
        return result;
    }

    static readonly Regex GuidRx = new(@"\{[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}");

    static bool MatchDevice(string deviceString, string pattern)
    {
        var groups = (pattern.Trim() + ";").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(g => g.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(g => g.Length > 0);
        var noGuid = GuidRx.Replace(deviceString, "");
        foreach (var words in groups)
        {
            if (words.Length == 1 && words[0].Equals("all", StringComparison.OrdinalIgnoreCase)) return true;
            if (words.All(w => (w.Contains('{') ? deviceString : noGuid).ToLowerInvariant().Contains(w.ToLowerInvariant())))
                return true;
        }
        return false;
    }

    public static List<string> SplitQuoted(string s, char split, char quote = '"')
    {
        var result = new List<string>();
        bool inQuotes = false;
        var current = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == split && !inQuotes)
            {
                if (current.Length > 0) { result.Add(current.ToString()); current.Clear(); }
            }
            else if (c == quote)
            {
                inQuotes = !inQuotes;
                if (inQuotes && i > 0 && s[i - 1] == quote) current.Append(quote);
            }
            else current.Append(c);
        }
        if (current.Length > 0) result.Add(current.ToString());
        return result;
    }
}
