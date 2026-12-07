using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Logging;
using Diduny.Win.Services;

namespace Diduny.Win.EdgePanel;

/// <summary><see cref="IDictationPanel"/> over <see cref="EdgePanelController"/>: localizes the dictation messages.</summary>
internal sealed class EdgeDictationPanel(EdgePanelController panel, Localizer strings, Action<string> showToast) : IDictationPanel
{
    public void ShowProcessing() => panel.ShowProcessing();

    public void ShowRecording() => panel.ShowRecording();

    public void ShowLiveText(string finalText, string provisionalText) => panel.UpdateLiveText(finalText, provisionalText);

    public void SetLevel(float level) => panel.SetLevel(level);

    public void SetReconnecting(bool reconnecting) => panel.SetReconnecting(reconnecting);

    public void ShowSuccess(string text, bool pasted) => panel.ShowSuccess(text, pasted);

    public void ShowError(DictationMessage message) => panel.ShowError(Text(message));

    public void ShowSignInNotice() => panel.ShowSignInNotice();

    public void ShowInfo(DictationMessage message) => panel.ShowInfo(Text(message), message.Duration ?? EdgePanelController.InfoHold);

    public void ShowToast(DictationMessage message) => showToast(Text(message));

    public void SetMicFallbackWarning(string? deviceName) => panel.SetMicFallbackWarning(deviceName);

    public void SetTranslationTarget(string? languageCode) => panel.SetTranslationTarget(languageCode);

    public void SetIdle() => panel.SetIdle();

    public void ShowHeaderLanding(bool done, bool pasted) => panel.ShowHeaderLanding(done, pasted);

    // OPEN-QUESTION: Diduny's own sounds (DECISIONS 11) are not in the Windows assets yet; the completion and Esc
    // tick sounds are silent until they are added.
    public void PlayCompletionSound() => Log.Ui.Debug($"completion sound (no asset yet)");

    public string Text(DictationMessage message) => message.Arguments.Count == 0
        ? strings[message.Key]
        : strings.Format(message.Key, [.. message.Arguments]);
}
