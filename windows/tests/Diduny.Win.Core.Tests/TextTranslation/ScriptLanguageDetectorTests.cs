using Diduny.Win.Core.TextTranslation;

namespace Diduny.Win.Core.Tests.TextTranslation;

/// <summary>Spec 02 section 3.3: script counts, then letters unique to one language; unknown → null.</summary>
public sealed class ScriptLanguageDetectorTests
{
    [Theory]
    [InlineData("Good morning, let's start the review.", "en")]
    [InlineData("Привіт, як справи?", "uk")]
    [InlineData("Їжак їсть яблуко", "uk")]
    [InlineData("Это съёмка", "ru")]
    [InlineData("Ўлада паўстала", "be")]
    [InlineData("Dzień dobry, proszę", "pl")]
    [InlineData("Schöne Grüße aus München", "de")]
    [InlineData("Mañana", "es")]
    [InlineData("Καλημέρα", "el")]
    [InlineData("שלום", "he")]
    [InlineData("안녕하세요", "ko")]
    [InlineData("こんにちは世界", "ja")]
    [InlineData("你好世界", "zh")]
    [InlineData("สวัสดี", "th")]
    public void Detects_the_language(string text, string expected) =>
        Assert.Equal(expected, ScriptLanguageDetector.Detect(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12345 !?")]
    [InlineData("добрий день")]
    [InlineData("café crème")]
    [InlineData("مرحبا")]
    public void Unknown_gives_null(string? text) => Assert.Null(ScriptLanguageDetector.Detect(text));

    [Fact]
    public void A_tie_between_unique_letters_is_unknown() => Assert.Null(ScriptLanguageDetector.Detect("її ыы"));

    [Fact]
    public void The_dominant_script_wins() => Assert.Equal("uk", ScriptLanguageDetector.Detect("Привіт усім у Zoom"));

    [Fact]
    public void Uppercase_unique_letters_count() => Assert.Equal("uk", ScriptLanguageDetector.Detect("ЇЖАК"));
}
