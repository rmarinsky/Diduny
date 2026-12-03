using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Dictation;

/// <summary>The keyboard gestures that drive a dictation (the dictation part of the hook's gesture list).</summary>
public enum DictationGesture
{
    /// <summary>The hold delay passed with the dictation key still down (Mac PushToTalkService.onKeyDown).</summary>
    HoldStart,

    /// <summary>The dictation key went up after a started hold (Mac onKeyUp).</summary>
    HoldStop,

    /// <summary>Another key after a started hold (slow AltGr typing, DECISIONS v4): cancel, discard, paste nothing.</summary>
    HoldAbort,

    /// <summary>The dictation key tapped twice (hands-free).</summary>
    Toggle,

    /// <summary>An Esc press before the last one.</summary>
    EscapeProgress,

    /// <summary>The last Esc press.</summary>
    Escape,

    /// <summary>Ctrl+Enter while recording.</summary>
    ForceSubmit,
}

// Port of: the push-to-talk, Esc and force-submit callbacks of AppDelegate+Hotkeys.setupPushToTalk and
// AppDelegate+Recording.setupEscapeCancelHandler (Diduny/App/AppDelegate+Hotkeys.swift, AppDelegate+Recording.swift).
/// <summary>Routes a dictation gesture to <see cref="DictationController"/>. Call on the controller's thread.</summary>
public sealed class DictationGestureRouter(DictationController controller, Func<string> escapeKeyName)
{
    /// <param name="pressCount">EscapeProgress: the presses so far.</param>
    /// <param name="requiredPressCount">EscapeProgress: the presses that cancel.</param>
    /// <param name="keepAudio">Escape: "Keep the audio when cancelled" (picks the message).</param>
    public Task HandleAsync(DictationGesture gesture, int pressCount = 0, int requiredPressCount = 0, bool keepAudio = false)
    {
        switch (gesture)
        {
            case DictationGesture.HoldStart:
                return controller.StartIfIdleAsync();
            case DictationGesture.HoldStop:
                return controller.StopIfRecordingAsync();
            case DictationGesture.HoldAbort:
                // Only a hold that is starting or recording; a dictation that already processes keeps going.
                if (controller.State == DictationState.Recording
                    || (controller.State == DictationState.Processing && controller.RecordingStartTime is null))
                {
                    Log.App.Info($"Dictation hold aborted by another key: cancel without audio");
                    return controller.CancelAsync(forceDiscardAudio: true);
                }

                return Task.CompletedTask;
            case DictationGesture.Toggle:
                return controller.ToggleAsync();
            case DictationGesture.EscapeProgress:
                controller.ShowEscapeProgress(pressCount, requiredPressCount, escapeKeyName());
                return Task.CompletedTask;
            case DictationGesture.Escape:
                return controller.State == DictationState.Recording
                    ? controller.CancelFromEscapeAsync(keepAudio)
                    : Task.CompletedTask;
            case DictationGesture.ForceSubmit:
                return controller.ForceSubmitAsync();
            default:
                return Task.CompletedTask;
        }
    }
}
