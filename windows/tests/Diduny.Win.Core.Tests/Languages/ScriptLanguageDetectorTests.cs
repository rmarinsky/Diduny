using Diduny.Win.Core.Languages;

namespace Diduny.Win.Core.Tests.Languages;

// Port of: InplaceTranslationDirectionTests and InplaceTranslationPairDirectionTests (T5-IP-09)
// (DidunyTests/InplaceTranslationTests.swift). The Mac uses NLLanguageRecognizer; Windows uses the script rule of
// spec 02 section 3.3, so the other tests here cover that rule.
public sealed class ScriptLanguageDetectorTests
{
    private static readonly TranslationLanguagePair EnUk = new("en", "uk");

    [Fact]
    public void EnglishTextGoesToUkrainian()
    {
        var (source, target) = ScriptLanguageDetector.Direction("Good morning, how are you doing today?", EnUk);
        Assert.Equal("en", source);
        Assert.Equal("uk", target);
    }

    [Fact]
    public void UkrainianTextGoesToEnglish()
    {
        var (source, target) = ScriptLanguageDetector.Direction("Доброго ранку, як у тебе справи сьогодні?", EnUk);
        Assert.Equal("uk", source);
        Assert.Equal("en", target);
    }

    [Fact]
    public void T5_IP_09_DirectionFollowsPairEnPl()
    {
        var pair = new TranslationLanguagePair("en", "pl");
        Assert.Equal("pl", ScriptLanguageDetector.Direction("Good morning, how are you doing today?", pair).Target);
        Assert.Equal("en", ScriptLanguageDetector.Direction("Dzień dobry, jak się dzisiaj masz?", pair).Target);
    }

    [Fact]
    public void DefaultPairUkEnWorksBothWays()
    {
        var pair = TranslationLanguagePair.DefaultPair;
        Assert.Equal("en", ScriptLanguageDetector.Direction("Привіт", pair).Target);
        Assert.Equal("uk", ScriptLanguageDetector.Direction("Hello", pair).Target);
    }

    [Fact]
    public void MajorityScriptWinsInMixedText()
    {
        Assert.Equal("uk", ScriptLanguageDetector.Detect("Запусти deploy на сервері сьогодні", "en", "uk"));
        Assert.Equal("en", ScriptLanguageDetector.Detect("Please send the report to Олег", "en", "uk"));
    }

    [Fact]
    public void NoLettersIsATieAndGoesFromA()
    {
        Assert.Null(ScriptLanguageDetector.Detect("12:30 — 42!", "en", "uk"));
        Assert.Equal(("uk", "en"), ScriptLanguageDetector.Direction("12345", TranslationLanguagePair.DefaultPair));
    }

    [Fact]
    public void UkrainianAndRussianDifferByTheirOwnLetters()
    {
        Assert.Equal("uk", ScriptLanguageDetector.Detect("Їжак їсть яблуко", "ru", "uk"));
        Assert.Equal("ru", ScriptLanguageDetector.Detect("Съешь этих мягких булок", "uk", "ru"));
        Assert.Null(ScriptLanguageDetector.Detect("Мама мила раму", "uk", "ru"));
    }

    [Fact]
    public void GermanMarkersAgainstEnglish()
    {
        Assert.Equal("de", ScriptLanguageDetector.Detect("Schöne Grüße aus München", "en", "de"));
        Assert.Equal("en", ScriptLanguageDetector.Detect("Kind regards from Munich", "de", "en"));
    }

    [Fact]
    public void TextWithoutMarkersReadsAsTheLanguageWithoutMarkers()
    {
        // A (pl, en) pair: English text has no Polish letters, so it goes to Polish (not "tie → A").
        Assert.Equal("en", ScriptLanguageDetector.Detect("Good morning", "pl", "en"));
    }

    [Fact]
    public void SameScriptWithoutMarkersOnEitherSideIsATie()
    {
        Assert.Null(ScriptLanguageDetector.Detect("Hello world", "en", "nl"));
    }

    [Fact]
    public void OtherScriptsCountAgainstLatinAndCyrillic()
    {
        Assert.Equal("ja", ScriptLanguageDetector.Detect("おはようございます", "en", "ja"));
        Assert.Equal("en", ScriptLanguageDetector.Detect("Good morning", "en", "ja"));
    }
}
