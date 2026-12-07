using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

// Port of: AutoFixControllerSeamTests (Packages/PapugaKit/Tests/PapugaKitTests/AutoFixControllerSeamTests.swift), 8
// tests. kVK codes become scan codes; the event-tap test becomes the Start/Stop contract (the hook belongs to S3).
public sealed class TypingControllerSeamTests
{
    private const ushort G = 0x22;
    private const ushort H = 0x23;
    private const ushort B = 0x30;
    private const ushort Z = 0x2C;

    [Fact]
    public void Settings_provider_is_read_live()
    {
        using var harness = new ControllerHarness(withDecisionStore: true);

        harness.Controller.RecordProposalPresentation(MakeProposal());
        harness.Settings = harness.Settings with { AutoFixProposalWindow = 0.31, AutoFixCandidateSeparation = 0.27, AutoFixMinWordLength = 5 };
        harness.Controller.RecordProposalPresentation(MakeProposal());

        var observations = harness.DecisionEntries();
        Assert.Equal(2, observations.Count);
        Assert.Equal(0.22, observations[0].ProposalWindow);
        Assert.Equal(0.15, observations[0].CandidateSeparation);
        Assert.Equal(2, observations[0].MinimumWordLength);
        Assert.Equal(0.31, observations[1].ProposalWindow);
        Assert.Equal(0.27, observations[1].CandidateSeparation);
        Assert.Equal(5, observations[1].MinimumWordLength);
    }

    [Fact]
    public void Secure_field_is_never_buffered_fixed_or_recorded()
    {
        using var harness = new ControllerHarness();
        harness.Field.IsPasswordField = true;

        // "ghbdsn" is "привіт" typed in the wrong layout: a fix candidate in a normal field.
        harness.Type("ghbdsn");
        Assert.Equal(string.Empty, harness.Controller.TypingBufferForTesting);
        harness.Space();
        harness.Idle();

        Assert.False(harness.Controller.HasPendingUndoForTesting);
        Assert.Empty(harness.Host.Recorded);
        Assert.Empty(harness.Writer.Writes);
        Assert.Empty(harness.HistoryEntries());
    }

    [Fact]
    public void Secure_focus_at_the_boundary_drops_the_buffered_word()
    {
        using var harness = new ControllerHarness();
        harness.Key(G, "g");
        harness.Key(H, "h");
        harness.Field.IsPasswordField = true;
        harness.Space();
        harness.Idle();

        Assert.Equal(string.Empty, harness.Controller.TypingBufferForTesting);
        Assert.False(harness.Controller.HasPendingUndoForTesting);
        Assert.Empty(harness.Host.Recorded);
        Assert.Empty(harness.HistoryEntries());
    }

    [Fact]
    public void NoteExternalEdit_clears_the_typing_buffer()
    {
        using var harness = new ControllerHarness();
        harness.Key(G, "g");
        harness.Key(H, "h");
        Assert.Equal("gh", harness.Controller.TypingBufferForTesting);
        var toastDismissals = harness.Presenter.ToastDismissals;
        var proposalDismissals = harness.Presenter.ProposalDismissals.Count;

        harness.Controller.NoteExternalEdit();

        Assert.Equal(string.Empty, harness.Controller.TypingBufferForTesting);
        Assert.False(harness.Controller.HasPendingUndoForTesting);
        Assert.Equal(toastDismissals + 1, harness.Presenter.ToastDismissals);
        Assert.Equal(proposalDismissals + 1, harness.Presenter.ProposalDismissals.Count);
        Assert.Null(harness.Presenter.ProposalDismissals[^1]);

        harness.Key(B, "b");
        Assert.Equal("b", harness.Controller.TypingBufferForTesting);
    }

    [Fact]
    public void Pause_and_resume_both_drop_the_typing_buffer()
    {
        using var harness = new ControllerHarness();
        var controller = harness.Controller;
        harness.Key(G, "g");
        Assert.False(controller.IsPaused);

        controller.SetPaused(true);
        Assert.True(controller.IsPaused);
        Assert.Equal(string.Empty, controller.TypingBufferForTesting);

        harness.Key(H, "h");
        controller.SetPaused(false);
        Assert.False(controller.IsPaused);
        Assert.Equal(string.Empty, controller.TypingBufferForTesting);
    }

    [Fact]
    public void Undo_shortcut_provider_is_read_live()
    {
        using var harness = new ControllerHarness();
        harness.Key(G, "g");

        // Not the undo shortcut yet: a Ctrl chord resets the typing state.
        harness.Key(Z, "z", TypingModifiers.Ctrl);
        Assert.Equal(string.Empty, harness.Controller.TypingBufferForTesting);

        harness.Key(G, "g");
        harness.UndoShortcut = new AutoFixUndoShortcut(Z, TypingModifiers.Ctrl);
        harness.Key(Z, "z", TypingModifiers.Ctrl);
        Assert.Equal("g", harness.Controller.TypingBufferForTesting);
    }

    [Fact]
    public void Stop_writes_the_cadence_gap_through_the_host()
    {
        using var harness = new ControllerHarness(new TypingSettings { TypingCadenceAverageGap = 0.21 });
        Assert.Empty(harness.Host.CadenceGaps);

        harness.Controller.Stop();

        Assert.Equal([0.21], harness.Host.CadenceGaps);
    }

    [Fact]
    public void Start_reports_that_it_is_live_and_stop_ends_it()
    {
        using var harness = new ControllerHarness();

        var started = harness.Controller.Start();

        Assert.True(started);
        Assert.Equal(started, harness.Controller.IsStarted);
        harness.Controller.Stop();
        Assert.False(harness.Controller.IsStarted);
    }

    private static AutoFixProposal MakeProposal() =>
        new(
            "ghbds",
            "привіт",
            " ",
            PapugaTestLayouts.EnId,
            PapugaTestLayouts.UkId,
            0.1,
            0.4,
            0.35,
            "en",
            "uk",
            ControllerHarness.AppId,
            0,
            new TextReplacementAnchor(FakeFocusedField.DefaultSignature, "ghbds", 1, AllowsKeyboardFallback: false),
            AutoFixProposalKind.Detected);
}

// Port of: AutoFixUndoShortcutTests (Packages/PapugaKit/Tests/PapugaKitTests/AutoFixUndoShortcutTests.swift), 7 tests.
// kVK_ANSI_Z (6) becomes scan code 0x2C, Command becomes Ctrl.
public sealed class AutoFixUndoShortcutTests
{
    private const ushort ZScanCode = 0x2C;

    [Fact]
    public void Matches_shortcut_recognizes_the_exact_recorded_chord() =>
        Assert.True(AutoFixUndoShortcut.MatchesShortcut(ZScanCode, TypingModifiers.Ctrl, ZScanCode, TypingModifiers.Ctrl));

    [Fact]
    public void Matches_shortcut_ignores_flags_a_shortcut_can_never_carry()
    {
        // A caller may fold lock-key state into the flags; a recorded shortcut holds none.
        const TypingModifiers capsLock = (TypingModifiers)0x100;
        Assert.True(AutoFixUndoShortcut.MatchesShortcut(ZScanCode, TypingModifiers.Ctrl | capsLock, ZScanCode, TypingModifiers.Ctrl));
    }

    [Fact]
    public void Matches_shortcut_rejects_an_extra_modifier() =>
        Assert.False(AutoFixUndoShortcut.MatchesShortcut(ZScanCode, TypingModifiers.Ctrl | TypingModifiers.Shift, ZScanCode, TypingModifiers.Ctrl));

    [Fact]
    public void Matches_shortcut_rejects_a_missing_modifier() =>
        Assert.False(AutoFixUndoShortcut.MatchesShortcut(ZScanCode, TypingModifiers.None, ZScanCode, TypingModifiers.Ctrl));

    [Fact]
    public void Matches_shortcut_rejects_a_different_key() =>
        Assert.False(AutoFixUndoShortcut.MatchesShortcut(0x2D, TypingModifiers.Ctrl, ZScanCode, TypingModifiers.Ctrl));

    [Fact]
    public void Matches_shortcut_is_false_when_no_shortcut_is_assigned() =>
        Assert.False(AutoFixUndoShortcut.MatchesShortcut(ZScanCode, TypingModifiers.Ctrl, null, TypingModifiers.None));

    [Fact]
    public void Only_text_types_over_a_proposal()
    {
        Assert.True(AutoFixKeyEventText.TypesOverProposal("a", false));
        Assert.True(AutoFixKeyEventText.TypesOverProposal(" ", false));
        Assert.False(AutoFixKeyEventText.TypesOverProposal("\t", false));
        Assert.False(AutoFixKeyEventText.TypesOverProposal("\r", false));
        Assert.False(AutoFixKeyEventText.TypesOverProposal(string.Empty, false));
        Assert.False(AutoFixKeyEventText.TypesOverProposal("z", true));
        Assert.False(AutoFixKeyEventText.TypesOverProposal("a", true));
    }
}

/// <summary>Windows-only controller behavior: the readback and blind write paths, the anchor-checked undo, and the
/// privacy gates on learning and the decision log.</summary>
public sealed class TypingControllerWindowsTests
{
    [Fact]
    public void Clear_fix_rewrites_the_word_after_readback_and_offers_undo()
    {
        using var harness = new ControllerHarness();

        harness.Type("ghbdsn");
        harness.Space();
        harness.Idle();

        Assert.Equal("привіт ", harness.Field.Document);
        var write = Assert.Single(harness.Writer.Writes);
        Assert.Equal(7, write.Backspaces);
        Assert.Equal("привіт ", write.Text);
        Assert.Equal("привіт ", write.ExpectedSuffix);
        Assert.True(harness.Writer.Releases >= 1);
        Assert.NotNull(Assert.Single(harness.Presenter.FixToasts));
        Assert.True(harness.Controller.HasPendingUndoForTesting);
        Assert.Equal(["привіт"], harness.Host.Recorded);
        var entry = Assert.Single(harness.HistoryEntries());
        Assert.Equal(ReplacementHistoryKind.AutoFixApplied, entry.Kind);
        Assert.Equal(ControllerHarness.AppId, entry.AppId);
    }

    [Fact]
    public void Undo_restores_the_typed_word_and_keeps_text_typed_since()
    {
        using var harness = new ControllerHarness();
        harness.Type("ghbdsn");
        harness.Space();
        harness.Idle();
        harness.Field.Document += "як";

        harness.Controller.UndoLastFix();

        Assert.Equal("ghbdsn як", harness.Field.Document);
        Assert.Equal(["привіт"], harness.Host.Reversed);
        Assert.Contains(new TypingWordObservation.Undone("ghbdsn", "привіт"), harness.Host.Observed);
        Assert.Equal(ReplacementHistoryKind.AutoFixUndone, harness.HistoryEntries()[^1].Kind);
        Assert.Equal(TypingRecoveryHint.ApplyAgain, Assert.Single(harness.Presenter.Recoveries).Hint);
        Assert.False(harness.Controller.HasPendingUndoForTesting);
    }

    [Fact]
    public void Undo_does_nothing_when_the_replacement_no_longer_reads_back()
    {
        using var harness = new ControllerHarness();
        harness.Type("ghbdsn");
        harness.Space();
        harness.Idle();
        harness.Field.Document = "something else entirely";
        var writes = harness.Writer.Writes.Count;

        harness.Controller.UndoLastFix();

        Assert.Equal("something else entirely", harness.Field.Document);
        Assert.Equal(writes, harness.Writer.Writes.Count);
        Assert.Empty(harness.Host.Reversed);
    }

    [Fact]
    public void Blind_path_writes_without_readback_and_offers_no_undo()
    {
        using var harness = new ControllerHarness();
        harness.Field.IsReadable = false;

        harness.Type("ghbdsn");
        harness.Space();
        harness.Idle();

        var write = Assert.Single(harness.Writer.Writes);
        Assert.Equal(7, write.Backspaces);
        Assert.Equal("привіт ", write.Text);
        Assert.Null(write.ExpectedSuffix);
        Assert.Null(Assert.Single(harness.Presenter.FixToasts));
        Assert.False(harness.Controller.HasPendingUndoForTesting);
    }

    [Fact]
    public void Blind_path_is_not_used_after_the_user_typed_on()
    {
        using var harness = new ControllerHarness();
        harness.Field.IsReadable = false;
        harness.BuiltInPolicies[ControllerHarness.AppId] = AutoFixAppPolicy.SuggestOnly;
        harness.Type("ghbdsn");
        harness.Space();
        harness.Idle();
        var (_, actions) = Assert.Single(harness.Presenter.Proposals);

        harness.Key(0x10, "q");
        actions.Replace();

        Assert.Empty(harness.Writer.Writes);
        Assert.Empty(harness.Host.Recorded);
    }

    [Fact]
    public void Password_field_never_buffers_or_writes_history_or_decisions()
    {
        using var harness = new ControllerHarness(withDecisionStore: true);
        harness.Field.IsPasswordField = true;

        harness.Type("ghbdsn");
        harness.Space();
        harness.Type("hello");
        harness.Space();
        harness.Idle();

        Assert.Empty(harness.Writer.Writes);
        Assert.Empty(harness.HistoryEntries());
        Assert.Empty(harness.DecisionEntries());
        Assert.Empty(harness.Host.Observed);
    }

    [Fact]
    public void Typed_words_are_observed_only_in_a_readable_field()
    {
        using var readable = new ControllerHarness();
        readable.Type("hello2");
        readable.Space();
        readable.Idle();
        Assert.Contains(new TypingWordObservation.Typed("hello2", "en"), readable.Host.Observed);

        using var unreadable = new ControllerHarness();
        unreadable.Field.IsReadable = false;
        unreadable.Type("hello2");
        unreadable.Space();
        unreadable.Idle();
        Assert.Empty(unreadable.Host.Observed);
    }

    [Fact]
    public void Blocklisted_app_is_not_fixed_and_writes_no_decision()
    {
        using var harness = new ControllerHarness(new TypingSettings { AutoFixBlocklist = ["NOTEPAD.EXE"] }, withDecisionStore: true);

        harness.Type("ghbdsn");
        harness.Space();
        harness.Type("hello");
        harness.Space();
        harness.Idle();

        Assert.Empty(harness.Writer.Writes);
        Assert.Empty(harness.DecisionEntries());
        Assert.Empty(harness.Host.Observed);
    }

    [Fact]
    public void Suggest_only_app_gets_a_proposal_that_applies_on_accept()
    {
        using var harness = new ControllerHarness(withDecisionStore: true);
        harness.BuiltInPolicies[ControllerHarness.AppId] = AutoFixAppPolicy.SuggestOnly;

        harness.Type("ghbdsn");
        harness.Space();
        harness.Idle();

        Assert.Empty(harness.Writer.Writes);
        var (hint, actions) = Assert.Single(harness.Presenter.Proposals);
        Assert.Equal("привіт", hint.Candidate);
        actions.Replace();

        Assert.Equal("привіт ", harness.Field.Document);
        Assert.Equal(["привіт"], harness.Host.Recorded);
        Assert.Single(harness.Host.RuleLists);
        Assert.Equal(["ghbdsn"], harness.Host.NeverFixRemoved);
    }
}
