namespace Diduny.Win.Core.Typing.Papuga;

// Port of: BufferedToken (Packages/PapugaKit/Sources/PapugaKit/Core/BufferedToken.swift)
/// <summary>
/// A token collected from the key stream up to a whitespace boundary. Edge punctuation is provisional: it can be
/// syntax that must survive a spelling/rule replacement, or a physical key that belongs to a layout conversion.
/// <see cref="KeyCodes"/>: Windows scan codes (Mac virtual key codes).
/// </summary>
public sealed class BufferedToken : IEquatable<BufferedToken>
{
    private static readonly HashSet<string> ProvisionalEdgePunctuation =
    [
        ",", ".", ";", ":", "?", "!", "…",
        "(", ")", "[", "]", "{", "}", "<", ">",
        "\"", "'", "`", "‘", "’", "“", "”", "«", "»", "‹", "›",
    ];

    public BufferedToken(string rawText, IReadOnlyList<ushort> keyCodes)
    {
        RawText = rawText;
        KeyCodes = keyCodes;

        var characters = Graphemes.Of(rawText);
        var coreStart = 0;
        while (coreStart < characters.Length && ProvisionalEdgePunctuation.Contains(characters[coreStart]))
        {
            coreStart += 1;
        }

        var coreEnd = characters.Length;
        while (coreEnd > coreStart && ProvisionalEdgePunctuation.Contains(characters[coreEnd - 1]))
        {
            coreEnd -= 1;
        }

        LeadingEdge = string.Concat(characters[..coreStart]);
        Core = string.Concat(characters[coreStart..coreEnd]);
        TrailingEdge = string.Concat(characters[coreEnd..]);
    }

    public BufferedToken(string rawText)
        : this(rawText, [])
    {
    }

    public string RawText { get; }

    public IReadOnlyList<ushort> KeyCodes { get; }

    public string Core { get; }

    public string LeadingEdge { get; }

    public string TrailingEdge { get; }

    public static string NormalizedCore(string text) => new BufferedToken(text.Trim()).Core;

    public string Render(string correctedCore) => LeadingEdge + correctedCore + TrailingEdge;

    public ReplacementPlan ReplacementPlan(string correctedCore, string boundary, ReplacementInterpretationReason reason) =>
        new(
            RawSource: RawText,
            CorrectedCore: correctedCore,
            PreservedLeadingPunctuation: LeadingEdge,
            PreservedTrailingPunctuation: TrailingEdge,
            RenderedReplacement: Render(correctedCore),
            Boundary: boundary,
            InterpretationReason: reason);

    public bool Equals(BufferedToken? other) =>
        other is not null && RawText == other.RawText && KeyCodes.SequenceEqual(other.KeyCodes);

    public override bool Equals(object? obj) => Equals(obj as BufferedToken);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(RawText);
}

// Port of: ReplacementInterpretationReason (Packages/PapugaKit/Sources/PapugaKit/Core/BufferedToken.swift)
public enum ReplacementInterpretationReason
{
    SameLanguageSpelling,
    CustomRule,
    LayoutFullToken,
    LayoutCorePreservingEdges,
    Phrase,
}

// Port of: ReplacementPlan (Packages/PapugaKit/Sources/PapugaKit/Core/BufferedToken.swift)
public sealed record ReplacementPlan(
    string RawSource,
    string CorrectedCore,
    string PreservedLeadingPunctuation,
    string PreservedTrailingPunctuation,
    string RenderedReplacement,
    string Boundary,
    ReplacementInterpretationReason InterpretationReason)
{
    public string BoundaryToReplay => Boundary.Length == 0 ? " " : Boundary;

    public string TextToType => RenderedReplacement + BoundaryToReplay;

    /// <summary>Graphemes to delete (Swift <c>count</c>).</summary>
    public int CharacterCountToDelete => Graphemes.Count(RawSource) + Graphemes.Count(BoundaryToReplay);

    /// <summary>Core-only custom rules cannot reproduce a layout mapping that consumed a punctuation-looking key from
    /// either edge of the raw token.</summary>
    public bool CanCreateCoreRule
    {
        get
        {
            if (InterpretationReason != ReplacementInterpretationReason.LayoutFullToken)
            {
                return true;
            }

            var token = new BufferedToken(RawSource);
            return token.LeadingEdge.Length == 0 && token.TrailingEdge.Length == 0;
        }
    }
}

// Port of: LayoutInterpretationDecision (Packages/PapugaKit/Sources/PapugaKit/Core/BufferedToken.swift)
public sealed record LayoutInterpretationDecision(LayoutInterpretationDecision.DecisionKind Kind, IReadOnlyList<ReplacementPlan> Suggestions)
{
    public enum DecisionKind
    {
        Replace,
        SuggestionOnly,
        Rejected,
    }

    public ReplacementPlan? ReplacementPlan => Kind == DecisionKind.Replace && Suggestions.Count > 0 ? Suggestions[0] : null;

    public bool IsSuggestionOnly => Kind == DecisionKind.SuggestionOnly;

    public bool IsRejected => Kind == DecisionKind.Rejected;

    public bool Equals(LayoutInterpretationDecision? other) =>
        other is not null && Kind == other.Kind && Suggestions.SequenceEqual(other.Suggestions);

    public override int GetHashCode() => HashCode.Combine(Kind, Suggestions.Count);
}

// Port of: LayoutInterpretationPolicy (Packages/PapugaKit/Sources/PapugaKit/Core/BufferedToken.swift)
public static class LayoutInterpretationPolicy
{
    /// <param name="unverifiable">Neither reading is dictionary-attested, but no dictionary rejected them either: there
    /// is no authority for that language. They come back as suggestion-only.</param>
    public static LayoutInterpretationDecision Select(
        BufferedToken token,
        string fullMapped,
        string coreMapped,
        bool fullIsValid,
        bool coreIsValid,
        string boundary,
        bool unverifiable = false)
    {
        var fullPlan = new ReplacementPlan(
            RawSource: token.RawText,
            CorrectedCore: fullMapped,
            PreservedLeadingPunctuation: string.Empty,
            PreservedTrailingPunctuation: string.Empty,
            RenderedReplacement: fullMapped,
            Boundary: boundary,
            InterpretationReason: ReplacementInterpretationReason.LayoutFullToken);
        var corePlan = token.ReplacementPlan(coreMapped, boundary, ReplacementInterpretationReason.LayoutCorePreservingEdges);

        switch (fullIsValid, coreIsValid)
        {
            case (true, true):
                return fullPlan.RenderedReplacement == corePlan.RenderedReplacement
                    ? new(LayoutInterpretationDecision.DecisionKind.Replace, [fullPlan])
                    : new(LayoutInterpretationDecision.DecisionKind.SuggestionOnly, [fullPlan, corePlan]);
            case (true, false):
                return new(LayoutInterpretationDecision.DecisionKind.Replace, [fullPlan]);
            case (false, true):
                return new(LayoutInterpretationDecision.DecisionKind.Replace, [corePlan]);
            default:
                if (!unverifiable)
                {
                    return new(LayoutInterpretationDecision.DecisionKind.Rejected, []);
                }

                // Offer the reading that at least looks like a word; if both do, the core plan wins because it
                // preserves the user's punctuation.
                var best = new[] { corePlan, fullPlan }.FirstOrDefault(p => WordPlausibility.IsWordLike(p.CorrectedCore));
                return best is null
                    ? new(LayoutInterpretationDecision.DecisionKind.Rejected, [])
                    : new(LayoutInterpretationDecision.DecisionKind.SuggestionOnly, [best]);
        }
    }
}

// Port of: CoreRuleSafety (Packages/PapugaKit/Sources/PapugaKit/Core/BufferedToken.swift)
public static class CoreRuleSafety
{
    public static bool CanCreateWithoutLayoutInterpretation(string rawSource, string targetCore, bool isLayoutCandidate)
    {
        var token = new BufferedToken(rawSource);
        var hasProvisionalEdges = token.LeadingEdge.Length != 0 || token.TrailingEdge.Length != 0;
        if (!hasProvisionalEdges)
        {
            return true;
        }

        if (isLayoutCandidate)
        {
            return false;
        }

        return !AutoFixDecision.IsCrossScriptConversion(token.Core, targetCore);
    }
}

// Port of: WordPlausibility (Packages/PapugaKit/Sources/PapugaKit/Core/WordPlausibility.swift)
/// <summary>Cheap "is this string a plausible word?" gate (spec 13 section 5.1).</summary>
public static class WordPlausibility
{
    private static readonly HashSet<string> Vowels =
        [.. "aeiouyAEIOUYаеєиіїоуюяёэыАЕЄИІЇОУЮЯЁЭЫ".Select(c => c.ToString())];

    /// <summary>Legal only between letters: <c>п'ять</c>, <c>по-перше</c>, <c>don't</c>.</summary>
    private static readonly HashSet<string> InternalConnectors = ["'", "’", "ʼ", "-"];

    public static bool IsWordLike(string text)
    {
        var trimmed = Graphemes.Of(text.Trim());
        if (trimmed.Length < 2)
        {
            return false;
        }

        if (!Graphemes.IsLetter(trimmed[0]) || !Graphemes.IsLetter(trimmed[^1]))
        {
            return false;
        }

        var previousWasConnector = false;
        foreach (var character in trimmed)
        {
            if (Graphemes.IsLetter(character))
            {
                previousWasConnector = false;
                continue;
            }

            if (!InternalConnectors.Contains(character) || previousWasConnector)
            {
                return false;
            }

            previousWasConnector = true;
        }

        // Must contain a vowel: kills consonant soup like "gktqhfqn".
        if (!trimmed.Any(Vowels.Contains))
        {
            return false;
        }

        // No absurd consonant run; a connector neither counts nor resets the run.
        var run = 0;
        foreach (var ch in trimmed)
        {
            if (InternalConnectors.Contains(ch))
            {
                continue;
            }

            if (Vowels.Contains(ch))
            {
                run = 0;
            }
            else
            {
                run += 1;
                if (run >= 6)
                {
                    return false;
                }
            }
        }

        return true;
    }
}
