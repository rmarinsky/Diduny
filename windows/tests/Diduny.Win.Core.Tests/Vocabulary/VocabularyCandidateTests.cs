using Diduny.Win.Core.Vocabulary;

namespace Diduny.Win.Core.Tests.Vocabulary;

// Port of: VocabularyCandidateTests (Packages/PapugaKit/Tests/PapugaKitTests/VocabularyCandidateTests.swift)
public sealed class VocabularyCandidateTests
{
    [Theory]
    [InlineData("Supabase")]
    [InlineData("yoy")]
    [InlineData("Хрещатик")]
    [InlineData("п'ять")]
    [InlineData("Supabase,")]
    public void Words_pass(string word) => Assert.True(VocabularyCandidate.IsCandidate(word), word);

    [Theory]
    [InlineData("a")]
    [InlineData("abc123")]
    [InlineData("me@example.com")]
    [InlineData("https://x.io")]
    [InlineData("example.com")]
    [InlineData("#tag")]
    [InlineData("$HOME")]
    [InlineData("bcdfgh")]
    [InlineData("averyveryverylongwordindeed")]
    public void Non_words_fail(string token) => Assert.False(VocabularyCandidate.IsCandidate(token), token);

    // Windows-only: Swift counts grapheme clusters. A decomposed "й" (и + U+0306) is one character and a letter.
    [Fact]
    public void Combining_marks_count_as_one_letter()
    {
        Assert.True(VocabularyCandidate.IsCandidate("край"));
        Assert.True(VocabularyCandidate.IsCandidate("здоровʼя"));
        Assert.False(VocabularyCandidate.IsCandidate("can''t"));
    }
}
