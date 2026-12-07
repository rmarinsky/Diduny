using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Logging;
using Diduny.Win.Native.Input;

namespace Diduny.Win.Native.Clipboard;

/// <summary><see cref="IDictationDelivery"/> over <see cref="PasteService"/>, <see cref="ClipboardWriter"/> and
/// <see cref="InputInjector"/> (spec 01 section 3.4).</summary>
/// <param name="ctrlEnterApps">P5: <c>forceSubmitCtrlEnterApps</c>, read at each submit (spec 10 section 3.2).</param>
public sealed class DictationDelivery(Func<IReadOnlyList<string>>? ctrlEnterApps = null) : IDictationDelivery
{
    public int? ForegroundProcessId()
    {
        var pid = PasteService.ForegroundProcessId();
        return pid == 0 ? null : (int)pid;
    }

    public async Task<DeliveryOutcome> CopyAndPasteAsync(string text, bool paste, int? targetProcessId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!paste || targetProcessId is null)
        {
            // No paste target known (the foreground had no process): copy only, like the Mac when the paste guard fails.
            if (!ClipboardWriter.SetText(text))
            {
                return DeliveryOutcome.ClipboardFailed;
            }

            return paste ? DeliveryOutcome.ForegroundChanged : DeliveryOutcome.Copied;
        }

        var result = await Task.Run(() => PasteService.CopyAndPasteAsync(text, (uint)targetProcessId.Value), cancellationToken).ConfigureAwait(false);
        return result switch
        {
            PasteResult.Pasted => DeliveryOutcome.Pasted,
            PasteResult.ForegroundChanged => DeliveryOutcome.ForegroundChanged,
            PasteResult.CopiedOnlyElevated => DeliveryOutcome.CopiedOnlyElevated,
            PasteResult.ClipboardFailed => DeliveryOutcome.ClipboardFailed,
            _ => DeliveryOutcome.SendInputFailed,
        };
    }

    // OPEN-QUESTION Q1: Enter, or Ctrl+Enter when the target process is on the allow-list (empty by default).
    public Task SendSubmitKeyAsync(int? targetProcessId, CancellationToken cancellationToken) => Task.Run(
        () =>
        {
            if (targetProcessId is { } target && PasteService.ForegroundProcessId() != (uint)target)
            {
                Log.Input.Info($"Force submit skipped: foreground changed");
                return;
            }

            var apps = ctrlEnterApps?.Invoke() ?? [];
            if (apps.Count > 0
                && ForceSubmitAllowList.SendsCtrlEnter(ForegroundAppWatcher.ForegroundProcessFileName(), apps))
            {
                Log.Input.Info($"Force submit: Ctrl+Enter (allow-listed app)");
                InputInjector.SendCtrlEnter();
                return;
            }

            InputInjector.SendEnter();
        },
        cancellationToken);
}
