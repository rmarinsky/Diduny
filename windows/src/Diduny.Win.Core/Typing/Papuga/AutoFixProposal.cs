namespace Diduny.Win.Core.Typing.Papuga;

// Port of: TextReplacementAnchor (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixTargetValidator.swift), the
// fields that survive on Windows. The AX range and caret offset have no counterpart: the Windows writer re-reads the
// text before the caret (spec 13 sections 6.6-6.7).
/// <summary>Where a proposal or a fix was found: the field, the exact source text, and whether the blind keyboard path
/// may be used when the field cannot be read back.</summary>
public sealed record TextReplacementAnchor(
    FieldSignature? Field,
    string ExpectedSource,
    int BoundaryUtf16Length,
    bool AllowsKeyboardFallback)
{
    /// <summary>Windows: the boundary as typed (" ", "\r", "\t"), so the readback can try its renderings. Null on an
    /// anchor made without one; then the whitespace renderings of that UTF-16 length are tried.</summary>
    public string? Boundary { get; init; }

    /// <summary>Mac <c>survivesLaterTyping</c>: a blind keyboard anchor dies once the user types on.</summary>
    public bool SurvivesLaterTyping => !AllowsKeyboardFallback;
}

// Port of: AutoFixProposal.Kind (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixProposal+Engine.swift)
public enum AutoFixProposalKind
{
    Detected,
    CustomRule,
    Spelling,
    Compound,
}

// Port of: AutoFixProposal (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixProposal+Engine.swift). The titles are
// UI strings (spec 13 section 7.4) and live with the hint panel.
public sealed record AutoFixProposal(
    string Original,
    string Candidate,
    string Boundary,
    string FromLayoutId,
    string TargetLayoutId,
    double ScoreOriginal,
    double ScoreCandidate,
    double Threshold,
    string CurrentLang,
    string TargetLang,
    string BundleId,
    double CreatedAt,
    TextReplacementAnchor ReplacementAnchor,
    AutoFixProposalKind Kind)
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>Swift <c>LanguageScorerAlgorithm</c> raw value.</summary>
    public string Algorithm { get; init; } = TypingSettings.AppleNlAlgorithm;

    public double Margin => ScoreCandidate - ScoreOriginal;

    public bool CreatesRuleOnAcceptance => Kind == AutoFixProposalKind.Detected;

    public bool ChangesInputLayout => Kind is AutoFixProposalKind.Detected or AutoFixProposalKind.Compound;

    public AutoFixDecisionCandidateOrigin CandidateOrigin => Kind switch
    {
        AutoFixProposalKind.CustomRule => AutoFixDecisionCandidateOrigin.CustomRule,
        AutoFixProposalKind.Spelling => AutoFixDecisionCandidateOrigin.Spelling,
        _ => AutoFixDecisionCandidateOrigin.KeyboardLayout,
    };

    /// <summary>"Possible fix" (spelling, compound) vs "Possible replacement" (spec 13 section 7.4).</summary>
    public TypingProposalKind HintKind =>
        Kind is AutoFixProposalKind.Spelling or AutoFixProposalKind.Compound ? TypingProposalKind.Correction : TypingProposalKind.Replacement;

    /// <summary>Canonical presentation record: never substitute an intermediate layout candidate for the text the user
    /// actually saw.</summary>
    public AutoFixDecisionObservation DecisionObservation(double proposalWindow, double candidateSeparation, int minimumWordLength)
    {
        var token = new BufferedToken(Original);
        return new AutoFixDecisionObservation
        {
            Id = Id,
            Source = Original,
            SelectedCandidate = Candidate,
            OriginalScore = ScoreOriginal,
            EffectiveCandidateScore = Kind == AutoFixProposalKind.Compound ? null : ScoreCandidate,
            Threshold = Threshold,
            ProposalWindow = proposalWindow,
            CandidateSeparation = candidateSeparation,
            MinimumWordLength = minimumWordLength,
            Algorithm = Algorithm,
            Outcome = AutoFixDecisionOutcome.Proposed,
            Reason = Kind == AutoFixProposalKind.Spelling ? AutoFixSkipReason.LikelySpellingTypo.RawValue() : null,
            Scope = Kind == AutoFixProposalKind.CustomRule
                ? AutoFixDecisionScope.CustomRule
                : (Graphemes.Of(Original).Any(Graphemes.IsWhitespace) ? AutoFixDecisionScope.Phrase : AutoFixDecisionScope.Word),
            SourceLayoutId = FromLayoutId,
            TargetLayoutId = TargetLayoutId,
            SourceLanguage = CurrentLang,
            TargetLanguage = TargetLang,
            BundleId = BundleId,
            SignalKind = Kind == AutoFixProposalKind.Spelling ? AutoFixDecisionSignalKind.SpellingSuggestion : AutoFixDecisionSignalKind.Proposal,
            CandidateOrigin = CandidateOrigin,
            ProposalContext = new AutoFixProposalContext(
                SwiftRawValue.Of(Kind),
                Graphemes.Prefix(token.Core, AutoFixDecisionObservation.MaxStoredCharacterCount),
                Graphemes.Prefix(token.LeadingEdge, AutoFixDecisionObservation.MaxStoredCharacterCount),
                Graphemes.Prefix(token.TrailingEdge, AutoFixDecisionObservation.MaxStoredCharacterCount)),
        };
    }
}

// Port of: PendingProposalRecovery (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixProposal+Engine.swift)
public sealed record PendingProposalRecovery(AutoFixProposal Proposal, double ExpiresAt)
{
    public bool IsValid(double timestamp) => timestamp < ExpiresAt;
}
