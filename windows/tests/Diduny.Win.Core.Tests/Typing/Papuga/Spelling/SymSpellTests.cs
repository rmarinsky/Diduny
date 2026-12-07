using System.Diagnostics;
using Diduny.Win.Core.Typing.Papuga.Spelling;

namespace Diduny.Win.Core.Tests.Typing.Papuga.Spelling;

// Port of: SymSpellTests (Packages/PapugaKit/Tests/PapugaKitTests/SymSpellTests.swift)
public sealed class SymSpellTests(ITestOutputHelper output)
{
    private static SymSpell Sample()
    {
        var s = new SymSpell(maxDictionaryEditDistance: 2, prefixLength: 7);
        s.Load([
            ("hello", 100), ("help", 80), ("hell", 50), ("shell", 30),
            ("world", 90), ("word", 40), ("work", 20), ("привіт", 70), ("привид", 25),
        ]);
        return s;
    }

    [Fact]
    public void DamerauLevenshtein_handles_transposition_and_edits()
    {
        static int Dl(string a, string b) => SymSpell.DamerauLevenshtein(a, b);

        Assert.Equal(0, Dl("hello", "hello"));
        Assert.Equal(1, Dl("helo", "hello"));   // one insertion
        Assert.Equal(1, Dl("wrold", "world"));  // adjacent transposition (Damerau)
        Assert.Equal(1, Dl("abc", "abd"));      // one substitution
        Assert.Equal(3, Dl(string.Empty, "abc"));
    }

    [Fact]
    public void Lookup_ranks_by_distance_then_frequency()
    {
        var r = Sample().Lookup("helo", maxEditDistance: 2, max: 5);

        Assert.NotEmpty(r);

        // hello (d1, freq100) beats hell (d1, freq50); both beat the d2 options.
        Assert.Equal("hello", r[0].Term);
        Assert.Equal(1, r[0].Distance);
        Assert.Contains(r, s => s.Term == "hell" && s.Distance == 1);
    }

    [Fact]
    public void Lookup_catches_transposition()
    {
        var r = Sample().Lookup("wrold", maxEditDistance: 2, max: 3);

        Assert.Equal("world", r[0].Term);
        Assert.Equal(1, r[0].Distance);
    }

    [Fact]
    public void Lookup_exact_match_is_distance_zero()
    {
        var r = Sample().Lookup("hello", maxEditDistance: 2);

        Assert.Equal(new SymSpellSuggestion("hello", 0, 100), r[0]);
    }

    [Fact]
    public void Lookup_works_for_cyrillic()
    {
        var r = Sample().Lookup("привт", maxEditDistance: 2, max: 3); // missing и

        Assert.Contains(r, s => s.Term == "привіт");
    }

    [Fact]
    public void Lookup_returns_empty_for_far_input() =>
        Assert.Empty(Sample().Lookup("xyzzyx", maxEditDistance: 2));

    // Perf (gated): the ~µs/word promise.
    [Fact]
    public void Bench_lookup_throughput()
    {
        if (Environment.GetEnvironmentVariable("PAPUGA_BENCH") != "1")
        {
            Assert.Skip("set PAPUGA_BENCH=1 to run perf benchmarks");
        }

        var s = new SymSpell(maxDictionaryEditDistance: 2, prefixLength: 7);

        // 20k varied deterministic pseudo-words (LCG).
        const string alphabet = "abcdefghijklmnopqrstuvwxyz";
        var seed = 0x9E3779B97F4A7C15UL;
        ulong Next()
        {
            seed = unchecked((seed * 6364136223846793005UL) + 1442695040888963407UL);
            return seed;
        }

        var entries = new List<(string, int)>();
        var seen = new HashSet<string>();
        while (entries.Count < 20_000)
        {
            var length = 4 + (int)(Next() % 6);
            var word = string.Concat(Enumerable.Range(0, length).Select(_ => alphabet[(int)(Next() % 26)]));
            if (seen.Add(word))
            {
                entries.Add((word, (int)(Next() % 50) + 1));
            }
        }

        var build = Stopwatch.StartNew();
        s.Load(entries);
        output.WriteLine($"BENCH| SymSpell build: {s.WordCount} words, {s.DeleteEntryCount} delete keys, {build.ElapsedMilliseconds} ms");

        var probes = entries.Take(2000).Select(entry =>
        {
            var last = entry.Item1[^1];
            return entry.Item1[..^1] + alphabet[(last + 1) % 26];
        }).ToList();
        var lookup = Stopwatch.StartNew();
        var hits = probes.Count(p => s.Lookup(p, maxEditDistance: 2, max: 3).Count > 0);
        var microsPerWord = lookup.Elapsed.TotalMicroseconds / probes.Count;
        output.WriteLine($"BENCH| SymSpell lookup: {probes.Count} probes, {microsPerWord:F1} µs/word avg, {hits} hits");

        Assert.True(microsPerWord < 1500);
    }
}
