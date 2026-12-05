using System.Text.Json.Nodes;
using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Library;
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

    [Fact]
    public void General_page_keys_have_the_spec_defaults()
    {
        var settings = SettingsStore.Load(FilePath);
        Assert.True(settings.AutoPaste);
        Assert.True(settings.PlaySoundOnCompletion);
        Assert.False(settings.LaunchAtLogin);
        Assert.Equal(MessageFormattingMode.Chat, settings.MessageFormattingMode);
        Assert.Null(settings.PreferredDeviceUid);
        Assert.True(settings.ShowLiveTranscriptModal);
        Assert.Equal(HistoryRetentionPolicy.Forever, settings.DictationTranslationHistoryRetentionPolicy);
        Assert.Equal(HistoryRetentionPolicy.Forever, settings.MeetingHistoryRetentionPolicy);
    }

    [Fact]
    public void General_page_keys_use_the_Mac_names_and_values()
    {
        var settings = SettingsStore.Load(FilePath);
        settings.PlaySoundOnCompletion = false;
        settings.LaunchAtLogin = true;
        settings.MessageFormattingMode = MessageFormattingMode.Normal;
        settings.PreferredDeviceUid = "{0.0.1.00000000}.{abc}";
        settings.DictationTranslationHistoryRetentionPolicy = HistoryRetentionPolicy.Days30;
        settings.MeetingHistoryRetentionPolicy = HistoryRetentionPolicy.Never;
        settings.ShowLiveTranscriptModal = false;

        var json = JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();
        Assert.False((bool?)json["playSoundOnCompletion"]);
        Assert.True((bool?)json["launchAtLogin"]);
        Assert.Equal("normal", (string?)json["messageFormattingMode"]);
        Assert.Equal("{0.0.1.00000000}.{abc}", (string?)json["preferredDeviceUID"]);
        Assert.Equal("days30", (string?)json["dictationTranslationHistoryRetentionPolicy"]);
        Assert.Equal("never", (string?)json["meetingHistoryRetentionPolicy"]);
        Assert.False((bool?)json["showLiveTranscriptModal"]);

        settings.PreferredDeviceUid = "";
        Assert.False(JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject().ContainsKey("preferredDeviceUID"));
    }

    [Theory]
    [InlineData("never", HistoryRetentionPolicy.Never)]
    [InlineData("days7", HistoryRetentionPolicy.Days7)]
    [InlineData("days90", HistoryRetentionPolicy.Days90)]
    [InlineData("year1", HistoryRetentionPolicy.Year1)]
    [InlineData("weekly", HistoryRetentionPolicy.Forever)]
    [InlineData(null, HistoryRetentionPolicy.Forever)]
    public void Retention_values_round_trip(string? value, HistoryRetentionPolicy expected)
    {
        Assert.Equal(expected, HistoryRetentionPolicyExtensions.ParseRawValue(value));
        Assert.Equal(expected, HistoryRetentionPolicyExtensions.ParseRawValue(expected.RawValue()));
        Assert.Equal(6, HistoryRetentionPolicyExtensions.All.Count);
    }

    [Fact]
    public void Proxy_url_override_applies_only_to_dev_and_test_builds()
    {
        var settings = SettingsStore.Load(FilePath);
        Assert.Equal(AppChannel.Test.DefaultProxyBaseUrl(), settings.ProxyBaseUrl(AppChannel.Test));
        settings.ProxyBaseUrlOverride = " http://127.0.0.1:9/ ";
        Assert.Equal("http://127.0.0.1:9/", settings.ProxyBaseUrl(AppChannel.Test).ToString());
        Assert.Equal("http://127.0.0.1:9/", settings.ProxyBaseUrl(AppChannel.Dev).ToString());
        Assert.Equal(AppChannel.Release.DefaultProxyBaseUrl(), settings.ProxyBaseUrl(AppChannel.Release));
        settings.ProxyBaseUrlOverride = "not a url";
        Assert.Equal(AppChannel.Test.DefaultProxyBaseUrl(), settings.ProxyBaseUrl(AppChannel.Test));
        settings.ProxyBaseUrlOverride = "  ";
        Assert.Null(settings.ProxyBaseUrlOverride);
    }
}
