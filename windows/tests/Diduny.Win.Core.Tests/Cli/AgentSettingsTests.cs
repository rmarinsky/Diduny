using System.Text.Json.Nodes;
using Diduny.Win.Core.Agents;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Tests.Cli;

// Port of: AgentSettingsTests (DidunyTests/AgentSettingsTests.swift), 7 tests, plus the Windows settings file sync.
public sealed class AgentSettingsTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "diduny-agent-settings-" + Guid.NewGuid().ToString("N"));

    public AgentSettingsTests() => Directory.CreateDirectory(folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static JsonNode? Valid(string name, JsonNode? value)
    {
        var (result, error) = AgentSettings.Validate(name, value);
        Assert.Null(error);
        return result;
    }

    private static void Invalid(string name, JsonNode? value) => Assert.NotNull(AgentSettings.Validate(name, value).Error);

    private static string[] Strings(JsonNode? node) => [.. node!.AsArray().Select(n => n!.GetValue<string>())];

    [Fact]
    public void Accepts_valid_values_and_normalizes_them()
    {
        Assert.Equal("uk", Valid("whisperLanguage", "UA")!.GetValue<string>());
        Assert.Equal(["en", "uk"], Strings(Valid("speechLanguages", AgentJson.Strings(["en", "uk", "EN"]))));
        Assert.Equal(90, AgentJson.Number(Valid("meetingSilenceAutoStopSeconds", 90)));
        Assert.True(AgentJson.Bool(Valid("playSoundOnCompletion", true)));
        // fillerWords is not a Windows setting (OPEN-QUESTION Q106).
        Assert.Equal(AgentSettings.UnknownKey("fillerWords"), AgentSettings.Validate("fillerWords", AgentJson.Strings(["um"])).Error);
    }

    [Fact]
    public void Rejects_wrong_types_ranges_and_keys()
    {
        Invalid("proxyBaseURL", "https://x");
        Invalid("dictationSilenceAutoStopSeconds", 60);
        Invalid("messageFormattingMode", "loud");
        Invalid("speechLanguages", AgentJson.Strings(["klingon"]));
        // JSON 1 is a number, not true; JSON true is not a number.
        Invalid("playSoundOnCompletion", 1);
        Invalid("meetingSilenceAutoStopSeconds", true);
    }

    [Fact]
    public void Keeps_dangerous_settings_out()
    {
        var names = AgentSettings.Keys.Select(k => k.Name).ToList();
        foreach (var forbidden in new[] { "proxyBaseURL", "remoteConfigURL", "meetingHistoryRetentionPolicy", "pushToTalkKey", "preferredDeviceUID" })
        {
            Assert.DoesNotContain(forbidden, names);
        }
    }

    [Fact]
    public void Parses_command_line_values()
    {
        Assert.True(AgentJson.Bool(AgentSettings.ParseArgument("on", "playSoundOnCompletion")));
        Assert.Equal(["uk", "en"], Strings(AgentSettings.ParseArgument("uk, en", "speechLanguages")));
        Assert.Equal(["a", "b, c"], Strings(AgentSettings.ParseArgument("""["a","b, c"]""", "translationTargetLanguages")));
        Assert.Equal(30, AgentJson.Number(AgentSettings.ParseArgument("30", "meetingSilenceAutoStopSeconds")));
    }

    [Fact]
    public void File_round_trips_and_keeps_builds_apart()
    {
        var path = Path.Combine(folder, "settings.json");
        File.WriteAllBytes(path, AgentSettings.FileData(new JsonObject { ["whisperPrompt"] = "Diduny, Soniox" }, ["x: bad"]));
        Assert.Equal("Diduny, Soniox", AgentJson.Text(AgentSettings.ReadSettings(path)?["whisperPrompt"]));
        Assert.Equal("settings.json", Path.GetFileName(AgentSettings.FilePath(folder, AppChannel.Release)));
        Assert.Equal("settings.dev.json", Path.GetFileName(AgentSettings.FilePath(folder, AppChannel.Dev)));
        Assert.Equal("settings.test.json", Path.GetFileName(AgentSettings.FilePath(folder, AppChannel.Test)));
        Assert.Equal(Path.Combine(folder, ".config", "diduny"), Path.GetDirectoryName(AgentSettings.FilePath(folder, AppChannel.Release)));
    }

    [Fact]
    public void Skill_points_at_the_guide_and_is_marked()
    {
        var text = AgentSkillInstaller.SkillText("diduny", "diduny");
        Assert.StartsWith("---\nname: diduny\n", text, StringComparison.Ordinal);
        Assert.Contains(AgentSkillInstaller.Marker, text, StringComparison.Ordinal);
        Assert.Contains(" guide", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", text, StringComparison.Ordinal);
        Assert.Contains("(diduny-dev build)", AgentSkillInstaller.SkillText("diduny-dev", "\"C:\\x\\diduny.exe\""), StringComparison.Ordinal);
    }

    [Fact]
    public void A_skill_is_offered_wherever_an_agent_keeps_skills()
    {
        var names = AgentSkillInstaller.Candidates.Select(c => c.Agent).ToList();
        foreach (var name in new[] { "Claude Code", "Codex", "Cursor", "Agents", "Gemini", "Grok", "Continue" })
        {
            Assert.Contains(name, names);
        }
    }

    // Windows: the skill installer against a fake home.

    [Fact]
    public void Skill_is_written_only_where_an_agent_lives_and_never_over_a_users_own_file()
    {
        Directory.CreateDirectory(Path.Combine(folder, ".claude"));
        Directory.CreateDirectory(Path.Combine(folder, ".cursor"));
        var targets = AgentSkillInstaller.Targets(folder, codexHome: null);
        Assert.Equal(["Claude Code", "Cursor"], targets.Select(t => t.Agent));
        var own = targets[1].SkillFile("diduny");
        Directory.CreateDirectory(Path.GetDirectoryName(own)!);
        File.WriteAllText(own, "mine");

        var text = AgentSkillInstaller.SkillText("diduny", "diduny");
        Assert.Equal(1, AgentSkillInstaller.Sync(true, targets, "diduny", text));
        Assert.Equal(text, File.ReadAllText(targets[0].SkillFile("diduny")));
        Assert.Equal("mine", File.ReadAllText(own));
        Assert.Equal(0, AgentSkillInstaller.Sync(true, targets, "diduny", text));

        Assert.Equal(1, AgentSkillInstaller.Sync(false, targets, "diduny", text));
        Assert.False(Directory.Exists(Path.GetDirectoryName(targets[0].SkillFile("diduny"))));
        Assert.Equal("mine", File.ReadAllText(own));
    }

    [Fact]
    public void Codex_follows_codex_home()
    {
        var codex = Path.Combine(folder, "codex-elsewhere");
        var targets = AgentSkillInstaller.Targets(folder, codex, exists: p => p == codex);
        Assert.Equal(codex, targets.Single(t => t.Agent == "Codex").Home);
    }

    // Windows: the agent settings file and settings.json (spec 15 section 4.1).

    private SettingsStore Store() => SettingsStore.Load(Path.Combine(folder, "app-settings.json"));

    [Fact]
    public void Sync_writes_the_values_in_use_and_applies_valid_edits()
    {
        var settings = Store();
        var file = Path.Combine(folder, "agent", "settings.dev.json");
        var sync = new AgentSettingsSync(settings, file);
        sync.Start();
        var written = AgentSettings.ReadSettings(file)!;
        Assert.Equal(AgentSettings.Keys.Select(k => k.Name).Order(StringComparer.Ordinal), written.Select(p => p.Key).Order(StringComparer.Ordinal));

        written["meetingSilenceAutoStopSeconds"] = 120;
        written["whisperLanguage"] = "klingon";
        written["proxyBaseURL"] = "https://x";
        File.WriteAllBytes(file, AgentSettings.FileData(written, []));
        sync.Check(fileChanged: true);

        Assert.Equal(120, settings.MeetingSilenceAutoStopSeconds);
        var root = JsonNode.Parse(File.ReadAllBytes(file))!.AsObject();
        Assert.Equal(2, root["problems"]!.AsArray().Count);
        Assert.Equal(120, AgentJson.Number(root["settings"]!["meetingSilenceAutoStopSeconds"]));
        Assert.Null(root["settings"]!["proxyBaseURL"]);
    }

    [Fact]
    public void An_edit_made_while_the_app_was_closed_is_applied_at_start()
    {
        var settings = Store();
        var file = Path.Combine(folder, "agent", "settings.json");
        new AgentSettingsSync(settings, file).Start();
        var edited = AgentSettings.ReadSettings(file)!;
        edited["playSoundOnCompletion"] = !settings.PlaySoundOnCompletion;
        var expected = !settings.PlaySoundOnCompletion;
        File.WriteAllBytes(file, AgentSettings.FileData(edited, []));

        new AgentSettingsSync(settings, file).Start();
        Assert.Equal(expected, settings.PlaySoundOnCompletion);
    }

    [Fact]
    public void A_broken_file_is_rewritten_with_the_settings_in_use()
    {
        var settings = Store();
        var file = Path.Combine(folder, "agent", "settings.json");
        var sync = new AgentSettingsSync(settings, file);
        sync.Start();
        File.WriteAllText(file, "{ not json");
        sync.Check(fileChanged: true);
        Assert.NotNull(AgentSettings.ReadSettings(file));
        Assert.Single(JsonNode.Parse(File.ReadAllBytes(file))!["problems"]!.AsArray());
    }

    [Fact]
    public void Only_the_mirrored_keys_rewrite_the_file()
    {
        Assert.True(AgentSettingsSync.IsMirrored(SettingsStore.Keys.WhisperPrompt));
        Assert.True(AgentSettingsSync.IsMirrored(SettingsStore.Keys.PlaySoundOnCompletion));
        Assert.False(AgentSettingsSync.IsMirrored(AgentSettingsSync.LastWrittenKey));
    }
}
