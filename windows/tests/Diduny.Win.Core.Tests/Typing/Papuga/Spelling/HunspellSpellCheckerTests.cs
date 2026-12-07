using Diduny.Win.Core.Typing.Papuga.Spelling;

namespace Diduny.Win.Core.Tests.Typing.Papuga.Spelling;

/// <summary>The bundled Hunspell authority for en and uk (spec 13 section 4.4, S1 step 4).</summary>
public sealed class HunspellSpellCheckerTests
{
    private static readonly HunspellSpellChecker Checker = HunspellSpellChecker.Shared;

    [Theory]
    [InlineData("привіт", "uk")]
    [InlineData("Привіт", "uk")]
    [InlineData("п'ять", "uk")]
    [InlineData("пʼять", "uk")]
    [InlineData("сімʼя", "uk")]
    [InlineData("сім'я", "uk")]
    [InlineData("дякую", "uk")]
    [InlineData("hello", "en")]
    [InlineData("world", "en")]
    [InlineData("Hello", "en")]
    public void Real_words_are_correct(string word, string language) =>
        Assert.False(Checker.IsMisspelled(word, language));

    /// <summary>The calibration probes of HybridSpellChecker.systemDictionaryIsReliable.</summary>
    [Theory]
    [InlineData("жцщфґк", "uk")]
    [InlineData("qxzvjk", "en")]
    [InlineData("ghbdsn", "en")]
    [InlineData("руддщ", "uk")]
    public void Nonsense_and_calibration_tokens_are_misspelled(string word, string language) =>
        Assert.True(Checker.IsMisspelled(word, language));

    /// <summary>The embedded dictionaries are the pinned upstream bytes (Dictionaries/NOTICE.md).</summary>
    [Theory]
    [InlineData("uk_UA.aff", "2219dd15e9802adebc45722c60943b1472640260491af38dd3e43b07e75585e6")]
    [InlineData("uk_UA.dic", "2e5a9e67be63bdb089b3459addb5d71113319d13768e277bcae20f3cc1ad5a93")]
    [InlineData("en_US.aff", "e746c882dd6f303c2c46e7452804b9201115a6942cfeb15f18f8edf774d2e24e")]
    [InlineData("en_US.dic", "f0b1a234bd178bdd01875b2a392a9647f888b8fe879f79c52aae62c2759b3647")]
    public void Embedded_dictionaries_are_the_pinned_files(string file, string sha256)
    {
        using var stream = Diduny.Win.Core.Typing.Papuga.Data.PapugaResources.Open("Hunspell." + file);

        Assert.NotNull(stream);
        Assert.Equal(sha256, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream)));
    }

    [Fact]
    public void Supports_en_and_uk_on_the_base_code()
    {
        Assert.True(Checker.Supports("en"));
        Assert.True(Checker.Supports("en_US"));
        Assert.True(Checker.Supports("uk-UA"));
        Assert.False(Checker.Supports("ru"));
        Assert.False(Checker.Supports(string.Empty));
    }

    [Fact]
    public void Unsupported_language_has_no_guesses() => Assert.Empty(Checker.Guesses("anything", "fr"));

    [Fact]
    public void Guesses_include_the_intended_word()
    {
        Assert.Contains("hello", Checker.Guesses("helo", "en"));
        Assert.Contains("привіт", Checker.Guesses("привт", "uk"));
    }
}
