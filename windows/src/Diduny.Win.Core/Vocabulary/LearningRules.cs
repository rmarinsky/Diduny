using System.Globalization;

namespace Diduny.Win.Core.Vocabulary;

// Port of: VocabularyRules (Diduny/Core/Vocabulary/VocabularyLearning.swift)
/// <summary>The thresholds and the decision. Pure, so tests need no files and no speller.</summary>
public static class VocabularyRules
{
    /// <summary>Starting values (spec 13 section 11.2). Tune on real typing history before release.</summary>
    public const int StrongCount = 3;
    public const int StrongDays = 2;
    public const int AutoAddCeiling = 250;
    public const int EvidenceMaxAgeDays = 30;
    public const int EvidenceMaxTokens = 2000;

    public static string WordKey(string word) => $"allowlist:{word.ToLowerInvariant()}";

    public static string RuleKey(string from, string to) => $"rule:{from.ToLowerInvariant()}→{to.ToLowerInvariant()}";

    /// <summary>The local calendar day (Mac <c>Calendar.current</c>) as "yyyy-MM-dd".</summary>
    public static string DayString(DateTimeOffset date, TimeZoneInfo? zone = null) =>
        TimeZoneInfo.ConvertTime(date, zone ?? TimeZoneInfo.Local).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Adds one sighting.</summary>
    public static void Count(VocabularyCounter counter, string spelling, DateTimeOffset date, TimeZoneInfo? zone = null)
    {
        counter.Count += 1;
        counter.Spelling = spelling;
        counter.LastSeen = date;
        var day = DayString(date, zone);
        if (!counter.Days.Contains(day))
        {
            counter.Days.Add(day);
        }
    }

    /// <summary>Drops counters not seen for 30 days, then the oldest above 2000.</summary>
    public static Dictionary<string, VocabularyCounter> Pruned(IReadOnlyDictionary<string, VocabularyCounter> counters, DateTimeOffset now)
    {
        var cutoff = now.AddSeconds(-(double)EvidenceMaxAgeDays * 86400);
        var kept = counters.Where(pair => pair.Value.LastSeen >= cutoff).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        if (kept.Count > EvidenceMaxTokens)
        {
            var drop = kept.OrderBy(pair => pair.Value.LastSeen).Take(kept.Count - EvidenceMaxTokens).Select(pair => pair.Key).ToList();
            foreach (var key in drop)
            {
                kept.Remove(key);
            }
        }

        return kept;
    }

    /// <summary>The word decision. <paramref name="isKnown"/>: the speller knows it in one of the user's languages.</summary>
    public static VocabularyDecision DecideWord(
        string word,
        VocabularySignal signal,
        VocabularyCounter counter,
        IReadOnlyList<string> terms,
        VocabularyExtras extras,
        bool isKnown)
    {
        var key = word.ToLowerInvariant();
        var wordKey = WordKey(word);
        if (isKnown
            || terms.Any(t => string.Equals(t.ToLowerInvariant(), key, StringComparison.Ordinal))
            || extras.RemovedAuto.Contains(key)
            || extras.Ignored.Contains(wordKey)
            || extras.Pending.Any(p => p.Kind == new VocabularyPendingKind.Word(word) || p.IgnoreKey == wordKey))
        {
            return VocabularyDecision.None;
        }

        var (count, days) = counter.Evidence;
        if (count < StrongCount)
        {
            return VocabularyDecision.None;
        }

        var evidence = new VocabularyEvidence(signal, count, days);
        return days >= StrongDays && terms.Count < AutoAddCeiling
            ? new VocabularyDecision.AddAutomatically(evidence)
            : new VocabularyDecision.Propose(evidence);
    }

    /// <summary>Replacements always wait for a click.</summary>
    public static VocabularyDecision DecideReplacement(
        string from,
        string to,
        VocabularyCounter counter,
        IReadOnlyList<string> existingSources,
        VocabularyExtras extras)
    {
        var key = RuleKey(from, to);
        if (counter.Count < StrongCount
            || extras.Ignored.Contains(key)
            || existingSources.Any(s => string.Equals(s.ToLowerInvariant(), from.ToLowerInvariant(), StringComparison.Ordinal))
            || extras.Pending.Any(p => p.IgnoreKey == key))
        {
            return VocabularyDecision.None;
        }

        return new VocabularyDecision.Propose(new VocabularyEvidence(VocabularySignal.ManualSwitch, counter.Count, counter.Days.Count));
    }
}

// Port of: VocabularyRules.Decision (Diduny/Core/Vocabulary/VocabularyLearning.swift)
public abstract record VocabularyDecision
{
    public static readonly VocabularyDecision None = new NoDecision();

    private VocabularyDecision()
    {
    }

    public sealed record NoDecision : VocabularyDecision;

    public sealed record AddAutomatically(VocabularyEvidence Evidence) : VocabularyDecision;

    public sealed record Propose(VocabularyEvidence Evidence) : VocabularyDecision;
}
