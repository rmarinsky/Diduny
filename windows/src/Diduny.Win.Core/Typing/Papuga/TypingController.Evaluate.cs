using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Typing.Papuga;

// Port of: AutoFixController.evaluateAndMaybeFix and the layout-incident (phrase run) machinery
// (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixController.swift)
public sealed partial class TypingController
{
    private enum LayoutIncidentFinalizeTrigger
    {
        /// <summary>The user genuinely paused, so a panel in front of them is fine.</summary>
        Idle,

        /// <summary>A boundary keystroke closed the run while they were still typing: proposals become the chip.</summary>
        MidFlow,
    }

    private void EvaluateAndMaybeFix(string boundary, string keyLayoutId)
    {
        var word = buffer;
        if (word.Length == 0)
        {
            // Boundary fired with nothing typed: the latch is cleared by NoteBoundary in the caller.
            return;
        }

        if (focusedField.IsPassword())
        {
            buffer = string.Empty;
            return;
        }

        var appId = CurrentAppId();
        var currentId = CurrentLayoutId(keyLayoutId);
        var currentLang = LanguageHintForLayoutId(currentId);
        var algorithm = TypingSettings.AppleNlAlgorithm;
        BeginDecision(word, currentId, currentLang, appId, algorithm);
        try
        {
            EvaluateWordAtBoundary(word, boundary, appId, currentId, currentLang, algorithm);
        }
        finally
        {
            FinishDecision();
        }
    }

    private void EvaluateWordAtBoundary(string word, string boundary, string appId, string currentId, string currentLang, string algorithm)
    {
        var targetSession = targetValidator.Session;
        var targetValidation = targetValidator.ValidateCurrentTarget(appId, word, boundary);
        if (targetValidation.State == AutoFixTargetValidation.Kind.Changed)
        {
            LogSkip(AutoFixSkipReason.TargetChanged, word, appId, extra: $"target_reason={targetValidation.Reason} from_lang={currentLang}");
            ResetLayoutIncident();
            return;
        }

        var appPolicy = AppPolicy(appId);
        if (appPolicy == AutoFixAppPolicy.Disabled)
        {
            LogSkip(AutoFixSkipReason.UnsafeEditor, word, appId, extra: $"app_policy={SwiftRawValue.Of(appPolicy)}");
            ResetLayoutIncident();
            return;
        }

        var canMutateDirectly = targetValidation.CanMutate && appPolicy.AllowsAutomaticMutation();
        var current = settings();

        if (manualCorrectionTracker.NoteCompletedWord(word, currentLang, appId.Length == 0 ? null : appId, clock.Now) is { } correction)
        {
            // The user is fixing this text by hand: offering to fix it too would race them.
            if (pendingDeferredChip is { } chip && ManualCorrectionTracker.PhraseContainsToken(chip.Original, correction.Source))
            {
                DropDeferredChip("chip_self_corrected");
            }
        }

        // The guard protects against a word glued to text after a click. When the field proves the word stands alone,
        // the danger is absent and the word stays fixable.
        if (editingGuard.ShouldSuppress(current.AutoFixConservativeEditingGuard)
            && targetValidator.TypedWordStandsAloneRejection(word, BoundaryOrSpace(boundary)) is { } guardReason)
        {
            LogSkip(AutoFixSkipReason.EditingContext, word, appId, extra: $"from_lang={currentLang} guard_reason={guardReason}");
            ResetLayoutIncident();

            // Words the user curated keep their meaning; anything else unmistakably wrong-layout still earns the switch.
            if (appPolicy.AllowsAutomaticMutation()
                && !IsBlocklisted(appId)
                && !AutoFixDecision.IsInAllowlist(word, current.AutoFixAllowlist)
                && !current.CustomAutoReplaceRules.Any(rule => rule.Matches(word))
                && EvaluateWord(word, currentId, current.AutoFixThreshold).Replacement is { } best)
            {
                SwitchLayoutWithoutReplacing(currentId, best.TargetId, appId, "editing_context");
            }

            return;
        }

        if (IsBlocklisted(appId))
        {
            LogSkip(AutoFixSkipReason.Blocklist, word, appId);
            ResetLayoutIncident();
            return;
        }

        // An explicit "Never replace" overrides every mutation source, an older custom rule included.
        if (AutoFixDecision.IsInAllowlist(word, current.AutoFixAllowlist))
        {
            LogSkip(AutoFixSkipReason.Allowlist, word, appId);

            // The word stays untouched, but it ends the run rather than destroying it: the words before it are still
            // a mistake worth judging.
            FinalizeLayoutIncident(trigger: LayoutIncidentFinalizeTrigger.MidFlow, typedPastRun: true);
            return;
        }

        if (FirstMatchingRule(current.CustomAutoReplaceRules, word) is { } rule)
        {
            ResetLayoutIncident();
            if (canMutateDirectly)
            {
                ApplyCustomRule(rule, word, boundary, appId, targetSession);
            }
            else if (appPolicy.AllowsProposal())
            {
                ShowRuleProposal(rule, word, boundary, currentId, appId, targetSession);
            }
            else
            {
                LogSkip(AutoFixSkipReason.UnsafeEditor, word, appId);
            }

            return;
        }

        var threshold = current.AutoFixThreshold;
        var evaluation = EvaluateWord(word, currentId, threshold);
        var scoreOriginal = evaluation.ScoreOriginal;
        UpdateDecisionCandidates(scoreOriginal, evaluation.Candidates, threshold);
        var disposition = evaluation.Disposition;
        if (disposition.Kind == AutoFixWordDispositionKind.FixSpelling)
        {
            // An ordinary word of the current language: it ends any layout run.
            ResetLayoutIncident();
            ApplySpellingFix(word, disposition.Text!, boundary, currentId, currentLang, algorithm, appId, targetSession,
                canMutateDirectly, appPolicy.AllowsProposal());
            return;
        }

        if (disposition.Kind == AutoFixWordDispositionKind.Keep)
        {
            var reason = disposition.KeepReason!.Value;
            LogSkip(reason, word, appId, currentId);
            ResetLayoutIncident();
            if (reason != AutoFixSkipReason.LikelySpellingTypo)
            {
                ObserveTyped(word, currentLang, appId);
            }

            return;
        }

        if (evaluation.Selection is not { } selection)
        {
            ResetLayoutIncident();
            ObserveTyped(word, currentLang, appId);
            return;
        }

        var targetId = selection.Best.TargetId;
        var targetLang = selection.Best.TargetLang;
        var candidate = selection.Best.Candidate;
        var scoreCandidate = selection.Best.ScoreCandidate;
        var isAmbiguousTarget = selection.IsAmbiguous;
        SelectDecisionCandidate(selection.Best);

        var shared = new TokenContext(word, candidate, boundary, currentId, targetId, scoreOriginal, threshold, algorithm,
            currentLang, targetLang, appId, canMutateDirectly, appPolicy.AllowsProposal(), targetSession);

        if (disposition.Kind == AutoFixWordDispositionKind.ShortWord)
        {
            LogSkip(AutoFixSkipReason.TooShort, word, appId, currentId);
            HandleLayoutIncidentToken(shared, scoreCandidate, scoreCandidate, false, LayoutIncidentEvidence.Neutral, DeferredSingleAction.None);
            return;
        }

        // Hard guard against false positives like "faster" -> "афіеук": a real word of the current language is meant.
        var hasLexicalCore = new BufferedToken(word).Core.Length > 0;
        if (disposition.Kind == AutoFixWordDispositionKind.SourceWord)
        {
            LogSkip(AutoFixSkipReason.OriginalIsRealWord, word, appId, currentId, $"from_lang={currentLang}");
            var evidence = AutoFixWordEvaluator.IsAmbiguousShortSourceWord(word, candidate, targetLang, spellChecker)
                ? LayoutIncidentEvidence.Neutral
                : LayoutIncidentEvidence.Contradiction;
            HandleLayoutIncidentToken(shared, scoreCandidate, scoreCandidate, false, evidence, DeferredSingleAction.None);
            return;
        }

        if (disposition.Kind == AutoFixWordDispositionKind.SuggestLayout)
        {
            if (appPolicy.AllowsProposal())
            {
                MaybeShowProposal(word, candidate, boundary, currentId, targetId, scoreOriginal, scoreCandidate, threshold,
                    algorithm, currentLang, targetLang, appId, targetSession, force: true);
            }

            ResetLayoutIncident();
            return;
        }

        if (disposition.Kind == AutoFixWordDispositionKind.SuggestCompound)
        {
            if (appPolicy.AllowsProposal() && current.AutoFixProposalEnabled)
            {
                ShowCompoundProposal(word, disposition.Text!, boundary, currentId, targetId, currentLang, targetLang, algorithm,
                    appId, targetSession, scoreOriginal, threshold);
            }

            ResetLayoutIncident();
            return;
        }

        if (disposition.Kind == AutoFixWordDispositionKind.SuggestSpelling && disposition.Typo is { ShouldSuppressAutoReplace: true } typo)
        {
            var distance = typo.EditDistance is { } d ? d.ToString(System.Globalization.CultureInfo.InvariantCulture) : "none";
            LogSkip(AutoFixSkipReason.LikelySpellingTypo, word, appId, extra:
                $"candidate_length={Graphemes.Count(candidate)} from_lang={currentLang} to_lang={targetLang} has_spell_suggestion={typo.Suggestion is not null} edit_distance={distance}");
            if (isCapturingLayoutIncident || pendingSingleDecision is not null)
            {
                MarkDecisionAggregateOnly(word);
                ResetLayoutIncident();
                return;
            }

            if (typo.Suggestion is { } suggestion && typo.EditDistance is { } editDistance)
            {
                var confidence = AutoFixDecision.SpellingConfidence(word, suggestion, editDistance);
                if (appPolicy.AllowsProposal() && current.AutoFixProposalEnabled)
                {
                    ShowSpellingProposal(word, suggestion, confidence, boundary, currentId, currentLang, algorithm, appId, targetSession);
                }
                else
                {
                    UpdateSpellingDecision(suggestion, word, confidence);
                    MarkDecision(AutoFixDecisionOutcome.Skipped, AutoFixSkipReason.LikelySpellingTypo.RawValue(), word,
                        AutoFixDecisionSignalKind.SpellingSuggestion, AutoFixDecisionCandidateOrigin.Spelling);
                }
            }
            else
            {
                MarkDecisionAggregateOnly(word);
            }

            ResetLayoutIncident();
            return;
        }

        var effectiveScoreCandidate = evaluation.EffectiveScore;
        var effectiveThreshold = evaluation.Threshold;
        UpdateEffectiveDecisionScore(effectiveScoreCandidate, effectiveThreshold);
        Log.Typing.Debug($"eval scores original={Log.Public(scoreOriginal)} candidate={Log.Public(effectiveScoreCandidate)} threshold={Log.Public(effectiveThreshold)}");
        var effective = shared with { Threshold = effectiveThreshold };

        if (disposition.Kind != AutoFixWordDispositionKind.Replace && !selection.IsAmbiguous)
        {
            LogSkip(AutoFixSkipReason.BelowThreshold, word, appId, currentId,
                $"score_original={scoreOriginal:0.###} score_candidate={effectiveScoreCandidate:0.###} score_candidate_raw={scoreCandidate:0.###} algorithm={algorithm} from_lang={currentLang} to_lang={targetLang}");
            var shouldOfferSingleProposal = appPolicy.AllowsProposal() && (
                AutoFixProposalPolicy.ShouldSuggest(scoreOriginal, effectiveScoreCandidate, effectiveThreshold, current.AutoFixProposalWindow)
                || AutoFixDecision.ShouldSuggestSingleTokenLayoutMistake(word, candidate, targetLang, effectiveScoreCandidate));
            if (HandleLayoutIncidentToken(
                effective,
                effectiveScoreCandidate,
                scoreCandidate,
                false,
                LayoutIncidentEvidenceFor(word, candidate, currentLang, targetLang, targetId, effectiveScoreCandidate),
                shouldOfferSingleProposal ? DeferredSingleAction.Proposal(force: false) : DeferredSingleAction.None))
            {
                return;
            }

            if (appPolicy.AllowsProposal())
            {
                MaybeShowProposal(word, candidate, boundary, currentId, targetId, scoreOriginal, effectiveScoreCandidate, effectiveThreshold,
                    algorithm, currentLang, targetLang, appId, targetSession);
            }

            return;
        }

        DeferredSingleAction deferredAction;
        if (!hasLexicalCore)
        {
            deferredAction = DeferredSingleAction.None;
        }
        else if (!canMutateDirectly || isAmbiguousTarget)
        {
            deferredAction = appPolicy.AllowsProposal() ? DeferredSingleAction.Proposal(force: true) : DeferredSingleAction.None;
        }
        else
        {
            deferredAction = DeferredSingleAction.Replace;
        }

        if (HandleLayoutIncidentToken(
            effective,
            effectiveScoreCandidate,
            scoreCandidate,
            evaluation.Replacement is not null,
            LayoutIncidentEvidenceFor(word, candidate, currentLang, targetLang, targetId, effectiveScoreCandidate),
            deferredAction))
        {
            return;
        }

        if (!canMutateDirectly)
        {
            if (evaluation.Replacement is not null && appPolicy.AllowsAutomaticMutation())
            {
                SwitchLayoutWithoutReplacing(currentId, targetId, appId, "target_unverifiable");
            }

            if (appPolicy.AllowsProposal())
            {
                MaybeShowProposal(word, candidate, boundary, currentId, targetId, scoreOriginal, effectiveScoreCandidate, effectiveThreshold,
                    algorithm, currentLang, targetLang, appId, targetSession, force: true);
            }
            else
            {
                LogSkip(AutoFixSkipReason.UnsafeEditor, word, appId, extra: $"app_policy={SwiftRawValue.Of(appPolicy)}");
            }

            ResetLayoutIncident();
            return;
        }

        ResetLayoutIncident();

        // Two plausible target layouts within the separation margin: don't guess a direction, propose instead.
        if (isAmbiguousTarget)
        {
            var runnerUpLang = selection.RunnerUp is { } runnerUp ? LanguageHintForLayoutId(runnerUp.TargetId) : string.Empty;
            LogSkip(AutoFixSkipReason.AmbiguousTarget, word, appId, currentId, $"from_lang={currentLang} to_lang={targetLang} runner_up_lang={runnerUpLang}");
            if (appPolicy.AllowsProposal())
            {
                MaybeShowProposal(word, candidate, boundary, currentId, targetId, scoreOriginal, effectiveScoreCandidate, effectiveThreshold,
                    algorithm, currentLang, targetLang, appId, targetSession, force: true);
            }

            return;
        }

        var didApply = ApplyFix(word, candidate, boundary, currentId, targetId, scoreOriginal, effectiveScoreCandidate, algorithm,
            currentLang, targetLang, appId, targetSession);
        if (!didApply)
        {
            SwitchLayoutWithoutReplacing(currentId, targetId, appId, "replacement_failed");
        }
    }

    private static CustomAutoReplaceRule? FirstMatchingRule(IReadOnlyList<CustomAutoReplaceRule> rules, string word)
    {
        foreach (var rule in rules)
        {
            if (rule.Matches(word))
            {
                return rule;
            }
        }

        return null;
    }

    private AutoFixWordEvaluation EvaluateWord(string word, string currentId, double threshold)
    {
        var current = settings();
        var targets = new List<LayoutInfo>();
        foreach (var id in layouts.CandidateTargets(currentId))
        {
            if (LayoutById(id) is { } layout)
            {
                targets.Add(layout);
            }
        }

        var configuration = new AutoFixWordEvaluator.Configuration
        {
            MinimumLength = current.AutoFixMinWordLength,
            Threshold = threshold,
            CandidateSeparation = current.AutoFixCandidateSeparation,
            SpellingTypoGuardEnabled = current.AutoFixSpellingTypoGuardEnabled,
            SpellingTypoGuardMinimumLength = current.AutoFixSpellingTypoGuardMinWordLength,
            SpellingTypoGuardMaximumDistance = current.AutoFixSpellingTypoGuardMaxEditDistance,
        };
        var previousWord = layoutIncident.Tokens.Count > 0 ? layoutIncident.Tokens[^1].Original : null;
        return evaluator.Evaluate(word, LayoutById(currentId), targets, configuration, previousWord);
    }

    /// <summary>The text could not be replaced safely, but the evidence that the layout is wrong stands on its own:
    /// switching now stops the mistake at this word. What is already typed stays; the manual hotkey converts it.</summary>
    private void SwitchLayoutWithoutReplacing(string fromLayoutId, string targetLayoutId, string appId, string cause)
    {
        if (settings().LayoutSwitchPolicy == AutoFixLayoutSwitchPolicy.KeepCurrentLayout
            || fromLayoutId == targetLayoutId
            || layouts.CurrentId != fromLayoutId)
        {
            return;
        }

        SwitchLayout(targetLayoutId);
        Log.Typing.Info($"auto_fix_layout_only app={Log.Public(appId)} layout={Log.Public(targetLayoutId)} cause={Log.Public(cause)}");
    }

    private LayoutIncidentEvidence LayoutIncidentEvidenceFor(
        string original,
        string candidate,
        string sourceLanguage,
        string targetLanguage,
        string targetLayoutId,
        double candidateScore)
    {
        var assessment = PhraseLayoutPolicy.Assess(original, candidate, sourceLanguage, targetLanguage, targetLayoutId, isAmbiguous: false,
            (word, language) => !spellChecker.IsMisspelled(word, language));
        if (assessment is PhraseTokenAssessment.LayoutCandidate)
        {
            return LayoutIncidentEvidence.Strong;
        }

        if (assessment == PhraseTokenAssessment.Keep)
        {
            return LayoutIncidentEvidence.Contradiction;
        }

        return AutoFixDecision.ShouldSuggestSingleTokenLayoutMistake(original, candidate, targetLanguage, candidateScore)
            ? LayoutIncidentEvidence.Strong
            : LayoutIncidentEvidence.Neutral;
    }

    /// <param name="scoreCandidate">The effective candidate score.</param>
    /// <param name="rawScoreCandidate">The un-boosted language score. Only the instant-apply bypass reads it.</param>
    private bool HandleLayoutIncidentToken(
        TokenContext token,
        double scoreCandidate,
        double rawScoreCandidate,
        bool hasVerifiedLayoutWord,
        LayoutIncidentEvidence evidence,
        DeferredSingleAction singleAction)
    {
        var context = new LayoutIncidentContext(
            token.FromLayoutId,
            token.TargetLayoutId,
            token.Algorithm,
            token.CurrentLang,
            token.TargetLang,
            token.AppId,
            token.CanMutateDirectly,
            token.AllowsProposal,
            token.Threshold,
            token.TargetSession);
        var incidentToken = new LayoutIncidentToken(
            token.Original,
            token.Candidate,
            BoundaryOrSpace(token.Boundary),
            token.TargetLayoutId,
            evidence,
            BoundaryCaret: null);

        if (isCapturingLayoutIncident)
        {
            if (layoutIncidentContext is { } existing && !existing.Matches(context))
            {
                ResetLayoutIncident();
            }
            else
            {
                var result = layoutIncident.Append(incidentToken);
                if (result == LayoutIncidentAppendResult.TargetChanged)
                {
                    ResetLayoutIncident();
                }
                else if (result == LayoutIncidentAppendResult.WouldExceedCap)
                {
                    var untouchedSuffix = layoutIncident.TrailingBoundary + token.Original + incidentToken.Boundary;
                    FinalizeLayoutIncident(untouchedSuffix, LayoutIncidentFinalizeTrigger.MidFlow);
                    return HandleLayoutIncidentToken(token, scoreCandidate, rawScoreCandidate, hasVerifiedLayoutWord, evidence, singleAction);
                }
                else if (evidence == LayoutIncidentEvidence.Contradiction)
                {
                    MarkDecisionAggregateOnly(token.Original);
                    FinalizeLayoutIncident(trigger: LayoutIncidentFinalizeTrigger.MidFlow);
                    return true;
                }
                else if (result == LayoutIncidentAppendResult.ReachedCap
                         || layoutIncident.EndsSentence
                         || LayoutIncidentTracker.IsHardBoundary(token.Boundary))
                {
                    MarkDecisionAggregateOnly(token.Original);
                    FinalizeLayoutIncident(trigger: LayoutIncidentFinalizeTrigger.MidFlow);
                    return true;
                }
                else
                {
                    MarkDecisionAggregateOnly(token.Original);
                    ArmLayoutIncidentIdleTimer();
                    return true;
                }
            }
        }

        if (singleAction.Kind == DeferredSingleActionKind.Replace
            && AutoFixDecision.ShouldBypassLayoutIncidentGrace(rawScoreCandidate, hasVerifiedLayoutWord))
        {
            return false;
        }

        if (evidence == LayoutIncidentEvidence.Contradiction)
        {
            return false;
        }

        // A weak word is only weak alone: "nj" scores nothing by itself, yet in "nj ljhtxs" it is obviously "то". A
        // neutral token opens the run too; the joined run is judged as a whole at finalization.
        if (evidence == LayoutIncidentEvidence.Neutral)
        {
            if (layoutIncident.Append(incidentToken) == LayoutIncidentAppendResult.WouldExceedCap)
            {
                ResetLayoutIncident();
                return false;
            }

            layoutIncidentContext = context;
            isCapturingLayoutIncident = true;
            MarkDecisionAggregateOnly(token.Original);
            if (LayoutIncidentTracker.IsHardBoundary(token.Boundary))
            {
                FinalizeLayoutIncident(trigger: LayoutIncidentFinalizeTrigger.MidFlow);
            }
            else
            {
                ArmLayoutIncidentIdleTimer();
            }

            return true;
        }

        if (layoutIncident.Append(incidentToken) == LayoutIncidentAppendResult.WouldExceedCap)
        {
            ResetLayoutIncident();
            return false;
        }

        layoutIncidentContext = context;
        pendingSingleDecision = new DeferredSingleDecision(
            singleAction,
            token.Original,
            token.Candidate,
            incidentToken.Boundary,
            token.FromLayoutId,
            token.TargetLayoutId,
            token.ScoreOriginal,
            scoreCandidate,
            token.Threshold,
            token.Algorithm,
            token.CurrentLang,
            token.TargetLang,
            token.AppId,
            token.TargetSession);
        MarkDecisionAggregateOnly(token.Original);
        if (LayoutIncidentTracker.IsHardBoundary(token.Boundary))
        {
            ExecuteDeferredSingleDecision();
            return true;
        }

        var grace = cadence.SingleWordGrace;
        layoutIncidentTimerState.ArmSingleWord(clock.Now, grace);
        ScheduleLayoutIncidentTimer(grace);
        return true;
    }

    private void NotePrintableContinuation(double timestamp)
    {
        if (layoutIncidentTimerState.ConsumeFastContinuation(timestamp) && pendingSingleDecision is not null)
        {
            CancelLayoutIncidentTimer();
            pendingSingleDecision = null;
            isCapturingLayoutIncident = true;
            return;
        }

        if (isCapturingLayoutIncident)
        {
            CancelLayoutIncidentTimer();
            layoutIncidentTimerState.Reset();
        }
    }

    private void ArmLayoutIncidentIdleTimer()
    {
        var idle = cadence.CommitPause;
        layoutIncidentTimerState.ArmIncidentIdle(clock.Now, idle);
        ScheduleLayoutIncidentTimer(idle);
    }

    private void ScheduleLayoutIncidentTimer(double delay)
    {
        CancelLayoutIncidentTimer();
        layoutIncidentTimerTask = clock.Schedule(delay, OnWorker(() => HandleLayoutIncidentTimer(clock.Now)));
    }

    private void CancelLayoutIncidentTimer()
    {
        layoutIncidentTimerTask?.Cancel();
        layoutIncidentTimerTask = null;
    }

    private void HandleLayoutIncidentTimer(double timestamp)
    {
        if (layoutIncidentTimerState.TakeDueAction(timestamp) is not { } action)
        {
            return;
        }

        layoutIncidentTimerTask = null;
        if (action == LayoutIncidentTimerState.DueAction.ApplySingleWord)
        {
            ExecuteDeferredSingleDecision();
        }
        else
        {
            FinalizeLayoutIncident();
        }
    }

    private void ExecuteDeferredSingleDecision()
    {
        // A deferred single is valid only while its run still holds just that word. Once more tokens joined, the run
        // is judged as a whole.
        if (layoutIncident.WordCount > 1)
        {
            pendingSingleDecision = null;
            FinalizeLayoutIncident();
            return;
        }

        if (pendingSingleDecision is not { } decision)
        {
            ResetLayoutIncident();
            return;
        }

        ResetLayoutIncident();
        switch (decision.Action.Kind)
        {
            case DeferredSingleActionKind.None:
                return;
            case DeferredSingleActionKind.Replace:
                {
                    var didApply = ApplyFix(decision.Original, decision.Candidate, decision.Boundary, decision.FromLayoutId,
                        decision.TargetLayoutId, decision.ScoreOriginal, decision.ScoreCandidate, decision.Algorithm,
                        decision.CurrentLang, decision.TargetLang, decision.AppId, decision.TargetSession);
                    if (!didApply)
                    {
                        SwitchLayoutWithoutReplacing(decision.FromLayoutId, decision.TargetLayoutId, decision.AppId, "replacement_failed");
                    }

                    RecordDeferredSingleDecision(
                        decision,
                        didApply ? AutoFixDecisionOutcome.Replaced : AutoFixDecisionOutcome.Skipped,
                        didApply ? null : AutoFixSkipReason.TargetUnverifiable,
                        didApply ? AutoFixDecisionSignalKind.Replacement : AutoFixDecisionSignalKind.MutationFailure);
                    return;
                }

            default:
                {
                    var didPresent = MaybeShowProposal(decision.Original, decision.Candidate, decision.Boundary, decision.FromLayoutId,
                        decision.TargetLayoutId, decision.ScoreOriginal, decision.ScoreCandidate, decision.Threshold, decision.Algorithm,
                        decision.CurrentLang, decision.TargetLang, decision.AppId, decision.TargetSession, decision.Action.Force);
                    if (!didPresent)
                    {
                        RecordDeferredSingleDecision(decision, AutoFixDecisionOutcome.Skipped, AutoFixSkipReason.TargetUnverifiable,
                            AutoFixDecisionSignalKind.MutationFailure);
                    }

                    return;
                }
        }
    }

    private void FinalizeLayoutIncident(
        string? boundaryOverride = null,
        LayoutIncidentFinalizeTrigger trigger = LayoutIncidentFinalizeTrigger.Idle,
        bool typedPastRun = false)
    {
        if (layoutIncidentContext is not { } context || layoutIncident.IsEmpty)
        {
            ResetLayoutIncident();
            return;
        }

        var tokens = layoutIncident.Tokens.ToList();
        var judged = layoutIncident.JudgedTokens.ToList();
        var trailingBoundary = layoutIncident.TrailingBoundary;
        ResetLayoutIncident();

        // Judge and replace only the tokens that are part of the mistake: a trailing contradiction stays untouched.
        if (judged.Count == 0)
        {
            return;
        }

        var lastJudged = judged[^1];
        var trimmedTrailing = judged.Count != tokens.Count;
        var original = LayoutIncidentTracker.JoinedBody(judged, t => t.Original);
        var candidate = LayoutIncidentTracker.JoinedBody(judged, t => t.Candidate);
        var incidentBoundaryCaret = lastJudged.BoundaryCaret;
        var untouchedBoundary = trimmedTrailing || incidentBoundaryCaret is not null
            ? lastJudged.Boundary
            : boundaryOverride ?? trailingBoundary;
        var allowsBlindReplacement = LayoutIncidentTracker.AllowsBlindReplacement(
            typedPastRun || trimmedTrailing || boundaryOverride is not null,
            incidentBoundaryCaret);
        var scoreOriginal = scorer.Score(original, context.CurrentLang);
        var scoreCandidate = scorer.Score(candidate, context.TargetLang);
        var current = settings();
        var decision = LayoutIncidentTracker.RunVerdict(
            scoreOriginal,
            scoreCandidate,
            context.Threshold,
            current.AutoFixProposalWindow,
            judged.Any(t => t.Evidence == LayoutIncidentEvidence.Contradiction),
            judged.All(t => t.Evidence == LayoutIncidentEvidence.Strong),
            judged.Any(t => t.Evidence == LayoutIncidentEvidence.Strong),
            LayoutIncidentTracker.IsDictionaryBackedRun(judged));

        var phrase = new PhraseDecision(original, candidate, scoreOriginal, scoreCandidate, context);
        if (decision == LayoutIncidentDecision.Discard
            || AutoFixDecision.ShouldSuppressPhraseAutoReplace(original, candidate, context.CurrentLang, context.TargetLang, current.AutoFixAllowlist))
        {
            // Aggregate counts are enough to see the miss rate.
            RecordPhraseDecision(phrase, AutoFixDecisionOutcome.Skipped, AutoFixSkipReason.BelowThreshold, null);
            return;
        }

        if (decision == LayoutIncidentDecision.Replace && context.CanMutateDirectly)
        {
            var didApply = ApplyPhraseFix(original, candidate, untouchedBoundary, context, scoreOriginal, scoreCandidate, allowsBlindReplacement);
            if (!didApply)
            {
                SwitchLayoutWithoutReplacing(context.FromLayoutId, context.TargetLayoutId, context.AppId, "replacement_failed");
            }

            RecordPhraseDecision(
                phrase,
                didApply ? AutoFixDecisionOutcome.Replaced : AutoFixDecisionOutcome.Skipped,
                didApply ? null : AutoFixSkipReason.TargetUnverifiable,
                didApply ? AutoFixDecisionSignalKind.LayoutIncident : AutoFixDecisionSignalKind.MutationFailure);
            return;
        }

        if (decision == LayoutIncidentDecision.Replace)
        {
            SwitchLayoutWithoutReplacing(context.FromLayoutId, context.TargetLayoutId, context.AppId, "target_unverifiable");
        }

        if (!context.AllowsProposal || !current.AutoFixProposalEnabled)
        {
            RecordPhraseDecision(
                phrase,
                AutoFixDecisionOutcome.Skipped,
                context.CanMutateDirectly ? AutoFixSkipReason.BelowThreshold : AutoFixSkipReason.UnsafeEditor,
                AutoFixDecisionSignalKind.LayoutIncident);
            return;
        }

        var didPresent = MaybeShowProposal(original, candidate, untouchedBoundary, context.FromLayoutId, context.TargetLayoutId,
            scoreOriginal, scoreCandidate, context.Threshold, context.Algorithm, context.CurrentLang, context.TargetLang, context.AppId,
            context.TargetSession, force: true,
            presentation: trigger == LayoutIncidentFinalizeTrigger.MidFlow ? ProposalPresentation.Chip : ProposalPresentation.Panel);
        if (!didPresent)
        {
            RecordPhraseDecision(phrase, AutoFixDecisionOutcome.Skipped, AutoFixSkipReason.TargetUnverifiable, AutoFixDecisionSignalKind.MutationFailure);
        }
    }

    private void ResetLayoutIncident()
    {
        CancelLayoutIncidentTimer();
        layoutIncidentTimerState.Reset();
        layoutIncident.Reset();
        layoutIncidentContext = null;
        pendingSingleDecision = null;
        isCapturingLayoutIncident = false;
    }
}
