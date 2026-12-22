using System.IO;
using System.Text;

namespace MintMic.Apo;

public sealed class ApoWriteException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What Remove everything did, for an honest message.</summary>
public sealed record RemoveResult(bool Restored, IReadOnlyList<string> LeftBehind)
{
    /// <summary>There was something of MintMic's in Equalizer APO.</summary>
    public bool TouchedApo { get; init; } = true;
}

/// <summary>
/// The only code that touches Equalizer APO's config folder.
///  - config.txt is never rewritten: MintMic backs it up once, then inserts a single
///    "Include: mintmic.txt" line at the top. Everything else in it stays byte-for-byte.
///  - The line goes first because Equalizer APO starts each file with every device selected;
///    added at the end it could fall under one of the user's own Device lines and be skipped.
///  - All of MintMic's settings live in mintmic.txt, written atomically.
/// </summary>
public sealed class ApoConfig
{
    public const string IncludeLine = "Include: " + MintMicFile.FileName;
    const string BackupName = "config.txt.mintmic-backup";
    internal const string CreatedMarker = "config.txt.created-by-mintmic";

    // What the app wrote when it was called Clearcut. Hook() takes these over.
    const string OldIncludeLine = "Include: clearcut.txt";
    const string OldFile = "clearcut.txt";
    const string OldPluginDir = "Clearcut";
    const string OldBackupName = "config.txt.clearcut-backup";

    readonly string _dir;
    readonly string _appBackupDir;

    public ApoConfig(string configDir, string appBackupDir)
    {
        _dir = configDir;
        _appBackupDir = appBackupDir;
    }

    public ApoConfig(ApoInstall install, string appBackupDir) : this(install.ConfigPath, appBackupDir) { }

    public string ConfigTxt => Path.Combine(_dir, "config.txt");
    public string MintMicTxt => Path.Combine(_dir, MintMicFile.FileName);
    public string PluginDir => Path.Combine(_dir, "MintMic");

    /// <summary>MintMic's line is in config.txt, and Clearcut's isn't.</summary>
    public bool IsHooked() => File.Exists(ConfigTxt) && Read(ConfigTxt) is var doc
                              && FindLine(doc, IncludeLine) >= 0 && FindLine(doc, OldIncludeLine) < 0;

    public bool HasClearcut() => File.Exists(ConfigTxt) && FindLine(Read(ConfigTxt), OldIncludeLine) >= 0;

    /// <summary>
    /// Backs up config.txt (once) and adds the Include line if it isn't there. A line left by Clearcut is
    /// swapped in place in the same write, so the mic never runs through both or through neither.
    /// </summary>
    public void Hook()
    {
        Guard(() =>
        {
            if (!File.Exists(ConfigTxt))
            {
                // Nothing to preserve. Remember that MintMic created the file.
                Directory.CreateDirectory(_appBackupDir);
                File.WriteAllText(Path.Combine(_appBackupDir, CreatedMarker), "");
                WriteAtomic(ConfigTxt, Encoding.UTF8.GetBytes(IncludeLine + "\r\n"));
                return;
            }

            var bytes = File.ReadAllBytes(ConfigTxt);
            var doc = Decode(bytes);
            int ours = FindLine(doc, IncludeLine), old = FindLine(doc, OldIncludeLine);
            if (old >= 0)
            {
                // Clearcut's backup is the real original; this file already has a line of ours in it.
                AdoptBackup();
                WriteAtomic(ConfigTxt, doc.Encode(ours >= 0
                    ? WithoutLine(doc.Text, old)
                    : doc.Text.Remove(old, LineLength(doc.Text, old)).Insert(old, IncludeLine)));
                return;
            }
            if (ours >= 0) return;
            BackUp(bytes);

            string nl = doc.Text.Contains("\r\n") || !doc.Text.Contains('\n') ? "\r\n" : "\n";
            WriteAtomic(ConfigTxt, doc.Encode(doc.Text.Insert(doc.BodyStart, IncludeLine + nl)));
        }, "add MintMic to Equalizer APO's config.txt");
    }

    void AdoptBackup()
    {
        string old = Path.Combine(_dir, OldBackupName), local = Path.Combine(_dir, BackupName);
        if (File.Exists(old) && !File.Exists(local)) File.Move(old, local);
    }

    /// <summary>
    /// Deletes Clearcut's file and plugin folder once config.txt no longer uses them. Windows may hold the
    /// plugin for a while, so this is tried again on every write until it's gone.
    /// </summary>
    public void DropClearcut()
    {
        string file = Path.Combine(_dir, OldFile), plugin = Path.Combine(_dir, OldPluginDir);
        if (!File.Exists(file) && !Directory.Exists(plugin) || HasClearcut()) return;
        try
        {
            File.Delete(file);
            if (Directory.Exists(plugin)) Directory.Delete(plugin, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    void BackUp(byte[] original)
    {
        var local = Path.Combine(_dir, BackupName);
        if (!File.Exists(local)) File.WriteAllBytes(local, original);
        Directory.CreateDirectory(_appBackupDir);
        var copy = Path.Combine(_appBackupDir, "config.txt");
        if (!File.Exists(copy)) File.WriteAllBytes(copy, original);
    }

    public void WriteMintMic(string content) =>
        Guard(() => WriteAtomic(MintMicTxt, Encoding.UTF8.GetBytes(content)), "save mintmic.txt");

    /// <summary>
    /// Takes the Include line out of config.txt (keeping any edits made since), deletes
    /// mintmic.txt and the plugin folder, and tidies the backups when they're no longer needed.
    /// </summary>
    public RemoveResult RemoveEverything()
    {
        var left = new List<string>();
        bool restored = true;

        Guard(() =>
        {
            if (File.Exists(ConfigTxt))
            {
                var doc = Read(ConfigTxt);
                AdoptBackup();
                var text = doc.Text;
                foreach (var line in new[] { IncludeLine, OldIncludeLine })
                {
                    int at = FindLine(doc with { Text = text }, line);
                    if (at >= 0) text = WithoutLine(text, at);
                }
                if (text != doc.Text)
                {
                    bool createdByUs = File.Exists(Path.Combine(_appBackupDir, CreatedMarker));
                    if (createdByUs && string.IsNullOrWhiteSpace(text[doc.BodyStart..]))
                        File.Delete(ConfigTxt);
                    else
                        WriteAtomic(ConfigTxt, doc.Encode(text));
                }
            }
        }, "remove MintMic from Equalizer APO's config.txt");

        TryDelete(MintMicTxt, left);
        DropClearcut();

        // The audio service may still hold the plugin for a moment after the config reloads.
        if (Directory.Exists(PluginDir))
        {
            for (int i = 0; i < 6 && Directory.Exists(PluginDir); i++)
            {
                try { Directory.Delete(PluginDir, true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(500); }
            }
            if (Directory.Exists(PluginDir)) left.Add(PluginDir);
        }

        // Keep the backups unless config.txt is now exactly what it was before MintMic.
        var local = Path.Combine(_dir, BackupName);
        var copy = Path.Combine(_appBackupDir, "config.txt");
        var reference = File.Exists(local) ? local : File.Exists(copy) ? copy : null;
        if (reference is not null)
        {
            restored = File.Exists(ConfigTxt) && File.ReadAllBytes(ConfigTxt).AsSpan().SequenceEqual(File.ReadAllBytes(reference));
            if (restored)
            {
                TryDelete(local, left);
                TryDelete(copy, left);
            }
        }
        TryDelete(Path.Combine(_appBackupDir, CreatedMarker), left);
        return new RemoveResult(restored, left);
    }

    static void TryDelete(string path, List<string> left)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { left.Add(path); }
    }

    // ---------- text handling that never changes bytes it doesn't mean to

    /// <summary>
    /// A config file as text. UTF-16 files are decoded properly; everything else is read as
    /// Latin-1, which maps every byte to one character and back, so lines MintMic doesn't
    /// touch are written back exactly as they were, whatever their encoding.
    /// </summary>
    /// <param name="BodyStart">Where text starts after a UTF-8 BOM read as Latin-1.</param>
    /// <param name="Preamble">BOM bytes kept outside Text (UTF-16 only).</param>
    sealed record Doc(string Text, int BodyStart, Encoding Encoding, byte[] Preamble)
    {
        public byte[] Encode(string text) => Preamble.Concat(Encoding.GetBytes(text)).ToArray();
    }

    static Doc Read(string path) => Decode(File.ReadAllBytes(path));

    static Doc Decode(byte[] b)
    {
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE)
            return new Doc(Encoding.Unicode.GetString(b, 2, b.Length - 2), 0, new UnicodeEncoding(false, false), b[..2]);
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF)
            return new Doc(Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2), 0, new UnicodeEncoding(true, false), b[..2]);
        int bom = b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF ? 3 : 0;
        return new Doc(Encoding.Latin1.GetString(b), bom, Encoding.Latin1, Array.Empty<byte>());
    }

    /// <summary>Length of the line starting at <paramref name="at"/>, without its line break.</summary>
    static int LineLength(string text, int at)
    {
        int end = text.IndexOf('\n', at);
        if (end < 0) return text.Length - at;
        return (end > at && text[end - 1] == '\r' ? end - 1 : end) - at;
    }

    static string WithoutLine(string text, int at)
    {
        int end = text.IndexOf('\n', at);
        return text.Remove(at, (end < 0 ? text.Length : end + 1) - at);
    }

    /// <summary>Start of the line that is exactly <paramref name="line"/> (ignoring case and spaces), or -1.</summary>
    static int FindLine(Doc doc, string line)
    {
        var t = doc.Text;
        int pos = doc.BodyStart;
        while (pos < t.Length)
        {
            int end = t.IndexOf('\n', pos);
            int stop = end < 0 ? t.Length : end;
            if (t[pos..stop].Trim().Equals(line, StringComparison.OrdinalIgnoreCase)) return pos;
            if (end < 0) break;
            pos = end + 1;
        }
        return -1;
    }

    /// <summary>Writes next to the target, then swaps it in, so Equalizer APO never reads half a file.</summary>
    static void WriteAtomic(string path, byte[] data)
    {
        var tmp = path + ".mintmic-tmp";
        File.WriteAllBytes(tmp, data);
        if (File.Exists(path)) File.Replace(tmp, path, null, ignoreMetadataErrors: true);
        else File.Move(tmp, path);
    }

    static void Guard(Action action, string what)
    {
        try { action(); }
        catch (UnauthorizedAccessException ex) { throw new ApoWriteException($"Windows didn't let MintMic {what}.", ex); }
        catch (IOException ex) { throw new ApoWriteException($"Couldn't {what}: {ex.Message}", ex); }
    }
}
