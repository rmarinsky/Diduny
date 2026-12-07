using Diduny.Win.Core.Batches;
using Diduny.Win.Core.RemoteMedia;
using Diduny.Win.Native.Media;
using Diduny.Win.Native.RemoteMedia;

namespace Diduny.Win.Native.Tests.RemoteMedia;

// Port of: YouTubeRemoteMediaE2ETests.test_examplePublicURLsRetrieveAudioWithSelectedChromeProfile
// (DidunyTests/FileTranscriptionBatchServiceTests.swift). Manual only (spec 14 section 19.3): set DIDUNY_YOUTUBE_E2E=1
// and DIDUNY_YOUTUBE_E2E_URLS (whitespace-separated public video URLs). It downloads the real runtime into
// %LOCALAPPDATA%\Diduny\tools\remote-media (SHA-256 checked), reads metadata of each URL with "No browser", fetches the
// caption (when the original-language rule picks one) and audio of the first one of 10 minutes or less, decodes that audio to a temp WAV (never played) and deletes
// all downloaded media. It prints only counts, durations and statuses, never titles or URLs.
public sealed class YouTubeRemoteMediaE2ETests
{
    private sealed class MemorySettings : IRemoteMediaRuntimeSettings
    {
        public DateTimeOffset? RuntimeCheckedAt { get; set; }
    }

    [Fact]
    public async Task Example_public_urls_retrieve_metadata_caption_and_audio_with_no_browser()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("DIDUNY_YOUTUBE_E2E") == "1", "Set DIDUNY_YOUTUBE_E2E=1 to run live YouTube acquisition");
        var urls = (Environment.GetEnvironmentVariable("DIDUNY_YOUTUBE_E2E_URLS") ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        Assert.InRange(urls.Length, 1, 3);
        var output = TestContext.Current.TestOutputHelper!;
        var cancel = TestContext.Current.CancellationToken;

        using var http = new HttpClient();
        var manager = new RemoteMediaRuntimeManager(http, new SandboxedRuntimeSmokeCheck(), new MemorySettings());
        var started = DateTime.UtcNow;
        var runtime = await manager.EnsureAsync(cancel);
        output.WriteLine($"runtime ytdlp={runtime.YtDlpVersion} qjs={runtime.QuickJsVersion} seconds={(DateTime.UtcNow - started).TotalSeconds:F1}");

        var extractor = new BundledRemoteMediaExtractor(manager);
        var done = false;
        for (var i = 0; i < urls.Length; i++)
        {
            var source = YouTubeUrls.Normalize(urls[i]);
            var metadata = await extractor.MetadataAsync(source, null, cancel);
            output.WriteLine($"video {i + 1}: duration={metadata.DurationSeconds:F0}s caption={metadata.PreferredCaption?.Kind.ToString() ?? "none"} estimate={metadata.EstimatedAudioBytes}");
            if (done || metadata.DurationSeconds > 600)
            {
                continue;
            }

            var caption = await extractor.RetrieveCaptionAsync(source, metadata, null, cancel);
            output.WriteLine($"video {i + 1}: caption chars={caption?.Text.Length ?? 0}");
            var progressUpdates = 0;
            var audio = await extractor.DownloadAudioAsync(source, metadata, null, new Progress<RemoteDownloadProgress>(_ => progressUpdates++), cancel);
            try
            {
                output.WriteLine($"video {i + 1}: audio bytes={new FileInfo(audio.FilePath).Length} progress updates={progressUpdates}");
                var prepared = await new ImportedMediaDecoder().PrepareAsync(audio.FilePath, cancel);
                output.WriteLine($"video {i + 1}: prepared wav duration={prepared.DurationSeconds:F1}s (metadata {metadata.DurationSeconds:F0}s)");
                Assert.InRange(prepared.DurationSeconds, metadata.DurationSeconds - 2, metadata.DurationSeconds + 2);
                File.Delete(prepared.WavPath);
            }
            finally
            {
                Directory.Delete(audio.TemporaryDirectory, recursive: true);
            }

            done = true;
        }

        Assert.True(done, "one URL was short enough to download");
    }
}
