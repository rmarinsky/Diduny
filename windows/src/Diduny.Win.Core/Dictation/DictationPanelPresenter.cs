using Diduny.Win.Core.PasteMark;
using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Dictation;

/// <summary>
/// The edge panel surface of a dictation (spec 04 sections 5.3-5.6). The app's adapter localizes the messages
/// (resource key + arguments) and calls the panel. Called on the UI thread.
/// </summary>
public interface IDictationPanel
{
    /// <summary>Processing: "Starting" before the recorder runs, the progress row after Stop (the panel tells them apart).</summary>
    void ShowProcessing();

    void ShowRecording();

    void ShowLiveText(string finalText, string provisionalText);

    void SetLevel(float level);

    void SetReconnecting(bool reconnecting);

    /// <summary>The outcome card. <paramref name="pasted"/> false = "Copied" (stays until closed).</summary>
    void ShowSuccess(string text, bool pasted);

    void ShowError(DictationMessage message);

    /// <summary>Home with the sign-in notice (a start while signed out).</summary>
    void ShowSignInNotice();

    void ShowInfo(DictationMessage message);

    /// <summary>The Windows toast (the "Press Ctrl+V" elevated-paste message, spec 01 section 3.4).</summary>
    void ShowToast(DictationMessage message);

    /// <summary>The fallback device name on the warning line; null hides it. Never log the name.</summary>
    void SetMicFallbackWarning(string? deviceName);

    /// <summary>The mode of the live panel and the outcome card: null = dictation, else a voice translation into that
    /// language code (title "Translating", the Output value, the caption, the Stop keycap, spec 04 section 5.4.1).</summary>
    void SetTranslationTarget(string? languageCode);

    /// <summary>Back to the idle tab.</summary>
    void SetIdle();

    void PlayCompletionSound();

    /// <summary>PasteMark with no caret (spec 10 section 14.3): the panel header alone, its logo's rim arc while
    /// saving (<paramref name="done"/> false), then the ring, one pulse, and the panel goes 0.68 s later. The line is the
    /// outcome title for <paramref name="pasted"/>.</summary>
    void ShowHeaderLanding(bool done, bool pasted)
    {
    }
}

/// <summary>Remembers the last <see cref="DeliveryOutcome"/>, so the outcome card can say "Pasted" or "Copied".</summary>
public sealed class TrackingDelivery(IDictationDelivery inner) : IDictationDelivery
{
    public DeliveryOutcome? LastOutcome { get; private set; }

    public int? ForegroundProcessId() => inner.ForegroundProcessId();

    public async Task<DeliveryOutcome> CopyAndPasteAsync(string text, bool paste, int? targetProcessId, CancellationToken cancellationToken)
    {
        LastOutcome = null;
        var outcome = await inner.CopyAndPasteAsync(text, paste, targetProcessId, cancellationToken);
        LastOutcome = outcome;
        return outcome;
    }

    public Task SendSubmitKeyAsync(int? targetProcessId, CancellationToken cancellationToken) =>
        inner.SendSubmitKeyAsync(targetProcessId, cancellationToken);
}

// Port of: the voice part of AppDelegate.handleRecordingStateChange and the DictationOverlayController calls of
// AppDelegate+Recording (show live, show processing, success → outcome, error → message, info, warning line).
/// <summary>
/// <see cref="IDictationFeedback"/> over the edge panel. Success and error hold their own time on the panel (the
/// controller's 1.5 s / 2.0 s reset to idle does not close the panel again, so a "Copied" card stays); only an idle
/// that follows recording or processing (cancel, no speech, a cancelled start) folds the panel.
/// </summary>
/// <param name="translationTarget">A voice translation's presenter: the controller's target. Null for dictation.</param>
public sealed class DictationPanelPresenter(IDictationPanel panel, Func<DeliveryOutcome?> lastDelivery, Func<string?>? translationTarget = null) : IDictationFeedback
{
    private DictationState previous = DictationState.Idle;

    /// <summary>The logo at the caret after Stop (spec 10 section 14). Null keeps the spec 04 outcome card.</summary>
    public IPasteMark? PasteMark { get; init; }

    /// <summary><c>autoPaste</c>, read at Stop and at the outcome.</summary>
    public Func<bool> AutoPaste { get; init; } = () => true;

    public void ShowState(DictationState state, DictationMessage? error, string? resultText)
    {
        var before = previous;
        previous = state;
        if (state is DictationState.Processing or DictationState.Recording or DictationState.Success)
        {
            // Dictation and voice translation share the panel: the mode that runs sets it.
            panel.SetTranslationTarget(translationTarget?.Invoke());
        }
        switch (state)
        {
            case DictationState.Processing:
                panel.ShowProcessing();
                BeginPasteMark(before);
                break;
            case DictationState.Recording:
                PasteMark?.Clear();
                panel.ShowRecording();
                break;
            case DictationState.Success when PasteMark is not null:
                ShowDictationSuccess(PasteMark, resultText ?? string.Empty);
                break;
            case DictationState.Success:
                panel.ShowSuccess(resultText ?? string.Empty, pasted: lastDelivery() == DeliveryOutcome.Pasted);
                break;
            case DictationState.Error when error?.Key == DictationMessageKeys.SignInRequired:
                panel.ShowSignInNotice();
                break;
            case DictationState.Error:
                PasteMark?.ClearIfWaiting();
                panel.ShowError(error ?? new DictationMessage(DictationMessageKeys.TranscriptionFailed));
                break;
            case DictationState.Idle when before is DictationState.Recording or DictationState.Processing:
                PasteMark?.ClearIfWaiting();
                panel.SetIdle();
                break;
            default:
                break;
        }
    }

    // Port of: DictationOverlayController.startFinalizing (the PasteMark part) and begin/startRecording's clear.
    private void BeginPasteMark(DictationState before)
    {
        if (PasteMark is not { } mark)
        {
            return;
        }

        if (before != DictationState.Recording)
        {
            // A start: a mark from the last dictation goes.
            mark.Clear();
            return;
        }

        if (AutoPaste())
        {
            // No caret: the full landing plays in the header.
            mark.BeginWaiting(() =>
            {
                if (previous == DictationState.Processing)
                {
                    panel.ShowHeaderLanding(done: false, pasted: false);
                }
            });
        }
    }

    // Port of: DictationOverlayController.showDictationSuccess and finishDictation (floating panel; no notch).
    private void ShowDictationSuccess(IPasteMark mark, string text)
    {
        var autoPaste = AutoPaste();
        if (lastDelivery() == DeliveryOutcome.Pasted)
        {
            mark.Land(caretKnown =>
            {
                if (previous == DictationState.Success)
                {
                    Finish(PasteMarkPlan.DictationEndFor(autoPaste, pasted: true, caretKnown), text, pasted: true);
                }
            });
            return;
        }

        mark.Clear();
        Finish(PasteMarkPlan.DictationEndFor(autoPaste, pasted: false, caretKnown: false), text, pasted: false);
    }

    private void Finish(PasteMarkPlan.DictationEnd end, string text, bool pasted)
    {
        switch (end)
        {
            case PasteMarkPlan.DictationEnd.CloseNow:
                panel.SetIdle();
                break;
            case PasteMarkPlan.DictationEnd.HeaderLogo:
                panel.ShowHeaderLanding(done: true, pasted);
                break;
            default:
                panel.ShowSuccess(text, pasted);
                break;
        }
    }

    public void ShowLiveText(string finalText, string provisionalText) => panel.ShowLiveText(finalText, provisionalText);

    public void ShowLevel(float level) => panel.SetLevel(level);

    public void ShowConnectionStatus(RealtimeConnectionStatus status) =>
        panel.SetReconnecting(status is RealtimeConnectionStatus.ReconnectingStatus);

    public void ShowInfo(DictationMessage message)
    {
        if (message.Key == DictationMessageKeys.PasteElevated)
        {
            panel.ShowToast(message);
        }
        else
        {
            panel.ShowInfo(message);
        }
    }

    public void ShowWarning(DictationMessage? message) =>
        panel.SetMicFallbackWarning(message is { Key: DictationMessageKeys.MicrophoneFallback } fallback
            ? (fallback.Arguments.Count > 0 ? fallback.Arguments[0].ToString() : null) ?? string.Empty
            : null);

    public void PlayCompletionSound() => panel.PlayCompletionSound();

    /// <summary>P5 S2: the panel's "Stopping in" line (<c>EdgePanelController.SetSilenceCountdown</c>).</summary>
    public Action<int?>? SilenceCountdown { get; init; }

    public void ShowSilenceCountdown(int? secondsLeft) => SilenceCountdown?.Invoke(secondsLeft);
}
