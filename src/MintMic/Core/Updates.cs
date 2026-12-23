using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace MintMic.Core;

/// <summary>A newer MintMic, as its public release describes it.</summary>
public sealed record Update(Version Version, Uri File, long Bytes, string Sha256);

/// <summary>Looking for or getting an update didn't work. The message is meant for people.</summary>
public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

public enum UpdateState { Unknown, Looking, Newest, Found, Loading, Installing, Failed }

/// <summary>
/// Finds new versions among MintMic's public releases on GitHub and, only when told to, downloads one and starts its installer.
/// The file has to come from MintMic's own releases and match the size and SHA-256 written there, or it is never started.
/// Belongs to the thread that made it.
/// </summary>
public sealed class Updates : IDisposable
{
    public const string FileName = "MintMicSetup.exe", DownloadPage = "https://www.mintmic.com/download";
    const string Latest = "https://api.github.com/repos/evenbuilt/mintmic/releases/latest", Files = "/evenbuilt/mintmic/releases/download/";
    const long MaxBytes = 400L << 20;
    static readonly TimeSpan Every = TimeSpan.FromDays(1);

    readonly HttpClient _http;
    readonly Uri _latest;
    readonly string _temp;
    readonly Func<string, Task<int>> _start;

    public Version Current { get; }

    public UpdateState State { get; private set; }

    /// <summary>The newer version, once one was found.</summary>
    public Update? Found { get; private set; }

    /// <summary>How much of it is here, 0 to 1.</summary>
    public double Progress { get; private set; }

    /// <summary>What went wrong last, for people.</summary>
    public string? Problem { get; private set; }

    public event Action? Changed;

    /// <summary>Only a copy the installer made can be updated by one.</summary>
    public static bool Installed { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    /// <param name="start">Runs the installer and says how it ended. Tests put something harmless here.</param>
    public Updates(Version? current = null, HttpMessageHandler? handler = null, string? temp = null, Func<string, Task<int>>? start = null)
    {
        Current = Short(current ?? typeof(Updates).Assembly.GetName().Version!);
        _latest = new Uri(Latest);
#if DEBUG
        // A test server on this PC, for trying a whole update.
        if (Environment.GetEnvironmentVariable("MINTMIC_UPDATES") is { Length: > 0 } dev && new Uri(dev) is { IsLoopback: true } local) _latest = local;
#endif
        _temp = temp ?? Path.GetTempPath();
        _start = start ?? StartInstaller;
        _http = new HttpClient(handler ?? new SocketsHttpHandler { UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10) }) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MintMic", null));
    }

    public void Dispose() => _http.Dispose();

    static Version Short(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    bool Busy => State is UpdateState.Looking or UpdateState.Loading or UpdateState.Installing;

    /// <summary>Whether it's time to look again without being asked.</summary>
    public static bool Due(AppSettings settings, DateTimeOffset now) =>
        settings.LookForUpdates && (settings.UpdatesLookedAt is not { } last || now - last >= Every || last > now);

    // ---------------------------------------------------------------- looking

    /// <param name="quietly">Nobody asked, so a failure (no internet, say) isn't worth showing.</param>
    public async Task LookAsync(bool quietly = false)
    {
        if (Busy) return;
        var before = State;
        Set(UpdateState.Looking);
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var ask = new HttpRequestMessage(HttpMethod.Get, _latest);
            ask.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var answer = await _http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, stop.Token);
            if (answer.StatusCode != HttpStatusCode.OK) throw new HttpRequestException(answer.StatusCode.ToString());
            await using var body = await answer.Content.ReadAsStreamAsync(stop.Token);
            var data = new byte[1 << 20];
            int n = await body.ReadAtLeastAsync(data, data.Length, throwOnEndOfStream: false, stop.Token);
            Found = Read(data.AsMemory(0, n), _latest) is { } u && u.Version > Current ? u : null;
            Set(Found is null ? UpdateState.Newest : UpdateState.Found);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or JsonException)
        {
            if (quietly) Set(Found is not null ? UpdateState.Found : before is UpdateState.Newest ? before : UpdateState.Unknown);
            else Set(UpdateState.Failed, "Couldn't look for updates. Check your internet and try again");
        }
    }

    /// <summary>The release in GitHub's answer. Null when it has no installer that can be checked.</summary>
    internal static Update? Read(ReadOnlyMemory<byte> json, Uri from)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object || Is(r, "draft") || Is(r, "prerelease")
            || Text(r, "tag_name") is not { } tag || !Version.TryParse(tag.TrimStart('v'), out var version) || version.Build < 0
            || !r.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
        foreach (var a in assets.EnumerateArray())
        {
            if (a.ValueKind != JsonValueKind.Object || Text(a, "name") != FileName) continue;
            if (Text(a, "digest") is not { } digest || !digest.StartsWith("sha256:", StringComparison.Ordinal) || digest.Length != 71 || !digest[7..].All(char.IsAsciiHexDigit)) return null;
            if (!a.TryGetProperty("size", out var s) || s.ValueKind != JsonValueKind.Number || !s.TryGetInt64(out long size) || size is <= 0 or > MaxBytes) return null;
            if (!Uri.TryCreate(Text(a, "browser_download_url"), UriKind.Absolute, out var file) || !Ours(file, from)) return null;
            return new Update(Short(version), file, size, digest[7..].ToLowerInvariant());
        }
        return null;

        static bool Is(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    static bool Ours(Uri file, Uri from) =>
        file.Scheme == Uri.UriSchemeHttps && file.IsDefaultPort && file.Host == "github.com" && file.UserInfo.Length == 0
        && file.AbsolutePath.StartsWith(Files, StringComparison.Ordinal) && file.AbsolutePath.EndsWith("/" + FileName, StringComparison.Ordinal)
#if DEBUG
        || from.IsLoopback && file.IsLoopback
#endif
        ;

    // ---------------------------------------------------------------- installing

    /// <summary>Downloads the update that was found, checks it and starts its installer, which closes MintMic and opens the new one.</summary>
    public async Task InstallAsync()
    {
        if (Busy || Found is not { } update) return;
        Progress = 0;
        Set(UpdateState.Loading);
        string? dir = null;
        try
        {
            dir = Directory.CreateDirectory(Path.Combine(_temp, "MintMic-update-" + Guid.NewGuid().ToString("N"))).FullName;
            var path = Path.Combine(dir, FileName);
            await LoadAsync(update, path);
            // Held open for reading from the check until the installer runs, so nothing can swap it in between.
            await using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (held.Length != update.Bytes || Convert.ToHexStringLower(await SHA256.HashDataAsync(held)) != update.Sha256)
                throw new UpdateException("The download was damaged, so it wasn't installed. Try again");
            Set(UpdateState.Installing);
            // When it works, the installer closes MintMic before this returns.
            int code = await _start(path);
            if (code != 0) throw new UpdateException("The update wasn't installed. MintMic still works as before");
            Set(UpdateState.Newest);
        }
        catch (UpdateException ex) { Set(UpdateState.Failed, ex.Message); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            Set(UpdateState.Failed, "The download stopped. Check your internet and try again");
        }
        finally { Drop(dir); }
    }

    async Task LoadAsync(Update update, string path)
    {
        // Slow internet is fine. A download that stands still isn't.
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var answer = await _http.GetAsync(update.File, HttpCompletionOption.ResponseHeadersRead, stop.Token);
        answer.EnsureSuccessStatusCode();
        await using var body = await answer.Content.ReadAsStreamAsync(stop.Token);
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var part = new byte[1 << 16];
        long done = 0;
        int shown = 0;
        while (true)
        {
            stop.CancelAfter(TimeSpan.FromSeconds(30));
            int n = await body.ReadAsync(part, stop.Token);
            if (n == 0) break;
            done += n;
            if (done > update.Bytes) throw new UpdateException("The download was damaged, so it wasn't installed. Try again");
            await file.WriteAsync(part.AsMemory(0, n), stop.Token);
            Progress = (double)done / update.Bytes;
            if ((int)(Progress * 100) == shown) continue;
            shown = (int)(Progress * 100);
            Changed?.Invoke();
        }
    }

    static async Task<int> StartInstaller(string path)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(path, "/SILENT /SP- /NORESTART /UPDATE") { UseShellExecute = true });
            if (p is null) return 1;
            await p.WaitForExitAsync();
            return p.ExitCode;
        }
        // Someone said no when Windows asked for permission.
        catch (System.ComponentModel.Win32Exception) { return 1; }
    }

    /// <summary>Downloads of earlier updates. The one that replaced this copy couldn't be deleted while it ran.</summary>
    public void DropOld()
    {
        try { foreach (var dir in Directory.GetDirectories(_temp, "MintMic-update-*")) Drop(dir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static void Drop(string? dir)
    {
        // Only what MintMic put there, and never anything a link leads to.
        try
        {
            if (dir is null || new DirectoryInfo(dir) is not { Exists: true, LinkTarget: null }) return;
            File.Delete(Path.Combine(dir, FileName));
            Directory.Delete(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    void Set(UpdateState state, string? problem = null)
    {
        (State, Problem) = (state, problem);
        Changed?.Invoke();
    }
}
