using Diduny.Win.Core.Batches;
using Diduny.Win.Core.RemoteMedia;
using Diduny.Win.Native.RemoteMedia;

namespace Diduny.Win.Native.Tests.RemoteMedia;

// Port of: test_metadataFallsBackToPublicAccessWhenChromeCookieDatabaseIsUnreadable,
// test_metadataFallsBackToPublicAccessWhenBrowserCookieDatabaseIsHidden (DidunyTests/FileTranscriptionBatchServiceTests.swift),
// plus spec 14 section 7.9: unreadable cookies with a public fallback that needs recovery, ExtractorOutdated → one
// manifest read and one retry, captions, download progress, disk space. A batch file stands in for yt-dlp (the Mac
// tests use a shell script); it runs in the real sandbox. No network.
public sealed class BundledRemoteMediaExtractorTests : IDisposable
{
    private const string PublicJson = """{"id":"dQw4w9WgXcQ","title":"Public video","duration":1,"original_language":"en","formats":[{"format_id":"audio","ext":"m4a","acodec":"mp4a.40.2","vcodec":"none","filesize":1000}],"subtitles":{"en":[{"name":"English","ext":"vtt"}]}}""";

    private readonly string root = Path.Combine(Path.GetTempPath(), "DidunyRemoteFallback-" + Guid.NewGuid().ToString("N"));
    private readonly YouTubeRemoteMediaSource source = YouTubeUrls.Normalize("https://youtu.be/dQw4w9WgXcQ");

    public BundledRemoteMediaExtractorTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        Directory.Delete(root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private RemoteMediaRuntimePaths FakeRuntime(string name, string script)
    {
        var directory = Path.Combine(root, name);
        Directory.CreateDirectory(directory);
        var ytdlp = Path.Combine(directory, "yt-dlp.cmd");
        File.WriteAllText(ytdlp, "@echo off\r\n" + script.ReplaceLineEndings("\r\n") + "\r\n");
        var qjs = Path.Combine(directory, "qjs.exe");
        File.WriteAllText(qjs, "fake");
        return new RemoteMediaRuntimePaths(directory, ytdlp, qjs, directory, name, "0.18.0");
    }

    // Prints the public metadata, but fails with <cookieError> while --cookies-from-browser is given.
    private static string FailsWithCookies(string cookieError) => $"""
        echo %* | %SystemRoot%\System32\findstr.exe /C:"--cookies-from-browser" >nul && (echo {cookieError} 1>&2 & exit /b 1)
        echo {PublicJson}
        """;

    private BundledRemoteMediaExtractor Extractor(FakeProvider provider) => new(provider, Path.Combine(root, "temp"));

    [Fact]
    public async Task Metadata_falls_back_to_public_access_when_chrome_cookie_database_is_unreadable()
    {
        var provider = new FakeProvider(FakeRuntime("2026.10.26", FailsWithCookies("ERROR: no such table: meta")));

        var metadata = await Extractor(provider).MetadataAsync(source, new BrowserSession(BrowserKind.Chrome, "Profile 1", "Personal"), TestContext.Current.CancellationToken);

        Assert.Equal("Public video", metadata.Source.Title);
        Assert.Equal("audio", metadata.AudioFormatId);
        Assert.Empty(Directory.GetDirectories(Path.Combine(root, "temp"), "extractor-*"));
    }

    [Fact]
    public async Task Metadata_falls_back_to_public_access_when_browser_cookie_database_is_hidden()
    {
        var provider = new FakeProvider(FakeRuntime("2026.10.26", FailsWithCookies("ERROR: could not find chrome cookies database in C:\\Users\\me")));

        var metadata = await Extractor(provider).MetadataAsync(source, new BrowserSession(BrowserKind.Chrome, null, null), TestContext.Current.CancellationToken);

        Assert.Equal("Public video", metadata.Source.Title);
    }

    // Mac test_unreadableCookiesRemainActionableWhenPublicFallbackRequiresVerification, extractor half.
    [Fact]
    public async Task Unreadable_cookies_stay_actionable_when_public_access_needs_sign_in()
    {
        var provider = new FakeProvider(FakeRuntime("2026.10.26", """
            echo %* | %SystemRoot%\System32\findstr.exe /C:"--cookies-from-browser" >nul && (echo ERROR: failed to load cookies 1>&2 & exit /b 1)
            echo ERROR: Sign in to confirm your age 1>&2
            exit /b 1
            """));

        var error = await Assert.ThrowsAsync<RemoteMediaException>(() => Extractor(provider).MetadataAsync(source, new BrowserSession(BrowserKind.Edge, "Default", null), TestContext.Current.CancellationToken));

        Assert.Equal(RemoteMediaFailure.BrowserCookiesUnavailable, error.Failure);
    }

    [Fact]
    public async Task No_browser_failure_is_classified_without_a_second_run()
    {
        var provider = new FakeProvider(FakeRuntime("2026.10.26", "echo ERROR: [youtube] x: Private video. Sign in if you've been granted access 1>&2\r\nexit /b 1"));

        var error = await Assert.ThrowsAsync<RemoteMediaException>(() => Extractor(provider).MetadataAsync(source, null, TestContext.Current.CancellationToken));

        Assert.Equal(RemoteMediaFailure.SourceUnavailable, error.Failure);
    }

    [Fact]
    public async Task Extractor_outdated_reads_the_manifest_once_and_retries_once_with_the_new_runtime()
    {
        var old = FakeRuntime("2026.10.26", "echo ERROR: Unsupported URL: https://www.youtube.com/ 1>&2\r\nexit /b 1");
        var newer = FakeRuntime("2026.12.06", $"echo {PublicJson}");
        var provider = new FakeProvider(old) { Newer = newer };

        var metadata = await Extractor(provider).MetadataAsync(source, null, TestContext.Current.CancellationToken);

        Assert.Equal("Public video", metadata.Source.Title);
        Assert.Equal(1, provider.UpdateCalls);
    }

    [Fact]
    public async Task Extractor_outdated_without_a_newer_runtime_stays_outdated()
    {
        var provider = new FakeProvider(FakeRuntime("2026.10.26", "echo ERROR: Unsupported URL: x 1>&2\r\nexit /b 1"));

        var error = await Assert.ThrowsAsync<RemoteMediaException>(() => Extractor(provider).MetadataAsync(source, null, TestContext.Current.CancellationToken));

        Assert.Equal(RemoteMediaFailure.ExtractorOutdated, error.Failure);
        Assert.Equal(1, provider.UpdateCalls);
    }

    [Fact]
    public async Task Caption_is_read_from_the_vtt_and_its_folder_is_deleted()
    {
        var provider = new FakeProvider(FakeRuntime("2026.10.26", """
            :loop
            if "%~1"=="" goto done
            if "%~1"=="--output" set "OUT=%~2"
            shift
            goto loop
            :done
            for %%F in ("%OUT%") do set "DIR=%%~dpF"
            (echo WEBVTT& echo.& echo 00:00:00.000 --^> 00:00:01.000& echo Hello world) > "%DIR%caption.en.vtt"
            """));
        var extractor = Extractor(provider);
        var metadata = RemoteMediaMetadataDecoder.DecodeYtDlpJson(System.Text.Encoding.UTF8.GetBytes(PublicJson), source);

        var caption = await extractor.RetrieveCaptionAsync(source, metadata, null, TestContext.Current.CancellationToken);

        Assert.Equal("Hello world", caption?.Text);
        Assert.Equal("en", caption?.LanguageCode);
        Assert.Equal(Diduny.Win.Core.Library.TranscriptArtifact.ArtifactProvenance.YoutubeAuthored, caption?.Provenance);
        Assert.Empty(Directory.GetDirectories(Path.Combine(root, "temp"), "youtube-caption-*"));
    }

    [Fact]
    public async Task Download_reports_progress_and_finds_the_audio_file()
    {
        var provider = new FakeProvider(FakeRuntime("2026.10.26", """
            :loop
            if "%~1"=="" goto done
            if "%~1"=="--output" set "OUT=%~2"
            shift
            goto loop
            :done
            for %%F in ("%OUT%") do set "DIR=%%~dpF"
            echo diduny-progress:500:1000:NA
            echo diduny-progress:1000:1000:NA
            echo audio> "%DIR%source.m4a"
            echo partial> "%DIR%source.m4a.part"
            """));
        var metadata = RemoteMediaMetadataDecoder.DecodeYtDlpJson(System.Text.Encoding.UTF8.GetBytes(PublicJson), source);
        var updates = new List<RemoteDownloadProgress>();

        var audio = await Extractor(provider).DownloadAudioAsync(source, metadata, null, new SyncProgress(updates.Add), TestContext.Current.CancellationToken);

        Assert.Equal("source.m4a", Path.GetFileName(audio.FilePath));
        Assert.StartsWith("youtube-audio-", Path.GetFileName(audio.TemporaryDirectory), StringComparison.Ordinal);
        Assert.Equal([new RemoteDownloadProgress(500, 1000), new RemoteDownloadProgress(1000, 1000)], updates);
        Directory.Delete(audio.TemporaryDirectory, recursive: true);
    }

    [Fact]
    public async Task Download_needs_free_space_above_the_estimate_and_100_mb()
    {
        var provider = new FakeProvider(FakeRuntime("2026.10.26", "exit /b 0"));
        var metadata = RemoteMediaMetadataDecoder.DecodeYtDlpJson(System.Text.Encoding.UTF8.GetBytes(PublicJson), source);
        var extractor = new BundledRemoteMediaExtractor(provider, Path.Combine(root, "temp")) { FreeBytes = _ => 100L * 1024 * 1024 };

        var error = await Assert.ThrowsAsync<RemoteMediaException>(() => extractor.DownloadAudioAsync(source, metadata, null, new SyncProgress(_ => { }), TestContext.Current.CancellationToken));

        Assert.Equal(RemoteMediaFailure.InsufficientDiskSpace, error.Failure);
        Assert.Equal(0, provider.EnsureCalls);
    }

    [Fact]
    public async Task Missing_runtime_files_are_runtime_unavailable()
    {
        var runtime = FakeRuntime("2026.10.26", "exit /b 0");
        File.Delete(runtime.QuickJs);

        var error = await Assert.ThrowsAsync<RemoteMediaException>(() => Extractor(new FakeProvider(runtime)).MetadataAsync(source, null, TestContext.Current.CancellationToken));

        Assert.Equal(RemoteMediaFailure.RuntimeUnavailable, error.Failure);
    }

    private sealed class SyncProgress(Action<RemoteDownloadProgress> report) : IProgress<RemoteDownloadProgress>
    {
        public void Report(RemoteDownloadProgress value) => report(value);
    }

    private sealed class FakeProvider(RemoteMediaRuntimePaths current) : IRemoteMediaRuntimeProvider
    {
        public RemoteMediaRuntimePaths? Newer { get; init; }

        public int UpdateCalls { get; private set; }

        public int EnsureCalls { get; private set; }

        public Task<RemoteMediaRuntimePaths> EnsureAsync(CancellationToken cancellationToken)
        {
            EnsureCalls++;
            return Task.FromResult(current);
        }

        public Task<RemoteMediaRuntimePaths?> UpdateAfterExtractorOutdatedAsync(RemoteMediaRuntimePaths current, CancellationToken cancellationToken)
        {
            UpdateCalls++;
            return Task.FromResult(Newer);
        }
    }
}
