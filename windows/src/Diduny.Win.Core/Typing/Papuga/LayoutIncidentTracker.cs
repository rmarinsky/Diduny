using System.Text;

namespace Diduny.Win.Core.Typing.Papuga;

// Port of: LayoutIncidentToken.Evidence (Packages/PapugaKit/Sources/PapugaKit/Core/LayoutIncidentTracker.swift)
public enum LayoutIncidentEvidence
{
    Strong,
    Neutral,
    Contradiction,
}

// Port of: LayoutIncidentToken (Packages/PapugaKit/Sources/PapugaKit/Core/LayoutIncidentTracker.swift)
/// <summary>One word of a run. <paramref name="BoundaryCaret"/>: the caret right after this token's boundary, sampled
/// while it was still true (kept per token because a trailing contradiction gets trimmed before replacement).</summary>
public sealed record LayoutIncidentToken(
    string Original,
    string Candidate,
    string Boundary,
    string TargetLayoutId,
    LayoutIncidentEvidence Evidence,
    int? BoundaryCaret = null);

// Port of: LayoutIncidentAppendResult (Packages/PapugaKit/Sources/PapugaKit/Core/LayoutIncidentTracker.swift)
public enum LayoutIncidentAppendResult
{
    Accepted,
    ReachedCap,
    WouldExceedCap,
    TargetChanged,
}

// Port of: LayoutIncidentDecision (Packages/PapugaKit/Sources/PapugaKit/Core/LayoutIncidentTracker.swift)
public enum LayoutIncidentDecision
{
    Replace,
    Propose,
    Discard,
}

// Port of: LayoutIncidentTracker (Packages/PapugaKit/Sources/PapugaKit/Core/LayoutIncidentTracker.swift). A Swift
// value type; here a class the controller owns (it never copies one).
/// <summary>A run of wrong-layout words (spec 13 section 5.4): at most 30 words and 300 UTF-16 units.</summary>
public sealed class LayoutIncidentTracker
{
    public const int DefaultMaxWords = 30;
    public const int DefaultMaxUtf16Length = 300;

    private readonly int maxWords;
    private readonly int maxUtf16Length;
    private readonly List<LayoutIncidentToken> tokens = [];

    public LayoutIncidentTracker(int maxWords = DefaultMaxWords, int maxUtf16Length = DefaultMaxUtf16Length)
    {
        this.maxWords = Math.Max(1, maxWords);
        this.maxUtf16Length = Math.Max(1, maxUtf16Length);
    }

    public IReadOnlyList<LayoutIncidentToken> Tokens => tokens;

    public string? TargetLayoutId { get; private set; }

    public int WordCount => tokens.Count;

    public bool IsEmpty => tokens.Count == 0;

    public string TrailingBoundary => tokens.Count > 0 ? tokens[^1].Boundary : " ";

    public string OriginalBody => JoinedBody(tokens, t => t.Original);

    public string CandidateBody => JoinedBody(tokens, t => t.Candidate);

    public bool IsAtSafetyCap =>
        WordCount >= maxWords
        || OriginalBody.Length >= maxUtf16Length
        || CandidateBody.Length >= maxUtf16Length;

    public bool EndsSentence => HasSentenceTerminator(OriginalBody) || HasSentenceTerminator(CandidateBody);

    /// <summary>Tokens worth judging: trailing contradictions (the correct word that ended the run) are cut.</summary>
    public IReadOnlyList<LayoutIncidentToken> JudgedTokens
    {
        get
        {
            var judged = new List<LayoutIncidentToken>(tokens);
            while (judged.Count > 0 && judged[^1].Evidence == LayoutIncidentEvidence.Contradiction)
            {
                judged.RemoveAt(judged.Count - 1);
            }

            return judged;
        }
    }

    public static bool IsHardBoundary(string boundary) => boundary is "\r" or "\n" or "\t";

    public LayoutIncidentAppendResult Append(LayoutIncidentToken token)
    {
        if (TargetLayoutId is not null && TargetLayoutId != token.TargetLayoutId)
        {
            return LayoutIncidentAppendResult.TargetChanged;
        }

        var internalBoundaryLength = tokens.Count > 0 ? tokens[^1].Boundary.Length : 0;
        var projectedOriginalLength = OriginalBody.Length + internalBoundaryLength + token.Original.Length;
        var projectedCandidateLength = CandidateBody.Length + internalBoundaryLength + token.Candidate.Length;
        if (tokens.Count + 1 > maxWords
            || projectedOriginalLength > maxUtf16Length
            || projectedCandidateLength > maxUtf16Length)
        {
            return LayoutIncidentAppendResult.WouldExceedCap;
        }

        TargetLayoutId = token.TargetLayoutId;
        tokens.Add(token);
        return IsAtSafetyCap ? LayoutIncidentAppendResult.ReachedCap : LayoutIncidentAppendResult.Accepted;
    }

    /// <summary>
    /// The joined run is the unit of judgment: the margin of the whole candidate phrase over the whole original is
    /// the verdict. Unanimous dictionary support earns a proposal only; a contradiction or a run without a strong word
    /// is never auto-replaced; a dictionary-backed run inside the proposal window applies.
    /// </summary>
    public static LayoutIncidentDecision RunVerdict(
        double scoreOriginal,
        double scoreCandidate,
        double threshold,
        double proposalWindow,
        bool hasContradiction,
        bool hasUnanimousDictionarySupport = false,
        bool hasStrongEvidence = true,
        bool isDictionaryBackedRun = false)
    {
        var margin = scoreCandidate - scoreOriginal;
        if (margin >= threshold)
        {
            return hasContradiction || !hasStrongEvidence ? LayoutIncidentDecision.Propose : LayoutIncidentDecision.Replace;
        }

        if (margin >= threshold - proposalWindow)
        {
            return isDictionaryBackedRun && !hasContradiction ? LayoutIncidentDecision.Replace : LayoutIncidentDecision.Propose;
        }

        if (hasUnanimousDictionarySupport && !hasContradiction)
        {
            return LayoutIncidentDecision.Propose;
        }

        return LayoutIncidentDecision.Discard;
    }

    /// <summary>Whether a finalized run may fall back to blind keyboard deletes: only when the caret still sits after
    /// the run, or a recorded boundary caret proves the position.</summary>
    public static bool AllowsBlindReplacement(bool typedPastRun, int? boundaryCaret) => !typedPastRun || boundaryCaret is not null;

    /// <summary>Two or more tokens, at least one strong, and nothing else but neutral fillers of at most 3 characters.</summary>
    public static bool IsDictionaryBackedRun(IReadOnlyList<LayoutIncidentToken> tokens) =>
        tokens.Count >= 2
        && tokens.Any(t => t.Evidence == LayoutIncidentEvidence.Strong)
        && tokens.All(t => t.Evidence == LayoutIncidentEvidence.Strong
            || (t.Evidence == LayoutIncidentEvidence.Neutral && Graphemes.Count(new BufferedToken(t.Original).Core) <= 3));

    public static string JoinedBody(IReadOnlyList<LayoutIncidentToken> tokens, Func<LayoutIncidentToken, string> text)
    {
        var builder = new StringBuilder();
        for (var index = 0; index < tokens.Count; index++)
        {
            builder.Append(text(tokens[index]));
            if (index < tokens.Count - 1)
            {
                builder.Append(tokens[index].Boundary);
            }
        }

        return builder.ToString();
    }

    public void Reset()
    {
        tokens.Clear();
        TargetLayoutId = null;
    }

    private static bool HasSentenceTerminator(string text)
    {
        const string IgnoredClosers = "\"'”’)]}";
        var runes = text.EnumerateRunes().ToList();
        for (var index = runes.Count - 1; index >= 0; index--)
        {
            var rune = runes[index];
            if (Rune.IsWhiteSpace(rune) || (rune.IsBmp && IgnoredClosers.Contains((char)rune.Value, StringComparison.Ordinal)))
            {
                continue;
            }

            return rune.Value is '.' or '!' or '?';
        }

        return false;
    }
}

// Port of: LayoutIncidentTimerState (Packages/PapugaKit/Sources/PapugaKit/Core/LayoutIncidentTracker.swift)
/// <summary>The one pending deadline of a run: the single-word grace or the idle commit pause. Seconds.</summary>
public sealed class LayoutIncidentTimerState
{
    /// <summary>Default used when no cadence estimate is supplied.</summary>
    public const double SingleWordGrace = 0.3;

    /// <summary>Default used when no cadence estimate is supplied.</summary>
    public const double IncidentIdleDelay = 0.6;

    private (DueAction Action, double Deadline)? pending;

    public enum DueAction
    {
        ApplySingleWord,
        FinalizeIncident,
    }

    public void ArmSingleWord(double timestamp, double grace = SingleWordGrace) =>
        pending = (DueAction.ApplySingleWord, timestamp + grace);

    public void ArmIncidentIdle(double timestamp, double idle = IncidentIdleDelay) =>
        pending = (DueAction.FinalizeIncident, timestamp + idle);

    public bool ConsumeFastContinuation(double timestamp)
    {
        if (pending is not { Action: DueAction.ApplySingleWord } single || !(timestamp < single.Deadline))
        {
            return false;
        }

        pending = null;
        return true;
    }

    public DueAction? TakeDueAction(double timestamp)
    {
        if (pending is not { } value || !(timestamp >= value.Deadline))
        {
            return null;
        }

        pending = null;
        return value.Action;
    }

    public void Reset() => pending = null;
}
