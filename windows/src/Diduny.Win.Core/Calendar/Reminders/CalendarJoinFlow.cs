using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Calendar.Reminders;

/// <summary>What the join flow needs from the app (spec 12 section 4.5).</summary>
public interface ICalendarJoinPorts
{
    /// <summary>Opens a validated meeting link: the Zoom or Teams app, the chosen browser or the default browser (4.4).</summary>
    bool OpenMeetingLink(string url);

    /// <summary>A meeting records now.</summary>
    bool MeetingRecording { get; }

    /// <summary>Dictation, voice translation or another meeting task records or processes.</summary>
    bool Busy { get; }

    bool IsSignedIn { get; }

    Guid? CurrentMeetingRecordingId { get; }

    /// <summary>Writes <c>calendarMeeting</c> on a recording (storage <c>LinkCalendarMeeting</c>). False when it failed.</summary>
    bool LinkCalendarMeeting(Guid recordingId, CalendarMeeting meeting);

    /// <summary>Starts the meeting with the calendar route and the link at start (<c>MeetingController</c>).</summary>
    void StartMeeting(CalendarMeeting meeting, bool? localOverride);

    /// <summary>A toast with a resource text.</summary>
    void ShowMessage(string key);

    void OpenAccount();

    void OpenRecordings();
}

// Port of: AppDelegate.joinCalendarMeeting (Diduny/App/AppDelegate+Calendar.swift)
public static class CalendarJoinFlow
{
    public const string SignInKey = "Reminder_JoinSignIn";
    public const string OpenFailedKey = "Reminder_JoinOpenFailed";
    public const string BusyKey = "Reminder_JoinBusy";
    public const string LinkFailedKey = "Reminder_JoinLinkFailed";

    /// <summary>Opens the link (when there is one), then records, links the running meeting or reports why not.</summary>
    /// <returns>The decision, or null when the link is not a join link, or there is none and it does not record.</returns>
    public static CalendarJoinDecision? Join(CalendarMeeting meeting, bool record, bool? local, ICalendarJoinPorts ports)
    {
        ArgumentNullException.ThrowIfNull(meeting);
        ArgumentNullException.ThrowIfNull(ports);
        bool opened;
        if (meeting.MeetingUrl is { } url)
        {
            if (!CalendarMeetingRules.IsJoinUrl(url))
            {
                return null;
            }

            opened = ports.OpenMeetingLink(url);
        }
        else
        {
            if (!record)
            {
                return null;
            }

            opened = true;
        }

        var decision = CalendarJoinDecision.Resolve(record, opened, ports.MeetingRecording, ports.Busy, ports.IsSignedIn, meeting.MeetingUrl is not null);
        Log.App.Info($"calendar join decision={decision.Kind} record={record} link={meeting.MeetingUrl is not null}");
        switch (decision.Kind)
        {
            case CalendarJoinDecisionKind.SignInRequired:
                if (decision.Show)
                {
                    ports.OpenAccount();
                }
                else
                {
                    ports.ShowMessage(SignInKey);
                }

                break;
            case CalendarJoinDecisionKind.OpenFailed:
                ports.ShowMessage(OpenFailedKey);
                break;
            case CalendarJoinDecisionKind.RecordingUnavailable:
                ports.ShowMessage(BusyKey);
                break;
            case CalendarJoinDecisionKind.LinkExisting:
                if (ports.CurrentMeetingRecordingId is { } id && ports.LinkCalendarMeeting(id, meeting))
                {
                    if (decision.Show)
                    {
                        ports.OpenRecordings();
                    }
                }
                else
                {
                    ports.ShowMessage(LinkFailedKey);
                }

                break;
            case CalendarJoinDecisionKind.StartRecording:
                ports.StartMeeting(meeting, local);
                if (decision.Show)
                {
                    ports.OpenRecordings();
                }

                break;
        }

        return decision;
    }
}

// Port of: AppDelegate.offerStopIfLinkedMeetingEnded and offerStopAfterCallEnded (Diduny/App/AppDelegate+Calendar.swift)
/// <summary>The meeting-ended prompt: 60 s after the linked meeting's end, once per recording (spec 12 section 4.5).</summary>
public sealed class MeetingEndedPrompt
{
    private readonly HashSet<Guid> offered = [];

    /// <summary>
    /// The linked meeting to name in the prompt, or null. A meeting moved in the calendar after linking ends when the
    /// calendar now says (<paramref name="latest"/>).
    /// </summary>
    public CalendarMeeting? Due(bool recording, Guid? recordingId, CalendarMeeting? stored, IEnumerable<CalendarMeeting> latest, bool callActive, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(latest);
        if (!recording)
        {
            return null;
        }

        var linked = stored is null ? null : latest.FirstOrDefault(m => m.Id == stored.Id) ?? stored;
        if (!CalendarMeetingRules.StopPromptDue(linked, recordingId, offered, now, callActive) || recordingId is not { } id)
        {
            return null;
        }

        offered.Add(id);
        return linked;
    }

    /// <summary>The call ended prompt was offered: the calendar end prompt is not needed for this recording.</summary>
    public void MarkOffered(Guid recordingId) => offered.Add(recordingId);
}
