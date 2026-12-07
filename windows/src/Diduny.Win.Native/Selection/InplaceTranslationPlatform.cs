using Diduny.Win.Core.InplaceTranslation;
using Diduny.Win.Native.Clipboard;

namespace Diduny.Win.Native.Selection;

/// <summary>The Windows side of Translate in place: SendInput Ctrl+C and Ctrl+V, the clipboard snapshot, UIPI, UI
/// Automation (spec 02 sections 1.B and 3.2).</summary>
public sealed class InplaceTranslationPlatform : IInplaceTranslationPlatform
{
    public uint ForegroundProcessId() => PasteService.ForegroundProcessId();

    public bool CanSendInputTo(uint processId) => PasteService.CanSendInputTo(processId);

    public Task<IDisposable> AcquireClipboardAsync(CancellationToken cancellationToken) => ClipboardRoundTrip.AcquireAsync(cancellationToken);

    public Task<ScreenPoint?> SelectionAnchorAsync(CancellationToken cancellationToken) => SelectionAnchor.FindAsync(cancellationToken);

    public async Task<InplaceCapture> CaptureSelectionAsync(CancellationToken cancellationToken)
    {
        var capture = await SelectionClipboard.CaptureSelectedTextAsync(SelectionClipboard.CaptureTimeout, restoreOnFailure: false, cancellationToken)
            .ConfigureAwait(false);
        var status = capture.Status switch
        {
            SelectionCaptureStatus.Captured => InplaceCaptureStatus.Captured,
            SelectionCaptureStatus.NoSelection => InplaceCaptureStatus.NoSelection,
            SelectionCaptureStatus.TargetElevated => InplaceCaptureStatus.TargetElevated,
            _ => InplaceCaptureStatus.Failed,
        };
        return new InplaceCapture(status, capture.Text, capture.ProcessId);
    }

    public async Task<InplacePasteOutcome> ReplaceSelectionAsync(string text, uint processId, TimeSpan restoreDelay, CancellationToken cancellationToken)
    {
        var result = await SelectionClipboard.ReplaceSelectionAsync(text, restoreDelay, processId, cancellationToken).ConfigureAwait(false);
        return result switch
        {
            PasteResult.Pasted => InplacePasteOutcome.Pasted,
            PasteResult.ForegroundChanged => InplacePasteOutcome.ForegroundChanged,
            PasteResult.CopiedOnlyElevated => InplacePasteOutcome.CopiedOnlyElevated,
            _ => InplacePasteOutcome.Failed,
        };
    }
}
