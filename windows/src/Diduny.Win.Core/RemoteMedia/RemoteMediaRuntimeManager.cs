using System.IO.Compression;
using System.Security.Cryptography;
using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.RemoteMedia;

/// <summary>The files of an installed runtime.</summary>
public sealed record RemoteMediaRuntimePaths(string Directory, string YtDlp, string QuickJs, string LicensesDirectory, string YtDlpVersion, string QuickJsVersion);

/// <summary>The smoke check of a new runtime: <c>yt-dlp --version</c> and <c>qjs -e "print(6*7)"</c> = 42 (Native runs them in the sandbox).</summary>
public interface IRemoteMediaRuntimeSmokeCheck
{
    Task<bool> CheckAsync(RemoteMediaRuntimePaths runtime, CancellationToken cancellationToken);
}

/// <summary>The runtime as the extractor sees it (<see cref="RemoteMediaRuntimeManager"/>; tests use a fake).</summary>
public interface IRemoteMediaRuntimeProvider
{
    Task<RemoteMediaRuntimePaths> EnsureAsync(CancellationToken cancellationToken);

    Task<RemoteMediaRuntimePaths?> UpdateAfterExtractorOutdatedAsync(RemoteMediaRuntimePaths current, CancellationToken cancellationToken);
}

/// <summary>The setting <c>remoteMediaRuntimeCheckedAt</c> (spec 14 section 15.1): the last manifest read. S1 stores it in settings.</summary>
public interface IRemoteMediaRuntimeSettings
{
    DateTimeOffset? RuntimeCheckedAt { get; set; }
}

/// <summary>
/// The yt-dlp runtime on Windows (spec 14 section 7.3, Q92-Q95, Q104): downloaded on the first YouTube use from the
/// official releases into <c>%LOCALAPPDATA%\Diduny\tools\remote-media\&lt;ytdlp&gt;-qjs-&lt;qjs&gt;\</c>, shared by all
/// channels. Each file goes to <c>.partial</c> hashed with SHA-256 while written, is checked against the manifest and
/// only then moved; the yt-dlp zip is unpacked into a staging folder that is renamed into place. The manifest is read
/// at most once in 24 hours (and at once after <c>ExtractorOutdated</c>); the last good copy is kept as
/// <c>manifest.json</c>; a manifest lower than the compiled-in pin is ignored. Older runtime folders are deleted after a
/// new one passes its smoke check. Logs versions, byte counts and status codes only.
/// </summary>
public sealed class RemoteMediaRuntimeManager(
    HttpClient http,
    IRemoteMediaRuntimeSmokeCheck smokeCheck,
    IRemoteMediaRuntimeSettings settings,
    string? rootDirectory = null,
    bool? arm64 = null,
    RemoteMediaRuntimeManifest? pin = null,
    Uri? manifestUrl = null,
    TimeProvider? time = null) : IRemoteMediaRuntimeProvider
{
    public static readonly TimeSpan ManifestReadInterval = TimeSpan.FromHours(24);

    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly RemoteMediaRuntimeManifest pinned = pin ?? RemoteMediaRuntimeManifest.Pin;
    private readonly Uri manifestAddress = manifestUrl ?? RemoteMediaRuntimeManifest.DefaultUrl;
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly bool isArm64 = arm64 ?? System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64;

    /// <summary><c>%LOCALAPPDATA%\Diduny\tools\remote-media</c> (Q104).</summary>
    public static string DefaultRootDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Diduny", "tools", "remote-media");

    public string RootDirectory { get; } = rootDirectory ?? DefaultRootDirectory;

    private string CachedManifestPath => Path.Combine(RootDirectory, "manifest.json");

    /// <summary>The manifest the next install uses: the cached read when higher than the pin, else the pin.</summary>
    public RemoteMediaRuntimeManifest CurrentManifest => RemoteMediaRuntimeManifest.Effective(ReadCachedManifest(), pinned);

    /// <summary>The installed runtime of <see cref="CurrentManifest"/>, or null (then the first use downloads it).</summary>
    public RemoteMediaRuntimePaths? Installed => PathsIfComplete(CurrentManifest);

    /// <summary>Bytes of the first download (the first-use note, spec 14 section 7.3).</summary>
    public long DownloadBytes
    {
        get
        {
            var manifest = CurrentManifest;
            return (manifest.YtDlp.For(isArm64).Size ?? 0) + (manifest.QuickJs.For(isArm64).Size ?? 0);
        }
    }

    /// <summary>
    /// The runtime for a batch start with YouTube work: reads the manifest when the last read is older than 24 hours,
    /// installs the effective runtime when it is missing. Throws <see cref="RemoteMediaException"/>
    /// (<c>RuntimeUnavailable</c>) when no runtime is installed and the download failed.
    /// </summary>
    public async Task<RemoteMediaRuntimePaths> EnsureAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var checkedAt = settings.RuntimeCheckedAt;
            if (checkedAt is null || clock.GetUtcNow() - checkedAt.Value >= ManifestReadInterval)
            {
                await ReadManifestAsync(cancellationToken).ConfigureAwait(false);
            }

            try
            {
                return await InstallAsync(CurrentManifest, cancellationToken).ConfigureAwait(false);
            }
            catch (RemoteMediaException) when (NewestInstalled() is { } older)
            {
                // The new runtime failed (download, hash or smoke check): the installed one stays in use.
                Log.App.Info($"remote media runtime keeps the installed ytdlp={Log.Public(older.YtDlpVersion)}");
                return older;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The highest complete runtime folder (<c>&lt;ytdlp&gt;-qjs-&lt;qjs&gt;</c>), or null.</summary>
    public RemoteMediaRuntimePaths? NewestInstalled()
    {
        if (!Directory.Exists(RootDirectory))
        {
            return null;
        }

        RemoteMediaRuntimePaths? best = null;
        foreach (var directory in Directory.GetDirectories(RootDirectory))
        {
            var name = Path.GetFileName(directory);
            var separator = name.IndexOf("-qjs-", StringComparison.Ordinal);
            if (separator <= 0 || name.StartsWith('.'))
            {
                continue;
            }

            var paths = new RemoteMediaRuntimePaths(
                directory,
                Path.Combine(directory, "yt-dlp", "yt-dlp.exe"),
                Path.Combine(directory, "qjs.exe"),
                Path.Combine(directory, "licenses"),
                name[..separator],
                name[(separator + 5)..]);
            if (!File.Exists(paths.YtDlp) || !File.Exists(paths.QuickJs))
            {
                continue;
            }

            if (best is null
                || RemoteMediaRuntimeManifest.CompareVersions(paths.YtDlpVersion, best.YtDlpVersion) is var c && (c > 0
                || (c == 0 && RemoteMediaRuntimeManifest.CompareVersions(paths.QuickJsVersion, best.QuickJsVersion) > 0)))
            {
                best = paths;
            }
        }

        return best;
    }

    /// <summary>
    /// After <c>ExtractorOutdated</c>: reads the manifest at once; returns the newer runtime when one was installed, or
    /// null when nothing newer exists (the item then shows the "needs a Diduny update" message).
    /// </summary>
    public async Task<RemoteMediaRuntimePaths?> UpdateAfterExtractorOutdatedAsync(RemoteMediaRuntimePaths current, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ReadManifestAsync(cancellationToken).ConfigureAwait(false);
            var manifest = CurrentManifest;
            if (RemoteMediaRuntimeManifest.CompareVersions(manifest.YtDlp.Version, current.YtDlpVersion) <= 0
                && RemoteMediaRuntimeManifest.CompareVersions(manifest.QuickJs.Version, current.QuickJsVersion) <= 0)
            {
                Log.App.Info($"remote media runtime has no newer version");
                return null;
            }

            return await InstallAsync(manifest, cancellationToken).ConfigureAwait(false);
        }
        catch (RemoteMediaException)
        {
            return null;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task ReadManifestAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(manifestAddress, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                Log.App.Warning($"remote media manifest status={(int)response.StatusCode}");
                return;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var manifest = RemoteMediaRuntimeManifest.Parse(bytes);
            if (manifest is null)
            {
                Log.App.Warning($"remote media manifest is not valid");
                return;
            }

            settings.RuntimeCheckedAt = clock.GetUtcNow();
            if (manifest.CompareVersion(pinned) <= 0)
            {
                Log.App.Info($"remote media manifest not newer than the pin ytdlp={Log.Public(manifest.YtDlp.Version)}");
                return;
            }

            Directory.CreateDirectory(RootDirectory);
            var temporary = CachedManifestPath + ".partial";
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, CachedManifestPath, overwrite: true);
            Log.App.Info($"remote media manifest read ytdlp={Log.Public(manifest.YtDlp.Version)} qjs={Log.Public(manifest.QuickJs.Version)}");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // The pin or the cached manifest stays in use.
            Log.App.Warning($"remote media manifest not read {Log.Error(ex)}");
        }
    }

    private RemoteMediaRuntimeManifest? ReadCachedManifest()
    {
        try
        {
            return File.Exists(CachedManifestPath) ? RemoteMediaRuntimeManifest.Parse(File.ReadAllBytes(CachedManifestPath)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private RemoteMediaRuntimePaths Paths(RemoteMediaRuntimeManifest manifest)
    {
        var directory = Path.Combine(RootDirectory, manifest.FolderName);
        return new RemoteMediaRuntimePaths(
            directory,
            Path.Combine(directory, "yt-dlp", "yt-dlp.exe"),
            Path.Combine(directory, "qjs.exe"),
            Path.Combine(directory, "licenses"),
            manifest.YtDlp.Version,
            manifest.QuickJs.Version);
    }

    private RemoteMediaRuntimePaths? PathsIfComplete(RemoteMediaRuntimeManifest manifest)
    {
        var paths = Paths(manifest);
        return File.Exists(paths.YtDlp) && File.Exists(paths.QuickJs) ? paths : null;
    }

    private async Task<RemoteMediaRuntimePaths> InstallAsync(RemoteMediaRuntimeManifest manifest, CancellationToken cancellationToken)
    {
        if (PathsIfComplete(manifest) is { } installed)
        {
            return installed;
        }

        var paths = Paths(manifest);
        var staging = Path.Combine(RootDirectory, ".staging-" + Guid.NewGuid().ToString("N"));
        var started = clock.GetTimestamp();
        try
        {
            Directory.CreateDirectory(staging);
            var zip = Path.Combine(staging, "yt-dlp.zip");
            await DownloadAsync(manifest.YtDlp.For(isArm64).Url, manifest.YtDlp.For(isArm64).Sha256, zip, cancellationToken).ConfigureAwait(false);
            ExtractYtDlp(zip, Path.Combine(staging, "yt-dlp"));
            File.Delete(zip);
            await DownloadAsync(manifest.QuickJs.For(isArm64).Url, manifest.QuickJs.For(isArm64).Sha256, Path.Combine(staging, "qjs.exe"), cancellationToken).ConfigureAwait(false);
            var licenses = Path.Combine(staging, "licenses");
            Directory.CreateDirectory(licenses);
            foreach (var license in manifest.YtDlp.Licenses.Concat(manifest.QuickJs.Licenses))
            {
                await DownloadAsync(license.Url, license.Sha256, Path.Combine(licenses, license.Name), cancellationToken).ConfigureAwait(false);
            }

            if (Directory.Exists(paths.Directory))
            {
                Directory.Delete(paths.Directory, recursive: true); // a half folder from an older app
            }

            Directory.Move(staging, paths.Directory);
        }
        catch (Exception ex)
        {
            TryDeleteDirectory(staging);
            if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            Log.App.Warning($"remote media runtime not installed ytdlp={Log.Public(manifest.YtDlp.Version)} {Log.Error(ex)}");
            throw new RemoteMediaException(RemoteMediaFailure.RuntimeUnavailable);
        }

        if (!await smokeCheck.CheckAsync(paths, cancellationToken).ConfigureAwait(false))
        {
            Log.App.Warning($"remote media runtime failed its smoke check ytdlp={Log.Public(manifest.YtDlp.Version)}");
            TryDeleteDirectory(paths.Directory);
            throw new RemoteMediaException(RemoteMediaFailure.RuntimeUnavailable);
        }

        DeleteOtherRuntimes(paths.Directory);
        Log.App.Info($"remote media runtime installed ytdlp={Log.Public(manifest.YtDlp.Version)} qjs={Log.Public(manifest.QuickJs.Version)} ms={(long)clock.GetElapsedTime(started).TotalMilliseconds}");
        return paths;
    }

    private async Task DownloadAsync(string url, string sha256, string destination, CancellationToken cancellationToken)
    {
        var partial = destination + ".partial";
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                Log.App.Warning($"remote media download status={(int)response.StatusCode}");
                throw new HttpRequestException(null, null, response.StatusCode);
            }

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long bytes = 0;
            var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (source.ConfigureAwait(false))
            {
                var target = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
                await using (target.ConfigureAwait(false))
                {
                    var buffer = new byte[1 << 16];
                    int read;
                    while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        hash.AppendData(buffer, 0, read);
                        await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        bytes += read;
                    }
                }
            }

            if (!string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), sha256, StringComparison.Ordinal))
            {
                Log.App.Warning($"remote media download hash mismatch bytes={bytes}");
                throw new InvalidDataException("SHA-256 mismatch.");
            }

            File.Move(partial, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(partial))
            {
                File.Delete(partial);
            }
        }
    }

    // The one-folder zip: yt-dlp.exe and _internal\ at the top or in one folder. Entries that leave the folder are refused by ExtractToDirectory.
    private static void ExtractYtDlp(string zip, string destination)
    {
        ZipFile.ExtractToDirectory(zip, destination);
        if (File.Exists(Path.Combine(destination, "yt-dlp.exe")))
        {
            return;
        }

        var nested = Directory.GetDirectories(destination).SingleOrDefault(d => File.Exists(Path.Combine(d, "yt-dlp.exe")))
            ?? throw new InvalidDataException("No yt-dlp.exe in the archive.");
        foreach (var entry in Directory.GetFileSystemEntries(nested))
        {
            var target = Path.Combine(destination, Path.GetFileName(entry));
            if (Directory.Exists(entry))
            {
                Directory.Move(entry, target);
            }
            else
            {
                File.Move(entry, target);
            }
        }

        Directory.Delete(nested);
    }

    private void DeleteOtherRuntimes(string keep)
    {
        foreach (var directory in Directory.GetDirectories(RootDirectory))
        {
            if (!string.Equals(Path.GetFullPath(directory), Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteDirectory(directory);
            }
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
            Log.App.Warning($"remote media folder stays {Log.Error(ex)}");
        }
    }
}
