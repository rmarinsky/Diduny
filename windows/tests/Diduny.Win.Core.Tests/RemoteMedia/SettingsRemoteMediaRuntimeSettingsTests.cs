using Diduny.Win.Core.RemoteMedia;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Tests.Engines;

namespace Diduny.Win.Core.Tests.RemoteMedia;

/// <summary>P9 integration: the runtime manager's last manifest read is <c>remoteMediaRuntimeCheckedAt</c> in settings.</summary>
public sealed class SettingsRemoteMediaRuntimeSettingsTests : EngineTestBase
{
    [Fact]
    public void Runtime_check_time_is_kept_in_the_settings_file()
    {
        var at = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);
        var adapter = new SettingsRemoteMediaRuntimeSettings(Settings);
        Assert.Null(adapter.RuntimeCheckedAt);

        adapter.RuntimeCheckedAt = at;
        Assert.Equal(at, Settings.RemoteMediaRuntimeCheckedAt);
        Assert.Equal(at, SettingsStore.Load(Path.Combine(Root, "settings.json")).RemoteMediaRuntimeCheckedAt);
    }
}
