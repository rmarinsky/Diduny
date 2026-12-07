using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Typing.Papuga.Spelling;

namespace Diduny.Win.Core.Typing.Papuga;

// Port of: AutoFixController (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixController.swift), 1:1 in logic.
// Windows (spec 13 sections 2, 6): the low-level hook and the typing worker replace the CGEvent tap and the main-actor
// hop, so the controller receives TypingKey values; the AX validator is TypingTargetValidator over IFocusedField and
// ITextWriter; TIS is ILayouts; the cursor UI is IHintPresenter, called directly. The bundle id is the foreground
// process image name. PapugaEventLog analytics become Log.Typing lines with counts, dispositions, scores, layout ids
// and app image names only: never typed text or words.
/// <summary>
/// Watches typed words and fixes the ones typed in the wrong layout, offers a proposal when unsure, and keeps the undo
/// and recovery hints. Every member runs on the typing worker. Presenter callbacks and timers are posted back to it.
/// </summary>
public sealed partial class TypingController
{
    private readonly Func<string?> foregroundAppId;
    private readonly Func<string, AutoFixAppPolicy?> builtInPolicy;
    private readonly Action<Action> postToWorker;
    private readonly Func<TypingSettings> settings;
    private readonly IFocusedField focusedField;
    private readonly ILayouts layouts;
    private readonly IHintPresenter presenter;
    private readonly ISpellCheckingClient spellChecker;
    private readonly ILanguageScorer scorer;
    private readonly AutoFixWordEvaluator evaluator;
    private readonly ReplacementHistoryStore? replacementHistory;
    private readonly IAutoFixDecisionRecording? decisionHistory;
    private readonly ITypingHostCalls hostCalls;
    private readonly IClock clock;
    private readonly Func<AutoFixUndoShortcut?> undoShortcut;
    private readonly TypingTargetValidator targetValidator;
    private readonly ManualCorrectionTracker manualCorrectionTracker = new();
    private readonly AutoFixEditingGuard editingGuard = new();
    private readonly LayoutIncidentTracker layoutIncident = new();
    private readonly LayoutIncidentTimerState layoutIncidentTimerState = new();
    private readonly TypingCadenceTracker cadence;

    private string buffer = string.Empty;
    private PendingUndo? lastFix;

    /// <summary>When the last automatic replacement landed, until the user types on. Deleting into it right away is a
    /// rejection nobody clicks Undo for.</summary>
    private ImplicitUndoWatch? implicitUndoWatch;
    private PendingProposalRecovery? pendingProposalRecovery;
    private PendingReapply? pendingReapply;

    /// <summary>One slot, newest wins: the fix the user typed past, kept as a passive chip until they click it, close
    /// it, or it times out.</summary>
    private AutoFixProposal? pendingDeferredChip;
    private LayoutIncidentContext? layoutIncidentContext;
    private DeferredSingleDecision? pendingSingleDecision;
    private bool isCapturingLayoutIncident;
    private Time.IScheduledWork? layoutIncidentTimerTask;
    private AutoFixDecisionDraft? activeDecisionDraft;
    private AutoFixReplacementDirection? consecutiveReplacementDirection;

    /// <param name="foregroundAppId">The foreground process image name, or null.</param>
    /// <param name="builtInPolicy">The built-in policy table (S3's WindowsAppPolicy); null for an unknown app.</param>
    /// <param name="postToWorker">Runs an action on the typing worker; wraps every presenter callback and timer.</param>
    /// <param name="settings">Read fresh at every use, like the Mac settings provider.</param>
    /// <param name="undoShortcut">The host's undo-the-last-fix shortcut, read on every key; null when none.</param>
    public TypingController(
        IFocusedField focusedField,
        ITextWriter textWriter,
        ILayouts layouts,
        IHintPresenter presenter,
        Func<string?> foregroundAppId,
        Func<string, AutoFixAppPolicy?> builtInPolicy,
        Action<Action> postToWorker,
        Func<TypingSettings> settings,
        ISpellCheckingClient spellChecker,
        ILanguageScorer scorer,
        ReplacementHistoryStore? replacementHistory,
        IAutoFixDecisionRecording? decisionHistory,
        PersonalLayoutModel? personalModel,
        ITypingHostCalls hostCalls,
        IClock clock,
        Func<AutoFixUndoShortcut?>? undoShortcut = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        this.focusedField = focusedField ?? throw new ArgumentNullException(nameof(focusedField));
        this.layouts = layouts ?? throw new ArgumentNullException(nameof(layouts));
        this.presenter = presenter ?? throw new ArgumentNullException(nameof(presenter));
        this.foregroundAppId = foregroundAppId ?? throw new ArgumentNullException(nameof(foregroundAppId));
        this.builtInPolicy = builtInPolicy ?? throw new ArgumentNullException(nameof(builtInPolicy));
        this.postToWorker = postToWorker ?? throw new ArgumentNullException(nameof(postToWorker));
        this.settings = settings;
        this.spellChecker = spellChecker ?? throw new ArgumentNullException(nameof(spellChecker));
        this.scorer = scorer ?? throw new ArgumentNullException(nameof(scorer));
        this.replacementHistory = replacementHistory;
        this.decisionHistory = decisionHistory;
        this.hostCalls = hostCalls ?? throw new ArgumentNullException(nameof(hostCalls));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        this.undoShortcut = undoShortcut ?? (() => null);
        targetValidator = new TypingTargetValidator(focusedField, textWriter ?? throw new ArgumentNullException(nameof(textWriter)));
        evaluator = new AutoFixWordEvaluator(spellChecker, scorer, personalModel);
        var initial = settings();
        cadence = new TypingCadenceTracker(initial.TypingCadenceAverageGap > 0
            ? initial.TypingCadenceAverageGap
            : TypingCadenceTracker.SeededGap(initial.MeasuredTypingWpm));
    }

    /// <summary>True between <see cref="Start"/> and <see cref="Stop"/>.</summary>
    public bool IsStarted { get; private set; }

    /// <summary>Set by <see cref="SetPaused(bool)"/>. While true every key is ignored.</summary>
    public bool IsPaused { get; private set; }

    internal string TypingBufferForTesting => buffer;

    internal bool HasPendingUndoForTesting => lastFix is not null;

    /// <summary>Starts handling keys. Windows: the hook belongs to the host, so this cannot fail; returns true.</summary>
    public bool Start()
    {
        IsPaused = false;
        IsStarted = true;
        Log.Typing.Info($"controller started");
        return true;
    }

    public void Stop()
    {
        IsStarted = false;
        RunEntry(() =>
        {
            ResetTypingState(clearLastFix: true);

            // A chip left on screen would still mutate text after the engine is off.
            DropDeferredChip("chip_stopped");
            hostCalls.SetTypingCadenceAverageGap(cadence.AverageGap);
        });
        Log.Typing.Info($"controller stopped");
    }

    /// <summary>Undoes the most recent fix on demand (the global shortcut), if one is still pending. No time limit:
    /// the rewrite happens only while the replacement still reads back where it was written.</summary>
    public void UndoLastFix() => RunEntry(() =>
    {
        if (lastFix is not { } pending)
        {
            Log.Typing.Info($"undoLastFix ignored: no pending fix");
            return;
        }

        if (Undo(pending) is { } reapply)
        {
            ShowReapplyRecovery(reapply);
        }

        lastFix = null;
    });

    /// <summary>The host changed the focused text itself (for example, it pasted). Drops the typing buffer and the
    /// pending undo, the same reset a mouse click does.</summary>
    public void NoteExternalEdit() => RunEntry(() => ResetTypingState(clearLastFix: true));

    /// <summary>Mac: the app-activation observer. Windows: a full reset, the pending undo included, because the
    /// anchor belongs to the window the user left.</summary>
    public void NoteForegroundChanged(string? appId) => RunEntry(() =>
    {
        // The chip's anchor belongs to the app the user just left.
        DropDeferredChip("chip_abandoned");
        ResetTypingState(clearLastFix: true);
    });

    /// <summary>Pauses or resumes. Both directions drop the typing buffer and the pending undo: keys typed across a
    /// pause must not join one word.</summary>
    public void SetPaused(bool paused) => RunEntry(() =>
    {
        if (paused == IsPaused)
        {
            return;
        }

        IsPaused = paused;
        ResetTypingState(clearLastFix: true);
    });

    /// <summary>Mac <c>handleProposalShortcutSynchronously</c>: Enter accepts, Escape dismisses the open proposal.
    /// The hook swallows the key only while <see cref="TypingProposalKeyGate.IsArmed"/>.</summary>
    public bool ProcessProposalKey(TypingProposalKey key)
    {
        var handled = false;
        RunEntry(() => handled = presenter.HandleProposalKey(key));
        return handled;
    }

    // Port of: AutoFixController.processEvent, the mouse-down branch.
    public void ProcessMouseDown(double time) => RunEntry(() =>
    {
        if (IsPaused)
        {
            return;
        }

        // If the click is on our undo toast, let the toast handle it. Resetting lastFix here would null out the
        // pending undo before its action can fire.
        if (presenter.IsMouseOverToast() || presenter.IsMouseOverChip() || presenter.IsMouseOverProposal())
        {
            return;
        }

        targetValidator.NoteKeystroke();

        // A click elsewhere moves the caret and the user's attention: the deferred fix is stale context now.
        DropDeferredChip("chip_abandoned");
        ResetTypingState(clearLastFix: true);

        // A click may land inside existing text, so suppress the very next word only.
        if (settings().AutoFixConservativeEditingGuard)
        {
            editingGuard.NoteClickSuppression();
        }
    });

    // Port of: AutoFixController.processEvent, the key-down branch.
    public void Process(TypingKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        RunEntry(() =>
        {
            if (!IsPaused)
            {
                ProcessKeyDown(key);
            }
        });
    }

    private void ProcessKeyDown(TypingKey key)
    {
        targetValidator.NoteKeystroke();

        // Typing over a panel is not a rejection: the proposal demotes to the deferred chip. Only printable text is
        // typing over; arrows, Tab and shortcuts just dismiss it.
        var typesText = AutoFixKeyEventText.TypesOverProposal(key.Text, key.IsChord);
        presenter.DismissProposal(typesText ? TypingProposalOutcome.TypedOver : TypingProposalOutcome.Dismissed);
        ClearRecovery();

        // Before every branch that resets typing state: lastFix has to survive until the shortcut fires.
        if (IsUndoShortcut(key))
        {
            return;
        }

        var isBoundary = AutoFixDecision.IsWordBoundary(key.ScanCode, key.Text);
        if (key.Text.Length > 0 && !isBoundary)
        {
            cadence.NotePrintable(key.Time);
            NotePrintableContinuation(key.Time);
        }

        if (key.IsChord)
        {
            ResetTypingState(clearLastFix: true);
            return;
        }

        if (key.ScanCode is PapugaScanCodes.Backspace or PapugaScanCodes.ForwardDelete)
        {
            HandleBackspace(key.Time);
            return;
        }

        if (IsResetKey(key.ScanCode))
        {
            ResetTypingState(clearLastFix: true);
            editingGuard.NoteResetKey(key.ScanCode, settings().AutoFixConservativeEditingGuard);
            return;
        }

        if (isBoundary)
        {
            targetValidator.NoteBoundaryKey();
            EvaluateAndMaybeFix(key.Text, key.LayoutId);
            editingGuard.NoteBoundary();
            buffer = string.Empty;
            targetValidator.Reset();
            return;
        }

        if (key.Text.Length == 0)
        {
            return;
        }

        implicitUndoWatch = null;
        if (buffer.Length == 0 && focusedField.IsPassword())
        {
            ResetTypingState(clearLastFix: false);
            return;
        }

        if (buffer.Length == 0)
        {
            targetValidator.StartSession(CurrentAppId());
        }

        buffer += key.Text;
    }

    private void HandleBackspace(double timestamp)
    {
        var bufferWasEmpty = buffer.Length == 0;
        NoteBackspaceAfterFix(bufferWasEmpty, timestamp);

        // The hook sees Backspace before the editor has the result, and using it as an undo gesture would delete the
        // boundary before anything can be validated. Undo stays on the shortcut and the hint.
        lastFix = null;
        manualCorrectionTracker.NoteBackspace(bufferWasEmpty, timestamp);
        editingGuard.NoteBackspace(bufferWasEmpty, settings().AutoFixConservativeEditingGuard);
        ResetLayoutIncident();
        if (buffer.Length > 0)
        {
            buffer = buffer[..^Graphemes.Last(buffer)!.Length];
        }

        if (buffer.Length == 0)
        {
            targetValidator.Reset();
        }
    }

    /// <summary>Two deletes straight into a fresh replacement, before anything else is typed, mean the user is taking
    /// it back by hand. Telemetry only.</summary>
    private void NoteBackspaceAfterFix(bool bufferWasEmpty, double timestamp)
    {
        if (implicitUndoWatch is not { } watch)
        {
            return;
        }

        if (!bufferWasEmpty || !AutoFixDecision.IsImplicitUndoWindow(timestamp - watch.AppliedAt))
        {
            implicitUndoWatch = null;
            return;
        }

        watch.Backspaces += 1;
        if (watch.Backspaces < 2)
        {
            return;
        }

        implicitUndoWatch = null;
        var elapsedMs = (int)((timestamp - watch.AppliedAt) * 1000);
        Log.Typing.Info($"auto_fix_retyped_after_fix app={Log.Public(watch.AppId)} layout={Log.Public(layouts.CurrentId)} time_to_delete_ms={Log.Public(elapsedMs)}");
    }

    private void UndoFromToast()
    {
        if (lastFix is not { } pending)
        {
            return;
        }

        if (Undo(pending) is { } reapply)
        {
            ShowReapplyRecovery(reapply);
        }

        lastFix = null;
    }

    private PendingReapply? Undo(PendingUndo pending)
    {
        var appId = CurrentAppId();
        if (targetValidator.ReplaceAnchoredText(pending.ReplacementAnchor, pending.Original) is not { } replacementResult)
        {
            Log.Typing.Info($"undo_skipped_anchor reason={Log.Public(targetValidator.LastReplaceFailureReason ?? "unknown")} app={Log.Public(appId)}");
            RecordMutationFailure(
                pending.Replacement,
                pending.Original,
                pending.TargetLayoutId,
                pending.FromLayoutId,
                appId,
                ContainsWhitespace(pending.Replacement) ? AutoFixDecisionScope.Phrase : AutoFixDecisionScope.Word);
            return null;
        }

        var elapsedMs = (int)((clock.Now - pending.Timestamp) * 1000);
        if (pending.ChangesInputLayout)
        {
            SwitchLayout(pending.FromLayoutId);
        }

        hostCalls.ReverseReplacement(pending.Replacement);
        if (MayLearnFromCurrentField(appId))
        {
            hostCalls.Observe(new TypingWordObservation.Undone(pending.Original, pending.Replacement));
        }

        Log.Typing.Info($"auto_fix_undone app={Log.Public(appId)} layout={Log.Public(layouts.CurrentId)} original_length={Log.Public(Graphemes.Count(pending.Original))} time_to_undo_ms={Log.Public(elapsedMs)}");
        RecordHistory(ReplacementHistoryKind.AutoFixUndone, pending.Original, pending.Replacement, pending.FromLayoutId, null, appId);
        if (replacementResult.RecoveryAnchor is not { } restoredAnchor)
        {
            return null;
        }

        return new PendingReapply(
            pending.Original,
            pending.Replacement,
            pending.FromLayoutId,
            pending.TargetLayoutId,
            pending.ChangesInputLayout,
            restoredAnchor,
            clock.Now + 10);
    }

    private void ResetTypingState(bool clearLastFix)
    {
        presenter.DismissProposal(null);
        ClearRecovery();
        buffer = string.Empty;
        if (clearLastFix)
        {
            lastFix = null;
        }

        editingGuard.Reset();
        ResetLayoutIncident();
        manualCorrectionTracker.ResetEditingState();
        targetValidator.Reset();
        consecutiveReplacementDirection = null;

        // Whatever caused this reset also broke the typing rhythm: the next gap must not count toward the cadence.
        cadence.NoteInterruption();
    }

    private static bool IsResetKey(ushort scanCode) => scanCode is PapugaScanCodes.Left or PapugaScanCodes.Right
        or PapugaScanCodes.Up or PapugaScanCodes.Down or PapugaScanCodes.Escape or PapugaScanCodes.Home
        or PapugaScanCodes.End or PapugaScanCodes.PageUp or PapugaScanCodes.PageDown;

    /// <summary>The undo shortcut reaches the hook on key-down, before the host's hotkey fires. Every reset path
    /// clears lastFix, so without this the hotkey would always find nothing to undo.</summary>
    private bool IsUndoShortcut(TypingKey key) =>
        undoShortcut() is { } shortcut
        && AutoFixUndoShortcut.MatchesShortcut(key.ScanCode, key.Modifiers, shortcut.ScanCode, shortcut.Modifiers);

    /// <summary>Runs one entry point and releases the keys the writer held, if it wrote.</summary>
    private void RunEntry(Action action)
    {
        try
        {
            action();
        }
        finally
        {
            targetValidator.ReleaseIfWritten();
        }
    }

    /// <summary>A presenter callback or timer: posted to the worker, then released like an entry point.</summary>
    private Action OnWorker(Action action) => () => postToWorker(() => RunEntry(action));

    private string CurrentAppId() => foregroundAppId() ?? string.Empty;

    private string CurrentLayoutId(string? hint = null) => string.IsNullOrEmpty(hint) ? layouts.CurrentId : hint;

    private void SwitchLayout(string id)
    {
        layouts.SwitchTo(id);
        targetValidator.ReleaseIfWritten();
    }

    private LayoutInfo? LayoutById(string id)
    {
        foreach (var layout in layouts.Available)
        {
            if (layout.Id == id)
            {
                return layout;
            }
        }

        return null;
    }

    private string LanguageHintForLayoutId(string layoutId) =>
        LayoutById(layoutId) is { LanguageTag.Length: > 0 } layout ? layout.LanguageTag : AutoFixDecision.LanguageHintForLayoutId(layoutId);

    private AutoFixAppPolicy AppPolicy(string appId)
    {
        if (string.IsNullOrEmpty(appId))
        {
            return AutoFixAppPolicy.SuggestOnly;
        }

        foreach (var (key, raw) in settings().AutoFixAppPolicyOverrides)
        {
            if (string.Equals(key, appId, StringComparison.OrdinalIgnoreCase) && SwiftRawValue.Parse<AutoFixAppPolicy>(raw) is { } policy)
            {
                return policy;
            }
        }

        return builtInPolicy(appId) ?? AutoFixAppPolicyResolver.Policy(appId);
    }

    private bool IsBlocklisted(string appId)
    {
        foreach (var entry in settings().AutoFixBlocklist)
        {
            if (string.Equals(entry, appId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A typed word may be learned only from a readable, non-password field of an app not on the blocklist.</summary>
    private void ObserveTyped(string word, string language, string appId)
    {
        if (targetValidator.Session?.Snapshot is { IsPrivate: false } && !IsBlocklisted(appId))
        {
            hostCalls.Observe(new TypingWordObservation.Typed(word, language));
        }
    }

    private bool MayLearnFromCurrentField(string appId) =>
        focusedField.Snapshot() is { IsPrivate: false } && !IsBlocklisted(appId);

    private void RecordHistory(ReplacementHistoryKind kind, string original, string converted, string? sourceLayoutId, string? targetLayoutId, string appId) =>
        replacementHistory?.Record(new ReplacementHistoryEntry(
            kind,
            original,
            converted,
            clock.UtcNow,
            sourceLayoutId,
            targetLayoutId,
            string.IsNullOrEmpty(appId) ? null : appId));

    private static bool ContainsWhitespace(string text) => Graphemes.Of(text).Any(Graphemes.IsWhitespace);

    private static string BoundaryOrSpace(string boundary) => boundary.Length == 0 ? " " : boundary;
}
