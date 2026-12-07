using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Typing.Papuga;

// Port of: AutoFixController applyFix, applyPhraseFix, the proposals, the deferred chip, recovery and undo bookkeeping
// (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixController.swift)
public sealed partial class TypingController
{
    /// <summary>How a proposal reaches the user: the panel (they paused) or the passive chip (still typing).</summary>
    private enum ProposalPresentation
    {
        Panel,
        Chip,
    }

    private enum ReplacementScope
    {
        SingleToken,
        Phrase,
        CustomRule,
    }

    private bool ApplyPhraseFix(
        string original,
        string candidate,
        string boundary,
        LayoutIncidentContext context,
        double scoreOriginal,
        double scoreCandidate,
        bool allowsKeyboardFallback)
    {
        if (PerformAnchoredReplacement(original, candidate, boundary, context.AppId, context.TargetSession, allowsKeyboardFallback) is not { } result)
        {
            return false;
        }

        Log.Typing.Info($"auto-fix phrase applying: originalLength={Log.Public(Graphemes.Count(original))} candidateLength={Log.Public(Graphemes.Count(candidate))}");
        presenter.DismissProposal(null);
        SwitchLayoutIfNeeded(context.FromLayoutId, context.TargetLayoutId, ReplacementScope.Phrase);
        var canUndo = SetPendingUndo(original, candidate, context.FromLayoutId, context.TargetLayoutId, true, result.RecoveryAnchor);
        hostCalls.RecordReplacement(candidate);
        ShowReplacementFeedback(canUndo);
        LogApplied(context.AppId, context.TargetLayoutId, original, candidate, scoreOriginal, scoreCandidate, context.CurrentLang, context.TargetLang, "phrase_auto_fix");
        RecordHistory(ReplacementHistoryKind.AutoFixApplied, original, candidate, context.FromLayoutId, context.TargetLayoutId, context.AppId);
        return true;
    }

    private bool ApplyFix(
        string original,
        string candidate,
        string boundary,
        string fromLayoutId,
        string targetLayoutId,
        double scoreOriginal,
        double scoreCandidate,
        string algorithm,
        string currentLang,
        string targetLang,
        string appId,
        AutoFixTargetSession? targetSession)
    {
        _ = algorithm;
        if (PerformAnchoredReplacement(original, candidate, BoundaryOrSpace(boundary), appId, targetSession) is not { } result)
        {
            return false;
        }

        Log.Typing.Info($"auto-fix applying: originalLength={Log.Public(Graphemes.Count(original))} candidateLength={Log.Public(Graphemes.Count(candidate))}");
        MarkDecision(AutoFixDecisionOutcome.Replaced, null, original);
        SwitchLayoutIfNeeded(fromLayoutId, targetLayoutId, ReplacementScope.SingleToken);
        var canUndo = SetPendingUndo(original, candidate, fromLayoutId, targetLayoutId, true, result.RecoveryAnchor);
        hostCalls.RecordReplacement(candidate);
        ShowReplacementFeedback(canUndo);
        LogApplied(appId, targetLayoutId, original, candidate, scoreOriginal, scoreCandidate, currentLang, targetLang, "auto_fix");
        RecordHistory(ReplacementHistoryKind.AutoFixApplied, original, candidate, fromLayoutId, targetLayoutId, appId);
        return true;
    }

    private bool MaybeShowProposal(
        string original,
        string candidate,
        string boundary,
        string fromLayoutId,
        string targetLayoutId,
        double scoreOriginal,
        double scoreCandidate,
        double threshold,
        string algorithm,
        string currentLang,
        string targetLang,
        string appId,
        AutoFixTargetSession? targetSession,
        bool force = false,
        ProposalPresentation presentation = ProposalPresentation.Panel)
    {
        var current = settings();
        if (!current.AutoFixProposalEnabled)
        {
            return false;
        }

        if (!force)
        {
            var nearThreshold = AutoFixProposalPolicy.ShouldSuggest(scoreOriginal, scoreCandidate, threshold, current.AutoFixProposalWindow);
            var layoutMistake = AutoFixDecision.ShouldSuggestSingleTokenLayoutMistake(original, candidate, targetLang, scoreCandidate);
            if (!nearThreshold && !layoutMistake)
            {
                return false;
            }
        }

        var boundaryToPreserve = BoundaryOrSpace(boundary);
        if (targetSession is null
            || targetValidator.CaptureReplacementAnchor(targetSession, appId, original, boundaryToPreserve) is not { } replacementAnchor)
        {
            LogTargetUnverifiable(original, appId);
            return false;
        }

        var proposal = new AutoFixProposal(original, candidate, boundaryToPreserve, fromLayoutId, targetLayoutId, scoreOriginal,
            scoreCandidate, threshold, currentLang, targetLang, appId, clock.Now, replacementAnchor, AutoFixProposalKind.Detected)
        {
            Algorithm = algorithm,
        };
        RecordProposalPresentation(proposal);
        MarkDecision(
            AutoFixDecisionOutcome.Proposed,
            null,
            original,
            ContainsWhitespace(original) ? AutoFixDecisionSignalKind.LayoutIncident : AutoFixDecisionSignalKind.Proposal,
            AutoFixDecisionCandidateOrigin.KeyboardLayout);
        if (presentation == ProposalPresentation.Panel)
        {
            PresentProposal(proposal, recordDecision: false);
        }
        else
        {
            DemoteProposalToChip(proposal);
        }

        return true;
    }

    /// <summary>Applies a NarrowTypoCorrector fix in place, with the usual Undo. Where the editor cannot be mutated
    /// directly it degrades to the proposal.</summary>
    private void ApplySpellingFix(
        string original,
        string suggestion,
        string boundary,
        string layoutId,
        string language,
        string algorithm,
        string appId,
        AutoFixTargetSession? targetSession,
        bool canMutateDirectly,
        bool allowsProposal)
    {
        var boundaryToPreserve = BoundaryOrSpace(boundary);
        if (!canMutateDirectly
            || targetSession is null
            || targetValidator.CaptureReplacementAnchor(targetSession, appId, original, boundaryToPreserve, allowsKeyboardFallback: false) is not { } anchor)
        {
            if (allowsProposal)
            {
                ShowSpellingProposal(original, suggestion, 1, boundary, layoutId, language, algorithm, appId, targetSession);
            }

            return;
        }

        UpdateSpellingDecision(suggestion, original, 1);
        var applied = ApplyProposal(
            new AutoFixProposal(original, suggestion, boundaryToPreserve, layoutId, layoutId, 0, 1, 0, language, language, appId, clock.Now,
                anchor, AutoFixProposalKind.Spelling)
            { Algorithm = algorithm },
            "spelling_auto");
        if (applied)
        {
            MarkDecision(AutoFixDecisionOutcome.Replaced, null, original, AutoFixDecisionSignalKind.SpellingSuggestion, AutoFixDecisionCandidateOrigin.Spelling);
        }
    }

    private void ShowSpellingProposal(
        string original,
        string suggestion,
        double confidence,
        string boundary,
        string layoutId,
        string language,
        string algorithm,
        string appId,
        AutoFixTargetSession? targetSession)
    {
        if (!settings().AutoFixProposalEnabled)
        {
            return;
        }

        var boundaryToPreserve = BoundaryOrSpace(boundary);
        if (targetSession is null
            || targetValidator.CaptureReplacementAnchor(targetSession, appId, original, boundaryToPreserve) is not { } anchor)
        {
            LogTargetUnverifiable(original, appId);
            return;
        }

        UpdateSpellingDecision(suggestion, original, confidence);
        MarkDecision(AutoFixDecisionOutcome.Proposed, AutoFixSkipReason.LikelySpellingTypo.RawValue(), original,
            AutoFixDecisionSignalKind.SpellingSuggestion, AutoFixDecisionCandidateOrigin.Spelling);
        PresentProposal(new AutoFixProposal(original, suggestion, boundaryToPreserve, layoutId, layoutId, 0, 1, 0, language, language, appId,
            clock.Now, anchor, AutoFixProposalKind.Spelling)
        { Algorithm = algorithm });
    }

    private void ShowCompoundProposal(
        string original,
        string suggestion,
        string boundary,
        string fromLayoutId,
        string targetLayoutId,
        string currentLang,
        string targetLang,
        string algorithm,
        string appId,
        AutoFixTargetSession? targetSession,
        double scoreOriginal,
        double threshold)
    {
        var boundaryToPreserve = BoundaryOrSpace(boundary);
        if (targetSession is null
            || targetValidator.CaptureReplacementAnchor(targetSession, appId, original, boundaryToPreserve) is not { } anchor)
        {
            return;
        }

        // Compound proposals used to record no decision at all: invisible in history and aggregates alike.
        MarkDecision(AutoFixDecisionOutcome.Proposed, null, original, AutoFixDecisionSignalKind.Proposal, AutoFixDecisionCandidateOrigin.KeyboardLayout);
        PresentProposal(new AutoFixProposal(original, suggestion, boundaryToPreserve, fromLayoutId, targetLayoutId, scoreOriginal, 0.74,
            threshold, currentLang, targetLang, appId, clock.Now, anchor, AutoFixProposalKind.Compound)
        { Algorithm = algorithm });
    }

    private void ShowRuleProposal(
        CustomAutoReplaceRule rule,
        string original,
        string boundary,
        string fromLayoutId,
        string appId,
        AutoFixTargetSession? targetSession)
    {
        var boundaryToPreserve = BoundaryOrSpace(boundary);
        if (targetSession is null
            || targetValidator.CaptureReplacementAnchor(targetSession, appId, original, boundaryToPreserve) is not { } anchor)
        {
            LogTargetUnverifiable(original, appId);
            return;
        }

        var language = LanguageHintForLayoutId(fromLayoutId);
        var proposal = new AutoFixProposal(original, rule.Target, boundaryToPreserve, fromLayoutId, fromLayoutId, 0, 1, 0, language, language,
            appId, clock.Now, anchor, AutoFixProposalKind.CustomRule);
        UpdateCustomRuleDecision(rule.Target, original);
        MarkDecision(AutoFixDecisionOutcome.Proposed, null, original);
        PresentProposal(proposal);
    }

    /// <summary>Records the presentation contract without touching windows or input.</summary>
    internal void RecordProposalPresentation(AutoFixProposal proposal)
    {
        // A presentation is the final decision for this token. Do not also flush its draft.
        if (activeDecisionDraft?.Source == proposal.Original)
        {
            activeDecisionDraft = null;
        }

        var current = settings();
        decisionHistory?.Record(proposal.DecisionObservation(current.AutoFixProposalWindow, current.AutoFixCandidateSeparation, current.AutoFixMinWordLength));
    }

    private void PresentProposal(AutoFixProposal proposal, bool recordDecision = true)
    {
        if (recordDecision)
        {
            RecordProposalPresentation(proposal);
        }

        presenter.ShowProposal(
            new TypingProposalHint(proposal.HintKind, proposal.Original, proposal.Candidate, proposal.CreatesRuleOnAcceptance),
            TimeSpan.FromSeconds(cadence.ProposalDuration),
            new TypingProposalActions(
                Replace: OnWorker(() =>
                {
                    var applied = AcceptProposal(proposal);
                    LogProposalResolution(proposal, applied ? "accepted" : "accept_failed");
                }),
                Dismiss: OnWorker(() =>
                {
                    LogProposalResolution(proposal, "esc");
                    ShowProposalRecovery(proposal);
                }),
                TypedOver: OnWorker(() =>
                {
                    LogProposalResolution(proposal, "typed_over");
                    DemoteProposalToChip(proposal);
                }),
                TimedOut: OnWorker(() =>
                {
                    LogProposalResolution(proposal, "timed_out");
                    ShowProposalRecovery(proposal);
                }),
                NeverReplace: OnWorker(() =>
                {
                    LogProposalResolution(proposal, "never_replace");
                    NeverReplace(proposal);
                })));
    }

    /// <summary>Where the panel's death used to be the end of the road, the fix now waits, passive and
    /// keyboard-transparent, for the user to click it in or let it fade.</summary>
    private void DemoteProposalToChip(AutoFixProposal proposal)
    {
        if (pendingDeferredChip is { } previous)
        {
            LogProposalResolution(previous, "chip_superseded");
        }

        pendingDeferredChip = proposal;
        presenter.ShowDeferredChip(
            proposal.Original,
            proposal.Candidate,
            TimeSpan.FromSeconds(cadence.ChipTimeToLive),
            OnWorker(ApplyDeferredChip),
            OnWorker(() => DropDeferredChip("chip_dismissed")),
            OnWorker(() => DropDeferredChip("chip_expired")));
    }

    private void ApplyDeferredChip()
    {
        if (pendingDeferredChip is not { } chip)
        {
            return;
        }

        pendingDeferredChip = null;

        // The captured anchor survives text typed after it. A chip exists because the user typed over the proposal,
        // so a blind anchor is never safe here; re-locate by content instead.
        if (chip.ReplacementAnchor.SurvivesLaterTyping && targetValidator.IsReplacementAnchorValid(chip.ReplacementAnchor))
        {
            LogProposalResolution(chip, AcceptProposal(chip) ? "chip_applied" : "chip_apply_failed");
            return;
        }

        if (targetValidator.CaptureRetroactiveAnchor(chip.BundleId, chip.ReplacementAnchor.Field, chip.Original, chip.Boundary) is not { } anchor)
        {
            // The run is no longer (uniquely) in the field: sent, self-corrected or duplicated. Touch nothing.
            LogProposalResolution(chip, "chip_apply_failed");
            return;
        }

        var reanchored = chip with { ReplacementAnchor = anchor };
        LogProposalResolution(chip, AcceptProposal(reanchored) ? "chip_applied" : "chip_apply_failed");
    }

    private void DropDeferredChip(string resolution)
    {
        if (pendingDeferredChip is not { } chip)
        {
            return;
        }

        pendingDeferredChip = null;
        presenter.DismissChip();
        LogProposalResolution(chip, resolution);
    }

    /// <summary>What became of a shown proposal: the acceptance rate every timing decision is tuned against.</summary>
    private void LogProposalResolution(AutoFixProposal proposal, string resolution)
    {
        var ageMs = (int)((clock.Now - proposal.CreatedAt) * 1000);
        Log.Typing.Info($"auto_fix_proposal_resolved app={Log.Public(proposal.BundleId)} layout={Log.Public(proposal.FromLayoutId)} proposal_id={Log.Public(proposal.Id)} proposal_kind={Log.Public(SwiftRawValue.Of(proposal.Kind))} resolution={Log.Public(resolution)} original_length={Log.Public(Graphemes.Count(proposal.Original))} age_ms={Log.Public(ageMs)}");
    }

    private bool AcceptProposal(AutoFixProposal proposal)
    {
        switch (proposal.Kind)
        {
            case AutoFixProposalKind.Detected:
                {
                    var canCreateRule = CanCreateRule(proposal);
                    var applied = ApplyProposal(
                        proposal,
                        canCreateRule ? "proposal_auto_rule" : "proposal",
                        canCreateRule ? ReplacementHistoryKind.AutoRuleApplied : ReplacementHistoryKind.AutoFixApplied);
                    if (applied && canCreateRule)
                    {
                        CreateRuleFromProposal(proposal);
                    }

                    return applied;
                }

            case AutoFixProposalKind.CustomRule:
                return ApplyProposal(proposal, "custom_rule_proposal", ReplacementHistoryKind.AutoRuleApplied);
            default:
                return ApplyProposal(proposal, "spelling_proposal");
        }
    }

    private bool ApplyProposal(AutoFixProposal proposal, string source, ReplacementHistoryKind historyKind = ReplacementHistoryKind.AutoFixApplied)
    {
        var isPhrase = ContainsWhitespace(proposal.Original);
        if (targetValidator.ReplaceAnchoredText(proposal.ReplacementAnchor, proposal.Candidate) is not { } result)
        {
            RecordMutationFailure(
                proposal.Original,
                proposal.Candidate,
                proposal.FromLayoutId,
                proposal.TargetLayoutId,
                proposal.BundleId,
                isPhrase ? AutoFixDecisionScope.Phrase : AutoFixDecisionScope.Word,
                proposal.Algorithm,
                proposal.CurrentLang,
                proposal.TargetLang,
                proposal.CandidateOrigin);
            return false;
        }

        Log.Typing.Info($"proposal accepted: originalLength={Log.Public(Graphemes.Count(proposal.Original))} candidateLength={Log.Public(Graphemes.Count(proposal.Candidate))}");
        ResetLayoutIncident();
        if (proposal.ChangesInputLayout)
        {
            SwitchLayoutIfNeeded(proposal.FromLayoutId, proposal.TargetLayoutId, isPhrase ? ReplacementScope.Phrase : ReplacementScope.SingleToken);
        }

        var canUndo = SetPendingUndo(proposal.Original, proposal.Candidate, proposal.FromLayoutId, proposal.TargetLayoutId,
            proposal.ChangesInputLayout, result.RecoveryAnchor);
        hostCalls.RecordReplacement(proposal.Candidate);
        ShowReplacementFeedback(canUndo);
        LogApplied(proposal.BundleId, proposal.TargetLayoutId, proposal.Original, proposal.Candidate, proposal.ScoreOriginal,
            proposal.ScoreCandidate, proposal.CurrentLang, proposal.TargetLang, source, proposal.Id);
        RecordHistory(historyKind, proposal.Original, proposal.Candidate, proposal.FromLayoutId, proposal.TargetLayoutId, proposal.BundleId);
        return true;
    }

    private void CreateRuleFromProposal(AutoFixProposal proposal)
    {
        if (!CanCreateRule(proposal))
        {
            return;
        }

        var rules = settings().CustomAutoReplaceRules
            .Where(rule => !string.Equals(rule.Source, proposal.Original, StringComparison.OrdinalIgnoreCase))
            .ToList();
        rules.Add(new CustomAutoReplaceRule
        {
            Source = proposal.Original,
            Target = proposal.Candidate,
            CreatedAt = clock.UtcNow,
            CreatedFromRecommendation = true,
        });
        hostCalls.SetCustomAutoReplaceRules(rules);

        // A rule for a word overrides an older "never replace" for it, the learned spelling included.
        hostCalls.RemoveNeverFixWord(proposal.Original);
    }

    private static bool CanCreateRule(AutoFixProposal proposal)
    {
        if (!proposal.CreatesRuleOnAcceptance)
        {
            return false;
        }

        var source = proposal.Original.Trim();
        var target = proposal.Candidate.Trim();
        return source.Length > 0 && target.Length > 0 && !ContainsWhitespace(source) && !ContainsWhitespace(target);
    }

    private void NeverReplace(AutoFixProposal proposal)
    {
        hostCalls.AddNeverFixWord(proposal.Original);
        ClearRecovery();
    }

    private void ShowProposalRecovery(AutoFixProposal proposal)
    {
        pendingProposalRecovery = new PendingProposalRecovery(proposal, clock.Now + 10);
        pendingReapply = null;
        presenter.ShowRecovery(TypingRecoveryHint.BringBackProposal, OnWorker(ReopenProposalRecovery));
    }

    private void ReopenProposalRecovery()
    {
        if (pendingProposalRecovery is not { } pending
            || !pending.IsValid(clock.Now)
            || !pending.Proposal.ReplacementAnchor.SurvivesLaterTyping
            || !targetValidator.IsReplacementAnchorValid(pending.Proposal.ReplacementAnchor))
        {
            ClearRecovery();
            return;
        }

        pendingProposalRecovery = null;
        PresentProposal(pending.Proposal, recordDecision: false);
    }

    private void ShowReapplyRecovery(PendingReapply pending)
    {
        pendingReapply = pending;
        pendingProposalRecovery = null;
        presenter.ShowRecovery(TypingRecoveryHint.ApplyAgain, OnWorker(ReapplyPendingFix));
    }

    private void ReapplyPendingFix()
    {
        if (pendingReapply is not { } pending || !pending.IsValid(clock.Now))
        {
            ClearRecovery();
            return;
        }

        if (targetValidator.ReplaceAnchoredText(pending.ReplacementAnchor, pending.Replacement) is not { } result)
        {
            RecordMutationFailure(pending.Original, pending.Replacement, pending.FromLayoutId, pending.TargetLayoutId, CurrentAppId(),
                ContainsWhitespace(pending.Original) ? AutoFixDecisionScope.Phrase : AutoFixDecisionScope.Word);
            ClearRecovery();
            return;
        }

        pendingReapply = null;
        if (pending.ChangesInputLayout)
        {
            SwitchLayout(pending.TargetLayoutId);
        }

        var canUndo = SetPendingUndo(pending.Original, pending.Replacement, pending.FromLayoutId, pending.TargetLayoutId,
            pending.ChangesInputLayout, result.RecoveryAnchor);
        hostCalls.RecordReplacement(pending.Replacement);
        ShowReplacementFeedback(canUndo);
    }

    private void ClearRecovery()
    {
        pendingProposalRecovery = null;
        pendingReapply = null;
        presenter.DismissFixToast();
    }

    private void ShowReplacementFeedback(bool canUndo)
    {
        if (!settings().AutoFixToastEnabled)
        {
            return;
        }

        presenter.ShowFixToast(focusedField.Caret(), canUndo ? OnWorker(UndoFromToast) : null);
    }

    private bool SetPendingUndo(
        string original,
        string replacement,
        string fromLayoutId,
        string targetLayoutId,
        bool changesInputLayout,
        TextReplacementAnchor? recoveryAnchor)
    {
        implicitUndoWatch = new ImplicitUndoWatch(clock.Now, CurrentAppId());
        if (recoveryAnchor is null)
        {
            lastFix = null;
            return false;
        }

        lastFix = new PendingUndo(original, replacement, fromLayoutId, targetLayoutId, changesInputLayout, clock.Now, recoveryAnchor);
        return true;
    }

    private void ApplyCustomRule(CustomAutoReplaceRule rule, string original, string boundary, string appId, AutoFixTargetSession? targetSession)
    {
        if (PerformAnchoredReplacement(original, rule.Target, BoundaryOrSpace(boundary), appId, targetSession) is not { } result)
        {
            return;
        }

        Log.Typing.Info($"custom rule applying: sourceLength={Log.Public(Graphemes.Count(rule.Source))} targetLength={Log.Public(Graphemes.Count(rule.Target))}");
        UpdateCustomRuleDecision(rule.Target, original);
        MarkDecision(AutoFixDecisionOutcome.RuleApplied, null, original);
        var fromLayoutId = layouts.CurrentId;
        var canUndo = SetPendingUndo(original, rule.Target, fromLayoutId, fromLayoutId, false, result.RecoveryAnchor);
        hostCalls.RecordReplacement(rule.Target);
        ShowReplacementFeedback(canUndo);
        var origin = rule.CreatedFromRecommendation ? "recommendation" : "manual";
        Log.Typing.Info($"auto_fix_applied app={Log.Public(appId)} layout={Log.Public(fromLayoutId)} original_length={Log.Public(Graphemes.Count(original))} replacement_length={Log.Public(Graphemes.Count(rule.Target))} rule_origin={Log.Public(origin)} source=custom_rule");
        RecordHistory(ReplacementHistoryKind.AutoRuleApplied, original, rule.Target, fromLayoutId, null, appId);
    }

    private TextReplacementResult? PerformAnchoredReplacement(
        string original,
        string candidate,
        string boundary,
        string appId,
        AutoFixTargetSession? targetSession,
        bool allowsKeyboardFallback = true)
    {
        if (targetSession is null)
        {
            LogSkip(AutoFixSkipReason.TargetUnverifiable, original, appId, extra: "target_reason=missing_session");
            return null;
        }

        if (targetValidator.CaptureReplacementAnchor(targetSession, appId, original, boundary, allowsKeyboardFallback) is not { } anchor)
        {
            LogTargetUnverifiable(original, appId);
            return null;
        }

        if (targetValidator.ReplaceAnchoredText(anchor, candidate) is not { } result)
        {
            LogSkip(AutoFixSkipReason.ReplacementNotCommitted, original, appId,
                extra: $"target_reason={targetValidator.LastReplaceFailureReason ?? "editor_content_mismatch"}");
            return null;
        }

        return result;
    }

    private void SwitchLayoutIfNeeded(string fromLayoutId, string targetLayoutId, ReplacementScope scope)
    {
        switch (settings().LayoutSwitchPolicy)
        {
            case AutoFixLayoutSwitchPolicy.AlwaysSwitchToReplacementLayout:
                SwitchLayout(targetLayoutId);
                return;
            case AutoFixLayoutSwitchPolicy.KeepCurrentLayout:
                return;
            default:
                break;
        }

        switch (scope)
        {
            case ReplacementScope.Phrase:
                SwitchLayout(targetLayoutId);
                return;
            case ReplacementScope.CustomRule:
                return;
            default:
                if (consecutiveReplacementDirection is { } direction
                    && direction.FromLayoutId == fromLayoutId
                    && direction.TargetLayoutId == targetLayoutId)
                {
                    direction.Count += 1;
                }
                else
                {
                    consecutiveReplacementDirection = new AutoFixReplacementDirection(fromLayoutId, targetLayoutId) { Count = 1 };
                }

                if (consecutiveReplacementDirection.Count >= 2)
                {
                    SwitchLayout(targetLayoutId);
                }

                return;
        }
    }

    private static void LogApplied(
        string appId,
        string layoutId,
        string original,
        string candidate,
        double scoreOriginal,
        double scoreCandidate,
        string fromLang,
        string toLang,
        string source,
        Guid? proposalId = null)
    {
        var id = proposalId?.ToString() ?? "none";
        Log.Typing.Info($"auto_fix_applied app={Log.Public(appId)} layout={Log.Public(layoutId)} proposal_id={Log.Public(id)} original_length={Log.Public(Graphemes.Count(original))} replacement_length={Log.Public(Graphemes.Count(candidate))} score_original={Log.Public(scoreOriginal)} score_candidate={Log.Public(scoreCandidate)} from_lang={Log.Public(fromLang)} to_lang={Log.Public(toLang)} source={Log.Public(source)}");
    }
}
