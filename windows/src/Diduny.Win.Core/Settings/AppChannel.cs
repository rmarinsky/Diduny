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

    public static AppPaths ForChannel(AppChannel channel) => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        channel.DataFolderName()));
}
