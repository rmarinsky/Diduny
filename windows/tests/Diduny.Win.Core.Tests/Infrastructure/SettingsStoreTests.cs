using System.Text.Json.Nodes;
using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Tests.Infrastructure;

/// <summary>settings.json rules (spec 08 section 9).</summary>
public sealed class SettingsStoreTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "diduny-settings-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(dir, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void First_start_writes_the_Mac_first_run_values_with_Windows_keys()
    {
        var settings = SettingsStore.Load(FilePath);
        var json = JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();

        Assert.Equal("rightAlt", (string?)json["pushToTalkKey"]);
        Assert.Equal(2, (int?)json["pushToTalkToggleTapCount"]);
        Assert.Equal("rightShift", (string?)json["translationPushToTalkKey"]);
        Assert.False((bool?)json["translationPushToTalkHoldEnabled"]);
        Assert.Equal(ModifierKey.RightAlt, settings.PushToTalkKey);
        Assert.Equal(2, settings.PushToTalkToggleTapCount);
        Assert.Equal(1.0, settings.PushToTalkHoldStartDelaySeconds);
        Assert.True(settings.EscapeCancelEnabled);
        Assert.Equal(3, settings.EscapeCancelPressCount);
        Assert.True(settings.EscapeCancelSaveAudio);
        Assert.Equal("system", settings.AppLanguage);
    }

    [Fact]
    public void Unknown_keys_are_kept_and_a_missing_key_means_the_default()
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(FilePath, """{"futureKey":{"a":1},"autoPaste":false,"pushToTalkKey":"leftCtrl"}""");
        var settings = SettingsStore.Load(FilePath);
        settings.AppLanguage = "uk";

        var json = JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();
        Assert.Equal(1, (int?)json["futureKey"]!["a"]);
        Assert.False(settings.AutoPaste);
        Assert.Equal(ModifierKey.LeftCtrl, settings.PushToTalkKey);
        Assert.Equal("uk", (string?)json["appLanguage"]);
        Assert.True(settings.ForceSubmitEnabled);
    }

    [Fact]
    public void Writes_are_atomic_and_leave_no_tmp_file()
    {
        var settings = SettingsStore.Load(FilePath);
        settings.EdgePanelDockEdge = "top";
        settings.EdgePanelDockOffset = 420.5;
        Assert.False(File.Exists(FilePath + ".tmp"));
        var reloaded = SettingsStore.Load(FilePath);
        Assert.Equal("top", reloaded.EdgePanelDockEdge);
        Assert.Equal(420.5, reloaded.EdgePanelDockOffset);
        reloaded.EdgePanelDockOffset = null;
        Assert.Null(SettingsStore.Load(FilePath).EdgePanelDockOffset);
    }

    [Fact]
    public void A_broken_file_is_kept_aside_and_defaults_load()
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(FilePath, "{ not json");
        var settings = SettingsStore.Load(FilePath);
        Assert.True(File.Exists(FilePath + ".broken"));
        Assert.Equal(ModifierKey.RightAlt, settings.PushToTalkKey);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(7, 3)]
    public void Tap_count_reads_like_the_Mac(int stored, int expected)
    {
        var settings = SettingsStore.Load(FilePath);
        settings.Set(SettingsStore.Keys.PushToTalkToggleTapCount, stored);
        Assert.Equal(expected, settings.PushToTalkToggleTapCount);
    }

    [Fact]
    public void Channels_have_their_own_folders_and_endpoints()
    {
        Assert.Equal("Diduny", AppChannel.Release.DataFolderName());
        Assert.Equal("Diduny DEV", AppChannel.Dev.DataFolderName());
        Assert.Equal("Diduny TEST", AppChannel.Test.DataFolderName());
        Assert.Equal(new Uri("https://diduny-ears-proxy.fly.dev"), AppChannel.Release.DefaultProxyBaseUrl());
        Assert.False(AppChannel.Release.AllowsEndpointOverride());
        Assert.True(AppChannel.Test.AllowsEndpointOverride());
    }
}
