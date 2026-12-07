using System.Text.Json;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Tests.TestSupport;
using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

/// <summary>One case of <c>shared/papuga/corpus.json</c> (spec 13 section 1.2).</summary>
internal sealed record CorpusCase(string Id, string Category, string Layer, string Expect, string WinKeys, string WinExpectedText, string WinExpectedLayout)
{
    private static readonly Lazy<IReadOnlyList<CorpusCase>> AllCases = new(Load);

    public static IReadOnlyList<CorpusCase> All => AllCases.Value;

    public static CorpusCase ById(string id) => All.First(c => c.Id == id);

    private static List<CorpusCase> Load()
    {
        var root = JsonNode.Parse(File.ReadAllText(SharedFiles.Path("papuga", "corpus.json")))!;
        return [.. root["cases"]!.AsArray().Select(node => new CorpusCase(
            (string)node!["id"]!,
            (string)node["category"]!,
            (string)node["layer"]!,
            (string)node["expect"]!,
            (string)node["winKeys"]!,
            (string)node["winExpectedText"]!,
            (string)node["winExpectedLayout"]!))];
    }
}

/// <summary>Collects one report row per evaluated case and writes <c>windows/artifacts/papuga-corpus-report.json</c>
/// after the class ran (spec 13 section 1.3 layer 2). Nothing is written while every row skipped.</summary>
public sealed class CorpusReport : IDisposable
{
    private readonly List<JsonObject> rows = [];

    public void Add(JsonObject row)
    {
        lock (rows)
        {
            rows.Add(row);
        }
    }

    public void Dispose()
    {
        if (rows.Count == 0)
        {
            return;
        }

        var repoDir = Directory.GetParent(SharedFiles.Path("papuga"))!.Parent!.FullName;
        var path = Path.Combine(repoDir, "windows", "artifacts", "papuga-corpus-report.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var report = new JsonObject { ["cases"] = new JsonArray([.. rows.OrderBy(r => (string?)r["id"], StringComparer.Ordinal)]) };
        File.WriteAllText(path, report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}

// Port of: AutoFixTypingCorpusTests.check, test_positiveCorpusTargetsAreExplicitlyAttested
// (Packages/PapugaKit/Tests/PapugaKitTests/AutoFixTypingCorpusTests.swift). Spec 13 section 1.3 layer 1: every
// layer=evaluator case is one theory row named by its id. The rows need S1's real inputs (CorpusEnvironment) and skip
// at run time until S1 is merged.
public sealed class CorpusTests(CorpusReport report) : IClassFixture<CorpusReport>
{
    private static readonly string[] EvaluatorCategories =
        ["punctuation", "typo", "common", "short", "long", "hyphen", "apostrophe", "capitalized", "negative", "protected"];

    /// <summary>
    /// Cases where the Windows spelling authority answers differently from the Mac one (spec 13 section 4.4, Q72). They
    /// still run and land in the report; the assertion is skipped with the reason.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> WindowsAuthorityDivergences = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // OPEN-QUESTION Q72: en_US Hunspell accepts "ks" (k/S plural); NSSpellChecker rejects it, so the Mac fixes [ks, → хліб.
        ["short.09"] = "Q72: Hunspell en_US accepts 'ks' (plural of k), NSSpellChecker does not; the source reads as an English word",
    };

    public static TheoryData<string> EvaluatorCaseIds =>
        [.. CorpusCase.All.Where(c => c.Layer == "evaluator").Select(c => c.Id)];

    [Fact]
    public void Corpus_has_272_evaluator_and_8_continuation_cases()
    {
        Assert.Equal(272, CorpusCase.All.Count(c => c.Layer == "evaluator"));
        Assert.Equal(8, CorpusCase.All.Count(c => c.Layer == "continuation"));
        Assert.Equal(155, CorpusCase.All.Count(c => c.Layer == "evaluator" && c.Expect == "replace"));
        Assert.Equal(117, CorpusCase.All.Count(c => c.Layer == "evaluator" && c.Expect == "keep"));
        Assert.Equal(272, EvaluatorCaseIds.Count);
    }

    /// <summary>Mac check(category): "A missing corpus category must not turn green".</summary>
    [Fact]
    public void Every_evaluator_category_has_cases()
    {
        foreach (var category in EvaluatorCategories)
        {
            Assert.Contains(CorpusCase.All, c => c.Layer == "evaluator" && c.Category == category);
        }

        Assert.All(CorpusCase.All.Where(c => c.Layer == "evaluator"), c => Assert.Contains(c.Category, EvaluatorCategories));
    }

    [Theory]
    [MemberData(nameof(EvaluatorCaseIds))]
    public void Evaluator_case(string id)
    {
        var tc = CorpusCase.ById(id);
        var environment = CorpusEnvironment.TryCreate(out var reason);
        Assert.SkipWhen(environment is null, reason);

        var actual = environment!.Evaluator().Evaluate(tc.WinKeys[..^1], environment.En, [environment.Uk], new AutoFixWordEvaluator.Configuration());
        report.Add(new JsonObject
        {
            ["id"] = tc.Id,
            ["expect"] = tc.Expect,
            ["actual"] = actual.Replacement is not null ? "replace"
                : actual.Disposition.Kind is AutoFixWordDispositionKind.SuggestLayout or AutoFixWordDispositionKind.SuggestSpelling
                    or AutoFixWordDispositionKind.SuggestCompound or AutoFixWordDispositionKind.FixSpelling ? "suggest" : "keep",
            ["candidate"] = actual.Selection?.Best.Candidate,
            ["disposition"] = actual.Disposition.ToString(),
            ["scoreOriginal"] = actual.ScoreOriginal,
            ["scoreCandidate"] = actual.EffectiveScore,
        });

        Assert.SkipWhen(WindowsAuthorityDivergences.TryGetValue(tc.Id, out var divergence), divergence ?? string.Empty);

        if (tc.Expect == "keep")
        {
            Assert.True(actual.Replacement is null, $"{tc.Id}: must preserve intentional input; got {actual.Disposition}");
            return;
        }

        Assert.True(
            actual.Replacement?.Candidate == tc.WinExpectedText[..^1],
            $"{tc.Id}: {actual.Disposition}; scores {actual.ScoreOriginal}/{actual.EffectiveScore}");
        Assert.Equal(tc.WinExpectedLayout, actual.Replacement!.TargetId);
        Assert.True(
            AutoFixDecision.ShouldBypassLayoutIncidentGrace(actual.Replacement.ScoreCandidate, hasVerifiedLayoutWord: true),
            $"{tc.Id}: an approved dictionary-backed correction must not wait for more words");
    }

    [Fact]
    public void Positive_corpus_targets_are_explicitly_attested()
    {
        var environment = CorpusEnvironment.TryCreate(out var reason);
        Assert.SkipWhen(environment is null, reason);
        foreach (var tc in CorpusCase.All.Where(c => c.Category != "continuous" && c.WinExpectedLayout == PapugaTestLayouts.UkId))
        {
            var core = new BufferedToken(tc.WinExpectedText[..^1]).Core;
            Assert.True(environment!.SpellChecker.IsExplicitlyKnown(core, "uk"), tc.Id);
        }
    }
}
