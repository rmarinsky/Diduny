using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Engine;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Services;

namespace Diduny.Win.EdgePanel;

// Port of: the meeting part of AppDelegate.handleMeetingStateChange and the overlay calls of
// AppDelegate+MeetingRecording (live panel, processing, outcome, messages).
/// <summary><see cref="IMeetingFeedback"/> over the edge panel: localizes the meeting messages (spec 03 section 1.3).
/// Called on the UI thread.</summary>
internal sealed class EdgeMeetingFeedback(
    EdgePanelController panel,
    Localizer strings,
    Action<string> showToast,
    Func<MeetingController> controller,
    Func<DeliveryOutcome?> lastDelivery) : IMeetingFeedback
{
    private MeetingState previous = MeetingState.Idle;
    private Guid? recordingId;
    private DateTimeOffset? startedAt;
    private DateTimeOffset? stoppedAt;

    public void ShowState(MeetingState state, DictationMessage? error)
    {
        var before = previous;
        previous = state;
        var meeting = controller();
        switch (state)
        {
            case MeetingState.Processing:
                if (before == MeetingState.Recording)
                {
                    stoppedAt = DateTimeOffset.UtcNow;
                }
                else
                {
                    panel.SetMeetingMode(meeting.IsLive ? MeetingLiveMode.Cloud : MeetingLiveMode.RecordOnly);
                }

                panel.ShowProcessing();
                break;
            case MeetingState.Recording:
                recordingId = meeting.RecordingId;
                startedAt = meeting.RecordingStartTime;
                stoppedAt = null;
                panel.SetMeetingMode(meeting.IsLive ? MeetingLiveMode.Cloud : MeetingLiveMode.RecordOnly);
                panel.SetMeetingStatusDetail(null);
                panel.UpdateMeetingTranscript([]);
                panel.ShowRecording();
                break;
            case MeetingState.Success:
                var duration = startedAt is { } start ? (stoppedAt ?? DateTimeOffset.UtcNow) - start : TimeSpan.Zero;
                panel.ShowMeetingSuccess(duration, lastDelivery() == DeliveryOutcome.Pasted, recordingId, meeting.LastTranscription is not null);
                break;
            case MeetingState.Error:
                panel.ShowError(Text(error ?? new DictationMessage(MeetingMessageKeys.StartFailed)));
                break;
            case MeetingState.Idle:
                if (before is MeetingState.Recording or MeetingState.Processing)
                {
                    panel.SetIdle();
                }

                panel.SetMeetingMode(null);
                break;
        }
    }

    public void ShowLiveText(IReadOnlyList<TimedTranscriptSegment> segments, string provisionalText)
    {
        List<MeetingLiveLine> lines = [.. segments.Select(s => new MeetingLiveLine(s.Speaker, s.Text))];
        if (!string.IsNullOrWhiteSpace(provisionalText))
        {
            lines.Add(new MeetingLiveLine(segments.Count > 0 ? segments[^1].Speaker : null, provisionalText));
        }

        panel.UpdateMeetingTranscript(lines);
    }

    public void ShowLevel(float level) => panel.SetLevel(level);

    public void ShowConnectionStatus(RealtimeConnectionStatus status) =>
        panel.SetMeetingStatusDetail(MeetingMessages.LiveStatusDetail(status) is { } key ? strings[key] : null);

    public void ShowInfo(DictationMessage message)
    {
        MeetingNotice? notice = message.Key switch
        {
            DictationMessageKeys.StopCurrentRecordingFirst => MeetingNotice.StopCurrentRecordingFirst,
            MeetingMessageKeys.SystemAudioLost => MeetingNotice.SystemAudioInterrupted,
            MeetingMessageKeys.SystemAudioRecovered => MeetingNotice.SystemAudioReconnected,
            MeetingMessageKeys.MicrophoneLost => MeetingNotice.MicrophoneChanged,
            MeetingMessageKeys.MicrophoneRecovered => MeetingNotice.MicrophoneReconnected,
            MeetingMessageKeys.MicrophoneUnavailable => MeetingNotice.MicrophoneUnavailable,
            MeetingMessageKeys.TranscribingInBackground => MeetingNotice.TranscribingInBackground,
            MeetingMessageKeys.StoppedBySleep => MeetingNotice.WokeAfterSleep,
            _ => null,
        };
        if (notice is { } n)
        {
            panel.ShowMeetingNotice(n);
        }
        else if (message.Key == MeetingMessageKeys.ChapterAdded && message.Arguments.Count > 0 && message.Arguments[0] is int number)
        {
            panel.ShowChapterAdded(number);
        }
        else
        {
            panel.ShowInfo(Text(message), message.Duration ?? EdgePanelController.InfoHold);
        }
    }

    // OPEN-QUESTION: the Mac notice stays on the overlay; on Windows the outcome card follows at once, so the notice
    // ("No engine on this PC can make the transcript yet") is a Windows toast.
    public void ShowNotice(DictationMessage message) => showToast(Text(message));

    public void ShowSilenceCountdown(int? seconds) => panel.SetSilenceCountdown(seconds);

    // OPEN-QUESTION: Diduny's own sounds are not in the Windows assets yet (as for dictation).
    public void PlayCompletionSound() => Log.Ui.Debug($"meeting completion sound (no asset yet)");

    // ---- P6 S1: the engine switch (spec 11 sections 2.2-2.4, 3.3) ----

    public void ShowSegment(MeetingSegment segment, string engineId, bool switchable) => panel.SetMeetingSegment(segment, engineId);

    public void ShowAvailableSegments(IReadOnlySet<MeetingSegment> segments) => panel.SetMeetingAvailableSegments(segments);

    public void ShowMeetingLine(MeetingPanelLine? line)
    {
        if (line is null)
        {
            panel.SetMeetingLine(null, null, MeetingLineAction.None);
            return;
        }

        var text = line.Current is { } current ? strings.Format(line.Key, Name(current)) : strings[line.Key];
        var link = line.Action switch
        {
            MeetingLineAction.TryAgain => strings[MeetingEngineKeys.LinkTryAgain],
            MeetingLineAction.UseLocal => strings[MeetingEngineKeys.LinkUseLocal],
            MeetingLineAction.UseCloud => strings[MeetingEngineKeys.LinkUseCloud],
            _ => null,
        };
        panel.SetMeetingLine(text, link, line.Action);
    }

    public void ShowMarkers(IReadOnlyList<MeetingPanelMarker> markers) =>
        panel.SetMeetingMarkers([.. markers.Select(m => new MeetingPanelNote(
            m.AfterTurnCount,
            strings.Format(m.Key, m.Time, m.PairLabel ?? (m.Name is { } name ? Name(name) : string.Empty)),
            m.GapKey is { } gap ? m.GapLength is { } length ? strings.Format(gap, length) : strings[gap] : null))]);

    public void ShowStopLine(MeetingStopLine? line) =>
        panel.SetMeetingStopLine(line is null ? null : strings.Format(line.Key, [.. line.Names.Select(n => (object)Name(n))]));

    /// <summary>A segment's localized name, or an engine's (engine names are not localized, spec 10 section 10.2).</summary>
    private string Name(MeetingName name) => name.Segment is { } segment
        ? strings[MeetingEngineKeys.Segment(segment)]
        : strings[name.Engine switch
        {
            MeetingEngineIds.ElevenLabs => "Live_EngineElevenLabs",
            MeetingEngineIds.Whisper => "Live_EngineWhisper",
            MeetingEngineIds.Parakeet => "Live_EngineParakeet",
            _ => "Panel_EngineDidunyCloud",
        }];

    private string Text(DictationMessage message) => message.Arguments.Count == 0
        ? strings[message.Key]
        : strings.Format(message.Key, [.. message.Arguments.Select(a => a is DictationMessage inner ? Text(inner) : a)]);
}

/// <summary>A resolved switch marker for the meeting box: the marker line and its gap note after
/// <see cref="AfterTurnCount"/> turns (P6 S1, spec 11 section 2.3).</summary>
public sealed record MeetingPanelNote(int AfterTurnCount, string Marker, string? Gap);
