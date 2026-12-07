using Diduny.Win.Core.Logging;
using Diduny.Win.Native.Input;
using Windows.Win32;

namespace Diduny.Win.Native.Clipboard;

public enum SelectionCaptureStatus
{
    /// <summary>The clipboard changed and holds text that is not blank; the user's clipboard was restored.</summary>
    Captured,

    /// <summary>No clipboard change with text before the time limit. Nothing was restored unless asked.</summary>
    NoSelection,

    /// <summary>The window in front runs at a higher integrity level (UIPI): Ctrl+C cannot reach it. Nothing was sent.
    /// Show nothing ("Select text to translate" would be false there).</summary>
    TargetElevated,

    /// <summary>The clipboard could not be opened, or there is no window in front.</summary>
    ClipboardFailed,

    /// <summary>SendInput did not accept the Ctrl+C events.</summary>
    CopyFailed,
}

/// <param name="Text">The copied text as the app gave it (not trimmed). Translate flows trim it (the Mac
/// captureSelectedText returns it trimmed); Convert keeps it as it is.</param>
/// <param name="ProcessId">The process of the window in front when the capture started (the paste target).</param>
public sealed record SelectionCapture(SelectionCaptureStatus Status, string? Text, uint ProcessId);

// Port of: ClipboardService.captureSelectedText and ClipboardService.replaceSelection
// (Diduny/Core/Services/ClipboardService.swift). Spec 02 sections 1.B step 5, 1.C steps 3-8 and 3.2.
/// <summary>
/// Copies the selection of the app in front with Ctrl+C and pastes over it with Ctrl+V, keeping the user's clipboard.
/// Callers hold <see cref="ClipboardRoundTrip"/> for the whole round trip. Never logs text.
/// </summary>
public static class SelectionClipboard
{
    /// <summary>Clipboard poll after Ctrl+C.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(40);

    /// <summary>Translate in place and the Translate window: 0.8 s.</summary>
    public static readonly TimeSpan CaptureTimeout = TimeSpan.FromMilliseconds(800);

    /// <summary>Convert: 10 polls 40 ms apart.</summary>
    public static readonly TimeSpan ConvertCaptureTimeout = TimeSpan.FromMilliseconds(400);

    /// <summary>Translate in place: the pasted text stays this long before the old clipboard returns.</summary>
    public static readonly TimeSpan InPlaceRestoreDelay = TimeSpan.FromMilliseconds(400);

    /// <summary>Convert: ClipboardService.replaceSelectionRestoreDelay.</summary>
    public static readonly TimeSpan ConvertRestoreDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>Before Ctrl+C: the gesture keys must be up, or the app gets Ctrl+Alt+C. 30 ms polls, at most 300 ms.</summary>
    public static readonly TimeSpan ModifierPollInterval = TimeSpan.FromMilliseconds(30);

    public static readonly TimeSpan ModifierWaitLimit = TimeSpan.FromMilliseconds(300);

    private static readonly int[] Modifiers =
        [(int)VirtualKeys.Shift, (int)VirtualKeys.Control, (int)VirtualKeys.Menu, (int)VirtualKeys.LeftWin, (int)VirtualKeys.RightWin];

    /// <summary>
    /// Sends Ctrl+C to the window in front and waits up to <paramref name="timeout"/> for the clipboard sequence number to
    /// change with text that is not blank. On success the saved clipboard is restored at once. On a time-out nothing is
    /// restored (a change may be the user's own copy) unless <paramref name="restoreOnFailure"/> (Convert) is set.
    /// </summary>
    public static async Task<SelectionCapture> CaptureSelectedTextAsync(
        TimeSpan timeout,
        bool restoreOnFailure = false,
        CancellationToken cancellationToken = default)
    {
        var processId = PasteService.ForegroundProcessId();
        if (processId == 0)
        {
            Log.Clipboard.Info($"capture: no window in front");
            return new SelectionCapture(SelectionCaptureStatus.ClipboardFailed, null, 0);
        }

        if (!PasteService.CanSendInputTo(processId))
        {
            Log.Clipboard.Info($"capture skipped: target is elevated");
            return new SelectionCapture(SelectionCaptureStatus.TargetElevated, null, processId);
        }

        await WaitForModifiersUpAsync(cancellationToken).ConfigureAwait(false);

        // The Ctrl+C result and the restored clipboard are not copies made by the user (spec 10 section 15.1).
        using var pause = ClipboardCapturePause.Begin();
        var saved = ClipboardSnapshot.Capture();
        if (saved is null)
        {
            return new SelectionCapture(SelectionCaptureStatus.ClipboardFailed, null, processId);
        }

        var initialSequence = ClipboardSnapshot.SequenceNumber;
        if (!InputInjector.SendCtrlC())
        {
            return new SelectionCapture(SelectionCaptureStatus.CopyFailed, null, processId);
        }

        var deadline = DateTime.UtcNow + timeout;
        var polls = 0;
        while (DateTime.UtcNow < deadline)
        {
            polls++;
            if (ClipboardSnapshot.SequenceNumber != initialSequence
                && ClipboardWriter.GetText() is { } text
                && !string.IsNullOrWhiteSpace(text))
            {
                // The Ctrl+C was ours: give the user's clipboard back.
                saved.Restore();
                Log.Clipboard.Info($"capture: selection copied after {polls} polls, chars {text.Length}");
                return new SelectionCapture(SelectionCaptureStatus.Captured, text, processId);
            }

            await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
        }

        if (restoreOnFailure)
        {
            saved.Restore();
        }

        Log.Clipboard.Info($"capture: no selection after {polls} polls");
        return new SelectionCapture(SelectionCaptureStatus.NoSelection, null, processId);
    }

    /// <summary>
    /// Pastes <paramref name="text"/> over the selection: saves the clipboard, writes the text (transient, out of clipboard
    /// history), checks that <paramref name="expectedProcessId"/> is still in front and accepts input, sends Ctrl+V, waits
    /// <paramref name="restoreDelay"/>, then restores the saved clipboard only if it still holds this write. A failure
    /// restores under the same condition. <see cref="PasteResult.CopiedOnlyElevated"/> keeps the text on the clipboard so
    /// the user can press Ctrl+V.
    /// </summary>
    public static async Task<PasteResult> ReplaceSelectionAsync(
        string text,
        TimeSpan restoreDelay,
        uint expectedProcessId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        using var pause = ClipboardCapturePause.Begin();
        var saved = ClipboardSnapshot.Capture();
        if (saved is null || !ClipboardWriter.SetText(text))
        {
            return PasteResult.ClipboardFailed;
        }

        var written = ClipboardSnapshot.SequenceNumber;
        try
        {
            await Task.Delay(PasteService.PasteReadinessDelay, cancellationToken).ConfigureAwait(false);
            if (PasteService.ForegroundProcessId() != expectedProcessId)
            {
                Log.Clipboard.Info($"replace skipped: foreground changed");
                saved.RestoreIfUnchanged(written);
                return PasteResult.ForegroundChanged;
            }

            if (!PasteService.CanSendInputTo(expectedProcessId))
            {
                Log.Clipboard.Info($"replace skipped: target is elevated, copy only");
                return PasteResult.CopiedOnlyElevated;
            }

            if (!InputInjector.SendCtrlV())
            {
                saved.RestoreIfUnchanged(written);
                return PasteResult.SendInputFailed;
            }
        }
        catch (OperationCanceledException)
        {
            saved.RestoreIfUnchanged(written);
            throw;
        }

        try
        {
            await Task.Delay(restoreDelay, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            saved.RestoreIfUnchanged(written);
        }

        return PasteResult.Pasted;
    }

    /// <summary>Waits until Shift, Ctrl, Alt and Win are all up: 30 ms polls, at most 300 ms (then goes on).</summary>
    public static async Task WaitForModifiersUpAsync(CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow + ModifierWaitLimit;
        while (AnyModifierDown() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(ModifierPollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool AnyModifierDown() => Array.Exists(Modifiers, vk => (PInvoke.GetAsyncKeyState(vk) & 0x8000) != 0);
}
