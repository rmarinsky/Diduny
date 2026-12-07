using Diduny.Win.Core.Batches;

namespace Diduny.Win.Core.RemoteMedia;

/// <summary>Resource keys of the YouTube texts (spec 14 sections 7.1, 7.3, 7.4, 7.7). EN and UK live in the .resw files.</summary>
public static class RemoteMessageKeys
{
    public const string UrlMalformed = "Remote_UrlMalformed";
    public const string UrlUnsupportedProvider = "Remote_UrlUnsupportedProvider";
    public const string UrlPlaylist = "Remote_UrlPlaylist";
    public const string UrlMissingVideoId = "Remote_UrlMissingVideoId";

    /// <summary>"Diduny downloads the YouTube tools (about {0}) the first time." {0} = size text.</summary>
    public const string RuntimeFirstUse = "Remote_RuntimeFirstUse";

    /// <summary>"No browser (public videos only)" (Q96).</summary>
    public const string NoBrowser = "Remote_NoBrowser";

    /// <summary>"{0} — {1}": browser name, profile name.</summary>
    public const string BrowserSessionName = "Remote_BrowserSessionName";
    public const string BrowserUnavailable = "Remote_BrowserUnavailable";
    public const string CloseFirefoxFirst = "Remote_CloseFirefoxFirst";

    // Port of: BrowserKind.displayName
    public static string BrowserName(BrowserKind browser) => "Remote_Browser" + browser;

    // Port of: RemoteMediaExtractorError.errorDescription
    public static string Failure(RemoteMediaFailure failure) => failure switch
    {
        RemoteMediaFailure.SourceIdentityMismatch => "Remote_MalformedMetadata",
        _ => "Remote_" + failure,
    };
}
