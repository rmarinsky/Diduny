using Diduny.Win.Core.PasteMark;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Typing.Papuga;

// P8 foundation (spec 13 section 18.1). The host calls of the ported TypingController (Mac AutoFixController): the
// AX field and write, TIS layouts, the cursor UI, the clock and the host app callbacks. Core implements none of
// them; S3 (Native) implements IFocusedField, ITextWriter and ILayouts, S4 (app) IHintPresenter, the app host
// ITypingHostCalls. Threading: the typing worker (spec 13 section 2.1) is the only caller unless a member says so.

// ---------------------------------------------------------------------------------------------------------------
// Focused field (spec 13 section 6.6)
// ---------------------------------------------------------------------------------------------------------------

// Port of: FocusedElementSignature.StableIdentity (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixTargetValidator.swift)
/// <summary>
/// The session signature of the focused field, taken at the first key of a word and again at its boundary; both must
/// be equal or the word is skipped (Mac: same pid, role, subrole, identifier). <paramref name="ControlType"/> is the
/// UIA control type id, <paramref name="AutomationId"/> the UIA AutomationId ("" when none).
/// </summary>
public readonly record struct FieldSignature(
    uint ProcessId,
    string ImageName,
    nint Window,
    int ControlType,
    string AutomationId);

// Port of: AutoFixTargetValidator.startSession, ManualReplacementSnapshot.focusedFieldIsSecure / focusedFieldIsPrivate
// (Packages/PapugaKit/Sources/PapugaKit/Engine/)
/// <summary>What one look at the focused field found.</summary>
/// <param name="Signature">The session signature.</param>
/// <param name="IsPassword">UIA IsPassword, or ES_PASSWORD on a Win32 edit. Never buffer, never learn.</param>
/// <param name="IsReadable">The field exposes its text (TextPattern or ValuePattern).</param>
public readonly record struct FieldSnapshot(FieldSignature Signature, bool IsPassword, bool IsReadable)
{
    /// <summary>Mac <c>focusedFieldIsPrivate</c>: nothing is learned from this field.</summary>
    public bool IsPrivate => IsPassword || !IsReadable;
}

// Port of: the AX reads of AutoFixTargetValidator and ManualReplacementSnapshot
// (Packages/PapugaKit/Sources/PapugaKit/Engine/); Windows: UI Automation (spec 13 section 6.6).
/// <summary>
/// The focused text field, read through UI Automation. Each UIA call has a 50 ms budget; a timeout reads as "nothing"
/// (null, or "not readable"), never as an exception.
/// </summary>
public interface IFocusedField
{
    /// <summary>Signature, password and readability of the focused field; null when nothing has focus.</summary>
    FieldSnapshot? Snapshot();

    /// <summary>Mac <c>isSecureField</c>: the focused field is a password field. Cheaper than <see cref="Snapshot"/>.</summary>
    bool IsPassword();

    /// <summary>
    /// Up to <paramref name="maxLength"/> UTF-16 units of the text before the caret (TextPattern, or ValuePattern when
    /// the caret is at the end). Null: no readback. The controller compares its end with <c>source + boundary</c>.
    /// </summary>
    string? TextBeforeCaret(int maxLength);

    /// <summary>The caret rectangle in physical screen pixels, for the undo and swapped hints; null when unknown.</summary>
    CaretRect? Caret();
}

// ---------------------------------------------------------------------------------------------------------------
// Writing the replacement (spec 13 section 6.7)
// ---------------------------------------------------------------------------------------------------------------

/// <summary>
/// One rewrite at the caret: <see cref="Backspaces"/> presses of Backspace, then <see cref="Text"/>. The controller
/// counts graphemes for <see cref="Backspaces"/> and puts the boundary (and, for undo, the characters typed since)
/// into <see cref="Text"/>. <see cref="ExpectedSuffix"/>: the text before the caret must end with it afterwards (the
/// verified path); null for the blind path (no readback, no undo offered).
/// </summary>
public sealed record TextWrite(int Backspaces, string Text, string? ExpectedSuffix);

public enum TextWriteOutcome
{
    /// <summary>Sent and read back: the text before the caret ends with the expected suffix.</summary>
    Committed,

    /// <summary>Sent on the blind path; nothing was read back.</summary>
    Sent,

    /// <summary>Sent, but the readback never showed the expected suffix (10 reads, 5 ms apart).</summary>
    NotConfirmed,

    /// <summary>SendInput did not take all events (for example UIPI). Nothing to undo.</summary>
    Failed,
}

// Port of: AutoFixTargetValidator.replaceAnchoredText, postUnicodeReplacement, postKeyboardFallback
// (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixTargetValidator.swift); Windows: SendInput.
/// <summary>
/// Types into the focused field with SendInput: Backspace by key, text as <c>KEYEVENTF_UNICODE</c> (one down/up per
/// UTF-16 unit), CR/LF as <c>VK_RETURN</c> and Tab as <c>VK_TAB</c>, every event with the synthetic marker.
/// From the start of <see cref="Write"/> the hook holds the user's own keys (the in-flight gate) until
/// <see cref="ReleaseHeldKeys"/>, or the 64-event / 300 ms cap.
/// </summary>
public interface ITextWriter
{
    TextWriteOutcome Write(TextWrite write);

    /// <summary>Opens the in-flight gate and re-sends the held keys by scan code, so they type in the layout in front.
    /// Call after <see cref="Write"/> and after any layout switch that follows it.</summary>
    void ReleaseHeldKeys();
}

// ---------------------------------------------------------------------------------------------------------------
// Layouts (spec 13 sections 3.2, 5.5)
// ---------------------------------------------------------------------------------------------------------------

// Port of: InputSourceInfo (Packages/PapugaKit/Sources/PapugaKit/Engine/LayoutManager.swift)
/// <summary>
/// An installed keyboard layout. <see cref="Id"/>: the HKL as 16 hex digits (P2 <c>KeyboardLayouts.Id</c>).
/// <see cref="LanguageTag"/>: from the HKL low word (LANGID), for example "uk" or "en" (Mac
/// <c>kTISPropertyInputSourceLanguages</c>). Two infos are equal when their ids are (as on the Mac).
/// </summary>
public sealed record LayoutInfo(string Id, string LanguageTag, KeyboardLayoutMap Map)
{
    public bool Equals(LayoutInfo? other) => other is not null && Id == other.Id;

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Id);
}

// Port of: LayoutManager.availableLayouts, getCurrentLayoutID, candidateTargets, switchTo
// (Packages/PapugaKit/Sources/PapugaKit/Engine/LayoutManager.swift)
/// <summary>The keyboard layouts as the controller sees them. Windows keeps a layout per thread: "current" and the
/// switch both mean the foreground window's thread.</summary>
public interface ILayouts
{
    /// <summary>The installed layouts, with their character maps.</summary>
    IReadOnlyList<LayoutInfo> Available { get; }

    /// <summary>The layout id of the foreground window's thread.</summary>
    string CurrentId { get; }

    /// <summary>The ordered, enabled layouts except <paramref name="currentId"/> (layoutOrder minus disabledLayouts).</summary>
    IReadOnlyList<string> CandidateTargets(string currentId);

    /// <summary>
    /// Asks the foreground window to switch (<c>WM_INPUTLANGCHANGEREQUEST</c>), checks after 150 ms and retries once.
    /// Returns whether the foreground thread then has <paramref name="id"/>.
    /// </summary>
    bool SwitchTo(string id);
}

// ---------------------------------------------------------------------------------------------------------------
// Hints near the cursor (spec 13 section 7)
// ---------------------------------------------------------------------------------------------------------------

// Port of: TypingProposalHint.Kind (Packages/PapugaKit/Sources/PapugaKit/Engine/TypingHintPresenting.swift)
public enum TypingProposalKind
{
    /// <summary>A wrong-layout word or a custom rule: "Possible replacement".</summary>
    Replacement,

    /// <summary>A spelling fix or a compound: "Possible fix".</summary>
    Correction,
}

// Port of: TypingProposalHint (Packages/PapugaKit/Sources/PapugaKit/Engine/TypingHintPresenting.swift)
/// <summary>What the proposal panel shows. <paramref name="CreatesRuleOnAcceptance"/>: accepting also saves a rule.</summary>
public sealed record TypingProposalHint(TypingProposalKind Kind, string Original, string Candidate, bool CreatesRuleOnAcceptance);

// Port of: TypingProposalOutcome (Packages/PapugaKit/Sources/PapugaKit/Engine/TypingHintPresenting.swift) and
// AutoFixProposalOutcome (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixProposal.swift); one enum serves both.
public enum TypingProposalOutcome
{
    Accepted,
    Dismissed,

    /// <summary>The user kept typing while the panel was up; the proposal becomes a chip.</summary>
    TypedOver,
    TimedOut,
    NeverReplace,
}

// Port of: TypingProposalActions (Packages/PapugaKit/Sources/PapugaKit/Engine/TypingHintPresenting.swift)
/// <summary>One action per outcome. The presenter calls the matching one once, after it hid the panel.</summary>
public sealed record TypingProposalActions(Action Replace, Action Dismiss, Action TypedOver, Action TimedOut, Action NeverReplace);

// Port of: TypingRecoveryHint (Packages/PapugaKit/Sources/PapugaKit/Engine/TypingHintPresenting.swift)
public enum TypingRecoveryHint
{
    /// <summary>"Bring back the hint": a proposal was closed or timed out; a click opens it again.</summary>
    BringBackProposal,

    /// <summary>"Apply again": a fix was undone; a click applies it again.</summary>
    ApplyAgain,
}

/// <summary>A proposal key the hook swallowed while <see cref="TypingProposalKeyGate"/> was armed.</summary>
public enum TypingProposalKey
{
    /// <summary>Enter (0x1C) or numpad Enter (0xE01C).</summary>
    Accept,

    /// <summary>Esc (0x01).</summary>
    Dismiss,
}

// Port of: TypingProposalKeyGate, AutoFixProposalShortcutGate (Packages/PapugaKit/Sources/PapugaKit/Engine/)
/// <summary>
/// While armed, the keyboard hook swallows Enter, numpad Enter and Esc (no Ctrl, Alt or Win held) and posts them to
/// the worker as <see cref="TypingProposalKey"/>. The presenter arms it when the proposal panel shows and disarms it on
/// every path that hides the panel. Read on the hook thread without a lock.
/// </summary>
public static class TypingProposalKeyGate
{
    private static volatile bool armed;

    public static bool IsArmed => armed;

    public static void Arm() => armed = true;

    public static void Disarm() => armed = false;
}

// Port of: TypingHintPresenting, AutoFixPresenting (Packages/PapugaKit/Sources/PapugaKit/Engine/TypingHintPresenting.swift,
// AutoFixHostSeams.swift)
/// <summary>
/// Everything the engine shows near the cursor (toast, chip, proposal windows). Called on the typing worker: the
/// implementation posts the window work to the UI thread and must answer the <c>IsMouseOver*</c> queries without
/// waiting for it. It calls the actions it was given on the UI thread; the controller posts them to the worker.
/// Hints without a caret argument sit at the pointer (spec 13 section 7.2).
/// </summary>
public interface IHintPresenter
{
    /// <summary>The hint after a fix, right of <paramref name="caret"/> (the pointer when null). <paramref name="onUndo"/>
    /// undoes the fix; null means it cannot be undone (the receipt).</summary>
    void ShowFixToast(CaretRect? caret, Action? onUndo);

    /// <summary>"Swapped", after Convert swapped a selection. No undo of its own.</summary>
    void ShowSwapHint(CaretRect? caret);

    /// <summary>A recovery hint, 10 s on screen.</summary>
    void ShowRecovery(TypingRecoveryHint hint, Action onClick);

    /// <summary>The passive chip a typed-over proposal becomes. Never takes keyboard input. One slot: replaces the last.</summary>
    void ShowDeferredChip(string original, string candidate, TimeSpan timeToLive, Action onApply, Action onDismiss, Action onExpire);

    void DismissChip();

    /// <summary>Hides the fix toast or the recovery hint. Does not hide the chip.</summary>
    void DismissFixToast();

    bool IsMouseOverToast();

    bool IsMouseOverChip();

    /// <summary>Shows the proposal panel for <paramref name="duration"/>, then calls <c>actions.TimedOut</c>. Arms
    /// <see cref="TypingProposalKeyGate"/>.</summary>
    void ShowProposal(TypingProposalHint hint, TimeSpan duration, TypingProposalActions actions);

    /// <summary>With an outcome: if the panel is visible, hide it and call the matching action once. With null: hide it
    /// and call nothing. Disarms <see cref="TypingProposalKeyGate"/> on every hide.</summary>
    void DismissProposal(TypingProposalOutcome? outcome);

    /// <summary>A key the gate swallowed. Returns whether a visible panel handled it.</summary>
    bool HandleProposalKey(TypingProposalKey key);

    bool IsMouseOverProposal();
}

// ---------------------------------------------------------------------------------------------------------------
// Clock (spec 13 sections 2.1, 5.4)
// ---------------------------------------------------------------------------------------------------------------

// Port of: ProcessInfo.systemUptime, Date() and the Task.sleep timers of AutoFixController
// (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixController.swift)
/// <summary>
/// <see cref="IMonotonicClock.Now"/>: seconds on the hook's time base (<see cref="Environment.TickCount64"/>), Mac
/// <c>systemUptime</c>. <see cref="IWallClock.UtcNow"/>: stored dates. <see cref="IDelayScheduler.Schedule"/>: the
/// grace, commit-pause, proposal, chip and recovery timers, run on the typing worker.
/// </summary>
public interface IClock : IMonotonicClock, IWallClock, IDelayScheduler;

// ---------------------------------------------------------------------------------------------------------------
// Host app calls (spec 13 sections 11, 12.1, 18.6)
// ---------------------------------------------------------------------------------------------------------------

// Port of: CustomAutoReplaceRule (Packages/PapugaKit/Sources/PapugaKit/Core/CustomAutoReplaceRule.swift), data only.
// S2 adds the matching methods (matches, hasSameMatchScope) in its own part of this partial record.
/// <summary>
/// A "replace as you type" rule (<c>typing.customReplaceRules</c>). <see cref="MatchesFullToken"/>: null on old rules
/// (match the core of the token); true for exact layout mappings such as <c>nfrj; → також</c>.
/// </summary>
public sealed partial record CustomAutoReplaceRule
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public required string Source { get; init; }

    public required string Target { get; init; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    public bool CreatedFromRecommendation { get; init; }

    public bool? MatchesFullToken { get; init; } = false;
}

// Port of: TypingWordObservation (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixHostSeams.swift)
/// <summary>A word the host may learn from (vocabulary learning, spec 13 section 11.2). Never sent for a private field.</summary>
public abstract record TypingWordObservation
{
    private TypingWordObservation()
    {
    }

    /// <summary>A finished word the engine judged and left alone. <paramref name="Language"/>: "uk", "en", ...</summary>
    public sealed record Typed(string Word, string Language) : TypingWordObservation;

    /// <summary>The user undid a fix: <paramref name="Original"/> is what they typed and kept.</summary>
    public sealed record Undone(string Original, string Replacement) : TypingWordObservation;
}

// Port of: TypingSettingsWriting, WordListEditing, TypingStatsRecording
// (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixHostSeams.swift; TypingEngine.HostCalls)
/// <summary>
/// What the controller tells the app. Each setting write takes effect before it returns: the next settings read sees it.
/// </summary>
public interface ITypingHostCalls
{
    /// <summary><c>typing.cadenceAverageGap</c>, written on stop.</summary>
    void SetTypingCadenceAverageGap(double gap);

    /// <summary><c>typing.customReplaceRules</c>: the complete new list (an accepted proposal became a rule).</summary>
    void SetCustomAutoReplaceRules(IReadOnlyList<CustomAutoReplaceRule> rules);

    /// <summary>"Never replace this word": add to <c>typing.neverFixWords</c> and drop the rules for it.</summary>
    void AddNeverFixWord(string rawWord);

    /// <summary>Takes back an earlier <see cref="AddNeverFixWord"/>.</summary>
    void RemoveNeverFixWord(string rawWord);

    /// <summary>Daily stats: one replacement of <paramref name="text"/>.</summary>
    void RecordReplacement(string text);

    /// <summary>Reverses a <see cref="RecordReplacement"/> when the user undoes the fix.</summary>
    void ReverseReplacement(string text);

    /// <summary>Vocabulary learning (S5). Called on the worker; keep it cheap.</summary>
    void Observe(TypingWordObservation observation);
}
