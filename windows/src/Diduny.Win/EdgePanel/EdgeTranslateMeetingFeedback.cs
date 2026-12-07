using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Translation;
using Diduny.Win.Core.Realtime;

namespace Diduny.Win.EdgePanel;

// Port of: the Translate meeting calls of AppDelegate+MeetingTranslationRecording into the overlay
// (showTranslateMeeting, the turns of TranslateMeetingTranscript). Spec 11 section 4.3.
/// <summary>P6 S2: <see cref="IMeetingFeedback"/> for the Translate meeting around the plain meeting feedback. The
/// plain meeting calls pass through; the Translate meeting session and turns go to the panel. Called on the UI thread.</summary>
internal sealed class EdgeTranslateMeetingFeedback(
    IMeetingFeedback inner,
    EdgePanelController panel,
    Func<IReadOnlyList<TranslationLanguagePair>> offeredPairs,
    Func<bool> showOriginal) : IMeetingFeedback
{
    private TranslateMeetingSession? session;

    public void ShowState(MeetingState state, DictationMessage? error)
    {
        inner.ShowState(state, error);
        if (state == MeetingState.Idle && session is not null)
        {
            session = null;
            panel.SetTranslateMeeting(null, [], showOriginal: false);
        }
    }

    public void ShowLiveText(IReadOnlyList<TimedTranscriptSegment> segments, string provisionalText) => inner.ShowLiveText(segments, provisionalText);

    public void ShowLevel(float level) => inner.ShowLevel(level);

    public void ShowConnectionStatus(RealtimeConnectionStatus status) => inner.ShowConnectionStatus(status);

    public void ShowInfo(DictationMessage message) => inner.ShowInfo(message);

    public void ShowNotice(DictationMessage message) => inner.ShowNotice(message);

    public void ShowSilenceCountdown(int? seconds) => inner.ShowSilenceCountdown(seconds);

    public void PlayCompletionSound() => inner.PlayCompletionSound();

    public void ShowTranslateMeeting(TranslateMeetingSession? session)
    {
        this.session = session;
        panel.SetTranslateMeeting(session, session is null ? [] : offeredPairs(), showOriginal());
    }

    public void ShowTranslateMeetingTurns(IReadOnlyList<TranslateMeetingTurn> turns) => panel.UpdateTranslateMeetingTurns(turns);
}
