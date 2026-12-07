using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.RemoteMedia;

/// <summary>P9 integration: the runtime manager's last manifest read in the settings store (<c>remoteMediaRuntimeCheckedAt</c>, spec 14 section 15.1).</summary>
public sealed class SettingsRemoteMediaRuntimeSettings(SettingsStore settings) : IRemoteMediaRuntimeSettings
{
    public DateTimeOffset? RuntimeCheckedAt
    {
        get => settings.RemoteMediaRuntimeCheckedAt;
        set => settings.RemoteMediaRuntimeCheckedAt = value;
    }
}
