using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Diduny.Win.Core.Batches;
using Diduny.Win.Core.RemoteMedia;

namespace Diduny.Win.Core.Tests.RemoteMedia;

// Spec 14 section 7.9, the manifest tests: a hash mismatch deletes the partial and keeps the old runtime; a manifest
// lower than the pin is ignored; ExtractorOutdated reads the manifest once. Fake HTTP, no network.
public sealed class RemoteMediaRuntimeManagerTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "DidunyRuntime-" + Guid.NewGuid().ToString("N"));
    private readonly FakeHandler handler = new();
    private readonly FakeSettings settings = new();
    private readonly FakeSmoke smoke = new();
    private readonly FakeTime time = new();

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        handler.Dispose();
        GC.SuppressFinalize(this);
    }

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private RemoteMediaRuntimeManifest Publish(string ytdlpVersion, string qjsVersion, bool nestedZip = false, bool badHash = false)
    {
        var zip = MakeZip(nestedZip ? "yt-dlp/" : string.Empty, ytdlpVersion);
        var qjs = Encoding.UTF8.GetBytes("qjs " + qjsVersion);
        var license = Encoding.UTF8.GetBytes("license " + ytdlpVersion);
        var zipUrl = $"https://example.test/ytdlp/{ytdlpVersion}/yt-dlp_win.zip";
        var qjsUrl = $"https://example.test/qjs/{qjsVersion}/qjs.exe";
        var licenseUrl = $"https://example.test/ytdlp/{ytdlpVersion}/LICENSE";
        handler.Files[zipUrl] = zip;
        handler.Files[qjsUrl] = qjs;
        handler.Files[licenseUrl] = license;
        var zipAsset = new RuntimeAsset { Url = zipUrl, Sha256 = badHash ? new string('0', 64) : Sha(zip), Size = zip.Length };
        var qjsAsset = new RuntimeAsset { Url = qjsUrl, Sha256 = Sha(qjs), Size = qjs.Length };
        return new RemoteMediaRuntimeManifest
        {
            Schema = 1,
            YtDlp = new RuntimeComponent { Version = ytdlpVersion, X64 = zipAsset, Arm64 = zipAsset, Licenses = [new RuntimeLicense { Name = "yt-dlp-LICENSE.txt", Url = licenseUrl, Sha256 = Sha(license) }] },
            QuickJs = new RuntimeComponent { Version = qjsVersion, X64 = qjsAsset, Arm64 = qjsAsset },
        };
    }

    private void ServeManifest(RemoteMediaRuntimeManifest manifest) => handler.Files[Manifest.AbsoluteUri] = Encoding.UTF8.GetBytes(manifest.ToJson());

    private static readonly Uri Manifest = new("https://example.test/windows/remote-media-runtime.json");

    private RemoteMediaRuntimeManager Manager(RemoteMediaRuntimeManifest pin) =>
        new(new HttpClient(handler, disposeHandler: false), smoke, settings, root, arm64: false, pin, Manifest, time);

    private static byte[] MakeZip(string prefix, string version)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var writer = new StreamWriter(archive.CreateEntry(prefix + "yt-dlp.exe").Open()))
            {
                writer.Write("yt-dlp " + version);
            }

            using (var writer = new StreamWriter(archive.CreateEntry(prefix + "_internal/python.dll").Open()))
            {
                writer.Write("python");
            }
        }

        return memory.ToArray();
    }

    [Fact]
    public async Task First_use_downloads_checks_and_installs_the_pin_in_its_fixed_folder()
    {
        var pin = Publish("2026.10.26", "0.18.0");
        var manager = Manager(pin);
        Assert.Null(manager.Installed);

        var runtime = await manager.EnsureAsync(TestContext.Current.CancellationToken);

        Assert.Equal(Path.Combine(root, "2026.10.26-qjs-0.18.0"), runtime.Directory);
        Assert.Equal("yt-dlp 2026.10.26", await File.ReadAllTextAsync(runtime.YtDlp, TestContext.Current.CancellationToken));
        Assert.True(File.Exists(Path.Combine(runtime.Directory, "yt-dlp", "_internal", "python.dll")));
        Assert.True(File.Exists(Path.Combine(runtime.LicensesDirectory, "yt-dlp-LICENSE.txt")));
        Assert.Empty(Directory.GetFiles(root, "*.partial", SearchOption.AllDirectories));
        Assert.Equal(1, smoke.Calls);
        Assert.Equal(runtime, manager.Installed);
        Assert.Equal(handler.Files[pin.YtDlp.X64.Url].Length + handler.Files[pin.QuickJs.X64.Url].Length, manager.DownloadBytes);
    }

    [Fact]
    public async Task Nested_zip_folder_is_flattened()
    {
        var runtime = await Manager(Publish("2026.10.26", "0.18.0", nestedZip: true)).EnsureAsync(TestContext.Current.CancellationToken);

        Assert.True(File.Exists(runtime.YtDlp));
    }

    [Fact]
    public async Task Hash_mismatch_deletes_the_partial_and_keeps_the_old_runtime()
    {
        var pin = Publish("2026.10.26", "0.18.0");
        var manager = Manager(pin);
        var old = await manager.EnsureAsync(TestContext.Current.CancellationToken);
        ServeManifest(Publish("2026.11.01", "0.18.0", badHash: true));
        time.Advance(TimeSpan.FromHours(25));

        var runtime = await manager.EnsureAsync(TestContext.Current.CancellationToken);

        Assert.Equal(old, runtime);
        Assert.True(File.Exists(old.YtDlp));
        Assert.False(Directory.Exists(Path.Combine(root, "2026.11.01-qjs-0.18.0")));
        Assert.Empty(Directory.GetFiles(root, "*.partial", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetDirectories(root, ".staging-*"));
    }

    [Fact]
    public async Task Hash_mismatch_with_nothing_installed_is_runtime_unavailable()
    {
        var error = await Assert.ThrowsAsync<RemoteMediaException>(() => Manager(Publish("2026.10.26", "0.18.0", badHash: true)).EnsureAsync(TestContext.Current.CancellationToken));

        Assert.Equal(RemoteMediaFailure.RuntimeUnavailable, error.Failure);
        Assert.DoesNotContain(Directory.GetFiles(root, "*", SearchOption.AllDirectories), f => !f.EndsWith("manifest.json", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Failed_smoke_check_removes_the_new_runtime()
    {
        smoke.Result = false;

        var error = await Assert.ThrowsAsync<RemoteMediaException>(() => Manager(Publish("2026.10.26", "0.18.0")).EnsureAsync(TestContext.Current.CancellationToken));

        Assert.Equal(RemoteMediaFailure.RuntimeUnavailable, error.Failure);
        Assert.False(Directory.Exists(Path.Combine(root, "2026.10.26-qjs-0.18.0")));
    }

    [Fact]
    public async Task Lower_manifest_than_the_pin_is_ignored()
    {
        var pin = Publish("2026.10.26", "0.18.0");
        ServeManifest(Publish("2026.09.01", "0.19.0"));
        var manager = Manager(pin);

        var runtime = await manager.EnsureAsync(TestContext.Current.CancellationToken);

        Assert.Equal("2026.10.26", runtime.YtDlpVersion);
        Assert.False(File.Exists(Path.Combine(root, "manifest.json")));
        Assert.NotNull(settings.RuntimeCheckedAt);
    }

    [Fact]
    public async Task Newer_manifest_installs_and_deletes_older_runtimes_after_its_smoke_check()
    {
        var pin = Publish("2026.10.26", "0.18.0");
        var manager = Manager(pin);
        var old = await manager.EnsureAsync(TestContext.Current.CancellationToken);
        ServeManifest(Publish("2026.12.06", "0.18.0"));
        time.Advance(TimeSpan.FromHours(24));

        var runtime = await manager.EnsureAsync(TestContext.Current.CancellationToken);

        Assert.Equal("2026.12.06", runtime.YtDlpVersion);
        Assert.False(Directory.Exists(old.Directory));
        Assert.Equal(2, smoke.Calls);
    }

    [Fact]
    public async Task Manifest_is_read_at_most_once_a_day()
    {
        var pin = Publish("2026.10.26", "0.18.0");
        ServeManifest(pin);
        var manager = Manager(pin);
        await manager.EnsureAsync(TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromHours(23));
        await manager.EnsureAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, handler.Count(Manifest.AbsoluteUri));

        time.Advance(TimeSpan.FromHours(2));
        await manager.EnsureAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, handler.Count(Manifest.AbsoluteUri));
    }

    [Fact]
    public async Task Unreadable_manifest_keeps_the_pin()
    {
        handler.Files[Manifest.AbsoluteUri] = Encoding.UTF8.GetBytes("{\"schema\":2}");

        var runtime = await Manager(Publish("2026.10.26", "0.18.0")).EnsureAsync(TestContext.Current.CancellationToken);

        Assert.Equal("2026.10.26", runtime.YtDlpVersion);
        Assert.Null(settings.RuntimeCheckedAt);
    }

    [Fact]
    public async Task Extractor_outdated_reads_the_manifest_once_and_gives_the_newer_runtime_or_null()
    {
        var pin = Publish("2026.10.26", "0.18.0");
        var manager = Manager(pin);
        var current = await manager.EnsureAsync(TestContext.Current.CancellationToken);
        var reads = handler.Count(Manifest.AbsoluteUri);

        Assert.Null(await manager.UpdateAfterExtractorOutdatedAsync(current, TestContext.Current.CancellationToken));
        Assert.Equal(reads + 1, handler.Count(Manifest.AbsoluteUri));

        ServeManifest(Publish("2026.12.06", "0.18.0"));
        var newer = await manager.UpdateAfterExtractorOutdatedAsync(current, TestContext.Current.CancellationToken);
        Assert.Equal("2026.12.06", newer?.YtDlpVersion);
        Assert.Equal(reads + 2, handler.Count(Manifest.AbsoluteUri));
    }

    [Fact]
    public void Manifest_parses_the_spec_shape_and_refuses_unsafe_values()
    {
        var json = RemoteMediaRuntimeManifest.Pin.ToJson();
        var parsed = RemoteMediaRuntimeManifest.Parse(Encoding.UTF8.GetBytes(json));
        Assert.Equal(RemoteMediaRuntimeManifest.Pin.YtDlp.X64, parsed?.YtDlp.X64);
        Assert.Equal("2026.10.26-qjs-0.18.0", parsed?.FolderName);

        Assert.Null(RemoteMediaRuntimeManifest.Parse(Encoding.UTF8.GetBytes(json.Replace("https://github.com/yt-dlp", "http://github.com/yt-dlp", StringComparison.Ordinal))));
        Assert.Null(RemoteMediaRuntimeManifest.Parse(Encoding.UTF8.GetBytes(json.Replace("yt-dlp-LICENSE.txt", "../evil.txt", StringComparison.Ordinal))));
        Assert.Null(RemoteMediaRuntimeManifest.Parse(Encoding.UTF8.GetBytes(json.Replace("\"2026.10.26\"", "\"../x\"", StringComparison.Ordinal))));
        Assert.Null(RemoteMediaRuntimeManifest.Parse("nope"u8));
        Assert.True(RemoteMediaRuntimeManifest.CompareVersions("2026.10.26.1", "2026.10.26") > 0);
        Assert.True(RemoteMediaRuntimeManifest.CompareVersions("0.9.0", "0.18.0") < 0);
    }

    [Fact]
    public void Repository_draft_manifest_equals_the_compiled_in_pin()
    {
        var path = Path.Combine(Path.GetDirectoryName(TestSupport.SharedFiles.Path("x"))!, "..", "windows", "remote-media-runtime.json");
        var draft = RemoteMediaRuntimeManifest.Parse(File.ReadAllBytes(path));

        Assert.NotNull(draft);
        Assert.Equal(0, draft.CompareVersion(RemoteMediaRuntimeManifest.Pin));
        Assert.Equal(RemoteMediaRuntimeManifest.Pin.YtDlp.X64, draft.YtDlp.X64);
        Assert.Equal(RemoteMediaRuntimeManifest.Pin.QuickJs.X64, draft.QuickJs.X64);
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly List<string> requests = [];

        public Dictionary<string, byte[]> Files { get; } = [];

        public int Count(string url)
        {
            lock (requests)
            {
                return requests.Count(r => r == url);
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            lock (requests)
            {
                requests.Add(url);
            }

            return Task.FromResult(Files.TryGetValue(url, out var bytes)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class FakeSettings : IRemoteMediaRuntimeSettings
    {
        public DateTimeOffset? RuntimeCheckedAt { get; set; }
    }

    private sealed class FakeSmoke : IRemoteMediaRuntimeSmokeCheck
    {
        public bool Result { get; set; } = true;

        public int Calls { get; private set; }

        public Task<bool> CheckAsync(RemoteMediaRuntimePaths runtime, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Result);
        }
    }

    private sealed class FakeTime : TimeProvider
    {
        private DateTimeOffset now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

        public void Advance(TimeSpan by) => now += by;

        public override DateTimeOffset GetUtcNow() => now;
    }
}
