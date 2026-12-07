namespace Diduny.Win.Core.Typing.Papuga;

// Port of: ManualCorrectionCandidate (Packages/PapugaKit/Sources/PapugaKit/Core/ManualCorrectionTracker.swift).
// AppId: Windows process image name (Mac bundle id).
public sealed record ManualCorrectionCandidate(string Source, string Target, string Language, string? AppId, double Confidence);

// Port of: ManualCorrectionTracker (Packages/PapugaKit/Sources/PapugaKit/Core/ManualCorrectionTracker.swift)
/// <summary>Notices a word deleted with Backspace and typed again within the correction window.</summary>
public sealed class ManualCorrectionTracker
{
    private readonly double correctionWindow;
    private readonly int minDeleteCount;
    private readonly int minWordLength;
    private CompletedToken? lastCompleted;
    private ActiveCorrection? activeCorrection;

    public ManualCorrectionTracker(double correctionWindow = 12, int minDeleteCount = 2, int minWordLength = 3)
    {
        this.correctionWindow = correctionWindow;
        this.minDeleteCount = minDeleteCount;
        this.minWordLength = minWordLength;
    }

    public ManualCorrectionCandidate? NoteCompletedWord(string word, string language, string? appId, double timestamp)
    {
        var token = new CompletedToken(word, language, appId, timestamp);
        try
        {
            if (activeCorrection is not { } active)
            {
                return null;
            }

            activeCorrection = null;

            if (!(timestamp - active.StartedAt <= correctionWindow) || active.DeleteCount < minDeleteCount)
            {
                return null;
            }

            var source = active.Source.Word;
            var target = word;
            if (!IsLikelyCorrection(source, target))
            {
                return null;
            }

            return new ManualCorrectionCandidate(source, target, language, appId ?? active.Source.AppId, Confidence(source, target));
        }
        finally
        {
            lastCompleted = token;
        }
    }

    public void NoteBackspace(bool bufferWasEmpty, double timestamp)
    {
        if (!bufferWasEmpty)
        {
            return;
        }

        if (activeCorrection is { } active)
        {
            activeCorrection = active with { DeleteCount = active.DeleteCount + 1 };
            return;
        }

        if (lastCompleted is not { } last || !(timestamp - last.Timestamp <= correctionWindow))
        {
            return;
        }

        activeCorrection = new ActiveCorrection(last, 1, timestamp);
    }

    public void ResetEditingState() => activeCorrection = null;

    /// <summary>Whether <paramref name="token"/> is one of the whitespace-separated words of <paramref name="phrase"/>
    /// (normalized), not merely a substring of one.</summary>
    public static bool PhraseContainsToken(string phrase, string token)
    {
        var needle = NormalizedToken(token);
        if (needle.Length == 0)
        {
            return false;
        }

        return phrase.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Any(part => NormalizedToken(part) == needle);
    }

    /// <summary>Levenshtein distance over graphemes (Swift <c>Array(String)</c>).</summary>
    public static int LevenshteinDistance(string lhs, string rhs)
    {
        var a = Graphemes.Of(lhs);
        var b = Graphemes.Of(rhs);
        if (a.Length == 0)
        {
            return b.Length;
        }

        if (b.Length == 0)
        {
            return a.Length;
        }

        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        var current = new int[b.Length + 1];
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    private static string NormalizedToken(string text) => BufferedToken.NormalizedCore(text).ToLowerInvariant();

    private bool IsLikelyCorrection(string source, string target)
    {
        var src = NormalizedToken(source);
        var tgt = NormalizedToken(target);
        if (Graphemes.Count(src) < minWordLength || Graphemes.Count(tgt) < minWordLength || src == tgt)
        {
            return false;
        }

        if (src.Any(char.IsWhiteSpace) || tgt.Any(char.IsWhiteSpace))
        {
            return false;
        }

        if (AutoFixDecision.ShouldSkipWord(src, minWordLength) is not null
            || AutoFixDecision.ShouldSkipWord(tgt, minWordLength) is not null)
        {
            return false;
        }

        var distance = LevenshteinDistance(src, tgt);
        var maxLength = Math.Max(Graphemes.Count(src), Graphemes.Count(tgt));
        if (maxLength <= 0)
        {
            return false;
        }

        var ratio = (double)distance / maxLength;
        return distance <= 3 || ratio <= 0.34;
    }

    private static double Confidence(string source, string target)
    {
        var distance = LevenshteinDistance(source.ToLowerInvariant(), target.ToLowerInvariant());
        var maxLength = Math.Max(Math.Max(Graphemes.Count(source), Graphemes.Count(target)), 1);
        var ratio = (double)distance / maxLength;
        return Math.Max(0.55, Math.Min(0.95, 0.95 - ratio));
    }

    private sealed record CompletedToken(string Word, string Language, string? AppId, double Timestamp);

    private sealed record ActiveCorrection(CompletedToken Source, int DeleteCount, double StartedAt);
}
