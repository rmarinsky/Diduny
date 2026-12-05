using System.Text.Json.Nodes;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Tests.Realtime;

// Port of: SpeechUserContextTests (DidunyTests/SpeechUserContextTests.swift)
// Skipped: batchConfig (RecordingQueueService / CloudTranscriptionService builders, not in this port),
// currentFromSettings (SpeechUserContext.current reads settings; the app layer builds the context on Windows).
public sealed class SpeechUserContextTests
{
    private static JsonObject Config(SpeechUserContext? context, RealtimeTranslationConfig? translation = null, params string[] hints) =>
        CloudRealtimeClient.MakeConnectionConfig(new RealtimeSessionOptions
        {
            LanguageHints = hints,
            StrictLanguageHints = hints.Length > 0,
            Translation = translation,
            EnableSpeakerDiarization = false,
            UserContext = context,
        });

    [Fact]
    public void RealtimeConfigCarriesClampedUserContext()
    {
        var context = new SpeechUserContext
        {
            Domain = "  " + new string('d', 250) + "  ",
            Text = new string('t', 3500),
            Terms = [" GitHub ", "github", "", "   ", new string('x', 100), .. Enumerable.Range(0, 400).Select(i => $"term{i}")],
            TranslationTerms = [new SpeechTranslationTerm("реліз", "release")],
        };

        var payload = Config(context, null, "uk")["user_context"]!.AsObject();

        Assert.Equal(200, ((string)payload["domain"]!).Length);
        Assert.Equal(3000, ((string)payload["text"]!).Length);
        var terms = payload["terms"]!.AsArray().Select(t => (string)t!).ToList();
        Assert.Equal(300, terms.Count);
        Assert.Equal("GitHub", terms[0]);
        Assert.Equal(new string('x', 80), terms[1]);
        Assert.DoesNotContain("github", terms);
        // Not a translation: no glossary.
        Assert.False(payload.ContainsKey("translation_terms"));
    }

    [Fact]
    public void RealtimeTranslationConfigCarriesTheGlossary()
    {
        SpeechTranslationTerm[] pairs =
        [
            new(" реліз ", "release"),
            new("Реліз", "duplicate"),
            new("empty", " "),
            .. Enumerable.Range(0, 250).Select(i => new SpeechTranslationTerm($"s{i}", $"t{i}")),
        ];

        var payload = Config(new SpeechUserContext { TranslationTerms = pairs }, new RealtimeTranslationConfig.TwoWay("uk", "en"))["user_context"]!.AsObject();

        var glossary = payload["translation_terms"]!.AsArray();
        Assert.Equal(200, glossary.Count);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"source":"реліз","target":"release"}"""), glossary[0]));
        Assert.False(payload.ContainsKey("terms"));
    }

    [Fact]
    public void EmptyContextOmitsUserContext()
    {
        var empty = new SpeechUserContext
        {
            Domain = "  ",
            Terms = [" ", ""],
            TranslationTerms = [new SpeechTranslationTerm("a", "b")],
        };

        Assert.False(Config(empty).ContainsKey("user_context"));
        Assert.False(Config(null).ContainsKey("user_context"));
    }
}
