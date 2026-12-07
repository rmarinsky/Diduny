using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Typing;
using Diduny.Win.Hints;
using Diduny.Win.Native.Clipboard;
using Diduny.Win.Native.Input;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.Services;

/// <summary>
/// Convert (spec 02 section 1.C): connects <see cref="ConvertSelectionFlow"/> to the clipboard, the keyboard layouts and
/// the hint. The flow runs on a worker task; the hint marshals to the dispatcher itself. No business logic.
/// </summary>
internal sealed class ConvertComposition : IConvertSelectionPorts, IDisposable
{
    /// <summary>Mac TypingHintPresenter.receiptDuration (the "Swapped" hint).</summary>
    private static readonly TimeSpan SwappedHintDuration = TimeSpan.FromSeconds(1.2);

    // OPEN-QUESTION: no Mac duration for "Layout not switched"; 3 s as the in-place failure badge (spec 02 section 1.B).
    private static readonly TimeSpan NotSwitchedHintDuration = TimeSpan.FromSeconds(3);

    private readonly SettingsStore settings;
    private readonly Localizer strings;
    private readonly HintWindow hint;
    private readonly ConvertSelectionFlow flow;

    /// <param name="converted">P8 S5: a selection was pasted in the other layout (vocabulary learning).</param>
    public ConvertComposition(DispatcherQueue dispatcher, SettingsStore settings, Localizer strings, Action<LayoutConversionResult>? converted = null)
    {
        this.settings = settings;
        this.strings = strings;
        hint = new HintWindow(dispatcher);
        flow = new ConvertSelectionFlow(this) { Converted = converted };
    }

    public bool HintsEnabled => settings.TypingUndoHintEnabled;

    /// <summary>The gesture fired: run off the UI thread. A second gesture during a run is ignored by the flow.</summary>
    public void Run() => _ = Task.Run(() => flow.RunAsync());

    public Task<IDisposable> AcquireClipboardAsync(CancellationToken cancellationToken) =>
        ClipboardRoundTrip.AcquireAsync(cancellationToken);

    public async Task<CapturedSelection?> CaptureSelectionAsync(CancellationToken cancellationToken)
    {
        var capture = await SelectionClipboard.CaptureSelectedTextAsync(
            SelectionClipboard.ConvertCaptureTimeout, restoreOnFailure: true, cancellationToken).ConfigureAwait(false);
        return capture is { Status: SelectionCaptureStatus.Captured, Text: { } text } ? new CapturedSelection(text, capture.ProcessId) : null;
    }

    public async Task<bool> ReplaceSelectionAsync(string text, uint processId, CancellationToken cancellationToken) =>
        await SelectionClipboard.ReplaceSelectionAsync(text, SelectionClipboard.ConvertRestoreDelay, processId, cancellationToken)
            .ConfigureAwait(false) == PasteResult.Pasted;

    public IReadOnlyList<string> OrderedLayouts() => KeyboardLayouts.Ordered();

    public string CurrentLayout() => KeyboardLayouts.Current();

    public KeyboardLayoutMap? Map(string layoutId) => KeyboardLayouts.Map(layoutId);

    public void RequestLayout(string layoutId) => KeyboardLayouts.Request(layoutId);

    public void ShowSwapped() => hint.Show(strings["SelectionHint_Swapped"], HintStyle.Success, SwappedHintDuration);

    public void ShowLayoutNotSwitched() =>
        hint.Show(strings["SelectionHint_LayoutNotSwitched"], HintStyle.Failure, NotSwitchedHintDuration);

    public void Dispose() => hint.Dispose();
}
