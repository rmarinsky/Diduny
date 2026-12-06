using System.Text.Json.Nodes;
using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Tests.Languages;

// Port of: the translation language tests of SettingsStorageProviderTests (DidunyTests/SettingsStorageProviderTests.swift),
// silenceFourKeys of ModesViewModelTests (DidunyTests/ModesViewModelTests.swift, the translation half) and the pair tests
// of SupportedLanguage.swift. The migration step of test_translationTargets_defaultFromLegacyPairAndFavoriteLanguages is
// not ported (no Mac migration on Windows).
public sealed class TranslationSettingsTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "diduny-translation-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(dir, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private SettingsStore Storage(JsonObject? seed = null)
    {
        if (seed is not null)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(FilePath, seed.ToJsonString());
        }

        return SettingsStore.Load(FilePath);
    }

    private static TranslationLanguagePair Pair(string a, string b) => new(a, b);

    [Fact]
    public void Translation_targets_default_from_the_legacy_pair_and_favorite_languages()
    {
        var storage = Storage(new JsonObject
        {
            ["translationLanguageA"] = "en",
            ["translationLanguageB"] = "uk",
            ["favoriteLanguages"] = new JsonArray("en", "fr", "es"),
        });

        Assert.Equal(["en", "uk", "fr", "es"], storage.TranslationTargetLanguages);
        Assert.Equal("uk", storage.VoiceTranslationTargetLanguage);
        // Your languages come from the pair; favorites are only the fallback when no pair is stored.
        Assert.Equal(["en", "uk"], storage.YourLanguages);
        Assert.Equal([Pair("en", "uk")], storage.OfferedTranslationPairs);
        // Unset, the target is the first of Your languages.
        Assert.Equal("en", storage.DefaultTranslationTargetLanguage);
    }

    [Fact]
    public void Translation_pairs_come_from_the_legacy_pair()
    {
        var storage = Storage(new JsonObject { ["translationLanguageA"] = "en-US", ["translationLanguageB"] = "uk-UA" });
        Assert.Equal([Pair("en", "uk")], storage.TranslationLanguagePairs);
        Assert.Equal("EN ⇄ UK", storage.DefaultTranslationLanguagePair.DisplayLabel);
    }

    [Fact]
    public void Speech_hints_are_Your_languages_in_order()
    {
        var storage = Storage();
        storage.YourLanguages = ["fr", "EN", "invalid"];
        Assert.Equal(["fr", "en"], storage.SpeechLanguageHints);
    }

    [Fact]
    public void Pair_resolver_uses_keyboard_default_last_used_and_fallbacks()
    {
        var storage = Storage();
        var englishUkrainian = Pair("en", "uk");
        var englishPolish = Pair("en", "pl");
        var germanFrench = Pair("de", "fr");
        storage.TranslationLanguagePairs = [englishUkrainian, englishPolish, germanFrench];

        storage.DefaultTranslationLanguagePairId = englishUkrainian.Id;
        storage.LastUsedTranslationLanguagePairId = englishPolish.Id;
        Assert.Equal(englishUkrainian, storage.ResolveTranslationLanguagePair("en-US"));
        Assert.Equal(englishUkrainian, storage.TranslationPair);

        storage.DefaultTranslationLanguagePairId = germanFrench.Id;
        Assert.Equal(englishPolish, storage.ResolveTranslationLanguagePair("en-US"));
        // The one pair replaces the last-used tie-break: it is the default pair.
        Assert.Equal(germanFrench, storage.TranslationPair);

        storage.LastUsedTranslationLanguagePairId = null;
        Assert.Equal(englishUkrainian, storage.ResolveTranslationLanguagePair("en-US"));

        Assert.Equal(germanFrench, storage.ResolveTranslationLanguagePair("it-IT"));
        Assert.Equal(germanFrench, storage.TranslationPair);
    }

    [Fact]
    public void Translation_language_hints_include_speech_hints_and_pair_languages()
    {
        var storage = Storage();
        storage.YourLanguages = ["pl"];
        Assert.Equal(["pl", "en", "uk"], storage.TranslationLanguageHints(Pair("en", "uk")));
    }

    [Fact]
    public void Translation_target_setter_normalizes_and_adds_to_the_shortlist()
    {
        var storage = Storage(new JsonObject { ["translationTargetLanguages"] = new JsonArray("uk") });

        storage.VoiceTranslationTargetLanguage = " FR ";
        Assert.Equal("fr", storage.VoiceTranslationTargetLanguage);
        Assert.Equal(["uk", "fr"], storage.TranslationTargetLanguages);

        storage.DefaultTranslationTargetLanguage = " DE ";
        Assert.Equal("de", storage.DefaultTranslationTargetLanguage);
        Assert.Equal(["en", "uk", "de"], storage.YourLanguages);
    }

    [Fact]
    public void Text_translation_source_defaults_to_auto_and_accepts_a_manual_language()
    {
        var storage = Storage();
        Assert.Equal("auto", storage.TextTranslationSourceLanguage);

        storage.TextTranslationSourceLanguage = "ES";
        Assert.Equal("es", storage.TextTranslationSourceLanguage);

        storage.TextTranslationSourceLanguage = "invalid";
        Assert.Equal("auto", storage.TextTranslationSourceLanguage);
    }

    [Fact]
    public void Text_translation_target_is_the_last_used_target_else_the_voice_target()
    {
        var storage = Storage();
        storage.TranslationTargetLanguages = ["en", "fr"];
        Assert.Equal("en", storage.TextTranslationTargetLanguage); // default pair uk-en: language B

        storage.TextTranslationTargetLanguage = "fr";
        Assert.Equal("fr", storage.TextTranslationTargetLanguage);

        storage.TextTranslationTargetLanguage = "de";
        Assert.Equal("de", storage.TextTranslationTargetLanguage);
        Assert.Equal(["en", "fr", "de"], storage.TranslationTargetLanguages);
    }

    [Fact]
    public void Dictation_translation_target_is_nullable_and_follows_the_default_target()
    {
        var storage = Storage();
        Assert.Null(storage.DictationTranslationTargetLanguage);
        Assert.Equal("en", storage.EffectiveDictationTranslationTargetLanguage);

        storage.DictationTranslationTargetLanguage = "pl";
        Assert.Equal("pl", storage.EffectiveDictationTranslationTargetLanguage);

        storage.DictationTranslationTargetLanguage = null;
        Assert.Equal(storage.DefaultTranslationTargetLanguage, storage.EffectiveDictationTranslationTargetLanguage);
    }

    [Fact]
    public void Stop_after_silence_translation_has_its_own_keys_and_reads_dictation_when_unset()
    {
        var storage = Storage();
        Assert.True(storage.TranslationSilenceAutoStopEnabled);
        Assert.Equal(5, storage.TranslationSilenceAutoStopSeconds);

        storage.DictationSilenceAutoStopSeconds = 7;
        Assert.Equal(7, storage.TranslationSilenceAutoStopSeconds);

        storage.TranslationSilenceAutoStopEnabled = false;
        storage.TranslationSilenceAutoStopSeconds = 3;
        Assert.False(storage.TranslationSilenceAutoStopEnabled);
        Assert.Equal(3, storage.TranslationSilenceAutoStopSeconds);
        Assert.True(storage.DictationSilenceAutoStopEnabled);
        Assert.Equal(7, storage.DictationSilenceAutoStopSeconds);

        storage.TranslationSilenceAutoStopSeconds = 60;
        Assert.Equal(10, storage.TranslationSilenceAutoStopSeconds);
    }

    [Fact]
    public void Pair_normalizes_codes_and_never_has_two_equal_languages()
    {
        var pair = Pair("en-US", "ua");
        Assert.Equal("en-uk", pair.Id);
        Assert.Equal(["en", "uk"], pair.Codes);
        Assert.Equal("uk", Pair("en", "en").LanguageB);
        Assert.Equal("en", Pair("uk", "uk").LanguageB);
        Assert.Equal("custom", new TranslationLanguagePair("en", "uk", " custom ").Id);
        Assert.True(pair.Contains("UK"));
        Assert.False(pair.Contains("pl"));
        Assert.Equal("en", pair.Opposite("uk-UA"));
        Assert.Null(pair.Opposite("pl"));
        Assert.True(pair.HasSameLanguages(Pair("uk", "en")));
    }

    [Fact]
    public void Stored_pairs_round_trip_as_json_objects_and_are_sanitized()
    {
        var storage = Storage();
        storage.TranslationLanguagePairs = [Pair("en", "uk"), Pair("uk", "en"), Pair("de", "pl")];
        var json = JsonNode.Parse(File.ReadAllText(FilePath))!["translationLanguagePairs"]!.AsArray();
        Assert.Equal(2, json.Count);
        Assert.Equal("en-uk", (string?)json[0]!["id"]);
        Assert.Equal([Pair("en", "uk"), Pair("de", "pl")], SettingsStore.Load(FilePath).TranslationLanguagePairs);

        storage.TranslationLanguagePairs = [];
        Assert.Equal([TranslationLanguagePair.DefaultPair], storage.TranslationLanguagePairs);
        Assert.Equal("uk-en", storage.DefaultTranslationLanguagePairId);
    }

    [Fact]
    public void Iso_codes_outside_the_cloud_list_are_kept_and_junk_is_refused()
    {
        Assert.Equal("mt", SupportedLanguage.NormalizedIsoCode("MT-mt"));
        Assert.Equal("uk", SupportedLanguage.NormalizedIsoCode("ua"));
        Assert.Null(SupportedLanguage.NormalizedIsoCode("invalid"));
        Assert.Null(SupportedLanguage.NormalizedIsoCode("q1"));
        Assert.Null(SupportedLanguage.NormalizedIsoCode(" "));
        Assert.Null(SupportedLanguage.NormalizedIsoCode(null));
    }
}
