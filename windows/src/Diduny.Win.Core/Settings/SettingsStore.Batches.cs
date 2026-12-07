namespace Diduny.Win.Core.Settings;

// Port of: SettingsStorage.remoteMediaRightsAcknowledged, selectedBrowserSessionID, selectedChromeProfileID
// (Diduny/Core/Storage/SettingsStorage.swift). Spec 14 section 15.1. The Files engine is sttJobDefault.file (P5 key).
public sealed partial class SettingsStore
{
    /// <summary>The rights step for YouTube URLs (spec 14 section 7.2). Default false.</summary>
    public bool RemoteMediaRightsAcknowledged
    {
        get => GetBool(Keys.RemoteMediaRightsAcknowledged) ?? false;
        set => Set(Keys.RemoteMediaRightsAcknowledged, value);
    }

    /// <summary><c>"&lt;browser&gt;|&lt;profile&gt;"</c>; Windows adds <c>"none|"</c> for "No browser" (Q96). Null when none picked.</summary>
    public string? SelectedBrowserSessionId
    {
        get => GetString(Keys.SelectedBrowserSessionId);
        set => Set(Keys.SelectedBrowserSessionId, string.IsNullOrEmpty(value) ? null : value);
    }

    /// <summary>Mac legacy value; read only.</summary>
    public string? SelectedChromeProfileId => GetString(Keys.SelectedChromeProfileId);

    /// <summary>[Windows only] When the YouTube runtime manifest was last read (spec 14 section 7.3).</summary>
    public DateTimeOffset? RemoteMediaRuntimeCheckedAt
    {
        get => GetDate(Keys.RemoteMediaRuntimeCheckedAt);
        set => SetDate(Keys.RemoteMediaRuntimeCheckedAt, value);
    }

    public static partial class Keys
    {
        public const string RemoteMediaRightsAcknowledged = "remoteMediaRightsAcknowledged";
        public const string SelectedBrowserSessionId = "selectedBrowserSessionID";
        public const string SelectedChromeProfileId = "selectedChromeProfileID";
        public const string RemoteMediaRuntimeCheckedAt = "remoteMediaRuntimeCheckedAt";
    }
}
