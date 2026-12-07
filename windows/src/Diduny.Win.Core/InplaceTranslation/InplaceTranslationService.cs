using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Net;

namespace Diduny.Win.Core.InplaceTranslation;

// Port of: InplaceTranslationToast (Diduny/Features/InplaceTranslation/InplaceTranslationFeedbackController.swift)
public enum InplaceTranslationToast
{
    /// <summary>"Select text to translate", 2 s.</summary>
    NothingSelected,

    /// <summary>"Translation failed. Original text kept.", 3 s.</summary>
    NetworkFailure,

    /// <summary>"Translation limit reached. Original text kept.", 3 s.</summary>
    QuotaFailure,
}

/// <summary>A screen point in physical pixels (the badge anchor).</summary>
public readonly record struct ScreenPoint(int X, int Y);

public enum InplaceCaptureStatus
{
    Captured,
    NoSelection,

    /// <summary>The window in front runs as administrator (UIPI): Ctrl+C cannot reach it.</summary>
    TargetElevated,

    /// <summary>The clipboard or SendInput failed. Shown as "Select text to translate", as the Mac shows any capture error.</summary>
    Failed,
}

/// <param name="Text">The copied text, not trimmed.</param>
/// <param name="ProcessId">The process in front when the copy started: the paste target.</param>
public sealed record InplaceCapture(InplaceCaptureStatus Status, string? Text, uint ProcessId);

public enum InplacePasteOutcome
{
    Pasted,

    /// <summary>Another app came in front before Ctrl+V. Nothing pasted, clipboard restored.</summary>
    ForegroundChanged,

    /// <summary>The target became elevated: the text stays on the clipboard for the user's own Ctrl+V.</summary>
    CopiedOnlyElevated,

    Failed,
}

/// <summary>The Windows pieces of Translate in place: foreground process, clipboard round trip, selection bounds.</summary>
public interface IInplaceTranslationPlatform
{
    uint ForegroundProcessId();

    /// <summary>False when the process runs at a higher integrity level than Diduny (UIPI).</summary>
    bool CanSendInputTo(uint processId);

    /// <summary>The clipboard round-trip lock (spec 02 §3.7). Dispose to release.</summary>
    Task<IDisposable> AcquireClipboardAsync(CancellationToken cancellationToken);

    /// <summary>The end of the selection (or the caret); null = stay at the mouse. Returns within 200 ms.</summary>
    Task<ScreenPoint?> SelectionAnchorAsync(CancellationToken cancellationToken);

    /// <summary>Ctrl+C with the user's clipboard saved and, on success, restored at once (spec 02 §1.B step 5).</summary>
    Task<InplaceCapture> CaptureSelectionAsync(CancellationToken cancellationToken);

    /// <summary>Transient write, Ctrl+V into <paramref name="processId"/>, then the saved clipboard returns after
    /// <paramref name="restoreDelay"/> if it still holds this write.</summary>
    Task<InplacePasteOutcome> ReplaceSelectionAsync(string text, uint processId, TimeSpan restoreDelay, CancellationToken cancellationToken);
}

/// <summary>POST /api/v1/translations (<see cref="TranslationClient"/>).</summary>
public interface IInplaceTranslator
{
    /// <exception cref="TranslationException">402 and other failures.</exception>
    /// <exception cref="TimeoutException">The timeout passed.</exception>
    Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage, TimeSpan timeout, CancellationToken cancellationToken);
}

// Port of: InplaceTranslationFeedbackController (Diduny/Features/InplaceTranslation/InplaceTranslationFeedbackController.swift),
// the surface the service uses. The app shows the texts (Strings, EN and UK).
public interface IInplaceTranslationFeedback
{
    /// <summary>"Translating…", no time-out. Null anchor = the mouse.</summary>
    void ShowWorking(ScreenPoint? anchor);

    /// <summary>"Translated" for <paramref name="hold"/>, then hide.</summary>
    void ShowSuccess(ScreenPoint? anchor, TimeSpan hold);

    /// <summary>A note or a failure for <paramref name="visible"/>, then hide.</summary>
    void ShowToast(InplaceTranslationToast toast, ScreenPoint? anchor, TimeSpan visible);

    /// <summary>"Copied. Press Ctrl+V: this app runs as administrator." (spec 02 §1.B messages).</summary>
    void ShowPasteElevated();

    void Hide();
}

// Port of: InplaceTranslationService (Diduny/Features/InplaceTranslation/InplaceTranslationService.swift). Spec 02
// sections 1.B steps 1-13, 2.2, 3.2 and 3.7.
// Not ported: the Accessibility permission check (Windows has none). ClipboardHistoryService.suspend is the capture pause
// of SelectionClipboard (Native); recordDelivery is the delivered callback (P5 S4).
/// <summary>
/// Double tap Left Ctrl + Left Alt: copy the selection, translate it within the pair, paste over it, keep the user's
/// clipboard. One run at a time. Never logs the selected text or the translation.
/// </summary>
public sealed class InplaceTranslationService(
    IInplaceTranslationPlatform platform,
    IInplaceTranslator translator,
    IInplaceTranslationFeedback feedback,
    Func<TranslationLanguagePair> pair,
    Action<string>? delivered = null)
{
    /// <summary>InplaceTranslationService.translationTimeoutSeconds.</summary>
    public static readonly TimeSpan TranslationTimeout = TranslationClient.InPlaceTimeout;

    /// <summary>InplaceTranslationService.clipboardRestoreDelay.</summary>
    public static readonly TimeSpan ClipboardRestoreDelay = TimeSpan.FromMilliseconds(400);

    /// <summary>InplaceTranslationFeedbackController.successHold.</summary>
    public static readonly TimeSpan SuccessHold = TimeSpan.FromSeconds(1.2);

    /// <summary>InplaceTranslationToast.visibleSeconds for the failures.</summary>
    public static readonly TimeSpan FailureVisible = TimeSpan.FromSeconds(3);

    /// <summary>InplaceTranslationToast.visibleSeconds for "Select text to translate".</summary>
    public static readonly TimeSpan NothingSelectedVisible = TimeSpan.FromSeconds(2);

    private int running;

    public bool IsRunning => Volatile.Read(ref running) == 1;

    // Port of: InplaceTranslationService.toast(for:)
    public static InplaceTranslationToast ToastFor(Exception error) =>
        error is TranslationException { Error: TranslationError.QuotaExceeded }
            ? InplaceTranslationToast.QuotaFailure
            : InplaceTranslationToast.NetworkFailure;

    public static TimeSpan VisibleTime(InplaceTranslationToast toast) =>
        toast == InplaceTranslationToast.NothingSelected ? NothingSelectedVisible : FailureVisible;

    /// <summary>One run. A second call while one runs returns at once.</summary>
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref running, 1, 0) != 0)
        {
            Log.App.Info($"[InplaceTranslation] already running, ignored");
            return;
        }

        try
        {
            await RunOnceAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref running, 0);
        }
    }

    private async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        // Spec 02 §3.2 (Windows rule): Ctrl+C cannot reach an elevated window, and "Select text to translate" would be
        // false there. Stop, log, show nothing.
        // OPEN-QUESTION spec 02 §3.2: no toast for an elevated target until Roman asks for one.
        var front = platform.ForegroundProcessId();
        if (front != 0 && !platform.CanSendInputTo(front))
        {
            Log.App.Info($"[InplaceTranslation] target is elevated, skipped");
            return;
        }

        using var clipboard = await platform.AcquireClipboardAsync(cancellationToken).ConfigureAwait(false);

        // Badge first (at the mouse), then to the end of the selection once its bounds are known.
        feedback.ShowWorking(null);
        var anchor = await platform.SelectionAnchorAsync(cancellationToken).ConfigureAwait(false);
        if (anchor is not null)
        {
            feedback.ShowWorking(anchor);
        }

        var capture = await platform.CaptureSelectionAsync(cancellationToken).ConfigureAwait(false);
        if (capture.Status == InplaceCaptureStatus.TargetElevated)
        {
            feedback.Hide();
            Log.App.Info($"[InplaceTranslation] target is elevated, skipped");
            return;
        }

        var source = capture.Text?.Trim();
        if (capture.Status != InplaceCaptureStatus.Captured || string.IsNullOrEmpty(source))
        {
            // No restore: a changed clipboard here may be the user's own copy, not ours.
            Log.App.Info($"[InplaceTranslation] no selection captured status={capture.Status}");
            feedback.Hide();
            feedback.ShowToast(InplaceTranslationToast.NothingSelected, anchor, NothingSelectedVisible);
            return;
        }

        var (sourceLanguage, target) = ScriptLanguageDetector.Direction(source, pair());
        try
        {
            var translated = await translator.TranslateAsync(source, sourceLanguage, target, TranslationTimeout, cancellationToken)
                .ConfigureAwait(false);

            // Never paste into an app the user switched to while translating.
            if (platform.ForegroundProcessId() != capture.ProcessId)
            {
                throw new InplaceFocusChangedException();
            }

            var outcome = await platform.ReplaceSelectionAsync(translated, capture.ProcessId, ClipboardRestoreDelay, cancellationToken)
                .ConfigureAwait(false);
            switch (outcome)
            {
                case InplacePasteOutcome.Pasted:
                    delivered?.Invoke(translated);
                    feedback.ShowSuccess(anchor, SuccessHold);
                    Log.App.Info($"[InplaceTranslation] replaced selection chars {source.Length} {Log.Public(sourceLanguage)}->{Log.Public(target)}");
                    break;
                case InplacePasteOutcome.CopiedOnlyElevated:
                    feedback.Hide();
                    feedback.ShowPasteElevated();
                    Log.App.Info($"[InplaceTranslation] paste blocked, target is elevated");
                    break;
                case InplacePasteOutcome.ForegroundChanged:
                    throw new InplaceFocusChangedException();
                default:
                    throw new InvalidOperationException("paste failed");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The capture already restored the clipboard and ReplaceSelection restores on its own failures.
            Log.App.Error($"[InplaceTranslation] failed {Log.Public(ex.GetType().Name)}");
            feedback.ShowToast(ToastFor(ex), anchor, FailureVisible);
        }
    }
}

/// <summary>InplaceTranslationService.FlowError.focusChanged.</summary>
public sealed class InplaceFocusChangedException : Exception
{
    public InplaceFocusChangedException()
        : base("Focus changed")
    {
    }

    public InplaceFocusChangedException(string message)
        : base(message)
    {
    }

    public InplaceFocusChangedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
