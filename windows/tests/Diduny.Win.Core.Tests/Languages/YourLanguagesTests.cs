using System.Text.Json.Nodes;
using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Tests.Languages;

// Port of: YourLanguagesTests (DidunyTests/YourLanguagesTests.swift).
// Not ported: the SettingsMigration tests (T5-MIG-18..22, readTimeEqualsMigration, migrationIdempotentAndNonDestructive,
// migrationKeepsImplicitPair): Windows has no Mac settings migration. fullName labels: language names are UI strings.
// voiceTranslationCommandPosition: spoken translation commands are P5.
public sealed class YourLanguagesTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "diduny-languages-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(dir, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private SettingsStore Storage() => SettingsStore.Load(FilePath);

    private JsonObject Raw() => JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();

    /// <summary>Writes raw keys into settings.json before the store loads it.</summary>
    private void Seed(JsonObject values)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(FilePath, values.ToJsonString());
    }

    private static JsonArray Pairs(params TranslationLanguagePair[] pairs) => [.. pairs.Select(p => (JsonNode)p.ToJson())];

    private static TranslationLanguagePair Pair(string a, string b) => new(a, b);

    private static YourLanguages Languages(params string[] codes) => YourLanguages.Create(codes)!;

    // MARK: Pure model

    [Fact]
    public void T5_LA_01_pairs_come_from_Your_languages_every_two_in_list_order()
    {
        Assert.Equal(["en-uk", "en-pl", "en-de", "uk-pl", "uk-de", "pl-de"], Languages("en", "uk", "pl", "de").Pairs.Select(p => p.Id));
        Assert.Equal(["en-uk"], Languages("en", "uk").Pairs.Select(p => p.Id));
        Assert.Empty(Languages("en").Pairs);
    }

    [Fact]
    public void Codes_are_normalized_and_deduplicated_an_empty_list_is_refused()
    {
        Assert.Equal(["en", "uk", "pl"], Languages(" EN ", "uk-UA", "ua", "en", "invalid", "pl_PL").Codes);
        Assert.Null(YourLanguages.Create([]));
        Assert.Null(YourLanguages.Create(["invalid", " "]));
    }

    [Fact]
    public void Maltese_outside_the_60_Cloud_languages_can_be_stored_but_forms_no_Cloud_pair()
    {
        var languages = Languages("en", "MT", "uk");
        Assert.Equal(["en", "mt", "uk"], languages.Codes);
        Assert.Equal(["en", "uk"], languages.TranslatableCodes);
        Assert.Equal(["en-uk"], languages.Pairs.Select(p => p.Id));

        var store = Storage();
        store.YourLanguages = ["en", "mt"];
        Assert.Equal(["en", "mt"], store.YourLanguages);
        Assert.Equal(["en", "mt"], Raw()["yourLanguages"]!.AsArray().Select(n => (string)n!));
    }

    [Fact]
    public void The_Cloud_normalizer_still_rejects_codes_outside_the_60()
    {
        Assert.Null(SupportedLanguage.NormalizedCode("mt"));
        Assert.Equal("uk", SupportedLanguage.NormalizedCode("ua"));
        Assert.Equal("uk", new TranslationLanguagePair("en", "mt").LanguageB);
    }

    [Fact]
    public void T5_LA_02_the_value_keeps_one_language_the_stored_list_may_be_emptied()
    {
        var one = Languages("en");
        Assert.Equal(["en"], one.Removing("en").Codes);
        Assert.Equal(["en", "pl"], one.Adding("pl").Codes);
        Assert.Equal(["en", "pl"], one.Adding("pl").Adding("EN").Codes);
        Assert.Equal(["pl"], one.Adding("pl").Removing("en").Codes);

        var store = Storage();
        store.YourLanguages = ["en"];
        store.YourLanguages = [];
        Assert.Empty(store.YourLanguages);
    }

    [Fact]
    public void T5_LA_03_the_default_target_falls_back_to_the_first_of_Your_languages()
    {
        var store = Storage();
        store.YourLanguages = ["en", "pl"];
        store.DefaultTranslationTargetLanguage = "pl";
        Assert.Equal("pl", store.DefaultTranslationTargetLanguage);

        store.YourLanguages = ["en"];
        Assert.Equal("en", store.DefaultTranslationTargetLanguage);
    }

    [Fact]
    public void T5_LA_04_the_pair_falls_back_to_the_first_pair_of_Your_languages()
    {
        var store = Storage();
        store.YourLanguages = ["en", "uk", "pl"];
        store.SelectTranslationPair(Pair("en", "pl"));
        Assert.Equal("en-pl", store.TranslationPair?.Id);

        store.YourLanguages = ["en", "uk"];
        Assert.Equal("uk-en", store.TranslationPair?.Id);

        store.YourLanguages = ["en"];
        Assert.Null(store.TranslationPair);
    }

    [Fact]
    public void Pair_labels_short_codes()
    {
        Assert.Equal("EN ↔ UK", Pair("en", "uk").ShortLabel);
        Assert.Equal("EN ⇄ UK", Pair("en", "uk").DisplayLabel);
        Assert.Equal("EN → UK", Pair("en", "uk").OneWayDisplayLabel);
    }

    // MARK: The one pair, shared by every place that edits it

    [Fact]
    public void T1_TM_01_Between_menu_rows_pairs_of_Your_languages_the_default_selected()
    {
        var store = Storage();
        store.YourLanguages = ["en", "uk", "pl", "de"];
        Assert.Equal(["uk-en", "en-pl", "en-de", "uk-pl", "uk-de", "pl-de"], store.OfferedTranslationPairs.Select(p => p.Id));
        var selected = store.TranslationPair!;
        Assert.Equal("uk-en", selected.Id);
        Assert.Equal("UK ↔ EN", selected.ShortLabel);
    }

    [Fact]
    public void T5_MD_07_picking_a_pair_not_stored_adds_it_every_reader_sees_the_same_pair()
    {
        var store = Storage();
        store.YourLanguages = ["en", "uk", "pl"];

        store.SelectTranslationPair(Pair("en", "pl"));
        Assert.Equal("en-pl", store.DefaultTranslationLanguagePairId);
        Assert.Equal(["uk-en", "en-pl"], store.TranslationLanguagePairs.Select(p => p.Id));
        Assert.Equal("en-pl", store.TranslationPair?.Id);
        Assert.Equal("en-pl", SettingsStore.Load(FilePath).TranslationPair?.Id);

        // The same pair in the other direction selects the stored one, without a duplicate.
        store.SelectTranslationPair(Pair("en", "uk"));
        Assert.Equal("uk-en", store.DefaultTranslationLanguagePairId);
        Assert.Equal(["uk-en", "en-pl"], store.TranslationLanguagePairs.Select(p => p.Id));
    }

    [Fact]
    public void A_picked_pair_adds_missing_languages_to_a_stored_Your_languages()
    {
        var store = Storage();
        store.YourLanguages = ["en", "uk"];
        store.SelectTranslationPair(Pair("en", "de"));
        Assert.Equal(["en", "uk", "de"], store.YourLanguages);
        Assert.Equal("en-de", store.TranslationPair?.Id);
    }

    [Fact]
    public void Picking_a_pair_keeps_Your_languages_derived_from_favorites()
    {
        Seed(new JsonObject { ["favoriteLanguages"] = new JsonArray("de", "fr") });
        var store = Storage();
        Assert.Equal(["de", "fr", "uk", "en"], store.YourLanguages);
        store.SelectTranslationPair(Pair("en", "pl"));
        Assert.Equal(["de", "fr", "uk", "en", "pl"], store.YourLanguages);
        Assert.Equal("en-pl", store.TranslationPair?.Id);
    }

    [Fact]
    public void A_stored_pair_keeps_its_direction_and_id_in_the_offered_list()
    {
        Seed(new JsonObject { ["translationLanguagePairs"] = Pairs(Pair("uk", "en"), Pair("de", "en")), ["defaultTranslationLanguagePairID"] = "de-en" });
        var store = Storage();
        Assert.Equal(["uk-en", "uk-de", "de-en"], store.OfferedTranslationPairs.Select(p => p.Id));
        Assert.Equal("de-en", store.TranslationPair?.Id);
        Assert.Equal("uk", store.DefaultTranslationTargetLanguage);
    }

    // MARK: Read-time defaults

    [Fact]
    public void Fresh_install_Your_languages_English_Ukrainian_target_English_pair_UK_EN()
    {
        var store = Storage();
        Assert.Equal(["en", "uk"], store.YourLanguages);
        Assert.Equal("en", store.DefaultTranslationTargetLanguage);
        Assert.Equal("uk-en", store.TranslationPair?.Id);
        Assert.False(Raw().ContainsKey("yourLanguages"));
        Assert.False(Raw().ContainsKey("defaultTranslationTargetLanguage"));
    }

    [Fact]
    public void The_default_target_setter_normalizes_and_adds_the_language_to_Your_languages()
    {
        var store = Storage();
        store.DefaultTranslationTargetLanguage = " FR ";
        Assert.Equal("fr", store.DefaultTranslationTargetLanguage);
        Assert.Equal(["en", "uk", "fr"], store.YourLanguages);

        store.DefaultTranslationTargetLanguage = "invalid";
        Assert.Equal("fr", store.DefaultTranslationTargetLanguage);
    }

    [Fact]
    public void Legacy_single_pair_keys_read_as_the_pair()
    {
        Seed(new JsonObject { ["translationLanguageA"] = "en", ["translationLanguageB"] = "pl" });
        Assert.Equal([Pair("en", "pl")], Storage().TranslationLanguagePairs);
    }

    [Fact]
    public void The_default_pair_keeps_its_direction()
    {
        var languages = Languages("en", "uk", "pl");
        var uaEn = TranslationLanguagePair.DefaultPair;
        var pair = languages.Pair(uaEn, [])!;
        Assert.True(pair.LanguageA == "uk" && pair.LanguageB == "en");
        Assert.Contains(languages.OfferedPairs([uaEn]), p => p.LanguageA == "uk" && p.LanguageB == "en");
        var chosen = languages.Pair(uaEn, [Pair("en", "uk")])!;
        Assert.Equal("en", chosen.LanguageA);
    }

    [Fact]
    public void Unset_pairs_read_as_the_default_pair()
    {
        var storage = Storage();
        Assert.Equal([TranslationLanguagePair.DefaultPair.Id], storage.TranslationLanguagePairs.Select(p => p.Id));
        Assert.Equal("uk", storage.TranslationPair?.LanguageA);
    }
}
