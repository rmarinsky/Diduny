using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

// Port of: LayoutIncidentTrackerTests (Packages/PapugaKit/Tests/PapugaKitTests/LayoutIncidentTrackerTests.swift), 19 tests.
public sealed class LayoutIncidentTrackerTests
{
    [Fact]
    public void High_phrase_margin_replaces_regardless_of_per_token_strength() =>
        Assert.Equal(LayoutIncidentDecision.Replace, LayoutIncidentTracker.RunVerdict(0.09, 0.99, 0.5, 0.22, hasContradiction: false));

    [Fact]
    public void Blind_replacement_refused_once_typed_past_without_caret()
    {
        Assert.False(LayoutIncidentTracker.AllowsBlindReplacement(typedPastRun: true, boundaryCaret: null));
        Assert.True(LayoutIncidentTracker.AllowsBlindReplacement(typedPastRun: true, boundaryCaret: 12));
        Assert.True(LayoutIncidentTracker.AllowsBlindReplacement(typedPastRun: false, boundaryCaret: null));
    }

    [Fact]
    public void Run_without_strong_token_never_auto_replaces() =>
        Assert.Equal(
            LayoutIncidentDecision.Propose,
            LayoutIncidentTracker.RunVerdict(0.09, 0.99, 0.5, 0.22, hasContradiction: false, hasStrongEvidence: false));

    [Fact]
    public void Margin_inside_proposal_window_proposes() =>
        Assert.Equal(LayoutIncidentDecision.Propose, LayoutIncidentTracker.RunVerdict(0.16, 0.60, 0.5, 0.22, hasContradiction: false));

    [Fact]
    public void Margin_below_window_discards() =>
        Assert.Equal(LayoutIncidentDecision.Discard, LayoutIncidentTracker.RunVerdict(0.5, 0.6, 0.5, 0.22, hasContradiction: false));

    [Fact]
    public void Unanimous_dictionary_support_proposes_despite_the_scorer()
    {
        Assert.Equal(
            LayoutIncidentDecision.Propose,
            LayoutIncidentTracker.RunVerdict(0.95, 0.5, 0.35, 0.22, hasContradiction: false, hasUnanimousDictionarySupport: true));
        Assert.Equal(
            LayoutIncidentDecision.Discard,
            LayoutIncidentTracker.RunVerdict(0.95, 0.5, 0.35, 0.22, hasContradiction: true, hasUnanimousDictionarySupport: true));
    }

    [Fact]
    public void Contradiction_inside_the_judged_run_never_auto_replaces() =>
        Assert.Equal(LayoutIncidentDecision.Propose, LayoutIncidentTracker.RunVerdict(0.05, 0.99, 0.5, 0.22, hasContradiction: true));

    [Fact]
    public void Trailing_contradiction_is_trimmed_from_the_judged_run()
    {
        var tracker = new LayoutIncidentTracker();
        tracker.Append(StrongToken("vj;yf", "можна", caret: 6));
        tracker.Append(StrongToken("dbrjhbcnfnb", "використати", caret: 18));
        tracker.Append(new LayoutIncidentToken("text", "еуые", " ", "uk", LayoutIncidentEvidence.Contradiction, 23));

        var judged = tracker.JudgedTokens;
        Assert.Equal(2, judged.Count);
        Assert.Equal("vj;yf dbrjhbcnfnb", LayoutIncidentTracker.JoinedBody(judged, t => t.Original));
        Assert.Equal("можна використати", LayoutIncidentTracker.JoinedBody(judged, t => t.Candidate));
        Assert.Equal(18, judged[^1].BoundaryCaret);
        Assert.DoesNotContain(judged, t => t.Evidence == LayoutIncidentEvidence.Contradiction);
    }

    [Fact]
    public void Run_of_only_contradictions_judges_as_empty()
    {
        var tracker = new LayoutIncidentTracker();
        tracker.Append(new LayoutIncidentToken("text", "еуые", " ", "uk", LayoutIncidentEvidence.Contradiction));
        Assert.Empty(tracker.JudgedTokens);
    }

    [Fact]
    public void Neutral_token_is_part_of_the_joined_run()
    {
        var tracker = new LayoutIncidentTracker();
        tracker.Append(NeutralToken("nj", "то"));
        tracker.Append(StrongToken("ljhtxs", "доречі"));

        Assert.Equal("nj ljhtxs", tracker.OriginalBody);
        Assert.Equal("то доречі", tracker.CandidateBody);
        Assert.Equal(2, tracker.JudgedTokens.Count);
    }

    [Fact]
    public void Neutral_emoji_adjacency_is_preserved()
    {
        var tracker = new LayoutIncidentTracker();
        tracker.Append(StrongToken("vj;yf", "можна"));
        tracker.Append(new LayoutIncidentToken("🙂", "🙂", " ", "uk", LayoutIncidentEvidence.Neutral));
        tracker.Append(StrongToken("dbrjhbcnfnb", "використати"));

        Assert.Equal("vj;yf 🙂 dbrjhbcnfnb", tracker.OriginalBody);
        Assert.Equal("можна 🙂 використати", tracker.CandidateBody);
    }

    [Fact]
    public void Sentence_boundary_recognises_source_or_converted_punctuation()
    {
        var sourceTerminated = new LayoutIncidentTracker();
        sourceTerminated.Append(StrongToken("wrong.", "словою"));
        var candidateTerminated = new LayoutIncidentTracker();
        candidateTerminated.Append(StrongToken("цкщтпю", "wrong."));

        Assert.True(sourceTerminated.EndsSentence);
        Assert.True(candidateTerminated.EndsSentence);
    }

    [Fact]
    public void Target_change_breaks_incident_instead_of_mixing_conversions()
    {
        var tracker = new LayoutIncidentTracker();
        Assert.Equal(LayoutIncidentAppendResult.Accepted, tracker.Append(StrongToken("one", "раз", target: "uk")));
        Assert.Equal(LayoutIncidentAppendResult.TargetChanged, tracker.Append(StrongToken("two", "два", target: "ru")));
        Assert.Equal(1, tracker.WordCount);
    }

    [Fact]
    public void Safety_cap_uses_words_or_utf16_without_splitting_stored_text()
    {
        var tracker = new LayoutIncidentTracker(maxWords: 30, maxUtf16Length: 300);
        for (var index = 0; index < 30; index++)
        {
            var result = tracker.Append(StrongToken($"w{index}", $"с{index}"));
            Assert.Equal(index == 29 ? LayoutIncidentAppendResult.ReachedCap : LayoutIncidentAppendResult.Accepted, result);
        }

        Assert.Equal(30, tracker.WordCount);
        Assert.True(tracker.IsAtSafetyCap);

        var utf16Tracker = new LayoutIncidentTracker(maxWords: 30, maxUtf16Length: 8);
        Assert.Equal(LayoutIncidentAppendResult.WouldExceedCap, utf16Tracker.Append(StrongToken("👨‍👩‍👧‍👦", "родина")));
        Assert.True(utf16Tracker.IsEmpty);
    }

    [Fact]
    public void Overflow_token_is_not_added_to_an_existing_incident()
    {
        var tracker = new LayoutIncidentTracker(maxWords: 30, maxUtf16Length: 12);
        Assert.Equal(LayoutIncidentAppendResult.Accepted, tracker.Append(StrongToken("abcd", "абвг")));
        Assert.Equal(LayoutIncidentAppendResult.WouldExceedCap, tracker.Append(StrongToken("0123456789", "0123456789")));
        Assert.Equal("abcd", tracker.OriginalBody);
        Assert.Equal("абвг", tracker.CandidateBody);
    }

    [Fact]
    public void Timer_promotes_fast_continuation_and_expires_at_defined_deadlines()
    {
        var timer = new LayoutIncidentTimerState();
        timer.ArmSingleWord(10);

        Assert.True(timer.ConsumeFastContinuation(10.29));
        Assert.Null(timer.TakeDueAction(11));

        timer.ArmSingleWord(20);
        Assert.Null(timer.TakeDueAction(20.29));
        Assert.Equal(LayoutIncidentTimerState.DueAction.ApplySingleWord, timer.TakeDueAction(20.3));

        timer.ArmIncidentIdle(30);
        Assert.Null(timer.TakeDueAction(30.59));
        Assert.Equal(LayoutIncidentTimerState.DueAction.FinalizeIncident, timer.TakeDueAction(30.6));
    }

    [Fact]
    public void Return_and_tab_are_hard_incident_boundaries()
    {
        Assert.True(LayoutIncidentTracker.IsHardBoundary("\r"));
        Assert.True(LayoutIncidentTracker.IsHardBoundary("\n"));
        Assert.True(LayoutIncidentTracker.IsHardBoundary("\t"));
        Assert.False(LayoutIncidentTracker.IsHardBoundary(" "));
    }

    [Fact]
    public void Dictionary_backed_run_applies_inside_proposal_window()
    {
        static LayoutIncidentDecision Verdict(bool backed, bool contradiction = false, double margin = 0.32) =>
            LayoutIncidentTracker.RunVerdict(0, margin, 0.5, 0.22, hasContradiction: contradiction, isDictionaryBackedRun: backed);

        Assert.Equal(LayoutIncidentDecision.Replace, Verdict(backed: true));
        Assert.Equal(LayoutIncidentDecision.Propose, Verdict(backed: false));
        Assert.Equal(LayoutIncidentDecision.Propose, Verdict(backed: true, contradiction: true));
        Assert.Equal(LayoutIncidentDecision.Discard, Verdict(backed: true, margin: 0.1));
    }

    [Fact]
    public void Dictionary_backed_run_needs_verified_word_and_only_short_fillers()
    {
        static LayoutIncidentToken Token(string original, LayoutIncidentEvidence evidence) =>
            new(original, original, " ", "uk", evidence);

        Assert.True(LayoutIncidentTracker.IsDictionaryBackedRun(
            [Token("z", LayoutIncidentEvidence.Neutral), Token("ot", LayoutIncidentEvidence.Neutral), Token("hfp", LayoutIncidentEvidence.Strong)]));
        Assert.False(LayoutIncidentTracker.IsDictionaryBackedRun(
            [Token("rhfot", LayoutIncidentEvidence.Strong), Token("ibdlie", LayoutIncidentEvidence.Neutral)]));
        Assert.False(LayoutIncidentTracker.IsDictionaryBackedRun(
            [Token("z", LayoutIncidentEvidence.Neutral), Token("s", LayoutIncidentEvidence.Neutral)]));
        Assert.False(LayoutIncidentTracker.IsDictionaryBackedRun([Token("hfp", LayoutIncidentEvidence.Strong)]));
        Assert.False(LayoutIncidentTracker.IsDictionaryBackedRun(
            [Token("hfp", LayoutIncidentEvidence.Strong), Token("the", LayoutIncidentEvidence.Contradiction)]));
    }

    private static LayoutIncidentToken StrongToken(string original, string candidate, string boundary = " ", string target = "uk", int? caret = null) =>
        new(original, candidate, boundary, target, LayoutIncidentEvidence.Strong, caret);

    private static LayoutIncidentToken NeutralToken(string original, string candidate, string boundary = " ") =>
        new(original, candidate, boundary, "uk", LayoutIncidentEvidence.Neutral);
}

// Port of: LayoutIncidentContradictionTests (Packages/PapugaKit/Tests/PapugaKitTests/LayoutIncidentContradictionTests.swift), 5 tests.
public sealed class LayoutIncidentContradictionTests
{
    private static LayoutIncidentTracker Incident(int strong, int contradictions)
    {
        var incident = new LayoutIncidentTracker();
        for (var index = 0; index < strong; index++)
        {
            incident.Append(new LayoutIncidentToken($"ghbdsn{index}", $"привіт{index}", " ", "uk", LayoutIncidentEvidence.Strong, 10 * (index + 1)));
        }

        for (var index = 0; index < contradictions; index++)
        {
            incident.Append(new LayoutIncidentToken($"hello{index}", $"руддщ{index}", " ", "uk", LayoutIncidentEvidence.Contradiction));
        }

        return incident;
    }

    [Fact]
    public void Trailing_contradiction_no_longer_annihilates_the_run()
    {
        var judged = Incident(strong: 9, contradictions: 1).JudgedTokens;
        Assert.Equal(9, judged.Count);
        Assert.Equal(
            LayoutIncidentDecision.Replace,
            LayoutIncidentTracker.RunVerdict(0.1, 0.95, 0.35, 0.22, hasContradiction: judged.Any(t => t.Evidence == LayoutIncidentEvidence.Contradiction)));
    }

    [Fact]
    public void Trimmed_run_anchors_at_the_last_judged_token() =>
        Assert.Equal(30, Incident(strong: 3, contradictions: 1).JudgedTokens[^1].BoundaryCaret);

    [Fact]
    public void Multiple_trailing_contradictions_all_trim() =>
        Assert.Equal(2, Incident(strong: 2, contradictions: 2).JudgedTokens.Count);

    [Fact]
    public void Surviving_contradiction_can_never_produce_a_replacement()
    {
        for (var step = 0; step <= 5; step++)
        {
            var original = step * 0.1;
            Assert.NotEqual(
                LayoutIncidentDecision.Replace,
                LayoutIncidentTracker.RunVerdict(original, 1.0, 0.35, 0.22, hasContradiction: true));
        }
    }

    [Fact]
    public void Weak_margin_still_discards_regardless_of_contradictions() =>
        Assert.Equal(LayoutIncidentDecision.Discard, LayoutIncidentTracker.RunVerdict(0.5, 0.55, 0.35, 0.1, hasContradiction: true));
}

// Port of: TypingCadenceTrackerTests (Packages/PapugaKit/Tests/PapugaKitTests/TypingCadenceTrackerTests.swift), 6 tests.
public sealed class TypingCadenceTrackerTests
{
    [Fact]
    public void Seed_from_measured_wpm_uses_five_char_words()
    {
        Assert.Equal(0.12, TypingCadenceTracker.SeededGap(100), 4);
        Assert.Equal(TypingCadenceTracker.DefaultGap, TypingCadenceTracker.SeededGap(0));
    }

    [Fact]
    public void Average_converges_toward_the_typists_real_gap()
    {
        var tracker = new TypingCadenceTracker();
        var now = 0.0;
        for (var i = 0; i < 200; i++)
        {
            tracker.NotePrintable(now);
            now += 0.08;
        }

        Assert.InRange(tracker.AverageGap, 0.07, 0.09);
    }

    [Fact]
    public void Pauses_do_not_drag_the_average()
    {
        var tracker = new TypingCadenceTracker(averageGap: 0.1);
        tracker.NotePrintable(0);
        tracker.NotePrintable(10);
        Assert.Equal(0.1, tracker.AverageGap, 4);
    }

    [Fact]
    public void Interruption_breaks_the_gap_chain()
    {
        var tracker = new TypingCadenceTracker(averageGap: 0.1);
        tracker.NotePrintable(0);
        tracker.NoteInterruption();
        tracker.NotePrintable(0.9);
        Assert.Equal(0.1, tracker.AverageGap, 4);
    }

    [Fact]
    public void Deadlines_scale_with_cadence_and_stay_clamped()
    {
        var fast = new TypingCadenceTracker(averageGap: 0.06);
        var slow = new TypingCadenceTracker(averageGap: 0.5);

        Assert.Equal(0.45, fast.CommitPause, 4);
        Assert.Equal(1.5, slow.CommitPause, 4);
        Assert.True(fast.SingleWordGrace < slow.SingleWordGrace);
        Assert.True(fast.ProposalDuration < slow.ProposalDuration);
        Assert.True(fast.ChipTimeToLive < slow.ChipTimeToLive);
        Assert.Equal(8, slow.ProposalDuration, 4);
        Assert.Equal(15, slow.ChipTimeToLive, 4);
    }

    [Fact]
    public void Default_cadence_keeps_familiar_deadlines()
    {
        var tracker = new TypingCadenceTracker();
        Assert.Equal(0.72, tracker.CommitPause, 4);
        Assert.Equal(0.36, tracker.SingleWordGrace, 4);
        Assert.Equal(4.5, tracker.ProposalDuration, 4);
    }
}

// Port of: AutoFixEditingGuardTests (Packages/PapugaKit/Tests/PapugaKitTests/AutoFixEditingGuardTests.swift), 9 tests.
public sealed class AutoFixEditingGuardTests
{
    [Fact]
    public void Backspace_with_empty_buffer_suppresses_only_the_next_token()
    {
        var guardrail = new AutoFixEditingGuard();
        guardrail.NoteBackspace(bufferWasEmpty: true, enabled: true);
        Assert.True(guardrail.ShouldSuppress(enabled: true));
        guardrail.NoteBoundary();
        Assert.False(guardrail.ShouldSuppress(enabled: true));
    }

    [Fact]
    public void Backspace_inside_current_buffer_does_not_suppress()
    {
        var guardrail = new AutoFixEditingGuard();
        guardrail.NoteBackspace(bufferWasEmpty: false, enabled: true);
        Assert.False(guardrail.ShouldSuppress(enabled: true));
    }

    [Fact]
    public void Navigation_key_suppresses_next_token()
    {
        var guardrail = new AutoFixEditingGuard();
        guardrail.NoteResetKey(PapugaScanCodes.Left, enabled: true);
        Assert.True(guardrail.ShouldSuppress(enabled: true));
    }

    [Fact]
    public void Escape_does_not_suppress()
    {
        var guardrail = new AutoFixEditingGuard();
        guardrail.NoteResetKey(PapugaScanCodes.Escape, enabled: true);
        Assert.False(guardrail.ShouldSuppress(enabled: true));
    }

    [Fact]
    public void Reset_clears_current_suppression()
    {
        var guardrail = new AutoFixEditingGuard();
        guardrail.NoteEditingStarted();
        Assert.True(guardrail.ShouldSuppress(enabled: true));
        guardrail.Reset();
        Assert.False(guardrail.ShouldSuppress(enabled: true));
    }

    [Fact]
    public void Disabled_guard_never_suppresses()
    {
        var guardrail = new AutoFixEditingGuard();
        guardrail.NoteBackspace(bufferWasEmpty: true, enabled: false);
        guardrail.NoteResetKey(PapugaScanCodes.Left, enabled: false);
        Assert.False(guardrail.ShouldSuppress(enabled: true));
    }

    [Fact]
    public void Should_suppress_honors_enabled_flag()
    {
        var guardrail = new AutoFixEditingGuard();
        guardrail.NoteEditingStarted();
        Assert.False(guardrail.ShouldSuppress(enabled: false));
        Assert.True(guardrail.ShouldSuppress(enabled: true));
    }

    [Fact]
    public void Click_suppression_suppresses_current_token_only()
    {
        var guardrail = new AutoFixEditingGuard();
        guardrail.NoteClickSuppression();
        Assert.True(guardrail.ShouldSuppress(enabled: true));
        guardrail.NoteBoundary();
        Assert.False(guardrail.ShouldSuppress(enabled: true));
    }

    [Fact]
    public void Editing_started_clears_after_first_boundary()
    {
        var guardrail = new AutoFixEditingGuard();
        guardrail.NoteEditingStarted();
        Assert.True(guardrail.ShouldSuppress(enabled: true));
        guardrail.NoteBoundary();
        Assert.False(guardrail.ShouldSuppress(enabled: true));
    }
}
