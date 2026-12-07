using System.Text.Json;
using System.Text.Json.Serialization;

namespace Diduny.Win.Core.Typing.Pages;

// Port of: TypingDecision.Kind (Packages/PapugaKit/Sources/PapugaKit/Engine/TypingDecisionLog.swift)
public enum TypingDecisionKind
{
    Hint,
    Replaced,
    Undone,
}

// Port of: TypingDecision.Origin (Packages/PapugaKit/Sources/PapugaKit/Engine/TypingDecisionLog.swift)
public enum TypingDecisionOrigin
{
    Layout,
    Spelling,
    Rule,
}

// Port of: TypingDecision (Packages/PapugaKit/Sources/PapugaKit/Engine/TypingDecisionLog.swift), the row the
// Decisions tab shows. S2 ports the log itself (TypingDecisionLog); this is the page's view of one row.
/// <summary>One decision. <paramref name="AppId"/>: the image name (<c>code.exe</c>); <paramref name="Confidence"/>: 0-1.</summary>
public sealed record TypingDecisionItem(
    Guid Id,
    DateTimeOffset Timestamp,
    TypingDecisionKind Kind,
    TypingDecisionOrigin? Origin,
    string Original,
    string Converted,
    string? AppId,
    double? Confidence);

// Port of: TypingDecisionCounts (Packages/PapugaKit/Sources/PapugaKit/Engine/TypingDecisionLog.swift)
public readonly record struct TypingDecisionCounts(int Signals, int Replaced, int Hints, int Undone)
{
    public static TypingDecisionCounts Of(IReadOnlyCollection<TypingDecisionItem> decisions)
    {
        ArgumentNullException.ThrowIfNull(decisions);
        return new(
            decisions.Count,
            decisions.Count(d => d.Kind == TypingDecisionKind.Replaced),
            decisions.Count(d => d.Kind == TypingDecisionKind.Hint),
            decisions.Count(d => d.Kind == TypingDecisionKind.Undone));
    }
}

/// <summary>Where the Decisions tab reads the log (works with the engine off). Never logs the words.</summary>
public interface ITypingDecisionSource
{
    /// <summary>Newest first.</summary>
    IReadOnlyList<TypingDecisionItem> Load();

    /// <summary>Deletes the decisions, the undos and their daily counts.</summary>
    void Clear();
}

// Port of: TypingDecisionLog.clear (Packages/PapugaKit/Sources/PapugaKit/Engine/TypingDecisionLog.swift)
/// <summary>
/// The engine's <c>Typing\</c> folder (spec 13 section 15). <see cref="Clear"/> deletes the three history files.
/// INTEGRATION (P8): the host passes S2's <c>TypingDecisionLog.Load</c> mapped to <see cref="TypingDecisionItem"/>.
/// </summary>
public sealed class TypingDecisionFolder(string directory, Func<string, IReadOnlyList<TypingDecisionItem>> load) : ITypingDecisionSource
{
    public static readonly IReadOnlyList<string> FileNames =
        ["auto-fix-decisions.jsonl", "auto-fix-decision-aggregates.json", "replacement-history.jsonl"];

    public string Directory => directory;

    public IReadOnlyList<TypingDecisionItem> Load() => load(directory);

    public void Clear()
    {
        foreach (var name in FileNames)
        {
            try
            {
                File.Delete(Path.Combine(directory, name));
            }
            catch (IOException)
            {
                // Mac: try? removeItem. A file in use stays.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

/// <summary>
/// A JSON array of <see cref="TypingDecisionItem"/> (camelCase, kinds and origins as lowercase names), for the demo
/// harness and the tests until S2's log reader is merged.
/// </summary>
public static class TypingDecisionFixture
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static IReadOnlyList<TypingDecisionItem> Parse(string json) =>
        [.. (JsonSerializer.Deserialize<List<TypingDecisionItem>>(json, Options) ?? []).OrderByDescending(d => d.Timestamp)];

    public static string Serialize(IEnumerable<TypingDecisionItem> items) => JsonSerializer.Serialize(items, Options);

    /// <summary>Reads <c>decisions.fixture.json</c> in <paramref name="directory"/>; empty when it is missing or unreadable.</summary>
    public static IReadOnlyList<TypingDecisionItem> LoadFolder(string directory)
    {
        var path = Path.Combine(directory, "decisions.fixture.json");
        try
        {
            return File.Exists(path) ? Parse(File.ReadAllText(path)) : [];
        }
        catch (JsonException)
        {
            return [];
        }
        catch (IOException)
        {
            return [];
        }
    }
}

// Port of: VocabularyDecisionsModel (Diduny/Features/Settings/Vocabulary/VocabularyDecisionsModel.swift)
/// <summary>Vocabulary > Decisions: filters, cards and row actions. Everything shown stays on the PC.</summary>
public sealed class VocabularyDecisionsModel(ITypingDecisionSource source, ITypingWordLists lists, Func<DateTimeOffset>? now = null)
{
    public enum Period
    {
        Today,
        Week,
        Month,
        AllTime,
    }

    public enum KindFilter
    {
        All,
        Hints,
        Replacements,
        Undone,
    }

    /// <summary>The list shows at most this many rows.</summary>
    public const int MaxRows = 200;

    private readonly Func<DateTimeOffset> clock = now ?? (() => DateTimeOffset.Now);

    public Period SelectedPeriod { get; set; } = Period.Month;

    public KindFilter SelectedKind { get; set; } = KindFilter.All;

    public string Search { get; set; } = string.Empty;

    public IReadOnlyList<TypingDecisionItem> Decisions { get; private set; } = [];

    public void Reload() => Decisions = source.Load();

    /// <summary>The period's decisions before the kind filter and the search; the cards count these.</summary>
    public IReadOnlyList<TypingDecisionItem> InPeriod => PeriodStart is { } start ? [.. Decisions.Where(d => d.Timestamp >= start)] : Decisions;

    public TypingDecisionCounts Counts => TypingDecisionCounts.Of(InPeriod);

    public int ReplacedPercent => Percent(Counts.Replaced);

    public int HintsPercent => Percent(Counts.Hints);

    public IReadOnlyList<TypingDecisionItem> Visible
    {
        get
        {
            var query = Search.Trim();
            return
            [
                .. InPeriod.Where(d => SelectedKind switch
                {
                    KindFilter.Hints => d.Kind == TypingDecisionKind.Hint,
                    KindFilter.Replacements => d.Kind == TypingDecisionKind.Replaced,
                    KindFilter.Undone => d.Kind == TypingDecisionKind.Undone,
                    _ => true,
                })
                .Where(d => query.Length == 0
                    || d.Original.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                    || d.Converted.Contains(query, StringComparison.CurrentCultureIgnoreCase)),
            ];
        }
    }

    private DateTimeOffset? PeriodStart
    {
        get
        {
            var current = clock();
            return SelectedPeriod switch
            {
                Period.Today => new DateTimeOffset(current.Date, current.Offset),
                Period.Week => current.AddDays(-7),
                Period.Month => current.AddMonths(-1),
                _ => null,
            };
        }
    }

    /// <summary>A rule shows for a layout or spelling fix that has none yet; a decision made by a rule already is one.</summary>
    public bool CanMakeRule(TypingDecisionItem decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return decision.Kind != TypingDecisionKind.Undone && decision.Origin != TypingDecisionOrigin.Rule
            && !lists.CustomReplaceRules.Any(r => string.Equals(r.Source, decision.Original, StringComparison.CurrentCultureIgnoreCase));
    }

    public void MakeRule(TypingDecisionItem decision)
    {
        if (CanMakeRule(decision))
        {
            lists.AddReplacement(decision.Original, decision.Converted);
        }
    }

    public bool CanNeverFix(TypingDecisionItem decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return !lists.NeverFixWords.Any(w => string.Equals(w, decision.Original, StringComparison.CurrentCultureIgnoreCase));
    }

    public void NeverFix(TypingDecisionItem decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        lists.AddNeverFixWord(decision.Original);
    }

    public void Clear()
    {
        source.Clear();
        Reload();
    }

    private int Percent(int part)
    {
        var total = Counts.Signals;
        return total == 0 ? 0 : (int)Math.Round((double)part / total * 100, MidpointRounding.AwayFromZero);
    }
}
