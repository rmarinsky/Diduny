using Diduny.Win.Core.Typing.Papuga.Data;
using Diduny.Win.Core.Typing.Papuga.Spelling;

namespace Diduny.Win.Core.Tests.Typing.Papuga.Spelling;

// Port of: the DictionaryBuilder and bundled-data tests of HybridDictionaryTests
// (Packages/PapugaKit/Tests/PapugaKitTests/Benchmarks/HybridDictionaryTests.swift), plus the S1 data checks.
public sealed class DictionaryBuilderTests
{
    /// <summary>Sizes reflect the filtered lists (FrequencyWords/NOTICE.md).</summary>
    [Fact]
    public void Bundled_frequency_dictionaries_load()
    {
        Assert.True(DictionaryBuilder.LoadBundledBase("uk").Count > 25_000);
        Assert.True(DictionaryBuilder.LoadBundledBase("en").Count > 34_000);
    }

    /// <summary>The `#` comment markers in the hand-edited supplement must not become dictionary words.</summary>
    [Fact]
    public void Bundled_base_skips_comment_lines()
    {
        var uk = DictionaryBuilder.LoadBundledBase("uk");

        Assert.DoesNotContain(uk, entry => entry.Word.StartsWith('#'));
        Assert.DoesNotContain(uk, entry => entry.Word.Length == 0);
    }

    [Fact]
    public void Builder_parse()
    {
        var parsed = DictionaryBuilder.Parse("hello 100\nworld 50\nlone\n");

        Assert.Equal(3, parsed.Count);
        Assert.Equal(("hello", 100), parsed[0]);
        Assert.Equal(("lone", 1), parsed[2]); // no count → 1
    }

    [Fact]
    public void Builder_parse_reads_crlf_like_lf()
    {
        Assert.Equal(DictionaryBuilder.Parse("hello 100\nlone\n"), DictionaryBuilder.Parse("hello 100\r\nlone\r\n"));
    }

    [Fact]
    public void Builder_learned_frequencies_normalize_and_count_per_language()
    {
        var learned = DictionaryBuilder.LearnedFrequencies([("Дев", "uk"), ("дев.", "uk"), ("дев", "uk"), ("hello", "en")]);
        var uk = learned["uk"].ToDictionary(entry => entry.Word, entry => entry.Count);

        Assert.Equal(3, uk["дев"]); // Дев / дев. / дев all normalize together
        Assert.Equal("hello", learned["en"][0].Word);
    }

    [Fact]
    public void Builder_build_combines_base_and_learned_with_weight()
    {
        var indexes = DictionaryBuilder.Build(
            new Dictionary<string, IReadOnlyList<(string, int)>> { ["uk"] = [("привіт", 1)] },
            new Dictionary<string, IReadOnlyList<(string, int)>> { ["uk"] = [("дев", 1)] },
            learnedWeight: 1000);
        var uk = indexes["uk"];

        Assert.Equal(1, uk.Words["привіт"]);
        Assert.Equal(1000, uk.Words["дев"]); // learned weighted up
    }

    /// <summary>The upstream list has zero apostrophe forms; the supplement supplies them.</summary>
    [Fact]
    public void Supplement_supplies_apostrophe_forms()
    {
        var words = DictionaryBuilder.LoadBundledBase("uk").Select(entry => entry.Word).ToHashSet();
        foreach (var word in new[] { "п'ять", "м'ясо", "об'єкт", "сім'я", "здоров'я", "ім'я", "комп'ютер" })
        {
            Assert.True(words.Contains(word), $"{word} missing from the bundled uk vocabulary");
        }
    }

    /// <summary>The regenerated list must not readmit Russian as valid Ukrainian.</summary>
    [Fact]
    public void Ukrainian_list_no_longer_carries_russian()
    {
        var words = DictionaryBuilder.LoadBundledBase("uk").Select(entry => entry.Word).ToHashSet();
        foreach (var word in new[] { "что", "это", "если", "тебя", "ничего", "пожалуйста" })
        {
            Assert.False(words.Contains(word), $"{word} is Russian and must not be in the uk list");
        }

        foreach (var word in new[] { "так", "він", "тебе", "привіт", "дякую" })
        {
            Assert.True(words.Contains(word), $"{word} was over-filtered out of the uk list");
        }
    }

    /// <summary>S1 verify (spec 13 section 18.2): the uk base is 27,683 list words + the supplement. The spec says 171
    /// for the supplement: that is its line count; 25 of the lines are comments or blank, so it has 146 words.</summary>
    [Fact]
    public void Ukrainian_base_has_the_list_and_the_supplement()
    {
        var ukList = DictionaryBuilder.Parse(PapugaResources.ReadText(PapugaResources.FrequencyUkrainian)!);
        var supplement = DictionaryBuilder.Parse(PapugaResources.ReadText(PapugaResources.FrequencyUkrainianSupplement)!);
        var en = DictionaryBuilder.Parse(PapugaResources.ReadText(PapugaResources.FrequencyEnglish)!);

        Assert.Equal(27_683, ukList.Count);
        Assert.Equal(146, supplement.Count);
        Assert.Equal(36_179, en.Count);
        Assert.Equal(27_683 + 146, DictionaryBuilder.LoadBundledBase("uk").Count);

        var index = DictionaryBuilder.Build(
            new Dictionary<string, IReadOnlyList<(string, int)>> { ["uk"] = DictionaryBuilder.LoadBundledBase("uk") },
            new Dictionary<string, IReadOnlyList<(string, int)>>())["uk"];
        var distinct = ukList.Concat(supplement).Select(entry => entry.Word.ToLowerInvariant()).Distinct().Count();
        Assert.Equal(distinct, index.WordCount);
    }

    /// <summary>The embedded files are the Mac files (spec 13 section 4.2): SHA-256 of their LF content.</summary>
    [Theory]
    [InlineData(PapugaResources.FrequencyEnglish)]
    [InlineData(PapugaResources.FrequencyUkrainian)]
    [InlineData(PapugaResources.FrequencyUkrainianSupplement)]
    [InlineData(PapugaResources.FrequencyNotice)]
    [InlineData(PapugaResources.ProtectedLexiconCore)]
    public void Embedded_data_files_are_the_mac_files(string name)
    {
        var dot = name.IndexOf('.', StringComparison.Ordinal);
        var mac = Path.Combine(RepoRoot(), "Packages", "PapugaKit", "Sources", "PapugaKit", "Resources", name[..dot], name[(dot + 1)..]);
        var macText = File.ReadAllText(mac).Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.Equal(macText, PapugaResources.ReadText(name)!.Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.Equal(64, PapugaResources.Sha256Lf(name)!.Length);
    }

    internal static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "Packages", "PapugaKit")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Packages/PapugaKit not found.");
    }
}
