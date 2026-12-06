using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Settings;
using Velopack;
using Velopack.Sources;

namespace Diduny.Win.Services;

public enum UpdateCheckResult
{
    /// <summary>A dev run from the build folder: Velopack is not installed.</summary>
    NotInstalled,
    UpToDate,
    Ready,
    Failed,
}

/// <summary>
/// Velopack updates from GitHub Releases (DECISIONS 2). Dev and test builds may point at a local folder or URL with
/// DIDUNY_UPDATE_URL (used by the P0 update check); release builds always use GitHub.
/// </summary>
public sealed class UpdateService
{
    public const string RepositoryUrl = "https://github.com/rmarinsky/Diduny";

    private readonly UpdateManager manager;
    private UpdateInfo? pending;

    public UpdateService(AppChannel channel)
    {
        var overrideUrl = channel.AllowsEndpointOverride() ? Environment.GetEnvironmentVariable("DIDUNY_UPDATE_URL") : null;
        IUpdateSource source = string.IsNullOrEmpty(overrideUrl)
            ? new GithubSource(RepositoryUrl, accessToken: null, prerelease: false)
            : new SimpleWebSource(overrideUrl);
        if (!string.IsNullOrEmpty(overrideUrl) && Directory.Exists(overrideUrl))
        {
            source = new SimpleFileSource(new DirectoryInfo(overrideUrl));
        }

        manager = new UpdateManager(source);
    }

    /// <summary>The newest version the last check found (About "Latest"); null before a check or after a failure.</summary>
    public string? LatestVersion { get; private set; }

    public async Task<UpdateCheckResult> CheckAndDownloadAsync()
    {
        LatestVersion = null;
        if (!manager.IsInstalled)
        {
            Log.Update.Info($"update check skipped: not installed");
            return UpdateCheckResult.NotInstalled;
        }

        try
        {
            pending = await manager.CheckForUpdatesAsync();
            if (pending is null)
            {
                LatestVersion = manager.CurrentVersion?.ToString();
                Log.Update.Info($"up to date version={Log.Public(manager.CurrentVersion)}");
                return UpdateCheckResult.UpToDate;
            }

            LatestVersion = pending.TargetFullRelease.Version.ToString();
            Log.Update.Info($"downloading version={Log.Public(pending.TargetFullRelease.Version)}");
            await manager.DownloadUpdatesAsync(pending);
            return UpdateCheckResult.Ready;
        }
        catch (Exception ex)
        {
            Log.Update.Error($"update check failed {Log.Error(ex)}");
            return UpdateCheckResult.Failed;
        }
    }

    public void ApplyAndRestart()
    {
        if (pending is not null)
        {
            manager.ApplyUpdatesAndRestart(pending.TargetFullRelease);
        }
    }
}
