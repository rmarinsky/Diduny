using Diduny.Win.Core.PasteMark;
using Diduny.Win.Core.Tests.TestSupport;
using Diduny.Win.Core.Time;
using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

// Port of: AutoFixControllerHarness (Packages/PapugaKit/Tests/PapugaKitTests/AutoFixControllerHarness.swift). The AX
// field, the synthetic keystrokes, TIS and the cursor UI become in-memory fakes of the Windows ports.

/// <summary>A focused field whose whole text sits before the caret.</summary>
internal sealed class FakeFocusedField : IFocusedField
{
    public static readonly FieldSignature DefaultSignature = new(42, "notepad.exe", 0x1234, 50004, "Edit");

    public string Document { get; set; } = string.Empty;

    public FieldSignature Signature { get; set; } = DefaultSignature;

    public bool HasFocus { get; set; } = true;

    public bool IsPasswordField { get; set; }

    /// <summary>False: no TextPattern or ValuePattern, so no readback (the blind path).</summary>
    public bool IsReadable { get; set; } = true;

    public FieldSnapshot? Snapshot() => HasFocus ? new FieldSnapshot(Signature, IsPasswordField, IsReadable) : null;

    public bool IsPassword() => HasFocus && IsPasswordField;

    public string? TextBeforeCaret(int maxLength) =>
        HasFocus && IsReadable ? (Document.Length <= maxLength ? Document : Document[^maxLength..]) : null;

    public CaretRect? Caret() => null;
}

/// <summary>Applies each write to the fake field: Backspace removes one grapheme, then the text is typed.</summary>
internal sealed class FakeTextWriter(FakeFocusedField field) : ITextWriter
{
    public List<TextWrite> Writes { get; } = [];

    public int Releases { get; private set; }

    /// <summary>When set, every write returns this and changes nothing.</summary>
    public TextWriteOutcome? ForcedOutcome { get; set; }

    public TextWriteOutcome Write(TextWrite write)
    {
        Writes.Add(write);
        if (ForcedOutcome is { } forced)
        {
            return forced;
        }

        var document = field.Document;
        for (var i = 0; i < write.Backspaces && document.Length > 0; i++)
        {
            document = document[..^Graphemes.Last(document)!.Length];
        }

        field.Document = document + write.Text;
        if (write.ExpectedSuffix is null || !field.IsReadable)
        {
            return TextWriteOutcome.Sent;
        }

        return field.Document.EndsWith(write.ExpectedSuffix, StringComparison.Ordinal) ? TextWriteOutcome.Committed : TextWriteOutcome.NotConfirmed;
    }

    public void ReleaseHeldKeys() => Releases += 1;
}

/// <summary>en-US and Ukrainian, switched by id.</summary>
internal sealed class FakeLayoutsPort : ILayouts
{
    public IReadOnlyList<LayoutInfo> Available { get; } = [PapugaTestLayouts.En, PapugaTestLayouts.Uk];

    public string CurrentId { get; set; } = PapugaTestLayouts.EnId;

    public List<string> Switches { get; } = [];

    public IReadOnlyList<string> CandidateTargets(string currentId) =>
        [.. Available.Where(l => l.Id != currentId).Select(l => l.Id)];

    public bool SwitchTo(string id)
    {
        Switches.Add(id);
        CurrentId = id;
        return true;
    }
}

internal sealed class FakeHintPresenter : IHintPresenter
{
    public List<Action?> FixToasts { get; } = [];

    public int SwapHints { get; private set; }

    public List<(TypingRecoveryHint Hint, Action OnClick)> Recoveries { get; } = [];

    public List<(string Original, string Candidate, Action OnApply)> Chips { get; } = [];

    public int ChipDismissals { get; private set; }

    public int ToastDismissals { get; private set; }

    public List<(TypingProposalHint Hint, TypingProposalActions Actions)> Proposals { get; } = [];

    public List<TypingProposalOutcome?> ProposalDismissals { get; } = [];

    public void ShowFixToast(CaretRect? caret, Action? onUndo) => FixToasts.Add(onUndo);

    public void ShowSwapHint(CaretRect? caret) => SwapHints += 1;

    public void ShowRecovery(TypingRecoveryHint hint, Action onClick) => Recoveries.Add((hint, onClick));

    public void ShowDeferredChip(string original, string candidate, TimeSpan timeToLive, Action onApply, Action onDismiss, Action onExpire) =>
        Chips.Add((original, candidate, onApply));

    public void DismissChip() => ChipDismissals += 1;

    public void DismissFixToast() => ToastDismissals += 1;

    public bool IsMouseOverToast() => false;

    public bool IsMouseOverChip() => false;

    public void ShowProposal(TypingProposalHint hint, TimeSpan duration, TypingProposalActions actions) => Proposals.Add((hint, actions));

    public void DismissProposal(TypingProposalOutcome? outcome) => ProposalDismissals.Add(outcome);

    public bool HandleProposalKey(TypingProposalKey key) => false;

    public bool IsMouseOverProposal() => false;
}

/// <summary>The monotonic clock and the timers of <see cref="ManualScheduler"/>, plus a fixed wall clock.</summary>
internal sealed class HarnessClock(ManualScheduler scheduler) : IClock
{
    public double Now => scheduler.Now;

    public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);

    public IScheduledWork Schedule(double delaySeconds, Action work) => scheduler.Schedule(delaySeconds, work);
}

internal sealed class FakeHostCalls : ITypingHostCalls
{
    public List<double> CadenceGaps { get; } = [];

    public List<IReadOnlyList<CustomAutoReplaceRule>> RuleLists { get; } = [];

    public List<string> NeverFixAdded { get; } = [];

    public List<string> NeverFixRemoved { get; } = [];

    public List<string> Recorded { get; } = [];

    public List<string> Reversed { get; } = [];

    public List<TypingWordObservation> Observed { get; } = [];

    public void SetTypingCadenceAverageGap(double gap) => CadenceGaps.Add(gap);

    public void SetCustomAutoReplaceRules(IReadOnlyList<CustomAutoReplaceRule> rules) => RuleLists.Add(rules);

    public void AddNeverFixWord(string rawWord) => NeverFixAdded.Add(rawWord);

    public void RemoveNeverFixWord(string rawWord) => NeverFixRemoved.Add(rawWord);

    public void RecordReplacement(string text) => Recorded.Add(text);

    public void ReverseReplacement(string text) => Reversed.Add(text);

    public void Observe(TypingWordObservation observation) => Observed.Add(observation);
}

/// <summary>
/// A TypingController over the fakes. "ghbdsn" (en layout) is "привіт" (uk), known to the spell checker and scored
/// high, so a Space after it is a clear fix. Keys are typed into <see cref="Field"/> as the hook would let them through.
/// </summary>
internal sealed class ControllerHarness : IDisposable
{
    public const string AppId = "notepad.exe";

    private static readonly Dictionary<char, ushort> ScanCodes = BuildScanCodes();

    public ControllerHarness(TypingSettings? settings = null, bool withDecisionStore = false)
    {
        Directory = Path.Combine(Path.GetTempPath(), "ControllerHarness-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(Directory);
        Settings = settings ?? new TypingSettings();
        Clock = new HarnessClock(Scheduler);
        Writer = new FakeTextWriter(Field);
        History = new ReplacementHistoryStore(Directory, Clock);
        if (withDecisionStore)
        {
            Decisions = new AutoFixDecisionHistoryStore(Directory, Clock);
        }

        SpellChecker.Known("uk", 5000, "привіт", "як", "справи").Known("en", 5000, "hello", "world");
        Scorer.Set("en", "ghbdsn", 0.02).Set("uk", "привіт", 0.97);
        Controller = new TypingController(
            Field,
            Writer,
            Layouts,
            Presenter,
            () => ForegroundApp,
            app => BuiltInPolicies.TryGetValue(app, out var policy) ? policy : null,
            action => action(),
            () => Settings,
            SpellChecker,
            Scorer,
            History,
            Decisions,
            null,
            Host,
            Clock,
            () => UndoShortcut);
    }

    public string Directory { get; }

    public TypingSettings Settings { get; set; }

    public ManualScheduler Scheduler { get; } = new();

    public HarnessClock Clock { get; }

    public FakeFocusedField Field { get; } = new();

    public FakeTextWriter Writer { get; }

    public FakeLayoutsPort Layouts { get; } = new();

    public FakeHintPresenter Presenter { get; } = new();

    public FakeHostCalls Host { get; } = new();

    public FakeSpellChecker SpellChecker { get; } = new();

    public FakeScorer Scorer { get; } = new();

    public ReplacementHistoryStore History { get; }

    public AutoFixDecisionHistoryStore? Decisions { get; }

    public Dictionary<string, AutoFixAppPolicy> BuiltInPolicies { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string? ForegroundApp { get; set; } = AppId;

    public AutoFixUndoShortcut? UndoShortcut { get; set; }

    public TypingController Controller { get; }

    /// <summary>Types each character (and the field receives it), 50 ms apart.</summary>
    public void Type(string text)
    {
        foreach (var character in text)
        {
            Key(ScanCodes.TryGetValue(char.ToLowerInvariant(character), out var code) ? code : (ushort)0x1E, character.ToString());
        }
    }

    public void Key(ushort scanCode, string text, TypingModifiers modifiers = TypingModifiers.None)
    {
        Scheduler.Advance(0.05);
        if (modifiers == TypingModifiers.None && text.Length > 0)
        {
            Field.Document += text;
        }
        else if (scanCode == PapugaScanCodes.Backspace && Field.Document.Length > 0)
        {
            Field.Document = Field.Document[..^Graphemes.Last(Field.Document)!.Length];
        }

        Controller.Process(new TypingKey(scanCode, text, modifiers, Scheduler.Now, Layouts.CurrentId));
    }

    public void Space() => Key(PapugaScanCodes.Space, " ");

    public void Backspace() => Key(PapugaScanCodes.Backspace, string.Empty);

    /// <summary>Lets the single-word grace and the run idle timers fire.</summary>
    public void Idle(double seconds = 2) => Scheduler.Advance(seconds);

    public IReadOnlyList<ReplacementHistoryEntry> HistoryEntries() => History.LoadEntriesSync();

    public IReadOnlyList<AutoFixDecisionObservation> DecisionEntries() =>
        Decisions is null ? [] : AutoFixDecisionHistoryStore.ReadEntries(Decisions.FilePath);

    public void Dispose()
    {
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static Dictionary<char, ushort> BuildScanCodes()
    {
        const string row1 = "qwertyuiop";
        const string row2 = "asdfghjkl";
        const string row3 = "zxcvbnm";
        var map = new Dictionary<char, ushort>();
        for (var i = 0; i < row1.Length; i++)
        {
            map[row1[i]] = (ushort)(0x10 + i);
        }

        for (var i = 0; i < row2.Length; i++)
        {
            map[row2[i]] = (ushort)(0x1E + i);
        }

        for (var i = 0; i < row3.Length; i++)
        {
            map[row3[i]] = (ushort)(0x2C + i);
        }

        return map;
    }
}
