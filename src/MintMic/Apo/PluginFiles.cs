using System.IO;
using System.Security.Cryptography;

namespace MintMic.Apo;

/// <summary>
/// Puts the plugins MintMic ships with into a "MintMic" folder inside Equalizer APO's config folder, which the
/// Windows audio service can read and normal users can write. A file is only written if it's missing or different.
/// </summary>
static class PluginFiles
{
    public static string Dir(string apoConfigPath) => Path.Combine(apoConfigPath, "MintMic");

    // Settings changes rewrite the config often; hash a plugin once per file version, not every time.
    static readonly Dictionary<string, (DateTime Written, long Length, string Sha256)> Verified = new(StringComparer.OrdinalIgnoreCase);

    /// <returns>The file's full path.</returns>
    /// <exception cref="InvalidDataException">The copy inside MintMic is damaged.</exception>
    public static string Install(string apoConfigPath, string resource, string fileName, string sha256) =>
        Place(Dir(apoConfigPath), resource, fileName, sha256);

    /// <summary>The same, straight into <paramref name="dir"/>.</summary>
    public static string Place(string dir, string resource, string fileName, string sha256)
    {
        // Two parts of MintMic may want the same file at the same moment.
        lock (Placing) return PlaceAlone(dir, resource, fileName, sha256);
    }

    static readonly object Placing = new();

    static string PlaceAlone(string dir, string resource, string fileName, string sha256)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        if (File.Exists(path) && Hash(path) == sha256) return path;

        var tmp = path + ".tmp";
        using (var src = Resource(resource))
        using (var dst = File.Create(tmp))
            src.CopyTo(dst);
        if (Hash(tmp) != sha256)
        {
            File.Delete(tmp);
            throw new InvalidDataException("A plugin that comes with MintMic is damaged.");
        }
        File.Move(tmp, path, overwrite: true);
        return path;
    }

    static string Hash(string path)
    {
        var info = new FileInfo(path);
        lock (Verified)
        {
            if (Verified.TryGetValue(path, out var v) && v.Written == info.LastWriteTimeUtc && v.Length == info.Length) return v.Sha256;
            string hash;
            using (var f = File.OpenRead(path)) hash = Convert.ToHexString(SHA256.HashData(f));
            if (!path.EndsWith(".tmp", StringComparison.Ordinal)) Verified[path] = (info.LastWriteTimeUtc, info.Length, hash);
            return hash;
        }
    }

    public static Stream Resource(string name) =>
        typeof(PluginFiles).Assembly.GetManifestResourceStream(name)
        ?? throw new FileNotFoundException($"Missing embedded resource {name}.");
}
