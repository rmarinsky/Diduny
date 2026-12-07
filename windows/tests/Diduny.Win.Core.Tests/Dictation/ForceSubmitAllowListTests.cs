using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Tests.Dictation;

/// <summary>The Windows submit key of "Stop, paste and send" (OPEN-QUESTIONS Q1, Q24).</summary>
public sealed class ForceSubmitAllowListTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "diduny-submit-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Enter_by_default_and_Ctrl_Enter_only_for_listed_apps()
    {
        Assert.False(ForceSubmitAllowList.SendsCtrlEnter("slack.exe", []));
        Assert.True(ForceSubmitAllowList.SendsCtrlEnter(@"C:\Apps\Slack\Slack.exe", ["slack.exe"]));
        Assert.False(ForceSubmitAllowList.SendsCtrlEnter("teams.exe", ["slack.exe"]));
        Assert.False(ForceSubmitAllowList.SendsCtrlEnter(null, ["slack.exe"]));
    }

    [Theory]
    [InlineData("OUTLOOK.EXE")]
    [InlineData("olk.exe")]
    [InlineData("WINWORD.EXE")]
    public void Outlook_and_Word_never_get_Ctrl_Enter(string app)
    {
        Assert.False(ForceSubmitAllowList.SendsCtrlEnter(app, [app.ToLowerInvariant()]));
        Assert.Empty(ForceSubmitAllowList.Normalized([app]));
    }

    [Fact]
    public void The_setting_is_empty_by_default_and_stores_normalized_names()
    {
        var path = Path.Combine(dir, "settings.json");
        var settings = SettingsStore.Load(path);
        Assert.Empty(settings.ForceSubmitCtrlEnterApps);

        settings.ForceSubmitCtrlEnterApps = [" Slack.exe ", "slack.exe", "WINWORD.EXE", @"C:\x\Telegram.exe"];

        Assert.Equal(["slack.exe", "telegram.exe"], SettingsStore.Load(path).ForceSubmitCtrlEnterApps);
    }
}
