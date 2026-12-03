namespace Diduny.Win.Core.Settings;

/// <summary>Build channel (spec 07 section 1, spec 08 section 1.2). The Mac has DEV, TEST and release builds.</summary>
public enum AppChannel
{
    Dev,
    Test,
    Release,
}

public static class AppChannelExtensions
{
    /// <summary>The <c>X-App-Channel</c> value: dev, test or release.</summary>
    public static string HeaderValue(this AppChannel channel) => channel switch
    {
        AppChannel.Dev => "dev",
        AppChannel.Test => "test",
        _ => "release",
    };

    /// <summary>The data folder name under %LOCALAPPDATA% (spec 08 section 1.2).</summary>
    public static string DataFolderName(this AppChannel channel) => channel switch
    {
        AppChannel.Dev => "Diduny DEV",
        AppChannel.Test => "Diduny TEST",
        _ => "Diduny",
    };

    /// <summary>Default proxy base URL (spec 07 section 1).</summary>
    public static Uri DefaultProxyBaseUrl(this AppChannel channel) => channel == AppChannel.Dev
        ? new Uri("http://localhost:3000")
        : new Uri("https://diduny-ears-proxy.fly.dev");

    /// <summary>Only dev and test builds accept a proxy URL override (spec 07 section 1).</summary>
    public static bool AllowsEndpointOverride(this AppChannel channel) => channel != AppChannel.Release;
}

/// <summary>Where the library, settings and logs live. Never inside the Velopack install folder (spec 08 section 1.2).</summary>
public sealed class AppPaths(string root)
{
    public string Root { get; } = root;

    public string SettingsFile => Path.Combine(Root, "settings.json");

    public string LogsDirectory => Path.Combine(Root, "Logs");

    // Library files (spec 08 section 2).
    public string RecordingsDirectory => Path.Combine(Root, "Recordings");

    public string InProgressRecordingsDirectory => Path.Combine(Root, "InProgressRecordings");

    public string RecoveryAudioDirectory => Path.Combine(Root, "RecoveryAudio");

    public string RecordingsMetadataFile => Path.Combine(Root, "recordings_metadata.json");

    public string UsageStatsArchiveFile => Path.Combine(Root, "usage_stats_archive.json");

    public string DeleteRecoveryJournalFile => Path.Combine(Root, "recordings_delete_recovery.json");

    public string DeleteCleanupJournalFile => Path.Combine(Root, "recordings_delete_cleanup.json");

    public string DeleteCommitJournalFile => Path.Combine(Root, "recordings_delete_commit.json");

    public string ProcessingQueueFile => Path.Combine(Root, "processing_queue.json");

    public string RecoveryStateFile => Path.Combine(Root, "recovery_state.json");

    public static AppPaths ForChannel(AppChannel channel) => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        channel.DataFolderName()));
}
