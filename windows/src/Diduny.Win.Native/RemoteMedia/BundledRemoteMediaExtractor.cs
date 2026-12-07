using System.Text;
using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.RemoteMedia;

namespace Diduny.Win.Native.RemoteMedia;

// Port of: BundledRemoteMediaExtractor (Diduny/Core/Services/RemoteMediaService.swift)
/// <summary>
/// yt-dlp behind the Windows sandbox (spec 14 sections 7.3, 7.5, 7.7). The runtime comes from
/// <see cref="IRemoteMediaRuntimeProvider"/> (downloaded on first use). Work folders in <c>%TEMP%\Diduny</c>:
/// <c>extractor-&lt;uuid&gt;</c> (deleted after each run), <c>youtube-caption-&lt;uuid&gt;</c> (deleted after the
/// caption is read) and <c>youtube-audio-&lt;uuid&gt;</c> (the caller deletes it). A cookie database failure runs once
/// more without the browser (public access); <c>ExtractorOutdated</c> reads the runtime manifest at once and retries
/// once with a newer runtime. Never logs stdout, stderr, titles, URLs or ids: exit codes and failure classes only.
/// </summary>
public sealed class BundledRemoteMediaExtractor(IRemoteMediaRuntimeProvider runtime, string? temporaryDirectory = null) : IRemoteMediaExtractor
{
    private const long MinimumFreeBytes = 100L * 1024 * 1024;
    private readonly string temporaryRoot = temporaryDirectory ?? ImportedMediaRules.DefaultTemporaryDirectory;

    /// <summary>Tests: free bytes of the temp volume.</summary>
    internal Func<string, long?> FreeBytes { get; init; } = DefaultFreeBytes;

    internal SandboxedProcess Sandbox { get; init; } = new();

    public Task<RemoteMediaMetadata> MetadataAsync(YouTubeRemoteMediaSource source, BrowserSession? session, CancellationToken cancellationToken) =>
        WithRuntimeAsync(
            async paths =>
            {
                var result = await RunAsync(paths, YtDlpArguments.Metadata(source, session, paths.QuickJs), null, true, cancellationToken).ConfigureAwait(false);
                return RemoteMediaMetadataDecoder.DecodeYtDlpJson(result.StandardOutput, source);
            },
            cancellationToken);

    public async Task<TranscriptArtifact?> RetrieveCaptionAsync(YouTubeRemoteMediaSource source, RemoteMediaMetadata metadata, BrowserSession? session, CancellationToken cancellationToken)
    {
        if (metadata.PreferredCaption is not { } track)
        {
            return null;
        }

        return await WithRuntimeAsync(
            async paths =>
            {
                var directory = NewDirectory("youtube-caption-");
                try
                {
                    var template = Path.Combine(directory, "caption.%(ext)s");
                    await RunAsync(paths, YtDlpArguments.Caption(source, track, session, paths.QuickJs, template), null, true, cancellationToken).ConfigureAwait(false);
                    var caption = Directory.GetFiles(directory).FirstOrDefault(f => Path.GetExtension(f).Equals(".vtt", StringComparison.OrdinalIgnoreCase));
                    if (caption is null)
                    {
                        return null;
                    }

                    var text = WebVttTranscriptParser.Parse(await File.ReadAllTextAsync(caption, Encoding.UTF8, cancellationToken).ConfigureAwait(false));
                    return text.Length == 0
                        ? null
                        : new TranscriptArtifact
                        {
                            Text = text,
                            LanguageCode = track.LanguageCode,
                            Provenance = track.Kind == RemoteCaptionKind.Authored
                                ? TranscriptArtifact.ArtifactProvenance.YoutubeAuthored
                                : TranscriptArtifact.ArtifactProvenance.YoutubeAutomatic,
                        };
                }
                finally
                {
                    TryDeleteDirectory(directory);
                }
            },
            cancellationToken).ConfigureAwait(false);
    }

    public Task<RemoteDownloadedAudio> DownloadAudioAsync(YouTubeRemoteMediaSource source, RemoteMediaMetadata metadata, BrowserSession? session, IProgress<RemoteDownloadProgress> progress, CancellationToken cancellationToken)
    {
        EnsureDiskSpace(metadata.EstimatedAudioBytes);
        return WithRuntimeAsync(
            async paths =>
            {
                var directory = NewDirectory("youtube-audio-");
                try
                {
                    var template = Path.Combine(directory, "source.%(ext)s");
                    await RunAsync(
                        paths,
                        YtDlpArguments.Download(source, session, paths.QuickJs, metadata.AudioFormatId, template),
                        line =>
                        {
                            foreach (var update in YtDlpArguments.ParseProgress(line))
                            {
                                progress.Report(update);
                            }
                        },
                        true,
                        cancellationToken).ConfigureAwait(false);
                    var audio = Directory.GetFiles(directory).FirstOrDefault(f => YtDlpArguments.IsAudioOutput(Path.GetFileName(f)))
                        ?? throw new RemoteMediaException(RemoteMediaFailure.AcquisitionFailed);
                    return new RemoteDownloadedAudio(audio, directory);
                }
                catch
                {
                    TryDeleteDirectory(directory);
                    throw;
                }
            },
            cancellationToken);
    }

    private async Task<T> WithRuntimeAsync<T>(Func<RemoteMediaRuntimePaths, Task<T>> operation, CancellationToken cancellationToken)
    {
        var paths = await runtime.EnsureAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await operation(paths).ConfigureAwait(false);
        }
        catch (RemoteMediaException ex) when (ex.Failure == RemoteMediaFailure.ExtractorOutdated)
        {
            // Spec 14 section 7.3: read the manifest at once and retry this call once with the newer runtime.
            var newer = await runtime.UpdateAfterExtractorOutdatedAsync(paths, cancellationToken).ConfigureAwait(false);
            if (newer is null)
            {
                throw;
            }

            Log.App.Info($"remote media retries with the updated runtime");
            return await operation(newer).ConfigureAwait(false);
        }
    }

    private async Task<SandboxResult> RunAsync(RemoteMediaRuntimePaths paths, IReadOnlyList<string> arguments, Action<string>? onLine, bool allowsPublicFallback, CancellationToken cancellationToken)
    {
        if (!File.Exists(paths.YtDlp) || !File.Exists(paths.QuickJs))
        {
            throw new RemoteMediaException(RemoteMediaFailure.RuntimeUnavailable);
        }

        var work = Path.Combine(temporaryRoot, "extractor-" + Guid.NewGuid().ToString("D"));
        SandboxResult result;
        try
        {
            result = await Sandbox.RunAsync(paths.YtDlp, arguments, work, onLine, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteDirectory(work);
        }

        if (result.ExitCode == 0)
        {
            return result;
        }

        if (allowsPublicFallback
            && YtDlpFailureClassifier.IsBrowserCookieDatabaseFailure(result.StandardError)
            && YtDlpArguments.RemovingBrowserSession(arguments) is { } publicArguments)
        {
            Log.App.Warning($"Selected browser session cookies are unavailable; retrying public YouTube access");
            try
            {
                return await RunAsync(paths, publicArguments, onLine, false, cancellationToken).ConfigureAwait(false);
            }
            catch (RemoteMediaException fallback) when (fallback.RequiresBrowserRecovery)
            {
                throw new RemoteMediaException(RemoteMediaFailure.BrowserCookiesUnavailable);
            }
        }

        var failure = YtDlpFailureClassifier.Classify(result.StandardError);
        Log.App.Error($"Remote media extractor failed with status {result.ExitCode}, category {failure}");
        throw new RemoteMediaException(failure);
    }

    private void EnsureDiskSpace(long? estimatedBytes)
    {
        Directory.CreateDirectory(temporaryRoot);
        if (FreeBytes(temporaryRoot) is not { } available)
        {
            return;
        }

        if (available <= Math.Max(estimatedBytes ?? 0, MinimumFreeBytes))
        {
            throw new RemoteMediaException(RemoteMediaFailure.InsufficientDiskSpace);
        }
    }

    private string NewDirectory(string prefix)
    {
        var directory = Path.Combine(temporaryRoot, prefix + Guid.NewGuid().ToString("D"));
        Directory.CreateDirectory(directory);
        SandboxedProcess.SetLowIntegrityLabel(directory); // yt-dlp runs at low integrity and writes here
        return directory;
    }

    private static long? DefaultFreeBytes(string path)
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.App.Warning($"remote media temp folder stays {Log.Error(ex)}");
        }
    }
}
