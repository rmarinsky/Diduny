namespace Diduny.Win.Core.Typing.Papuga;

// Port of: PersonalLayoutModel (Packages/PapugaKit/Sources/PapugaKit/Engine/PersonalLayoutModel.swift)
/// <summary>
/// A bounded, local word-pair/bigram model rebuilt from retained history. Scores influence ranking only: dictionary,
/// protected-word and mutation gates still apply. The Mac reads layouts through TIS; here <paramref name="layoutMap"/>
/// returns the character map of a layout id (null when not installed). Not a singleton: the host gives one instance
/// to the history store and the evaluator. Mac bug kept as is (spec 13 section 3.3, Q78): only entries with
/// <c>verificationSucceeded == true</c> teach, and Convert records null.
/// </summary>
public sealed class PersonalLayoutModel(Func<string, KeyboardLayoutMap?> layoutMap)
{
    private readonly Dictionary<Key, int> counts = [];
    private readonly Dictionary<Guid, IReadOnlyList<Key>> validatedPairs = [];
    private IReadOnlyList<Guid> historyIds = [];

    public int ValidatedEntryCount { get; private set; }

    public void ReplaceHistory(IReadOnlyList<ReplacementHistoryEntry> history)
    {
        var relevant = history
            .Where(e => e.Kind is ReplacementHistoryKind.ManualSwitch or ReplacementHistoryKind.AutoFixUndone)
            .OrderByDescending(e => e.Timestamp)
            .Take(2000)
            .ToList();
        var ids = relevant.Select(e => e.Id).ToList();
        if (ids.SequenceEqual(historyIds))
        {
            return;
        }

        historyIds = ids;
        var retained = ids.ToHashSet();
        foreach (var stale in validatedPairs.Keys.Where(k => !retained.Contains(k)).ToList())
        {
            validatedPairs.Remove(stale);
        }

        counts.Clear();
        var lastEpisode = new Dictionary<Key, Dictionary<string, DateTimeOffset>>();

        // An undo invalidates earlier positive evidence for that exact source/result.
        var reversals = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        foreach (var entry in relevant.Where(e => e.Kind == ReplacementHistoryKind.AutoFixUndone))
        {
            var originals = Words(entry.Original);
            var candidates = Words(entry.Converted);
            if (originals.Length != candidates.Length)
            {
                continue;
            }

            for (var i = 0; i < originals.Length; i++)
            {
                var key = ReversalKey(originals[i], candidates[i]);
                reversals[key] = reversals.TryGetValue(key, out var existing) && existing > entry.Timestamp ? existing : entry.Timestamp;
            }
        }

        for (var index = relevant.Count - 1; index >= 0; index--)
        {
            var entry = relevant[index];
            if (entry.Kind != ReplacementHistoryKind.ManualSwitch)
            {
                continue;
            }

            if (!validatedPairs.TryGetValue(entry.Id, out var keys))
            {
                keys = ValidatedKeys(entry);
                validatedPairs[entry.Id] = keys;
            }

            foreach (var key in keys)
            {
                if (reversals.TryGetValue(ReversalKey(key.Original, key.Candidate), out var reversed) && !(entry.Timestamp > reversed))
                {
                    continue;
                }

                var app = entry.AppId ?? string.Empty;
                if (!lastEpisode.TryGetValue(key, out var byApp))
                {
                    byApp = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
                    lastEpisode[key] = byApp;
                }

                if (byApp.TryGetValue(app, out var previous) && (entry.Timestamp - previous).TotalSeconds < 60)
                {
                    continue;
                }

                byApp[app] = entry.Timestamp;
                counts[key] = counts.GetValueOrDefault(key) + 2;
            }
        }
    }

    /// <summary>Three separated, verified episodes in this exact context can resolve a dictionary-valid layout tie.</summary>
    public bool HasContextPreference(string original, string candidate, string sourceId, string targetId, string? previousWord)
    {
        if (previousWord is null)
        {
            return false;
        }

        var key = new Key(original.ToLowerInvariant(), candidate.ToLowerInvariant(), sourceId, targetId, previousWord.ToLowerInvariant());
        return counts.GetValueOrDefault(key) >= 6;
    }

    public double Boost(string original, string candidate, string sourceId, string targetId, string? previousWord = null)
    {
        var key = new Key(original.ToLowerInvariant(), candidate.ToLowerInvariant(), sourceId, targetId, null);
        var count = counts.GetValueOrDefault(key);
        if (count < 3)
        {
            return 0;
        }

        var contextual = key with { PreviousWord = previousWord?.ToLowerInvariant() };
        var contextBonus = previousWord is not null && counts.GetValueOrDefault(contextual) >= 3 ? 0.03 : 0;
        return Math.Min(0.12, (0.02 * count) + contextBonus);
    }

    private List<Key> ValidatedKeys(ReplacementHistoryEntry entry)
    {
        if (entry.VerificationSucceeded != true
            || entry.OriginalTruncated || entry.ConvertedTruncated
            || entry.Original == entry.Converted
            || entry.SourceLayoutId is not { } sourceId || entry.TargetLayoutId is not { } targetId
            || sourceId == targetId
            || layoutMap(sourceId) is not { } source || layoutMap(targetId) is not { } target)
        {
            return [];
        }

        ValidatedEntryCount += 1;
        if (CharacterMapper.Convert(entry.Original, source, target) != entry.Converted)
        {
            return [];
        }

        var originals = Words(entry.Original);
        var candidates = Words(entry.Converted);
        if (originals.Length != candidates.Length)
        {
            return [];
        }

        var keys = new List<Key>();
        for (var index = 0; index < originals.Length; index++)
        {
            var original = originals[index].ToLowerInvariant();
            var candidate = candidates[index].ToLowerInvariant();
            var originalChars = Graphemes.Of(original);
            var candidateChars = Graphemes.Of(candidate);
            if (originalChars.Length < 2 || candidateChars.Length < 2
                || !originalChars.All(Graphemes.IsLetter) || !candidateChars.All(Graphemes.IsLetter)
                || original == candidate)
            {
                continue;
            }

            keys.Add(new Key(original, candidate, sourceId, targetId, null));
            if (index > 0)
            {
                keys.Add(new Key(original, candidate, sourceId, targetId, originals[index - 1].ToLowerInvariant()));
            }
        }

        return keys;
    }

    /// <summary>Swift <c>split(whereSeparator: \.isWhitespace)</c>: whitespace-separated, empty parts dropped.</summary>
    private static string[] Words(string text) =>
        [.. SplitOnWhitespace(text)];

    private static IEnumerable<string> SplitOnWhitespace(string text)
    {
        var current = new System.Text.StringBuilder();
        foreach (var element in Graphemes.Of(text))
        {
            if (Graphemes.IsWhitespace(element))
            {
                if (current.Length > 0)
                {
                    yield return current.ToString();
                    current.Clear();
                }
            }
            else
            {
                current.Append(element);
            }
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }

    private static string ReversalKey(string original, string candidate) =>
        original.ToLowerInvariant() + "\0" + candidate.ToLowerInvariant();

    private readonly record struct Key(string Original, string Candidate, string SourceId, string TargetId, string? PreviousWord);
}
