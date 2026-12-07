using Diduny.Win.Core.Typing.Papuga.Spelling;

namespace Diduny.Win.Core.Typing.Papuga;

// Port of: TypingEngine (Packages/PapugaKit/Sources/PapugaKit/Engine/TypingEngine.swift). Windows: the host passes the
// ports (S3 field, writer and layouts; S4 presenter), the spell checker and the scorer instead of the engine building
// LayoutManager, CharacterMapper and HybridSpellChecker; the host-call closures are one ITypingHostCalls; the layout
// conversion itself is LayoutConversion.Convert (Typing/LayoutConversion.cs). PapugaEventLog is Log.Typing.
/// <summary>
/// The one type the host app uses: builds the two history stores in the storage directory and the controller, and
/// forwards the host controls. It draws nothing; without a presenter no proposal appears.
/// </summary>
public sealed class TypingEngine
{
    private readonly Func<TypingSettings> settings;
    private readonly ITypingHostCalls hostCalls;
    private readonly ILayouts layouts;
    private readonly IHintPresenter? hintPresenter;
    private readonly Func<string?> foregroundAppId;

    public TypingEngine(
        string storageDirectory,
        Func<TypingSettings> settings,
        IFocusedField focusedField,
        ITextWriter textWriter,
        ILayouts layouts,
        IHintPresenter? hintPresenter,
        Func<string?> foregroundAppId,
        Func<string, AutoFixAppPolicy?> builtInPolicy,
        Action<Action> postToWorker,
        ISpellCheckingClient spellChecker,
        ILanguageScorer scorer,
        ITypingHostCalls hostCalls,
        IClock clock,
        PersonalLayoutModel? personalModel = null,
        Func<AutoFixUndoShortcut?>? undoShortcut = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(storageDirectory);
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        this.hostCalls = hostCalls ?? throw new ArgumentNullException(nameof(hostCalls));
        this.layouts = layouts ?? throw new ArgumentNullException(nameof(layouts));
        this.hintPresenter = hintPresenter;
        this.foregroundAppId = foregroundAppId ?? throw new ArgumentNullException(nameof(foregroundAppId));
        ArgumentNullException.ThrowIfNull(clock);
        Directory.CreateDirectory(storageDirectory);
        Clock = clock;

        // Same order as Papuga's app delegate: the two histories, then the controller.
        ReplacementHistory = new ReplacementHistoryStore(storageDirectory, clock, personalModel);
        DecisionHistory = new AutoFixDecisionHistoryStore(storageDirectory, clock);
        Controller = new TypingController(
            focusedField,
            textWriter,
            layouts,
            hintPresenter ?? new NoOpHintPresenter(),
            foregroundAppId,
            builtInPolicy,
            postToWorker,
            settings,
            spellChecker,
            scorer,
            ReplacementHistory,
            DecisionHistory,
            personalModel,
            hostCalls,
            clock,
            undoShortcut);
        ApplyHistorySettings();
        ReplacementHistory.Bootstrap();
        DecisionHistory.Bootstrap();
    }

    /// <summary>True between a <see cref="Start"/> that returned true and the next <see cref="Stop"/>.</summary>
    public bool IsRunning { get; private set; }

    public ReplacementHistoryStore ReplacementHistory { get; }

    public AutoFixDecisionHistoryStore DecisionHistory { get; }

    /// <summary>The controller the typing worker feeds with keys.</summary>
    public TypingController Controller { get; }

    private IClock Clock { get; }

    public bool Start()
    {
        IsRunning = Controller.Start();
        return IsRunning;
    }

    public void Stop()
    {
        if (!IsRunning)
        {
            return;
        }

        IsRunning = false;
        Controller.Stop();
    }

    /// <summary>The host changed the focused text itself (for example, it pasted).</summary>
    public void NoteExternalEdit() => Controller.NoteExternalEdit();

    /// <summary>While paused every key passes through untouched and nothing is fixed.</summary>
    public void SetPaused(bool paused) => Controller.SetPaused(paused);

    public void UndoLastFix() => Controller.UndoLastFix();

    /// <summary>Call after the converted text was pasted: switches the layout and records the switch.</summary>
    public void FinishLayoutConversion(LayoutConversionResult conversion)
    {
        RecordLayoutConversion(conversion);
        layouts.SwitchTo(conversion.TargetLayoutId);

        // The hint after a fix, as "swapped"; Convert has no undo of its own.
        if (settings().AutoFixToastEnabled)
        {
            hintPresenter?.ShowSwapHint(null);
        }
    }

    /// <summary>
    /// The engine side of the P2 Convert flow (spec 13 section 10, Q82): the flow pastes, switches the layout and shows
    /// "Swapped" itself; the engine records the manual switch (verificationSucceeded null, Q78), counts it in the
    /// daily stats and drops its word buffer. The host calls the vocabulary store's manual-switch learning beside it.
    /// </summary>
    public void RecordLayoutConversion(LayoutConversionResult conversion)
    {
        ArgumentNullException.ThrowIfNull(conversion);
        var appId = foregroundAppId();
        ReplacementHistory.Record(new ReplacementHistoryEntry(
            ReplacementHistoryKind.ManualSwitch,
            conversion.Original,
            conversion.Converted,
            Clock.UtcNow,
            conversion.SourceLayoutId,
            conversion.TargetLayoutId,
            string.IsNullOrEmpty(appId) ? null : appId,
            verificationSucceeded: null));
        hostCalls.RecordReplacement(conversion.Original);
        Controller.NoteExternalEdit();
    }

    /// <summary>Call after <see cref="TypingSettings.ReplacementHistoryEnabled"/> or the retention changed.</summary>
    public void ApplyHistorySettings()
    {
        var current = settings();
        var retention = ReplacementHistoryRetentions.FromRawValue(current.ReplacementHistoryRetention) ?? ReplacementHistoryRetention.OneMonth;
        ReplacementHistory.IsEnabled = current.ReplacementHistoryEnabled;
        ReplacementHistory.Retention = retention;
        DecisionHistory.IsEnabled = current.ReplacementHistoryEnabled;
        DecisionHistory.Retention = retention;
    }

    // Port of: NoOpAutoFixPresenter (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixHostSeams.swift)
    /// <summary>Shows nothing and never arms the proposal key gate.</summary>
    private sealed class NoOpHintPresenter : IHintPresenter
    {
        public void ShowFixToast(PasteMark.CaretRect? caret, Action? onUndo)
        {
        }

        public void ShowSwapHint(PasteMark.CaretRect? caret)
        {
        }

        public void ShowRecovery(TypingRecoveryHint hint, Action onClick)
        {
        }

        public void ShowDeferredChip(string original, string candidate, TimeSpan timeToLive, Action onApply, Action onDismiss, Action onExpire)
        {
        }

        public void DismissChip()
        {
        }

        public void DismissFixToast()
        {
        }

        public bool IsMouseOverToast() => false;

        public bool IsMouseOverChip() => false;

        public void ShowProposal(TypingProposalHint hint, TimeSpan duration, TypingProposalActions actions)
        {
        }

        public void DismissProposal(TypingProposalOutcome? outcome)
        {
        }

        public bool HandleProposalKey(TypingProposalKey key) => false;

        public bool IsMouseOverProposal() => false;
    }
}
