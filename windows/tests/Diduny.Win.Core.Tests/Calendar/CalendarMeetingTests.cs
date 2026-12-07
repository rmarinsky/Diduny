using System.Text;
using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Library;
using static Diduny.Win.Core.Tests.Calendar.CalendarTestSupport;

namespace Diduny.Win.Core.Tests.Calendar;

// Port of: CalendarMeetingTests (DidunyTests/CalendarMeetingTests.swift). 28 of 29 tests.
// Dropped: testRecordCurrentMeetingReportsStartOnlyWhenTheRecordingStarted - the macOS Shortcuts intent
//   (RecordCurrentMeetingIntent, AppIntents); Windows has no Shortcuts actions.
// Changed: the stored-meeting JSON uses the recordings_metadata ISO dates (LibraryJson), not Swift's reference-date
//   numbers; time zones are TimeZoneInfo instead of Calendar.
public sealed class CalendarMeetingTests
{
    private static readonly DateTimeOffset T = Epoch(1_800_000_000);

    [Fact]
    public void ReminderUsesOccurrenceAndStartTimeAndRejectsStaleOrCancelledEvents()
    {
        var now = T;
        var meeting = Meeting("account/event/occurrence", now.AddSeconds(300), now.AddSeconds(1800), "https://meet.google.com/abc-defg-hij");
        var reminders = new CalendarReminderLedger();
        Assert.Equal([meeting.Id], reminders.Due([meeting], Work, now, now, 15).Select(m => m.Id));
        Assert.Empty(reminders.Due([meeting], Work, now, now, 15));
        var moved = meeting with { Start = now.AddSeconds(600) };
        Assert.Single(reminders.Due([moved], Work, now, now, 15));
        moved = moved with { Start = now.AddSeconds(700), Cancelled = true };
        Assert.Empty(reminders.Due([moved], Work, now, now, 15));
        var freshLedger = new CalendarReminderLedger();
        Assert.Empty(freshLedger.Due([meeting], Work, now, now.AddSeconds(-301), 15));
        Assert.Empty(freshLedger.Due([meeting], None, now, now, 15));
    }

    [Fact]
    public void JoinLinksRejectCredentialsLookalikeHostsAndNonWebSchemes()
    {
        Assert.Equal("https://meet.google.com/abc-defg-hij", CalendarMeetingRules.JoinUrl("Join https://meet.google.com/abc-defg-hij"));
        Assert.NotNull(CalendarMeetingRules.JoinUrl("https://teams.microsoft.com/l/meetup-join/meeting?context=test"));
        foreach (var text in new[]
        {
            "https://meet.google.com.evil.test/abc", "https://user:password@meet.google.com/abc", "javascript:alert(1)",
            "https://localhost/meeting", "http://zoom.us/j/123", "https://zoom.us/", "https://zoom.us/privacy",
            "https://teams.microsoft.com/meetingOptions/?token=test", "https://meet.google.com/",
        })
        {
            Assert.Null(CalendarMeetingRules.JoinUrl(text));
        }
    }

    [Fact]
    public void TeamsLinkStopsBeforeAdjacentOutlookSafeLinksWithoutChangingJoinParameters()
    {
        const string teams = "https://teams.microsoft.com/meet/123456789?p=ExamplePasscode";
        const string safe = "https://eur02.safelinks.protection.outlook.com/?url=https%3A%2F%2Fteams.microsoft.com%2Fmeet%2F123456789%3Fp%3DExamplePasscode&data=synthetic";
        foreach (var text in new[] { $"Join {teams}<{safe}>", $"{teams}%3C{safe}%3E", $"{teams}&lt;{safe}&gt;" })
        {
            Assert.Equal(teams, CalendarMeetingRules.JoinUrl(text));
        }

        const string legacy = "https://teams.microsoft.com/l/meetup-join/19%3ameeting_example%40thread.v2/0?context=%7B%22Tid%22%3A%22example%22%7D&anon=true";
        Assert.Equal(legacy, CalendarMeetingRules.JoinUrl(legacy));
        const string encodedContext = "https://teams.microsoft.com/meet/123?context=%3Chttps://example.com%3E";
        Assert.Equal(encodedContext, CalendarMeetingRules.JoinUrl(encodedContext));
        Assert.Null(CalendarMeetingRules.JoinUrl("https://eur02.safelinks.protection.outlook.com/?url=%3Chttps://teams.microsoft.com/meet/123%3E"));
        Assert.Null(CalendarMeetingRules.JoinUrl(safe));
        Assert.Null(CalendarMeetingRules.JoinUrl($"https://teams.microsoft.com.evil.test/meet/123<{safe}>"));
    }

    [Fact]
    public void PendingRemindersMergeStaggeredOccurrencesAndPruneRemovedEvents()
    {
        var now = DateTimeOffset.UtcNow;
        var a = Meeting("a", now, now.AddSeconds(600));
        var b = Meeting("b", now.AddSeconds(15), now.AddSeconds(900));
        Assert.Equal([a, b], CalendarMeetingRules.PendingReminders([a], [b], [a, b]));
        Assert.Equal([b], CalendarMeetingRules.PendingReminders([a], [b], [b]));
    }

    [Fact]
    public void DeliveredReminderSurvivesRestartAndIgnoresAllDayDeclinedAndEnded()
    {
        var now = T;
        var meeting = Meeting("event", now, now.AddSeconds(1800));
        var ledger = new CalendarReminderLedger();
        Assert.Single(ledger.Due([meeting], Work, now, now, 0));
        var restored = CalendarReminderLedger.FromJson(ledger.ToJson());
        Assert.Empty(restored.Due([meeting], Work, now, now, 0));
        var fresh = new CalendarReminderLedger();
        Assert.Empty(fresh.Due([meeting with { AllDay = true }], Work, now, now, 0));
        Assert.Empty(fresh.Due([meeting with { Declined = true }], Work, now, now, 0));
        Assert.Empty(fresh.Due([meeting with { End = now }], Work, now, now, 0));
    }

    [Fact]
    public void CalendarJoinKeepsMeetingInFrontAndOnlyShowsAccountForInPersonRecording()
    {
        Assert.Equal(new CalendarJoinDecision(CalendarJoinDecisionKind.SignInRequired, false), CalendarJoinDecision.Resolve(true, true, false, false, isSignedIn: false));
        Assert.Equal(new CalendarJoinDecision(CalendarJoinDecisionKind.SignInRequired, true), CalendarJoinDecision.Resolve(true, true, false, false, isSignedIn: false, hasMeetingUrl: false));
        Assert.Equal(new CalendarJoinDecision(CalendarJoinDecisionKind.JoinOnly), CalendarJoinDecision.Resolve(false, true, false, false, isSignedIn: false));
    }

    [Fact]
    public void InPersonCalendarRecordingStillOpensTheLibrary()
    {
        Assert.Equal(new CalendarJoinDecision(CalendarJoinDecisionKind.StartRecording, true), CalendarJoinDecision.Resolve(true, true, false, false, hasMeetingUrl: false));
        Assert.Equal(new CalendarJoinDecision(CalendarJoinDecisionKind.LinkExisting, true), CalendarJoinDecision.Resolve(true, true, true, false, hasMeetingUrl: false));
    }

    [Fact]
    public void JoinDoesNotToggleAnActiveRecordingAndNeverRecordsIfOpeningFails()
    {
        Assert.Equal(new CalendarJoinDecision(CalendarJoinDecisionKind.JoinOnly), CalendarJoinDecision.Resolve(false, true, false, false));
        Assert.Equal(new CalendarJoinDecision(CalendarJoinDecisionKind.LinkExisting, false), CalendarJoinDecision.Resolve(true, true, true, false));
        Assert.Equal(new CalendarJoinDecision(CalendarJoinDecisionKind.RecordingUnavailable), CalendarJoinDecision.Resolve(true, true, false, true));
        Assert.Equal(new CalendarJoinDecision(CalendarJoinDecisionKind.OpenFailed), CalendarJoinDecision.Resolve(true, false, false, false));
        Assert.Equal(new CalendarJoinDecision(CalendarJoinDecisionKind.StartRecording, false), CalendarJoinDecision.Resolve(true, true, false, false));
    }

    [Fact]
    public void AgendaShowsAllOfTodayIncludingEndedMeetingsThenTomorrowWithoutDuplicates()
    {
        DateTimeOffset At(int day, int hour, int minute) => CalendarTestSupport.At(Kyiv, 2026, 10, day, hour, minute);
        var now = At(23, 12, 53);
        var ended = Meeting("tennis", At(23, 9, 0), At(23, 10, 0));
        var next = Meeting("ba", At(23, 16, 0), At(23, 16, 30));
        var overnight = Meeting("release", At(23, 23, 30), At(24, 0, 30));
        var tomorrow = Meeting("standup", At(24, 10, 0), At(24, 10, 15));
        var declined = Meeting("declined", At(23, 14, 0), At(23, 15, 0)) with { Declined = true };
        var allDay = Meeting("holiday", At(23, 0, 0), At(24, 0, 0)) with { AllDay = true };
        var later = Meeting("later", At(25, 10, 0), At(25, 11, 0));

        var agenda = CalendarMeetingRules.Agenda([tomorrow, later, next, overnight, declined, allDay, ended], now, Kyiv);
        Assert.Equal([At(23, 0, 0), At(24, 0, 0)], agenda.Select(d => d.Day));
        Assert.Equal(["tennis", "ba", "release"], agenda[0].Meetings.Select(m => m.Id));
        Assert.Equal(["standup"], agenda[1].Meetings.Select(m => m.Id));
        Assert.Equal(CalendarPhase.Past, ended.Phase(now));
        Assert.Equal(CalendarPhase.Upcoming, next.Phase(now));
        Assert.Equal(CalendarPhase.Current, Meeting("now", At(23, 12, 30), At(23, 13, 0)).Phase(now));
        Assert.Empty(CalendarMeetingRules.Agenda([later, ended], At(26, 8, 0), Kyiv));
    }

    [Fact]
    public void TimelineShowsEightHoursFromTwoHoursBeforeNowAndClipsMeetingsToIt()
    {
        DateTimeOffset At(int hour, int minute) => CalendarTestSupport.At(Kyiv, 2026, 10, 23, hour, minute);
        var cancelled = Meeting("cancelled", At(15, 0), At(15, 30)) with { Cancelled = true };
        var timeline = new CalendarTimeline(
            [
                Meeting("qa", At(17, 0), At(19, 0)), Meeting("tennis", At(9, 0), At(10, 30)),
                Meeting("sync", At(11, 30), At(11, 45)), Meeting("current", At(12, 30), At(13, 30)),
                Meeting("tomorrow", At(19, 0), At(20, 0)), cancelled,
            ],
            At(12, 53),
            Kyiv);

        Assert.Equal(Enumerable.Range(10, 9), timeline.Hours.Select(h => h.Hour));
        Assert.Equal(0, timeline.Hours[0].Position);
        Assert.Equal(1, timeline.Hours[^1].Position);
        Assert.Equal((2 * 60 + 53) / 480.0, timeline.Now, 4);
        Assert.Equal(["tennis", "sync", "current", "qa"], timeline.Segments.Select(s => s.Id));
        Assert.Equal([CalendarPhase.Past, CalendarPhase.Past, CalendarPhase.Current, CalendarPhase.Upcoming], timeline.Segments.Select(s => s.Phase));
        Assert.Equal(0, timeline.Segments[0].From); // Meetings before the window are clipped
        Assert.Equal(1, timeline.Segments[^1].To); // Meetings after the window are clipped
        Assert.Equal(90 / 480.0, timeline.Segments[1].From, 4);
        Assert.Equal(1, timeline.Lanes);
    }

    [Fact]
    public void TimelinePutsOverlappingMeetingsInSeparateLanes()
    {
        DateTimeOffset At(int hour, int minute) => CalendarTestSupport.At(TimeZoneInfo.Utc, 2026, 10, 23, hour, minute);
        var timeline = new CalendarTimeline(
            [
                Meeting("a", At(11, 0), At(12, 0)), Meeting("b", At(11, 30), At(12, 30)),
                Meeting("c", At(11, 45), At(12, 15)), Meeting("d", At(12, 0), At(13, 0)), Meeting("e", At(13, 0), At(14, 0)),
            ],
            At(12, 0),
            TimeZoneInfo.Utc);

        Assert.Equal(["a", "b", "c", "d", "e"], timeline.Segments.Select(s => s.Id));
        Assert.Equal([0, 1, 2, 0, 0], timeline.Segments.Select(s => s.Lane)); // Back-to-back meetings reuse the freed lane
        Assert.Equal(3, timeline.Lanes);
    }

    [Fact]
    public void AgendaNotesDropMarkupAndJoinBoilerplate()
    {
        const string notes = "<p>Agenda:<br>1. Pilot scope<br/>2. Metrics &amp; owners</p>\n"
            + "________________________________________________________________________________\n"
            + "Microsoft Teams meeting\n"
            + "Join on your computer, mobile app or room device";
        Assert.Equal("Agenda:\n1. Pilot scope\n2. Metrics & owners", CalendarMeetingRules.CleanedNotes(notes));
        Assert.Equal("Review", CalendarMeetingRules.CleanedNotes("Review\n\n\n\nJoin Zoom Meeting\nhttps://zoom.us/j/1"));
        Assert.Equal("Notes", CalendarMeetingRules.CleanedNotes("Notes\n-::~:~::~:~:~::~:~::-\nJoin with Google Meet"));
        Assert.Null(CalendarMeetingRules.CleanedNotes("  \n<br>  "));
        Assert.Null(CalendarMeetingRules.CleanedNotes(null));
    }

    [Fact]
    public void AgendaNotesKeepPlainTextInAngleBrackets()
    {
        Assert.Equal(
            "Host: Jane Doe <jane@example.com>\nDeck <https://example.com/deck>",
            CalendarMeetingRules.CleanedNotes("Host: Jane Doe <jane@example.com>\nDeck <https://example.com/deck>"));
        Assert.Equal("Agenda deck", CalendarMeetingRules.CleanedNotes("<div class=\"x\"><b>Agenda</b> <a href=\"https://a.b\">deck</a></div>"));
    }

    [Fact]
    public async Task FindingAnEventTellsAFailedCalendarReadFromNoOverlap()
    {
        var start = T;
        var end = start.AddSeconds(1800);
        var review = Meeting("r", start, end);
        var later = Meeting("l", end.AddSeconds(7200), end.AddSeconds(9000));

        var found = await CalendarMeetingRules.FindEventsAsync(start, end, (_, _) => Task.FromResult<IReadOnlyList<CalendarMeeting>>([review, later]));
        Assert.Equal([review], found.Events);
        Assert.False(found.IsReadFailed);
        Assert.Same(CalendarEventSearch.NoOverlap, await CalendarMeetingRules.FindEventsAsync(start, end, (_, _) => Task.FromResult<IReadOnlyList<CalendarMeeting>>([later])));
        Assert.Same(CalendarEventSearch.ReadFailed, await CalendarMeetingRules.FindEventsAsync(start, end, (_, _) => throw new CalendarReadException(CalendarReadError.Network)));
    }

    [Fact]
    public void StoredMeetingsWithoutEventDetailsStillDecodeAndDetailsRoundTrip()
    {
        const string legacy = """{"id":"a","calendarID":"work","title":"Review","start":"2026-12-03T10:00:00Z","end":"2026-12-03T10:10:00Z","cancelled":false,"declined":false,"allDay":false}""";
        var decoded = LibraryJson.Deserialize<CalendarMeeting>(Encoding.UTF8.GetBytes(legacy))!;
        Assert.Equal("Review", decoded.Title);
        Assert.Null(decoded.Attendees);
        Assert.Null(decoded.Notes);

        var meeting = decoded with
        {
            Notes = "Agenda",
            Location = "Room 4",
            CalendarTitle = "Work",
            CalendarColorRgb = 0x4285F4,
            MyResponse = CalendarResponse.Tentative,
            Attendees =
            [
                new CalendarAttendee { Name = "Olena Test", Email = "olena@example.com", Response = CalendarResponse.Accepted, IsOrganizer = true },
                new CalendarAttendee { Email = "mark@example.com", Response = CalendarResponse.Declined },
            ],
        };
        var json = LibraryJson.Serialize(meeting);
        var restored = LibraryJson.Deserialize<CalendarMeeting>(json)!;
        Assert.Equal(Encoding.UTF8.GetString(json), Encoding.UTF8.GetString(LibraryJson.Serialize(restored)));
        Assert.Equal("Olena Test", restored.Organizer()!.DisplayName(Text));
        Assert.Equal("mark@example.com", restored.Attendees![^1].DisplayName(Text));
    }

    [Fact]
    public void RunningMeetingIsShownAgainUntilJoinedOrDismissedAndSnoozeDelaysIt()
    {
        var now = T;
        var meeting = Meeting("m", now.AddSeconds(-600), now.AddSeconds(1200), "https://meet.google.com/abc-defg-hij");
        var ledger = new CalendarReminderLedger();
        IEnumerable<string> Due(CalendarReminderLedger l, DateTimeOffset at) => l.Due([meeting], Work, at, at, 0, repeatDuringMeeting: true).Select(m => m.Id);

        Assert.Empty(ledger.Due([meeting], Work, now, now, 0)); // Without the setting a meeting that started 10 minutes ago is not shown
        Assert.Equal(["m"], Due(ledger, now));
        Assert.Empty(Due(ledger, now)); // Shown once per session
        var restored = CalendarReminderLedger.FromJson(ledger.ToJson());
        Assert.Equal(["m"], Due(restored, now)); // Shown again after relaunch while not joined or dismissed
        ledger.ResetSession();
        Assert.Equal(["m"], Due(ledger, now)); // Shown again after wake or unlock

        ledger.Snooze(meeting, now.AddSeconds(60));
        Assert.Empty(Due(ledger, now.AddSeconds(30)));
        Assert.Equal(["m"], Due(ledger, now.AddSeconds(61)));

        ledger.Acknowledge(meeting, now);
        ledger.ResetSession();
        Assert.Empty(Due(ledger, now.AddSeconds(90))); // Joined or dismissed meetings stay quiet
        restored = CalendarReminderLedger.FromJson(ledger.ToJson());
        Assert.Empty(Due(restored, now.AddSeconds(90)));
        meeting = meeting with { LastModified = now };
        Assert.Empty(Due(ledger, now.AddSeconds(90))); // An RSVP or note edit does not re-arm a dismissed meeting
        meeting = meeting with { MeetingUrl = "https://meet.google.com/xyz-abcd-efg" };
        Assert.Equal(["m"], Due(ledger, now.AddSeconds(90))); // A new link re-arms it

        var focus = Meeting("focus", now.AddSeconds(-600), now.AddSeconds(3600));
        var fresh = new CalendarReminderLedger();
        Assert.Empty(fresh.Due([focus], Work, now, now, 0, repeatDuringMeeting: true)); // Blocks without a link or attendees
        focus = focus with { Attendees = [new CalendarAttendee { Name = "Olena", Email = "olena@example.com" }] };
        Assert.Equal(["focus"], fresh.Due([focus], Work, now, now, 0, repeatDuringMeeting: true).Select(m => m.Id));
    }

    [Fact]
    public void SavedCalendarSettingsWithoutNewKeysKeepTheirValues()
    {
        var configuration = CalendarConfiguration.FromJson(System.Text.Json.Nodes.JsonNode.Parse(
            """{"version":1,"connected":true,"selected":["work"],"displayMinutes":15,"reminderMinutes":5,"popup":true,"fullScreen":false,"recordOnJoin":true,"localRecording":false,"ledger":{"delivered":{}}}"""))!;
        Assert.True(configuration.Connected);
        Assert.Equal(["work"], configuration.Selected);
        Assert.Equal(5, configuration.ReminderMinutes);
        Assert.Equal(CalendarReminderStyle.Window, configuration.ReminderStyle);
        Assert.True(configuration.RecordOnJoin);
        Assert.True(configuration.RepeatDuringMeeting);
        var snapped = CalendarConfiguration.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"connected":true,"reminderMinutes":30,"displayMinutes":120}"""))!;
        Assert.Equal(15, snapped.ReminderMinutes); // Older values outside the picker snap to the nearest choice
        Assert.Equal(60, snapped.DisplayMinutes);
        var fresh = new CalendarConfiguration();
        Assert.Equal(CalendarReminderStyle.FullScreen, fresh.ReminderStyle);
        Assert.Equal(5, fresh.ReminderMinutes);
        Assert.True(fresh.RecordOnJoin);
        Assert.True(fresh.LocalRecording);
    }

    [Fact]
    public void OlderSettingsGetTheHeadsUpAndRecordOnJoinOnceButKeepLaterChoices()
    {
        var migrated = CalendarConfiguration.FromJson(System.Text.Json.Nodes.JsonNode.Parse(
            """{"version":1,"connected":true,"reminderMinutes":0,"recordOnJoin":false,"popup":false,"fullScreen":false}"""))!;
        Assert.Equal(5, migrated.ReminderMinutes);
        Assert.True(migrated.RecordOnJoin);
        Assert.Equal(CalendarReminderStyle.Off, migrated.ReminderStyle); // A start reminder turned off stays off

        migrated.ReminderMinutes = 0;
        migrated.RecordOnJoin = false;
        var restored = CalendarConfiguration.FromJson(migrated.ToJson())!;
        Assert.Equal(0, restored.ReminderMinutes); // Turning the heads-up off after the update is kept
        Assert.False(restored.RecordOnJoin);
    }

    [Fact]
    public void HeadsUpComesOnceBeforeTheStartAndDismissingItKeepsTheStartReminder()
    {
        var now = T;
        var meeting = Meeting("m", now.AddSeconds(240), now.AddSeconds(2040), "https://meet.google.com/abc-defg-hij");
        var ledger = new CalendarReminderLedger();
        IEnumerable<string> Early(CalendarReminderLedger l, DateTimeOffset at, int lead) => l.DueEarly([meeting], Work, at, at, lead).Select(m => m.Id);

        Assert.Empty(Early(ledger, now.AddSeconds(-120), 5)); // Not before the lead time
        Assert.Empty(Early(ledger, now, 0)); // Off
        Assert.Equal(["m"], Early(ledger, now, 5));
        Assert.Empty(Early(ledger, now.AddSeconds(30), 5)); // Once per occurrence
        var copy = CalendarReminderLedger.FromJson(ledger.ToJson());
        Assert.Empty(Early(copy, now.AddSeconds(30), 5)); // Also after relaunch
        Assert.Equal(["m"], ledger.Due([meeting], Work, meeting.Start, meeting.Start, 0).Select(m => m.Id)); // The start reminder still comes

        var late = new CalendarReminderLedger();
        Assert.Empty(Early(late, meeting.Start.AddSeconds(-59), 5)); // Less than a minute before the start only the start reminder comes
        var joined = new CalendarReminderLedger();
        joined.Acknowledge(meeting, now);
        Assert.Empty(Early(joined, now, 5)); // Joined already
    }

    [Fact]
    public void MeetingServiceNamesComeFromTheJoinLink()
    {
        Assert.Equal("Google Meet", CalendarMeetingRules.ServiceName("https://meet.google.com/abc-defg-hij"));
        Assert.Equal("Microsoft Teams", CalendarMeetingRules.ServiceName("https://teams.microsoft.com/l/meetup-join/x"));
        Assert.Equal("Zoom", CalendarMeetingRules.ServiceName("https://acme.zoom.us/j/123"));
        Assert.Equal("Webex", CalendarMeetingRules.ServiceName("https://acme.webex.com/meet/x"));
        Assert.Null(CalendarMeetingRules.ServiceName("https://example.com/x"));
    }

    [Fact]
    public void MeetingNowStatusAndAttendeeSummary()
    {
        var start = T;
        var utc = TimeZoneInfo.Utc;
        var meeting = Meeting("m", start, start.AddSeconds(1800), "https://meet.google.com/abc-defg-hij");
        string Time(DateTimeOffset d) => d.UtcDateTime.ToString(Culture.DateTimeFormat.ShortTimePattern, Culture);
        Assert.Equal(Format("Calendar_StartsInMinutes", 3), meeting.StatusLine(start.AddSeconds(-170), utc, Culture, Text));
        Assert.Equal(Text("Calendar_StartingNow"), meeting.StatusLine(start.AddSeconds(20), utc, Culture, Text));
        Assert.Equal(Format("Calendar_StartedAgo", 6, Time(meeting.End)), meeting.StatusLine(start.AddSeconds(400), utc, Culture, Text));
        Assert.StartsWith("Google Meet · ", meeting.ScheduleLine(utc, Culture, Text), StringComparison.Ordinal);
        Assert.EndsWith(" " + Format("Calendar_DurationMinutes", 30), meeting.ScheduleLine(utc, Culture, Text), StringComparison.Ordinal);
        Assert.Equal(
            string.Join(" · ", Format("Calendar_People", 5), Format("Calendar_Accepted", 2), Format("Calendar_Declined", 1), Format("Calendar_NoResponse", 2)),
            CalendarMeetingRules.AttendeeSummary(
                [
                    new CalendarAttendee { Name = "A", Response = CalendarResponse.Accepted }, new CalendarAttendee { Name = "B", Response = CalendarResponse.Accepted },
                    new CalendarAttendee { Name = "C", Response = CalendarResponse.Declined }, new CalendarAttendee { Name = "D", Response = CalendarResponse.Pending },
                    new CalendarAttendee { Name = "E" },
                ],
                Culture,
                Text));
    }

    [Fact]
    public void MoreMeetingServicesAreRecognizedWithoutLookalikes()
    {
        foreach (var link in new[] { "https://app.slack.com/huddle/T0123ABCD/C0456EFGH", "https://facetime.apple.com/join#v=1&p=AbCdEf&k=xyz", "https://whereby.com/team-standup", "https://chime.aws/1234567890" })
        {
            Assert.Equal(link, CalendarMeetingRules.JoinUrl("Join: " + link));
        }

        foreach (var link in new[] { "https://app.slack.com/client/T0123ABCD", "https://whereby.com/", "https://whereby.com/information/pricing", "https://chime.aws/", "https://facetime.apple.com/", "https://whereby.com.evil.test/room" })
        {
            Assert.Null(CalendarMeetingRules.JoinUrl(link));
        }

        Assert.Equal("Slack huddle", CalendarMeetingRules.ServiceName("https://app.slack.com/huddle/T1/C2"));
        Assert.Equal("FaceTime", CalendarMeetingRules.ServiceName("https://facetime.apple.com/join#v=1"));
    }

    [Fact]
    public void ZoomAndTeamsLinksOpenInTheirAppsOnlyWhenRequested()
    {
        const string zoom = "https://acme.zoom.us/j/123456789?pwd=AbC12";
        Assert.Equal("zoommtg://zoom.us/join?action=join&confno=123456789&pwd=AbC12", CalendarMeetingRules.AppUrl(zoom));
        Assert.Equal("zoommtg://zoom.us/join?action=join&confno=987", CalendarMeetingRules.AppUrl("https://zoom.us/j/987"));
        Assert.Null(CalendarMeetingRules.AppUrl("https://zoom.us/my/roman")); // Personal rooms stay in the browser
        const string teams = "https://teams.microsoft.com/l/meetup-join/19%3ameeting_x%40thread.v2/0?context=%7B%7D";
        Assert.Equal("msteams:/l/meetup-join/19%3ameeting_x%40thread.v2/0?context=%7B%7D", CalendarMeetingRules.AppUrl(teams));
        Assert.Null(CalendarMeetingRules.AppUrl("https://meet.google.com/abc-defg-hij"));

        var configuration = new CalendarConfiguration();
        Assert.Equal(new CalendarOpenTarget(false, zoom, null), CalendarMeetingRules.OpenTarget(zoom, configuration, _ => true));
        configuration.OpenInApps = true;
        configuration.BrowserBundleId = "ChromeHTML";
        Assert.Equal(new CalendarOpenTarget(true, CalendarMeetingRules.AppUrl(zoom)!, null), CalendarMeetingRules.OpenTarget(zoom, configuration, _ => true));
        Assert.Equal(new CalendarOpenTarget(false, zoom, "ChromeHTML"), CalendarMeetingRules.OpenTarget(zoom, configuration, _ => false)); // Without the Zoom app the chosen browser opens it
    }

    [Fact]
    public void RecordingMatchesTheEventItOverlapsAndAsksWhenTwoFit()
    {
        DateTimeOffset At(int hour, int minute) => CalendarTestSupport.At(Kyiv, 2026, 10, 23, hour, minute);
        var standup = Meeting("standup", At(10, 0), At(10, 30));
        var sync = Meeting("sync", At(10, 30), At(11, 0));
        var hour = Meeting("hour", At(10, 0), At(11, 0));
        var shortOne = Meeting("short", At(10, 40), At(10, 50));
        var holiday = Meeting("holiday", At(0, 0), At(23, 59)) with { AllDay = true };
        var declined = Meeting("declined", At(9, 58), At(10, 31)) with { Declined = true };

        Assert.Same(standup, CalendarMeetingRules.Match(At(9, 58), At(10, 31), [standup, holiday, declined]).Meeting); // Joining early and leaving late still links
        Assert.Equal([standup, sync], CalendarMeetingRules.Match(At(10, 0), At(11, 0), [sync, standup]).Candidates); // Two back-to-back meetings: ask
        Assert.Same(hour, CalendarMeetingRules.Match(At(10, 0), At(10, 45), [hour, shortOne]).Meeting);
        Assert.True(CalendarMeetingRules.Match(At(12, 0), At(12, 30), [standup, sync]).IsNone);
        Assert.True(CalendarMeetingRules.Match(At(10, 0), At(10, 0), [standup]).IsNone);
    }

    [Fact]
    public void SilenceStopWaitsWhileTheMeetingIsGoingOn()
    {
        var end = T;
        var meeting = Meeting("m", end.AddSeconds(-900), end);
        Assert.True(CalendarMeetingRules.SilenceStopHeld(meeting, false, end.AddSeconds(-60))); // Quiet before the calendar end
        Assert.True(CalendarMeetingRules.SilenceStopHeld(meeting, true, end.AddSeconds(160))); // The call runs past the end
        Assert.True(CalendarMeetingRules.SilenceStopHeld(null, true, end));
        Assert.False(CalendarMeetingRules.SilenceStopHeld(meeting, false, end.AddSeconds(160)));
        Assert.False(CalendarMeetingRules.SilenceStopHeld(null, false, end)); // No call and no event: silence stops as before
    }

    [Fact]
    public void StopIsOfferedOnceAMinuteAfterTheLinkedMeetingEnds()
    {
        var end = T;
        var meeting = Meeting("m", end.AddSeconds(-1800), end);
        var id = Guid.NewGuid();
        var none = new HashSet<Guid>();
        Assert.False(CalendarMeetingRules.StopPromptDue(meeting, id, none, end.AddSeconds(30)));
        Assert.True(CalendarMeetingRules.StopPromptDue(meeting, id, none, end.AddSeconds(60)));
        Assert.False(CalendarMeetingRules.StopPromptDue(meeting, id, new HashSet<Guid> { id }, end.AddSeconds(600)));
        Assert.False(CalendarMeetingRules.StopPromptDue(null, id, none, end.AddSeconds(600))); // No event: no end to compare
        Assert.False(CalendarMeetingRules.StopPromptDue(meeting, null, none, end.AddSeconds(600)));
        Assert.False(CalendarMeetingRules.StopPromptDue(meeting, id, none, end.AddSeconds(600), callActive: true)); // The call detector offers Stop
    }

    [Fact]
    public void StartsInUsesTheRightUnitForTheDistance()
    {
        DateTimeOffset At(int day, int hour, int minute) => CalendarTestSupport.At(Kyiv, 2026, 10, day, hour, minute);
        string Time(DateTimeOffset d) => TimeZoneInfo.ConvertTime(d, Kyiv).ToString(Culture.DateTimeFormat.ShortTimePattern, Culture);
        var now = At(23, 22, 30); // Friday evening
        CalendarMeeting M(DateTimeOffset start) => Meeting("m", start, start.AddSeconds(3600));
        Assert.Equal(Format("Calendar_StartsInMinutes", 12), M(At(23, 22, 42)).StatusLine(now, Kyiv, Culture, Text));
        Assert.Equal(Format("Calendar_StartsInHoursMinutes", 1, 20), M(At(23, 23, 50)).StatusLine(now, Kyiv, Culture, Text));
        Assert.Equal(Format("Calendar_TomorrowAt", Time(At(24, 9, 0))), M(At(24, 9, 0)).StatusLine(now, Kyiv, Culture, Text));
        var monday = At(26, 9, 0);
        Assert.Equal(Format("Calendar_DayAt", "Monday", Time(monday)), M(monday).StatusLine(now, Kyiv, Culture, Text));
        var later = At(31, 9, 0);
        Assert.Equal(Format("Calendar_DayAt", "31 Oct", Time(later)), M(later).StatusLine(now, Kyiv, Culture, Text));
    }

    [Fact]
    public void JoinIsOfferedFromTenMinutesBeforeTheStartUntilTheEnd()
    {
        var start = T;
        var meeting = Meeting("m", start, start.AddSeconds(1800), "https://meet.google.com/abc-defg-hij");
        Assert.False(meeting.IsJoinable(start.AddSeconds(-3 * 86400))); // Three days ahead there is nothing to join
        Assert.False(meeting.IsJoinable(start.AddSeconds(-601)));
        Assert.True(meeting.IsJoinable(start.AddSeconds(-600)));
        Assert.True(meeting.IsJoinable(start.AddSeconds(900)));
        Assert.False(meeting.IsJoinable(start.AddSeconds(1800)));
    }

    [Fact]
    public void ReminderKeyPrintsTheEpochAsSwiftDoes()
    {
        Assert.Equal("m|1800000000.0", Meeting("m", T, T.AddHours(1)).ReminderKey());
        Assert.Equal("m|1800000000.5", Meeting("m", T.AddMilliseconds(500), T.AddHours(1)).ReminderKey());
    }
}
