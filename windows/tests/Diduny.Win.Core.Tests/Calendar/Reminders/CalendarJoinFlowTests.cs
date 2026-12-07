using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Calendar.Reminders;
using static Diduny.Win.Core.Tests.Calendar.Reminders.ReminderMeetings;

namespace Diduny.Win.Core.Tests.Calendar.Reminders;

/// <summary>The six join decisions through the flow (spec 12 section 4.5): what opens, records, links and shows.</summary>
public sealed class CalendarJoinFlowTests
{
    private const string Teams = "https://teams.microsoft.com/l/meetup-join/19%3ameeting_x%40thread.v2/0";

    private static readonly CalendarMeeting Online = Make("m", Epoch1800, Epoch1800.AddMinutes(30), Teams);
    private static readonly CalendarMeeting InPerson = Make("p", Epoch1800, Epoch1800.AddMinutes(30));

    [Fact]
    public void Join_only_opens_the_link_and_records_nothing()
    {
        var ports = new FakePorts();
        Assert.Equal(CalendarJoinDecisionKind.JoinOnly, CalendarJoinFlow.Join(Online, record: false, null, ports)!.Value.Kind);
        Assert.Equal([Teams], ports.Opened);
        Assert.Empty(ports.Started);
        Assert.Empty(ports.Messages);
    }

    [Fact]
    public void Start_recording_starts_the_meeting_with_the_override_and_opens_recordings_only_without_a_link()
    {
        var ports = new FakePorts();
        Assert.Equal(CalendarJoinDecisionKind.StartRecording, CalendarJoinFlow.Join(Online, record: true, true, ports)!.Value.Kind);
        Assert.Equal([(Online, (bool?)true)], ports.Started);
        Assert.Equal(0, ports.RecordingsOpened);

        var inPerson = new FakePorts();
        CalendarJoinFlow.Join(InPerson, record: true, null, inPerson);
        Assert.Empty(inPerson.Opened);
        Assert.Equal(1, inPerson.RecordingsOpened);
        Assert.Null(CalendarJoinFlow.Join(InPerson, record: false, null, new FakePorts()));
    }

    [Fact]
    public void Open_failed_never_records()
    {
        var ports = new FakePorts { OpenResult = false };
        Assert.Equal(CalendarJoinDecisionKind.OpenFailed, CalendarJoinFlow.Join(Online, record: true, null, ports)!.Value.Kind);
        Assert.Empty(ports.Started);
        Assert.Equal([CalendarJoinFlow.OpenFailedKey], ports.Messages);
    }

    [Fact]
    public void Busy_reports_and_does_not_start()
    {
        var ports = new FakePorts { Busy = true };
        Assert.Equal(CalendarJoinDecisionKind.RecordingUnavailable, CalendarJoinFlow.Join(Online, record: true, null, ports)!.Value.Kind);
        Assert.Empty(ports.Started);
        Assert.Equal([CalendarJoinFlow.BusyKey], ports.Messages);
    }

    [Fact]
    public void Sign_in_required_shows_a_message_with_a_link_and_account_without_one()
    {
        var ports = new FakePorts { IsSignedIn = false };
        CalendarJoinFlow.Join(Online, record: true, null, ports);
        Assert.Equal([CalendarJoinFlow.SignInKey], ports.Messages);
        Assert.Equal(0, ports.AccountOpened);

        var inPerson = new FakePorts { IsSignedIn = false };
        Assert.Equal(CalendarJoinDecisionKind.SignInRequired, CalendarJoinFlow.Join(InPerson, record: true, null, inPerson)!.Value.Kind);
        Assert.Equal(1, inPerson.AccountOpened);
        Assert.Empty(inPerson.Messages);
    }

    [Fact]
    public void Link_existing_links_the_running_meeting_or_reports_that_the_old_link_was_kept()
    {
        var id = Guid.NewGuid();
        var ports = new FakePorts { MeetingRecording = true, CurrentMeetingRecordingId = id };
        Assert.Equal(CalendarJoinDecisionKind.LinkExisting, CalendarJoinFlow.Join(Online, record: true, null, ports)!.Value.Kind);
        Assert.Equal([(id, Online)], ports.Linked);
        Assert.Empty(ports.Started);

        var failing = new FakePorts { MeetingRecording = true, CurrentMeetingRecordingId = id, LinkResult = false };
        CalendarJoinFlow.Join(Online, record: true, null, failing);
        Assert.Equal([CalendarJoinFlow.LinkFailedKey], failing.Messages);
    }

    [Fact]
    public void A_link_that_is_not_a_join_link_opens_nothing()
    {
        var ports = new FakePorts();
        Assert.Null(CalendarJoinFlow.Join(Online with { MeetingUrl = "https://example.com/meet" }, record: true, null, ports));
        Assert.Empty(ports.Opened);
    }

    private sealed class FakePorts : ICalendarJoinPorts
    {
        public bool OpenResult { get; init; } = true;

        public bool LinkResult { get; init; } = true;

        public List<string> Opened { get; } = [];

        public List<(CalendarMeeting, bool?)> Started { get; } = [];

        public List<(Guid, CalendarMeeting)> Linked { get; } = [];

        public List<string> Messages { get; } = [];

        public int AccountOpened { get; private set; }

        public int RecordingsOpened { get; private set; }

        public bool MeetingRecording { get; init; }

        public bool Busy { get; init; }

        public bool IsSignedIn { get; init; } = true;

        public Guid? CurrentMeetingRecordingId { get; init; }

        public bool OpenMeetingLink(string url)
        {
            Opened.Add(url);
            return OpenResult;
        }

        public bool LinkCalendarMeeting(Guid recordingId, CalendarMeeting meeting)
        {
            Linked.Add((recordingId, meeting));
            return LinkResult;
        }

        public void StartMeeting(CalendarMeeting meeting, bool? localOverride) => Started.Add((meeting, localOverride));

        public void ShowMessage(string key) => Messages.Add(key);

        public void OpenAccount() => AccountOpened++;

        public void OpenRecordings() => RecordingsOpened++;
    }
}
