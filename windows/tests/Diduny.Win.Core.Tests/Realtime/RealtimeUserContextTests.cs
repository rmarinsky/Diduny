using System.Text.Json.Nodes;
using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Tests.TestSupport;
using Diduny.Win.Core.Vocabulary;

namespace Diduny.Win.Core.Tests.Realtime;

/// <summary>P5 S2: the dictation adapter puts the Vocabulary context into the first realtime frame (spec 10 section 6.3).</summary>
public sealed class RealtimeUserContextTests
{
    [Fact]
    public async Task The_adapter_sends_the_settings_context_in_the_config_frame()
    {
        var harness = new RealtimeHarness();
        var context = new SpeechUserContext { Domain = "payments", Terms = ["Diduny", "Olena Petrenko", "GitHub"] };
        var session = new CloudRealtimeDictationSession(harness.Client, () => context);

        _ = session.ConnectAsync(new RealtimeSessionOptions());
        await Wait.Until(() => harness.Factory.Created.Count == 1 && harness.Factory.Created[0].Sent.Count == 1);

        var config = JsonNode.Parse(harness.Factory.Created[0].Sent[0].Text!)!;
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""{"domain":"payments","terms":["Diduny","Olena Petrenko","GitHub"]}"""),
            config["user_context"]));
    }

    [Fact]
    public async Task The_config_frame_from_settings_matches_the_fixture()
    {
        var dir = Path.Combine(Path.GetTempPath(), "diduny-vocab-" + Guid.NewGuid().ToString("N"));
        try
        {
            var settings = SettingsStore.Load(Path.Combine(dir, "settings.json"));
            settings.SpeechVocabularyTerms = ["Diduny", "Olena Petrenko"];
            settings.SpeechDomain = "payments";
            settings.SpeechTranslationTerms = [new SpeechTranslationTerm("реліз", "release")];
            var lexicon = new ProtectedLexiconMatcher(ProtectedLexiconService.BuiltInEntries);
            var harness = new RealtimeHarness();
            var session = new CloudRealtimeDictationSession(harness.Client, () => SpeechUserContext.Current(settings, lexicon));

            _ = session.ConnectAsync(new RealtimeSessionOptions());
            await Wait.Until(() => harness.Factory.Created.Count == 1 && harness.Factory.Created[0].Sent.Count == 1);

            var config = JsonNode.Parse(harness.Factory.Created[0].Sent[0].Text!)!;
            SharedFiles.AssertJsonEqual(SharedFiles.ApiFixture("realtime.request.user-context.json")["user_context"]!, config["user_context"]);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task A_context_already_in_the_options_wins()
    {
        var harness = new RealtimeHarness();
        var session = new CloudRealtimeDictationSession(harness.Client, () => new SpeechUserContext { Terms = ["settings"] });

        _ = session.ConnectAsync(new RealtimeSessionOptions { UserContext = new SpeechUserContext { Terms = ["options"] } });
        await Wait.Until(() => harness.Factory.Created.Count == 1 && harness.Factory.Created[0].Sent.Count == 1);

        var config = JsonNode.Parse(harness.Factory.Created[0].Sent[0].Text!)!;
        Assert.Equal("options", (string)config["user_context"]!["terms"]![0]!);
    }
}
