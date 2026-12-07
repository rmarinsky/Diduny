using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Typing.Papuga;

// Port of: AutoFixController decision drafts and skip logging, and its private types (WordBuffer is a string field;
// DeferredSingleAction, DeferredSingleDecision, LayoutIncidentContext, PendingUndo, PendingReapply,
// AutoFixDecisionDraft) (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixController.swift)
public sealed partial class TypingController
{
    private enum DeferredSingleActionKind
    {
        None,
        Replace,
        Proposal,
    }

    private void BeginDecision(string source, string sourceLayoutId, string sourceLanguage, string appId, string algorithm)
    {
        var current = settings();
        activeDecisionDraft = new AutoFixDecisionDraft
        {
            Timestamp = clock.UtcNow,
            Source = source,
            Threshold = current.AutoFixThreshold,
            ProposalWindow = current.AutoFixProposalWindow,
            CandidateSeparation = current.AutoFixCandidateSeparation,
            MinimumWordLength = current.AutoFixMinWordLength,
            Algorithm = algorithm,
            SourceLayoutId = sourceLayoutId,
            SourceLanguage = sourceLanguage,
            BundleId = appId.Length == 0 ? null : appId,
        };
    }

    private void FinishDecision()
    {
        if (activeDecisionDraft is not { } draft)
        {
            return;
        }

        activeDecisionDraft = null;
        decisionHistory?.Record(draft.Observation);
    }

    private void UpdateDecisionCandidates(double scoreOriginal, IReadOnlyList<AutoFixTargetCandidate> candidates, double threshold)
    {
        if (activeDecisionDraft is not { } draft)
        {
            return;
        }

        draft.OriginalScore = scoreOriginal;
        draft.Threshold = threshold;
        draft.Candidates = [.. candidates.Select(c => new AutoFixScoredCandidate(c.Candidate, c.TargetId, c.TargetLang, c.ScoreCandidate))];
    }

    private void SelectDecisionCandidate(AutoFixTargetCandidate candidate)
    {
        if (activeDecisionDraft is not { } draft)
        {
            return;
        }

        draft.SelectedCandidate = candidate.Candidate;
        draft.RawCandidateScore = candidate.ScoreCandidate;
        draft.EffectiveCandidateScore = candidate.ScoreCandidate;
        draft.Confidence = null;
        draft.TargetLayoutId = candidate.TargetId;
        draft.TargetLanguage = candidate.TargetLang;
        draft.CandidateOrigin = AutoFixDecisionCandidateOrigin.KeyboardLayout;
    }

    private void UpdateEffectiveDecisionScore(double effectiveCandidateScore, double threshold)
    {
        if (activeDecisionDraft is not { } draft)
        {
            return;
        }

        draft.EffectiveCandidateScore = effectiveCandidateScore;
        draft.Threshold = threshold;
    }

    private void UpdateCustomRuleDecision(string candidate, string source)
    {
        if (activeDecisionDraft is not { } draft || draft.Source != source)
        {
            return;
        }

        draft.Scope = AutoFixDecisionScope.CustomRule;
        draft.SelectedCandidate = candidate;
        draft.Confidence = 1;
        draft.CandidateOrigin = AutoFixDecisionCandidateOrigin.CustomRule;
    }

    private void UpdateSpellingDecision(string suggestion, string source, double confidence)
    {
        if (activeDecisionDraft is not { } draft || draft.Source != source)
        {
            return;
        }

        draft.SelectedCandidate = suggestion;
        draft.Candidates = [];
        draft.RawCandidateScore = null;
        draft.EffectiveCandidateScore = null;
        draft.Confidence = confidence;
        draft.TargetLayoutId = draft.SourceLayoutId;
        draft.TargetLanguage = draft.SourceLanguage;
        draft.CandidateOrigin = AutoFixDecisionCandidateOrigin.Spelling;
    }

    private void MarkDecisionAggregateOnly(string source)
    {
        if (activeDecisionDraft is { } draft && draft.Source == source)
        {
            draft.AggregateOnly = true;
        }
    }

    private void MarkDecision(
        AutoFixDecisionOutcome outcome,
        string? reason,
        string source,
        AutoFixDecisionSignalKind? signalKind = null,
        AutoFixDecisionCandidateOrigin? candidateOrigin = null)
    {
        if (activeDecisionDraft is not { } draft || draft.Source != source)
        {
            return;
        }

        draft.Outcome = outcome;
        draft.Reason = reason;
        if (signalKind is not null)
        {
            draft.SignalKind = signalKind;
        }

        if (candidateOrigin is not null)
        {
            draft.CandidateOrigin = candidateOrigin;
        }
    }

    private void RecordPhraseDecision(PhraseDecision phrase, AutoFixDecisionOutcome outcome, AutoFixSkipReason? reason, AutoFixDecisionSignalKind? signalKind)
    {
        var context = phrase.Context;
        var current = settings();
        decisionHistory?.Record(new AutoFixDecisionObservation
        {
            Timestamp = clock.UtcNow,
            Source = phrase.Original,
            SelectedCandidate = phrase.Candidate,
            Candidates = [new AutoFixScoredCandidate(phrase.Candidate, context.TargetLayoutId, context.TargetLang, phrase.ScoreCandidate)],
            OriginalScore = phrase.ScoreOriginal,
            RawCandidateScore = phrase.ScoreCandidate,
            EffectiveCandidateScore = phrase.ScoreCandidate,
            Threshold = context.Threshold,
            ProposalWindow = current.AutoFixProposalWindow,
            CandidateSeparation = current.AutoFixCandidateSeparation,
            MinimumWordLength = current.AutoFixMinWordLength,
            Algorithm = context.Algorithm,
            Outcome = outcome,
            Reason = reason?.RawValue(),
            Scope = AutoFixDecisionScope.Phrase,
            SourceLayoutId = context.FromLayoutId,
            TargetLayoutId = context.TargetLayoutId,
            SourceLanguage = context.CurrentLang,
            TargetLanguage = context.TargetLang,
            BundleId = context.AppId.Length == 0 ? null : context.AppId,
            SignalKind = signalKind ?? (outcome is AutoFixDecisionOutcome.Replaced or AutoFixDecisionOutcome.Proposed ? AutoFixDecisionSignalKind.LayoutIncident : null),
            CandidateOrigin = AutoFixDecisionCandidateOrigin.KeyboardLayout,
        });
    }

    private void RecordDeferredSingleDecision(
        DeferredSingleDecision decision,
        AutoFixDecisionOutcome outcome,
        AutoFixSkipReason? reason,
        AutoFixDecisionSignalKind signalKind)
    {
        var current = settings();
        decisionHistory?.Record(new AutoFixDecisionObservation
        {
            Timestamp = clock.UtcNow,
            Source = decision.Original,
            SelectedCandidate = decision.Candidate,
            Candidates = [new AutoFixScoredCandidate(decision.Candidate, decision.TargetLayoutId, decision.TargetLang, decision.ScoreCandidate)],
            OriginalScore = decision.ScoreOriginal,
            RawCandidateScore = decision.ScoreCandidate,
            EffectiveCandidateScore = decision.ScoreCandidate,
            Threshold = decision.Threshold,
            ProposalWindow = current.AutoFixProposalWindow,
            CandidateSeparation = current.AutoFixCandidateSeparation,
            MinimumWordLength = current.AutoFixMinWordLength,
            Algorithm = decision.Algorithm,
            Outcome = outcome,
            Reason = reason?.RawValue(),
            Scope = AutoFixDecisionScope.Word,
            SourceLayoutId = decision.FromLayoutId,
            TargetLayoutId = decision.TargetLayoutId,
            SourceLanguage = decision.CurrentLang,
            TargetLanguage = decision.TargetLang,
            BundleId = decision.AppId.Length == 0 ? null : decision.AppId,
            SignalKind = signalKind,
            CandidateOrigin = AutoFixDecisionCandidateOrigin.KeyboardLayout,
        });
    }

    private void RecordMutationFailure(
        string source,
        string candidate,
        string fromLayoutId,
        string targetLayoutId,
        string appId,
        AutoFixDecisionScope scope,
        string algorithm = TypingSettings.AppleNlAlgorithm,
        string? sourceLanguage = null,
        string? targetLanguage = null,
        AutoFixDecisionCandidateOrigin candidateOrigin = AutoFixDecisionCandidateOrigin.KeyboardLayout)
    {
        var current = settings();
        decisionHistory?.Record(new AutoFixDecisionObservation
        {
            Timestamp = clock.UtcNow,
            Source = source,
            SelectedCandidate = candidate,
            Threshold = current.AutoFixThreshold,
            ProposalWindow = current.AutoFixProposalWindow,
            CandidateSeparation = current.AutoFixCandidateSeparation,
            MinimumWordLength = current.AutoFixMinWordLength,
            Algorithm = algorithm,
            Outcome = AutoFixDecisionOutcome.Skipped,
            Reason = AutoFixSkipReason.ReplacementNotCommitted.RawValue(),
            Scope = scope,
            SourceLayoutId = fromLayoutId,
            TargetLayoutId = targetLayoutId,
            SourceLanguage = sourceLanguage ?? LanguageHintForLayoutId(fromLayoutId),
            TargetLanguage = targetLanguage ?? LanguageHintForLayoutId(targetLayoutId),
            BundleId = appId.Length == 0 ? null : appId,
            SignalKind = AutoFixDecisionSignalKind.MutationFailure,
            CandidateOrigin = candidateOrigin,
        });
    }

    /// <summary>Skip event for "could not pin the token to the field", naming the read that failed.</summary>
    private void LogTargetUnverifiable(string word, string appId)
    {
        var reason = targetValidator.LastFailureReason;
        LogSkip(AutoFixSkipReason.TargetUnverifiable, word, appId, extra: reason is null ? null : $"target_reason={reason}");
    }

    /// <param name="extra">Counts, scores, languages, reasons and policies only: never typed text.</param>
    private void LogSkip(AutoFixSkipReason reason, string word, string appId, string? layoutId = null, string? extra = null)
    {
        MarkDecision(AutoFixDecisionOutcome.Skipped, reason.RawValue(), word);
        var layout = layoutId ?? layouts.CurrentId;
        Log.Typing.Info($"auto_fix_skipped reason={Log.Public(reason.RawValue())} word_length={Log.Public(Graphemes.Count(word))} app={Log.Public(appId)} layout={Log.Public(layout)} {Log.Public(extra ?? string.Empty)}");
    }

    /// <summary>What every token of one judgement shares; <see cref="Threshold"/> may become the effective one.</summary>
    private sealed record TokenContext(
        string Original,
        string Candidate,
        string Boundary,
        string FromLayoutId,
        string TargetLayoutId,
        double ScoreOriginal,
        double Threshold,
        string Algorithm,
        string CurrentLang,
        string TargetLang,
        string AppId,
        bool CanMutateDirectly,
        bool AllowsProposal,
        AutoFixTargetSession? TargetSession);

    private sealed record DeferredSingleAction(DeferredSingleActionKind Kind, bool Force = false)
    {
        public static DeferredSingleAction None { get; } = new(DeferredSingleActionKind.None);

        public static DeferredSingleAction Replace { get; } = new(DeferredSingleActionKind.Replace);

        public static DeferredSingleAction Proposal(bool force) => new(DeferredSingleActionKind.Proposal, force);
    }

    private sealed record DeferredSingleDecision(
        DeferredSingleAction Action,
        string Original,
        string Candidate,
        string Boundary,
        string FromLayoutId,
        string TargetLayoutId,
        double ScoreOriginal,
        double ScoreCandidate,
        double Threshold,
        string Algorithm,
        string CurrentLang,
        string TargetLang,
        string AppId,
        AutoFixTargetSession? TargetSession);

    private sealed record LayoutIncidentContext(
        string FromLayoutId,
        string TargetLayoutId,
        string Algorithm,
        string CurrentLang,
        string TargetLang,
        string AppId,
        bool CanMutateDirectly,
        bool AllowsProposal,
        double Threshold,
        AutoFixTargetSession? TargetSession)
    {
        // A policy change mid-run must not inherit the first token's permissions.
        public bool Matches(LayoutIncidentContext other) =>
            FromLayoutId == other.FromLayoutId
            && TargetLayoutId == other.TargetLayoutId
            && Algorithm == other.Algorithm
            && CurrentLang == other.CurrentLang
            && TargetLang == other.TargetLang
            && AppId == other.AppId
            && CanMutateDirectly == other.CanMutateDirectly
            && AllowsProposal == other.AllowsProposal;
    }

    private sealed record PhraseDecision(string Original, string Candidate, double ScoreOriginal, double ScoreCandidate, LayoutIncidentContext Context);

    private sealed record PendingUndo(
        string Original,
        string Replacement,
        string FromLayoutId,
        string TargetLayoutId,
        bool ChangesInputLayout,
        double Timestamp,
        TextReplacementAnchor ReplacementAnchor);

    private sealed record PendingReapply(
        string Original,
        string Replacement,
        string FromLayoutId,
        string TargetLayoutId,
        bool ChangesInputLayout,
        TextReplacementAnchor ReplacementAnchor,
        double ExpiresAt)
    {
        public bool IsValid(double timestamp) => timestamp < ExpiresAt;
    }

    private sealed class ImplicitUndoWatch(double appliedAt, string appId)
    {
        public double AppliedAt { get; } = appliedAt;

        public string AppId { get; } = appId;

        public int Backspaces { get; set; }
    }

    private sealed class AutoFixDecisionDraft
    {
        public Guid Id { get; } = Guid.NewGuid();

        public DateTimeOffset Timestamp { get; init; }

        public required string Source { get; init; }

        public string? SelectedCandidate { get; set; }

        public IReadOnlyList<AutoFixScoredCandidate> Candidates { get; set; } = [];

        public double? OriginalScore { get; set; }

        public double? RawCandidateScore { get; set; }

        public double? EffectiveCandidateScore { get; set; }

        public double? Confidence { get; set; }

        public double Threshold { get; set; }

        public double ProposalWindow { get; init; }

        public double CandidateSeparation { get; init; }

        public int MinimumWordLength { get; init; }

        public string Algorithm { get; init; } = TypingSettings.AppleNlAlgorithm;

        public AutoFixDecisionOutcome Outcome { get; set; } = AutoFixDecisionOutcome.Skipped;

        public string? Reason { get; set; }

        public AutoFixDecisionScope Scope { get; set; } = AutoFixDecisionScope.Word;

        public string? SourceLayoutId { get; init; }

        public string? TargetLayoutId { get; set; }

        public string? SourceLanguage { get; init; }

        public string? TargetLanguage { get; set; }

        public string? BundleId { get; init; }

        public AutoFixDecisionSignalKind? SignalKind { get; set; }

        public AutoFixDecisionCandidateOrigin? CandidateOrigin { get; set; }

        public bool AggregateOnly { get; set; }

        public AutoFixDecisionObservation Observation => new()
        {
            Id = Id,
            Timestamp = Timestamp,
            Source = Source,
            SelectedCandidate = SelectedCandidate,
            Candidates = Candidates,
            OriginalScore = OriginalScore,
            RawCandidateScore = RawCandidateScore,
            EffectiveCandidateScore = EffectiveCandidateScore,
            Confidence = Confidence,
            Threshold = Threshold,
            ProposalWindow = ProposalWindow,
            CandidateSeparation = CandidateSeparation,
            MinimumWordLength = MinimumWordLength,
            Algorithm = Algorithm,
            Outcome = Outcome,
            Reason = Reason,
            Scope = Scope,
            SourceLayoutId = SourceLayoutId,
            TargetLayoutId = TargetLayoutId,
            SourceLanguage = SourceLanguage,
            TargetLanguage = TargetLanguage,
            BundleId = BundleId,
            SignalKind = SignalKind,
            CandidateOrigin = CandidateOrigin,
            AggregateOnly = AggregateOnly,
        };
    }
}
