namespace Diduny.Win.Core.Typing.Papuga;

// Port of: TypingDecision (Packages/PapugaKit/Sources/PapugaKit/Engine/TypingDecisionLog.swift)
/// <summary>One row of the Decisions tab (spec 13 section 11.3). Labels are the UI's job.</summary>
/// <param name="Origin">Null for an undo, which the history does not tag.</param>
/// <param name="AppId">Windows: the process image name (Mac <c>bundleID</c>).</param>
/// <param name="Confidence">0...1; null when the engine did not score it.</param>
public sealed record TypingDecision(
    Guid Id,
    DateTimeOffset Timestamp,
    TypingDecisionKind Kind,
    TypingDecisionOrigin? Origin,
    string Original,
    string Converted,
    string? AppId,
    double? Confidence);

// Port of: TypingDecision.Kind
public enum TypingDecisionKind
{
    Hint,
    Replaced,
    Undone,
}

// Port of: TypingDecision.Origin
public enum TypingDecisionOrigin
{
    Layout,
    Spelling,
    Rule,
}

// Port of: TypingDecisionCounts (Packages/PapugaKit/Sources/PapugaKit/Engine/TypingDecisionLog.swift)
public sealed record TypingDecisionCounts
{
    public TypingDecisionCounts(IReadOnlyCollection<TypingDecision> decisions)
    {
        Signals = decisions.Count;
        Replaced = decisions.Count(d => d.Kind == TypingDecisionKind.Replaced);
        Hints = decisions.Count(d => d.Kind == TypingDecisionKind.Hint);
        Undone = decisions.Count(d => d.Kind == TypingDecisionKind.Undone);
    }

    public int Signals { get; }

    public int Replaced { get; }

    public int Hints { get; }

    public int Undone { get; }
}

// Port of: TypingDecisionLog (Packages/PapugaKit/Sources/PapugaKit/Engine/TypingDecisionLog.swift)
/// <summary>Reads and clears the decision log in the engine's folder, so the page works while the engine is off.</summary>
public static class TypingDecisionLog
{
    /// <summary>Newest first: shown decisions (a proposal or a completed fix) and the fixes the user undid.</summary>
    public static IReadOnlyList<TypingDecision> Load(string directory)
    {
        var observations = AutoFixDecisionHistoryStore.ReadEntries(Path.Combine(directory, AutoFixDecisionHistoryStore.DecisionsFileName));
        var history = ReadHistory(Path.Combine(directory, ReplacementHistoryStore.FileName));

        var decisions = observations
            .Where(o => o.IsDisplayableHistorySignal && o.SelectedCandidate is not null)
            .Select(o => new TypingDecision(
                o.Id,
                o.Timestamp,
                o.Outcome == AutoFixDecisionOutcome.Proposed ? TypingDecisionKind.Hint : TypingDecisionKind.Replaced,
                o.Outcome == AutoFixDecisionOutcome.RuleApplied || o.CandidateOrigin == AutoFixDecisionCandidateOrigin.CustomRule
                    ? TypingDecisionOrigin.Rule
                    : o.CandidateOrigin == AutoFixDecisionCandidateOrigin.Spelling ? TypingDecisionOrigin.Spelling : TypingDecisionOrigin.Layout,
                o.Source,
                o.SelectedCandidate!,
                o.BundleId,
                o.ResolvedConfidence));
        var undone = history
            .Where(e => e.Kind == ReplacementHistoryKind.AutoFixUndone)
            .Select(e => new TypingDecision(e.Id, e.Timestamp, TypingDecisionKind.Undone, null, e.Original, e.Converted, e.AppId, null));
        return [.. decisions.Concat(undone).OrderByDescending(d => d.Timestamp)];
    }

    /// <summary>Deletes the stored decisions, undos and their daily counts. A running engine keeps its in-memory copy
    /// until it restarts.</summary>
    public static void Clear(string directory)
    {
        foreach (var name in new[] { AutoFixDecisionHistoryStore.DecisionsFileName, AutoFixDecisionHistoryStore.AggregatesFileName, ReplacementHistoryStore.FileName })
        {
            try
            {
                File.Delete(Path.Combine(directory, name));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Mac: `try? removeItem`.
            }
        }
    }

    private static List<ReplacementHistoryEntry> ReadHistory(string path)
    {
        try
        {
            return File.Exists(path)
                ? [.. File.ReadAllText(path).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(ReplacementHistoryEntry.FromJsonLine).OfType<ReplacementHistoryEntry>()]
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
