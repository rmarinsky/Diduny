using System.Globalization;

namespace Diduny.Win.Core.Vocabulary;

// Port of: TypingEvent (Diduny/Core/Vocabulary/VocabularyLearning.swift)
/// <summary>One row of the typing log, reduced to what a review needs. <see cref="Kind"/> is hint, replaced, kept or undone.</summary>
public sealed record TypingEvent(DateTimeOffset At, string Kind, string From, string To, string Origin, string? App, bool Truncated);

// Port of: TypingPair (Diduny/Core/Vocabulary/VocabularyLearning.swift)
/// <summary>One typed text and what it became, counted across the log.</summary>
/// <param name="Suggestion">rule, vocabulary, leave or saved. A starting label for a person or an agent.</param>
/// <param name="Term">The word to add when <paramref name="Suggestion"/> is vocabulary. Empty otherwise.</param>
public sealed record TypingPair(
    string From,
    string To,
    string Origin,
    int Replacements,
    int Hints,
    int Kept,
    int Undos,
    int Days,
    DateTimeOffset Last,
    IReadOnlyList<string> Apps,
    bool Truncated,
    string Suggestion,
    string Term);

// Port of: TypingReview (Diduny/Core/Vocabulary/VocabularyLearning.swift)
/// <summary>
/// Collapses the typing log into pairs and a starting label for each. A label needs the same bar as an automatic
/// vocabulary word: 3 times on 2 days. A word the system flags is a vocabulary word only when the person's own notes
/// already use it.
/// </summary>
public static class TypingReview
{
    public static DateTimeOffset? ParseDate(string text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date) ? date : null;

    public static IReadOnlyList<TypingPair> Pairs(
        IEnumerable<TypingEvent> events,
        IReadOnlyList<string>? context = null,
        IReadOnlyList<string>? savedTerms = null,
        IReadOnlyList<string>? savedRules = null,
        TimeZoneInfo? zone = null)
    {
        context ??= [];
        zone ??= TimeZoneInfo.Local;
        var buckets = new Dictionary<string, Bucket>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var e in events)
        {
            var key = e.From.ToLowerInvariant() + "\u001F" + e.To.ToLowerInvariant();
            if (!buckets.TryGetValue(key, out var bucket))
            {
                bucket = new Bucket { From = e.From, To = e.To, Last = e.At };
                buckets[key] = bucket;
                order.Add(key);
            }

            if (e.At >= bucket.Last)
            {
                bucket.Last = e.At;
                bucket.From = e.From;
                bucket.To = e.To;
            }

            bucket.Days.Add(TimeZoneInfo.ConvertTime(e.At, zone).Date);
            if (e.Truncated)
            {
                bucket.Truncated = true;
            }

            if (!string.IsNullOrEmpty(e.App))
            {
                bucket.Apps.Add(e.App);
            }

            if (e.Origin != "unknown")
            {
                bucket.Origins[e.Origin] = bucket.Origins.GetValueOrDefault(e.Origin) + 1;
            }

            switch (e.Kind)
            {
                case "replaced": bucket.Replacements += 1; break;
                case "hint": bucket.Hints += 1; break;
                case "kept": bucket.Kept += 1; break;
                case "undone": bucket.Undos += 1; break;
                default: break;
            }
        }

        var terms = new HashSet<string>((savedTerms ?? []).Select(t => t.ToLowerInvariant()), StringComparer.Ordinal);
        var rules = new HashSet<string>((savedRules ?? []).Select(r => r.ToLowerInvariant()), StringComparer.Ordinal);
        return [.. order.Select(key => buckets[key]).Select(bucket =>
        {
            var origin = bucket.Origins.Count == 0 ? "unknown" : bucket.Origins.MaxBy(pair => pair.Value).Key;
            var (suggestion, term) = Label(bucket.From, bucket.To, origin, bucket.Replacements, bucket.Kept, bucket.Undos,
                bucket.Days.Count, bucket.Truncated, context, terms, rules);
            return new TypingPair(bucket.From, bucket.To, origin, bucket.Replacements, bucket.Hints, bucket.Kept, bucket.Undos,
                bucket.Days.Count, bucket.Last, [.. bucket.Apps.Order(StringComparer.Ordinal)], bucket.Truncated, suggestion, term);
        }).OrderByDescending(pair => pair.Last)];
    }

    /// <summary>True when <paramref name="term"/> is a whole word inside something the person already wrote: a project, a name, a tag.</summary>
    public static bool Mentions(string term, IReadOnlyList<string> context)
    {
        var needle = term.ToLowerInvariant();
        if (new StringInfo(needle).LengthInTextElements < 2)
        {
            return false;
        }

        return context.Any(blob => Words(blob.ToLowerInvariant()).Contains(needle));
    }

    private static IEnumerable<string> Words(string text)
    {
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var isWordChar = i < text.Length && (char.IsLetterOrDigit(text[i]) || char.IsSurrogate(text[i]));
            if (isWordChar && start < 0)
            {
                start = i;
            }
            else if (!isWordChar && start >= 0)
            {
                yield return text[start..i];
                start = -1;
            }
        }
    }

    private static (string Suggestion, string Term) Label(
        string from,
        string to,
        string origin,
        int replacements,
        int kept,
        int undos,
        int days,
        bool truncated,
        IReadOnlyList<string> context,
        HashSet<string> terms,
        HashSet<string> rules)
    {
        if (truncated)
        {
            return ("leave", string.Empty);
        }

        var repeated = days >= VocabularyRules.StrongDays;
        if (undos >= VocabularyRules.StrongCount && repeated && undos > replacements && origin != "layout" && Mentions(from, context))
        {
            return terms.Contains(from.ToLowerInvariant()) ? ("saved", string.Empty) : ("vocabulary", from);
        }

        if (replacements >= VocabularyRules.StrongCount && repeated && undos == 0)
        {
            if (rules.Contains(from.ToLowerInvariant()))
            {
                return ("saved", string.Empty);
            }

            if (origin == "layout")
            {
                return ("rule", string.Empty);
            }

            if (origin == "spelling")
            {
                if (Mentions(to, context))
                {
                    return terms.Contains(to.ToLowerInvariant()) ? ("saved", string.Empty) : ("vocabulary", to);
                }

                if (Mentions(from, context))
                {
                    return terms.Contains(from.ToLowerInvariant()) ? ("saved", string.Empty) : ("vocabulary", from);
                }

                return ("rule", string.Empty);
            }
        }

        if (kept >= VocabularyRules.StrongCount && repeated && Mentions(from, context))
        {
            return terms.Contains(from.ToLowerInvariant()) ? ("saved", string.Empty) : ("vocabulary", from);
        }

        return ("leave", string.Empty);
    }

    private sealed class Bucket
    {
        public required string From { get; set; }

        public required string To { get; set; }

        public Dictionary<string, int> Origins { get; } = new(StringComparer.Ordinal);

        public int Replacements { get; set; }

        public int Hints { get; set; }

        public int Kept { get; set; }

        public int Undos { get; set; }

        public HashSet<DateTime> Days { get; } = [];

        public required DateTimeOffset Last { get; set; }

        public HashSet<string> Apps { get; } = new(StringComparer.Ordinal);

        public bool Truncated { get; set; }
    }
}
