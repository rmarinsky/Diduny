using System.Text.Json.Nodes;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Vocabulary;

namespace Diduny.Win.Core.Tests.Net;

// Port of: SpeechUserContextTests (DidunyTests/SpeechUserContextTests.swift)
// The realtime tests run against SpeechUserContext.Payload, which CloudRealtimeService.makeConnectionConfig embeds as
// it is (the realtime client is not ported yet).
// currentFromSettings: without the calendar meeting (P7).
public sealed class SpeechUserContextTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "diduny-context-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Current_from_settings_has_own_terms_then_built_in_names()
    {
        var path = Path.Combine(dir, "settings.json");
        var settings = SettingsStore.Load(path);
        settings.SpeechVocabularyTerms = ["Марінський", "Olena Petrenko"];
        settings.SpeechDomain = "Windows app";
        settings.SpeechTranslationTerms = [new SpeechTranslationTerm("реліз", "release")];
        var reloaded = SettingsStore.Load(path);

        var context = SpeechUserContext.Current(reloaded, new ProtectedLexiconMatcher(ProtectedLexiconService.BuiltInEntries));

        Assert.Equal("Windows app", context.Domain);
        Assert.Empty(context.Text);
        Assert.Equal(["Марінський", "Olena Petrenko"], context.Terms.Take(2));
        Assert.Contains("GitHub", context.Terms);
        Assert.Equal(15, context.Terms.Count);
        Assert.Equal([new SpeechTranslationTerm("реліз", "release")], context.TranslationTerms);
    }

    // Port of: currentFromSettings, the calendar part (spec 12 section 3.5).
    [Fact]
    public void Current_adds_the_meeting_title_and_spoken_attendee_names_unless_turned_off()
    {
        var settings = SettingsStore.Load(Path.Combine(dir, "settings.json"));
        settings.SpeechVocabularyTerms = ["Марінський"];
        settings.SpeechDomain = "Windows app";
        var meeting = new Core.Calendar.CalendarMeeting
        {
            Id = "m",
            CalendarId = "work",
            Title = "Weekly sync",
            Start = DateTimeOffset.UnixEpoch,
            End = DateTimeOffset.UnixEpoch,
            Attendees =
            [
                new() { Name = "Olena Petrenko" },
                new() { Name = null, Email = "a@b.c" },
                new() { Name = "x@y.z" },
            ],
        };
        var lexicon = new ProtectedLexiconMatcher(ProtectedLexiconService.BuiltInEntries);

        Assert.True(settings.SpeechUsesCalendarContext);
        var context = SpeechUserContext.Current(settings, lexicon, meeting);
        Assert.Equal("Windows app", context.Domain);
        Assert.Equal("Meeting: Weekly sync", context.Text);
        Assert.Equal("Марінський", context.Terms[0]);
        Assert.Contains("GitHub", context.Terms);
        Assert.Equal("Olena Petrenko", context.Terms[^1]);
        Assert.DoesNotContain("a@b.c", context.Terms);
        Assert.DoesNotContain("x@y.z", context.Terms);

        // The realtime config embeds the payload as it is (spec 12 section 3.7 contract check).
        var payload = context.Payload(translation: false)!;
        Assert.Equal("Meeting: Weekly sync", (string)payload["text"]!);
        Assert.Contains("Olena Petrenko", payload["terms"]!.AsArray().Select(t => (string)t!));

        settings.SpeechUsesCalendarContext = false;
        Assert.False(SettingsStore.Load(Path.Combine(dir, "settings.json")).SpeechUsesCalendarContext);
        var off = SpeechUserContext.Current(settings, lexicon, meeting);
        Assert.Empty(off.Text);
        Assert.DoesNotContain("Olena Petrenko", off.Terms);
        Assert.False(off.Payload(translation: false)!.ContainsKey("text"));
    }

    [Fact]
    public void A_fresh_store_has_no_vocabulary()
    {
        var settings = SettingsStore.Load(Path.Combine(dir, "settings.json"));

        Assert.Empty(settings.SpeechVocabularyTerms);
        Assert.Empty(settings.SpeechDomain);
        Assert.Empty(settings.SpeechTranslationTerms);
    }

    [Fact]
    public void Payload_is_clamped_to_the_backend_limits()
    {
        var context = new SpeechUserContext
        {
            Domain = "  " + new string('d', 250) + "  ",
            Text = new string('t', 3500),
            Terms = [" GitHub ", "github", "", "   ", new string('x', 100), .. Enumerable.Range(0, 400).Select(i => $"term{i}")],
            TranslationTerms = [new SpeechTranslationTerm("реліз", "release")],
        };

        var payload = context.Payload(translation: false)!;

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
    public void Translation_payload_carries_the_glossary()
    {
        var pairs = new List<SpeechTranslationTerm>
        {
            new(" реліз ", "release"),
            new("Реліз", "duplicate"),
            new("empty", " "),
        };
        pairs.AddRange(Enumerable.Range(0, 250).Select(i => new SpeechTranslationTerm($"s{i}", $"t{i}")));

        var payload = new SpeechUserContext { TranslationTerms = pairs }.Payload(translation: true)!;

        var glossary = payload["translation_terms"]!.AsArray();
        Assert.Equal(200, glossary.Count);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"source":"реліз","target":"release"}"""), glossary[0]));
        Assert.False(payload.ContainsKey("terms"));
    }

    [Fact]
    public void An_empty_context_omits_user_context()
    {
        var context = new SpeechUserContext
        {
            Domain = "  ",
            Terms = [" ", ""],
            TranslationTerms = [new SpeechTranslationTerm("a", "b")],
        };
        Assert.Null(context.Payload(translation: false));

        var config = new JsonObject { ["mode"] = "transcribe" };
        context.Apply(config);
        Assert.False(config.ContainsKey("user_context"));
        new SpeechUserContext().Apply(config);
        Assert.False(config.ContainsKey("user_context"));
    }

    [Fact]
    public void Batch_config_gets_user_context_and_a_translation_config_also_the_glossary()
    {
        var context = new SpeechUserContext
        {
            Domain = "payments",
            Terms = ["WayForPay"],
            TranslationTerms = [new SpeechTranslationTerm("реліз", "release")],
        };

        var transcribe = CloudTranscriptionService.MakeTranscriptionConfig(new CloudLanguageConfig(["uk"], true), enableSpeakerDiarization: true);
        context.Apply(transcribe);
        var payload = transcribe["user_context"]!.AsObject();
        Assert.Equal("payments", (string)payload["domain"]!);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""["WayForPay"]"""), payload["terms"]));
        Assert.False(payload.ContainsKey("translation_terms"));

        var translate = CloudTranscriptionService.MakeOneWayTranslationConfig("en", new CloudLanguageConfig([], false));
        context.Apply(translate);
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""[{"source":"реліз","target":"release"}]"""),
            translate["user_context"]!["translation_terms"]));
    }

    [Fact]
    public void Clamp_counts_characters_not_utf16_units()
    {
        // A flag emoji is one character of two code points (four UTF-16 units).
        var payload = new SpeechUserContext { Terms = [string.Concat(Enumerable.Repeat("🇺🇦", 90))] }.Payload(translation: false)!;

        Assert.Equal(string.Concat(Enumerable.Repeat("🇺🇦", 80)), (string)payload["terms"]![0]!);
    }
}
