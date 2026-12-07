using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Calendar.Reminders;
using static Diduny.Win.Core.Tests.Calendar.Reminders.ReminderMeetings;

namespace Diduny.Win.Core.Tests.Calendar.Reminders;

// Port of: the join, agenda, timeline, status and prompt cases of CalendarMeetingTests
// (DidunyTests/CalendarMeetingTests.swift). The joinURL(in:) text cases go through IsJoinUrl here (stream A ports joinURL).
public sealed class ReminderMeetingRulesTests
{
    private const string Meet = "https://meet.google.com/abc-defg-hij";

    [Fact]
    public void Calendar_join_keeps_meeting_in_front_and_only_shows_account_for_in_person_recording()
    {
        Assert.Equal(new CalendarJoinDecision(CalendarJoinKind.SignInRequired, ShowAccount: false), CalendarJoinDecision.Resolve(true, true, false, false, isSignedIn: false));
        Assert.Equal(new CalendarJoinDecision(CalendarJoinKind.SignInRequired, ShowAccount: true), CalendarJoinDecision.Resolve(true, true, false, false, isSignedIn: false, hasMeetingUrl: false));
        Assert.Equal(new CalendarJoinDecision(CalendarJoinKind.JoinOnly), CalendarJoinDecision.Resolve(false, true, false, false, isSignedIn: false));
    }

    [Fact]
    public void In_person_calendar_recording_still_opens_the_library()
    {
        Assert.Equal(new CalendarJoinDecision(CalendarJoinKind.StartRecording, ShowLibrary: true), CalendarJoinDecision.Resolve(true, true, false, false, hasMeetingUrl: false));
        Assert.Equal(new CalendarJoinDecision(CalendarJoinKind.LinkExisting, ShowLibrary: true), CalendarJoinDecision.Resolve(true, true, true, false, hasMeetingUrl: false));
    }

    [Fact]
    public void Join_does_not_toggle_an_active_recording_and_never_records_if_opening_fails()
    {
        Assert.Equal(CalendarJoinKind.JoinOnly, CalendarJoinDecision.Resolve(false, true, false, false).Kind);
        Assert.Equal(new CalendarJoinDecision(CalendarJoinKind.LinkExisting), CalendarJoinDecision.Resolve(true, true, true, false));
        Assert.Equal(CalendarJoinKind.RecordingUnavailable, CalendarJoinDecision.Resolve(true, true, false, true).Kind);
        Assert.Equal(CalendarJoinKind.OpenFailed, CalendarJoinDecision.Resolve(true, false, false, false).Kind);
        Assert.Equal(new CalendarJoinDecision(CalendarJoinKind.StartRecording), CalendarJoinDecision.Resolve(true, true, false, false));
    }

    [Fact]
    public void Agenda_shows_all_of_today_including_ended_meetings_then_tomorrow_without_duplicates()
    {
        var zone = Kyiv;
        DateTimeOffset At(int day, int hour, int minute) => Kyiv2026(10, day, hour, minute);
        var now = At(23, 12, 53);
        var ended = Make("tennis", At(23, 9, 0), At(23, 10, 0));
        var next = Make("ba", At(23, 16, 0), At(23, 16, 30));
        var overnight = Make("release", At(23, 23, 30), At(24, 0, 30));
        var tomorrow = Make("standup", At(24, 10, 0), At(24, 10, 15));
        var declined = Make("declined", At(23, 14, 0), At(23, 15, 0)) with { Declined = true };
        var allDay = Make("holiday", At(23, 0, 0), At(24, 0, 0)) with { AllDay = true };
        var later = Make("later", At(25, 10, 0), At(25, 11, 0));

        var agenda = ReminderMeetingRules.Agenda([tomorrow, later, next, overnight, declined, allDay, ended], now, zone);

        Assert.Equal([At(23, 0, 0), At(24, 0, 0)], agenda.Select(d => d.Day));
        Assert.Equal(["tennis", "ba", "release"], agenda[0].Meetings.Select(m => m.Id));
        Assert.Equal(["standup"], agenda[1].Meetings.Select(m => m.Id));
        Assert.Equal(MeetingPhase.Past, ended.Phase(now));
        Assert.Equal(MeetingPhase.Upcoming, next.Phase(now));
        Assert.Equal(MeetingPhase.Current, Make("now", At(23, 12, 30), At(23, 13, 0)).Phase(now));
        Assert.Empty(ReminderMeetingRules.Agenda([later, ended], At(26, 8, 0), zone));
    }

    [Fact]
    public void Timeline_shows_eight_hours_from_two_hours_before_now_and_clips_meetings_to_it()
    {
        DateTimeOffset At(int hour, int minute) => Kyiv2026(10, 23, hour, minute);
        var cancelled = Make("cancelled", At(15, 0), At(15, 30)) with { Cancelled = true };

        var timeline = new CalendarTimeline(
            [Make("qa", At(17, 0), At(19, 0)), Make("tennis", At(9, 0), At(10, 30)), Make("sync", At(11, 30), At(11, 45)),
             Make("current", At(12, 30), At(13, 30)), Make("tomorrow", At(19, 0), At(20, 0)), cancelled],
            At(12, 53),
            Kyiv);

        Assert.Equal(Enumerable.Range(10, 9), timeline.Hours.Select(h => h.Hour));
        Assert.Equal(0, timeline.Hours[0].Position);
        Assert.Equal(1, timeline.Hours[^1].Position);
        Assert.Equal(((2 * 60) + 53) / 480.0, timeline.Now, 4);
        Assert.Equal(["tennis", "sync", "current", "qa"], timeline.Segments.Select(s => s.Id));
        Assert.Equal([MeetingPhase.Past, MeetingPhase.Past, MeetingPhase.Current, MeetingPhase.Upcoming], timeline.Segments.Select(s => s.Phase));
        Assert.Equal(0, timeline.Segments[0].From); // Meetings before the window are clipped.
        Assert.Equal(1, timeline.Segments[^1].To); // Meetings after the window are clipped.
        Assert.Equal(90 / 480.0, timeline.Segments[1].From, 4);
        Assert.Equal(1, timeline.Lanes);
    }

    [Fact]
    public void Timeline_puts_overlapping_meetings_in_separate_lanes()
    {
        DateTimeOffset At(int hour, int minute) => Kyiv2026(10, 23, hour, minute);

        var timeline = new CalendarTimeline(
            [Make("a", At(11, 0), At(12, 0)), Make("b", At(11, 30), At(12, 30)), Make("c", At(11, 45), At(12, 15)),
             Make("d", At(12, 0), At(13, 0)), Make("e", At(13, 0), At(14, 0))],
            At(12, 0),
            Kyiv);

        Assert.Equal(["a", "b", "c", "d", "e"], timeline.Segments.Select(s => s.Id));
        Assert.Equal([0, 1, 2, 0, 0], timeline.Segments.Select(s => s.Lane)); // Back-to-back meetings reuse the freed lane.
        Assert.Equal(3, timeline.Lanes);
    }

    [Fact]
    public void Join_links_reject_credentials_lookalike_hosts_and_non_web_schemes()
    {
        Assert.True(ReminderMeetingRules.IsJoinUrl(Meet));
        Assert.True(ReminderMeetingRules.IsJoinUrl("https://teams.microsoft.com/l/meetup-join/meeting?context=test"));
        foreach (var text in new[]
        {
            "https://meet.google.com.evil.test/abc", "https://user:password@meet.google.com/abc", "javascript:alert(1)",
            "https://localhost/meeting", "http://zoom.us/j/123", "https://zoom.us/", "https://zoom.us/privacy",
            "https://teams.microsoft.com/meetingOptions/?token=test", "https://meet.google.com/", "https://meet.google.com:8443/abc-defg-hij",
        })
        {
            Assert.False(ReminderMeetingRules.IsJoinUrl(text), text);
        }
    }

    [Fact]
    public void More_meeting_services_are_recognized_without_lookalikes()
    {
        foreach (var link in new[] { "https://app.slack.com/huddle/T0123ABCD/C0456EFGH", "https://facetime.apple.com/join#v=1&p=AbCdEf&k=xyz", "https://whereby.com/team-standup", "https://chime.aws/1234567890" })
        {
            Assert.True(ReminderMeetingRules.IsJoinUrl(link), link);
        }

        foreach (var link in new[] { "https://app.slack.com/client/T0123ABCD", "https://whereby.com/", "https://whereby.com/information/pricing", "https://chime.aws/", "https://facetime.apple.com/", "https://whereby.com.evil.test/room" })
        {
            Assert.False(ReminderMeetingRules.IsJoinUrl(link), link);
        }

        Assert.Equal("Slack huddle", ReminderMeetingRules.ServiceName("https://app.slack.com/huddle/T1/C2"));
        Assert.Equal("FaceTime", ReminderMeetingRules.ServiceName("https://facetime.apple.com/join#v=1"));
    }

    [Fact]
    public void Meeting_service_names_come_from_the_join_link()
    {
        Assert.Equal("Google Meet", ReminderMeetingRules.ServiceName(Meet));
        Assert.Equal("Microsoft Teams", ReminderMeetingRules.ServiceName("https://teams.microsoft.com/l/meetup-join/x"));
        Assert.Equal("Zoom", ReminderMeetingRules.ServiceName("https://acme.zoom.us/j/123"));
        Assert.Equal("Webex", ReminderMeetingRules.ServiceName("https://acme.webex.com/meet/x"));
        Assert.Null(ReminderMeetingRules.ServiceName("https://example.com/x"));
    }

    [Fact]
    public void Zoom_and_teams_links_open_in_their_apps_only_when_requested()
    {
        var zoom = new Uri("https://acme.zoom.us/j/123456789?pwd=AbC12");
        Assert.Equal("zoommtg://zoom.us/join?action=join&confno=123456789&pwd=AbC12", ReminderMeetingRules.AppUrl(zoom)!.OriginalString);
        Assert.Equal("zoommtg://zoom.us/join?action=join&confno=987", ReminderMeetingRules.AppUrl(new Uri("https://zoom.us/j/987"))!.OriginalString);
        Assert.Null(ReminderMeetingRules.AppUrl(new Uri("https://zoom.us/my/roman"))); // Personal rooms stay in the browser.
        var teams = new Uri("https://teams.microsoft.com/l/meetup-join/19%3ameeting_x%40thread.v2/0?context=%7B%7D");
        Assert.Equal("msteams:/l/meetup-join/19%3ameeting_x%40thread.v2/0?context=%7B%7D", ReminderMeetingRules.AppUrl(teams)!.OriginalString);
        Assert.Null(ReminderMeetingRules.AppUrl(new Uri(Meet)));

        Assert.Equal(new MeetingOpenTarget.Browser(zoom, null), ReminderMeetingRules.OpenTarget(zoom, openInApps: false, browserKey: null, _ => true));
        Assert.IsType<MeetingOpenTarget.App>(ReminderMeetingRules.OpenTarget(zoom, openInApps: true, browserKey: "Google Chrome", _ => true));
        Assert.Equal(new MeetingOpenTarget.Browser(zoom, "Google Chrome"), ReminderMeetingRules.OpenTarget(zoom, openInApps: true, browserKey: "Google Chrome", _ => false));
    }

    [Fact]
    public void Meeting_now_status_and_attendee_summary()
    {
        var start = Epoch1800;
        var meeting = Make("m", start, start.AddSeconds(1800), Meet);

        Assert.Equal(new CalendarText("Reminder_StartsInMinutes", 3), Normalize(meeting.StatusLine(start.AddSeconds(-170))));
        Assert.Equal("Reminder_StartingNow", meeting.StatusLine(start.AddSeconds(20)).Key);
        var started = meeting.StatusLine(start.AddSeconds(400));
        Assert.Equal("Reminder_StartedAgo", started.Key);
        Assert.Equal([6, new ClockTime(meeting.End)], started.Args);
        var schedule = meeting.ScheduleParts();
        Assert.Equal("Google Meet", schedule.Service);
        Assert.Equal(30, schedule.Minutes);

        var summary = ReminderMeetingRules.AttendeeSummary(
        [
            new() { Name = "A", Response = CalendarResponse.Accepted }, new() { Name = "B", Response = CalendarResponse.Accepted },
            new() { Name = "C", Response = CalendarResponse.Declined }, new() { Name = "D", Response = CalendarResponse.Pending },
            new() { Name = "E" },
        ]);
        Assert.Equal(["Reminder_People:5", "Reminder_Accepted:2", "Reminder_DeclinedCount:1", "Reminder_NoResponse:2"], summary.Select(t => $"{t.Key}:{t.Args[0]}"));
    }

    [Fact]
    public void Starts_in_uses_the_right_unit_for_the_distance()
    {
        DateTimeOffset At(int day, int hour, int minute) => Kyiv2026(10, day, hour, minute);
        var now = At(23, 22, 30); // Friday evening
        CalendarMeeting Meeting(DateTimeOffset start) => Make("m", start, start.AddHours(1));

        Assert.Equal(new CalendarText("Reminder_StartsInMinutes", 12), Normalize(Meeting(At(23, 22, 42)).StatusLine(now, Kyiv)));
        Assert.Equal(new CalendarText("Reminder_StartsInHoursMinutes", 1, 20), Normalize(Meeting(At(23, 23, 50)).StatusLine(now, Kyiv)));
        Assert.Equal(new CalendarText("Reminder_TomorrowAt", new ClockTime(At(24, 9, 0))), Normalize(Meeting(At(24, 9, 0)).StatusLine(now, Kyiv)));
        Assert.Equal(new CalendarText("Reminder_WeekdayAt", new WeekdayName(At(26, 9, 0)), new ClockTime(At(26, 9, 0))), Normalize(Meeting(At(26, 9, 0)).StatusLine(now, Kyiv)));
        Assert.Equal(new CalendarText("Reminder_DateAt", new DayMonth(At(31, 9, 0)), new ClockTime(At(31, 9, 0))), Normalize(Meeting(At(31, 9, 0)).StatusLine(now, Kyiv)));
        Assert.Equal("Reminder_StartsInHours", Meeting(At(24, 0, 30)).StatusLine(now, Kyiv).Key);
    }

    [Fact]
    public void Join_is_offered_from_ten_minutes_before_the_start_until_the_end()
    {
        var start = Epoch1800;
        var meeting = Make("m", start, start.AddSeconds(1800), Meet);

        Assert.False(meeting.IsJoinable(start.AddDays(-3))); // Three days ahead there is nothing to join.
        Assert.False(meeting.IsJoinable(start.AddSeconds(-601)));
        Assert.True(meeting.IsJoinable(start.AddSeconds(-600)));
        Assert.True(meeting.IsJoinable(start.AddSeconds(900)));
        Assert.False(meeting.IsJoinable(start.AddSeconds(1800)));
    }

    [Fact]
    public void Short_countdown_reads_now_minutes_and_hours()
    {
        var start = Epoch1800;
        var meeting = Make("m", start, start.AddSeconds(1800));

        Assert.Null(meeting.ShortCountdown(start));
        Assert.Equal("12m", meeting.ShortCountdown(start.AddMinutes(-12)));
        Assert.Equal("1h", meeting.ShortCountdown(start.AddMinutes(-60)));
        Assert.Equal("1h 20m", meeting.ShortCountdown(start.AddMinutes(-80)));
    }

    [Fact]
    public void Silence_stop_waits_while_the_meeting_is_going_on()
    {
        var end = Epoch1800;
        var meeting = Make("m", end.AddSeconds(-900), end);

        Assert.True(ReminderMeetingRules.SilenceStopHeld(meeting, callActive: false, end.AddSeconds(-60))); // Quiet before the calendar end.
        Assert.True(ReminderMeetingRules.SilenceStopHeld(meeting, callActive: true, end.AddSeconds(160))); // The call runs past the end.
        Assert.True(ReminderMeetingRules.SilenceStopHeld(null, callActive: true, end));
        Assert.False(ReminderMeetingRules.SilenceStopHeld(meeting, callActive: false, end.AddSeconds(160)));
        Assert.False(ReminderMeetingRules.SilenceStopHeld(null, callActive: false, end)); // No call and no event: silence stops as before.
    }

    [Fact]
    public void Stop_is_offered_once_a_minute_after_the_linked_meeting_ends()
    {
        var end = Epoch1800;
        var meeting = Make("m", end.AddSeconds(-1800), end);
        var id = Guid.NewGuid();
        var none = new HashSet<Guid>();

        Assert.False(ReminderMeetingRules.StopPromptDue(meeting, id, none, end.AddSeconds(30)));
        Assert.True(ReminderMeetingRules.StopPromptDue(meeting, id, none, end.AddSeconds(60)));
        Assert.False(ReminderMeetingRules.StopPromptDue(meeting, id, new HashSet<Guid> { id }, end.AddSeconds(600)));
        Assert.False(ReminderMeetingRules.StopPromptDue(null, id, none, end.AddSeconds(600))); // No event: no end to compare.
        Assert.False(ReminderMeetingRules.StopPromptDue(meeting, null, none, end.AddSeconds(600)));
        Assert.False(ReminderMeetingRules.StopPromptDue(meeting, id, none, end.AddSeconds(600), callActive: true)); // The call detector offers it.

        // The prompt: once per recording, and the calendar's newer end wins.
        var prompt = new MeetingEndedPrompt();
        var extended = meeting with { End = end.AddSeconds(1800) };
        Assert.Null(prompt.Due(true, id, meeting, [extended], false, end.AddSeconds(120)));
        Assert.Equal(extended, prompt.Due(true, id, meeting, [extended], false, end.AddSeconds(1900)));
        Assert.Null(prompt.Due(true, id, meeting, [extended], false, end.AddSeconds(2000)));
        Assert.Null(new MeetingEndedPrompt().Due(false, id, meeting, [], false, end.AddSeconds(600)));
        var called = new MeetingEndedPrompt();
        called.MarkOffered(id);
        Assert.Null(called.Due(true, id, meeting, [], false, end.AddSeconds(600)));
    }

    private static CalendarText Normalize(CalendarText text) => new(text.Key, [.. text.Args]);
}
