using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MintMic.Core;

namespace MintMic.Tests;

/// <summary>Finding a newer MintMic, and never starting a file that isn't exactly the one that was released.</summary>
public sealed class UpdateTests : IDisposable
{
    const string Good = "https://github.com/evenbuilt/mintmic/releases/download/v1.3.0/MintMicSetup.exe";
    static readonly byte[] Setup = Encoding.ASCII.GetBytes(new string('m', 200_000));

    readonly string _temp = Directory.CreateTempSubdirectory("mintmic-update-tests-").FullName;
    readonly List<(byte[] Content, bool Locked)> _started = new();

    public void Dispose() => Directory.Delete(_temp, true);

    sealed class Server(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public readonly List<Uri> Asked = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken stop)
        {
            Asked.Add(r.RequestUri!);
            return Task.FromResult(answer(r));
        }
    }

    static string Release(string tag = "v1.3.0", string url = Good, string? digest = null, long? size = null, string name = "MintMicSetup.exe", bool pre = false) =>
        JsonSerializer.Serialize(new
        {
            tag_name = tag, draft = false, prerelease = pre,
            assets = new[] { new { name, size = size ?? Setup.Length, digest = digest ?? "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Setup)), browser_download_url = url } },
        });

    (Updates Updates, Server Server) With(string release, byte[]? file = null, HttpStatusCode code = HttpStatusCode.OK, int exit = 0)
    {
        var server = new Server(r => r.RequestUri!.Host == "api.github.com"
            ? new(code) { Content = new StringContent(release) }
            : new(HttpStatusCode.OK) { Content = new ByteArrayContent(file ?? Setup) });
        return (new Updates(new Version(1, 2, 0), server, _temp, path =>
        {
            bool locked = false;
            try { File.WriteAllText(path, "swapped"); } catch (IOException) { locked = true; }
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var data = new byte[f.Length];
            f.ReadExactly(data);
            _started.Add((data, locked));
            return Task.FromResult(exit);
        }), server);
    }

    [Theory]
    [InlineData("v1.3.0", true)]
    [InlineData("v1.10.0", true)]
    [InlineData("v2.0.0", true)]
    [InlineData("v1.2.0", false)]
    [InlineData("v1.1.9", false)]
    [InlineData("nonsense", false)]
    public async Task Only_a_newer_version_counts(string tag, bool newer)
    {
        var (u, _) = With(Release(tag));
        await u.LookAsync();
        Assert.Equal(newer ? UpdateState.Found : UpdateState.Newest, u.State);
        Assert.Equal(newer, u.Found is not null);
    }

    [Fact]
    public async Task Downloads_checks_and_starts_it()
    {
        var (u, _) = With(Release());
        await u.LookAsync();
        Assert.Empty(_started); // finding one installs nothing
        await u.InstallAsync();
        var (content, locked) = Assert.Single(_started);
        Assert.Equal(Setup, content);
        Assert.True(locked, "the file could be swapped after the check");
        Assert.Empty(Directory.GetDirectories(_temp));
    }

    [Fact]
    public async Task A_file_that_differs_is_never_started()
    {
        var changed = (byte[])Setup.Clone();
        changed[1000] ^= 1;
        foreach (var file in new[] { changed, Setup[..^1], [.. Setup, 0], Array.Empty<byte>() })
        {
            var (u, _) = With(Release(), file);
            await u.LookAsync();
            await u.InstallAsync();
            Assert.Equal(UpdateState.Failed, u.State);
            Assert.NotNull(u.Problem);
        }
        Assert.Empty(_started);
        Assert.Empty(Directory.GetDirectories(_temp));
    }

    [Fact]
    public async Task Only_MintMics_own_releases_count()
    {
        foreach (var bad in new[]
        {
            Release(url: Good.Replace("https", "http")), Release(url: "https://github.com.evil.test/evenbuilt/mintmic/releases/download/v1.3.0/MintMicSetup.exe"),
            Release(url: "https://github.com/someone/mintmic/releases/download/v1.3.0/MintMicSetup.exe"), Release(url: "https://github.com/evenbuilt/mintmic/releases/download/../../../../someone/x/MintMicSetup.exe"),
            Release(url: "https://github.com@evil.test/evenbuilt/mintmic/releases/download/v1.3.0/MintMicSetup.exe"), Release(url: "C:\\x\\MintMicSetup.exe"),
            Release(digest: ""), Release(digest: "sha256:12"), Release(digest: "md5:" + new string('0', 64)), Release(size: 0), Release(size: 1L << 40),
            Release(name: "Other.exe"), Release(pre: true), "[]", "{}", "{\"tag_name\":\"v9.0.0\",\"assets\":[1,null]}",
        })
        {
            var (u, server) = With(bad);
            await u.LookAsync();
            await u.InstallAsync();
            Assert.Null(u.Found);
            Assert.Single(server.Asked);
        }
        Assert.Empty(_started);
    }

    [Fact]
    public async Task Trouble_is_said_only_when_someone_asked()
    {
        var (u, _) = With("busy", code: HttpStatusCode.Forbidden);
        await u.LookAsync(quietly: true);
        Assert.Equal((UpdateState.Unknown, null), (u.State, u.Problem));
        await u.LookAsync();
        Assert.Equal(UpdateState.Failed, u.State);
        var (v, _) = With("not json");
        await v.LookAsync();
        Assert.Equal(UpdateState.Failed, v.State);
    }

    [Fact]
    public async Task Saying_no_to_Windows_leaves_the_update_there()
    {
        var (u, _) = With(Release(), exit: 1);
        await u.LookAsync();
        await u.InstallAsync();
        Assert.Equal(UpdateState.Failed, u.State);
        Assert.NotNull(u.Found);
        await u.InstallAsync();
        Assert.Equal(2, _started.Count);
    }

    [Fact]
    public void Looks_once_a_day_and_never_when_switched_off()
    {
        var now = DateTimeOffset.Now;
        Assert.True(Updates.Due(new AppSettings(), now));
        Assert.False(Updates.Due(new AppSettings { UpdatesLookedAt = now.AddHours(-23) }, now));
        Assert.True(Updates.Due(new AppSettings { UpdatesLookedAt = now.AddHours(-25) }, now));
        Assert.True(Updates.Due(new AppSettings { UpdatesLookedAt = now.AddDays(300) }, now)); // the clock was wrong once
        Assert.False(Updates.Due(new AppSettings { LookForUpdates = false }, now));
    }
}
