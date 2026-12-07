using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Calendar.Reminders;
using static Diduny.Win.Core.Tests.Calendar.Reminders.ReminderMeetings;

namespace Diduny.Win.Core.Tests.Calendar.Reminders;

// Port of: the reminder and join cases of CalendarConnectionTests (DidunyTests/CalendarConnectionTests.swift):
// testDismissedOrDetectedMeetingIsNotOfferedAgainAfterWake, testNoLinkEventCanRecordAndDeselectedEventsCannotAct...,
// testMenuSelectionRefreshesUnavailableSnapshot..., testMenuSelectionReportsRefreshFailureAndChangedMeeting...
// Dropped (EventKit, AppKit panels, screenshots): testDueFullscreenReminderStaysAboveOtherApps..., the consent, source and
// menu screenshot tests (stream A or the parity review).
public sealed class CalendarReminderSchedulerTests
{
    private const string Meet = "https://meet.google.com/abc-defg-hij";

    private readonly ReminderClock clock = new(Epoch1800);
    private readonly ReminderFakeConnection connection = new();
    private readonly InMemoryCalendarReminderSettings settings = new();

    private CalendarReminderScheduler NewScheduler(Func<CancellationToken, Task>? refresh = null) => new(connection, settings, clock, refresh);

    [Fact]
    public void Dismissed_or_detected_meeting_is_not_offered_again_after_wake_or_unlock()
    {
        var now = clock.UtcNow;
        var running = Make("running", now.AddSeconds(-900), now.AddSeconds(900), Meet);
        var other = Make("other", now.AddSeconds(-60), now.AddSeconds(1800));
        connection.Meetings.AddRange([running, other]);
        connection.LastRead = now;
        var scheduler = NewScheduler();
        var shown = new List<string[]>();
        scheduler.ReminderDue += m => shown.Add([.. m.Select(x => x.Id)]);

        scheduler.Tick();
        Assert.Equal([["running", "other"]], shown); // Running meetings are offered by default.

        scheduler.Acknowledge([running]); // Dismiss on the start reminder.
        scheduler.AcknowledgeMeetingsInProgress(); // The call detector saw a call.
        scheduler.ResetReminderSession();
        Assert.Single(shown); // Not offered again after wake.

        scheduler.SetScreenLocked(true);
        scheduler.SetScreenLocked(false);
        Assert.Single(shown);
    }

    [Fact]
    public void Locked_session_waits_and_unlock_offers_the_start_reminder_once()
    {
        var start = clock.UtcNow.AddSeconds(120);
        connection.Meetings.Add(Make("m", start, start.AddMinutes(30), Meet));
        var scheduler = NewScheduler();
        var shown = 0;
        scheduler.ReminderDue += _ => shown++;

        scheduler.SetScreenLocked(true);
        clock.UtcNow = start.AddSeconds(30);
        connection.LastRead = clock.UtcNow;
        scheduler.Tick();
        Assert.Equal(0, shown);

        scheduler.SetScreenLocked(false);
        Assert.Equal(1, shown);
        scheduler.Tick();
        Assert.Equal(1, shown);
    }

    [Fact]
    public void Heads_up_comes_before_and_the_start_reminder_replaces_it_and_style_off_keeps_only_the_heads_up()
    {
        var start = clock.UtcNow.AddMinutes(4);
        var meeting = Make("m", start, start.AddMinutes(30), Meet);
        connection.Meetings.Add(meeting);
        connection.LastRead = clock.UtcNow;
        var scheduler = NewScheduler();
        var early = 0;
        var due = 0;
        scheduler.EarlyReminderDue += _ => early++;
        scheduler.ReminderDue += _ => due++;

        scheduler.Tick();
        Assert.Equal((1, 0), (early, due));
        clock.UtcNow = start;
        connection.LastRead = start;
        scheduler.Tick();
        Assert.Equal((1, 1), (early, due));
        Assert.True(settings.LedgerSaves >= 2);

        settings.Update(p => p with { Style = CalendarReminderStyle.Off });
        var quiet = new CalendarReminderScheduler(connection, new InMemoryCalendarReminderSettings(), clock);
        quiet.Settings.Update(p => p with { Style = CalendarReminderStyle.Off });
        var quietDue = 0;
        quiet.ReminderDue += _ => quietDue++;
        quiet.Tick();
        Assert.Equal(0, quietDue);
    }

    [Fact]
    public void Snooze_shows_the_start_reminder_again_after_the_minutes()
    {
        var now = clock.UtcNow;
        var meeting = Make("m", now, now.AddMinutes(30), Meet);
        connection.Meetings.Add(meeting);
        connection.LastRead = now;
        var scheduler = NewScheduler();
        var shown = 0;
        scheduler.ReminderDue += _ => shown++;
        scheduler.Tick();

        scheduler.Snooze([meeting], 1);
        clock.UtcNow = now.AddSeconds(45);
        connection.LastRead = clock.UtcNow;
        scheduler.Tick();
        Assert.Equal(1, shown);
        clock.UtcNow = now.AddSeconds(60);
        connection.LastRead = clock.UtcNow;
        scheduler.Tick();
        Assert.Equal(2, shown);
    }

    [Fact]
    public void No_link_event_can_record_and_a_stale_or_missing_event_cannot_act()
    {
        var now = clock.UtcNow;
        var meeting = Make("local", now, now.AddMinutes(10), title: "In person");
        connection.Meetings.Add(meeting);
        connection.LastRead = now;
        var scheduler = NewScheduler();
        var actions = new List<(CalendarMeeting, bool, bool?)>();
        scheduler.JoinRequested += (m, record, local) => actions.Add((m, record, local));

        Assert.False(scheduler.Join(meeting, record: false));
        Assert.True(scheduler.Join(meeting, record: true));
        Assert.Equal([(meeting, true, (bool?)null)], actions); // No pick: Settings › Modes decides.

        connection.Meetings.Clear();
        Assert.False(scheduler.Join(meeting, record: true));
        connection.Meetings.Add(meeting);
        connection.LastRead = now.AddSeconds(-301);
        Assert.False(scheduler.Join(meeting, record: true));
        Assert.Single(actions);
    }

    [Fact]
    public async Task Menu_selection_refreshes_a_stale_read_and_opens_the_selected_occurrence()
    {
        var now = clock.UtcNow;
        var meeting = Make("menu", now, now.AddMinutes(10), Meet);
        connection.Meetings.Add(meeting);
        connection.LastRead = now.AddSeconds(-400);
        var reads = 0;
        var scheduler = NewScheduler(_ =>
        {
            reads++;
            connection.LastRead = clock.UtcNow;
            return Task.CompletedTask;
        });
        var opened = new List<(string?, bool)>();
        scheduler.JoinRequested += (m, record, _) => opened.Add((m.MeetingUrl, record));

        Assert.Null(await scheduler.JoinFromMenuAsync(meeting, record: false, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(1, reads);
        Assert.Equal([(Meet, false)], opened); // Opening a link keeps the recording opt-out.
    }

    [Fact]
    public async Task Menu_selection_reports_refresh_failure_and_a_changed_meeting_without_opening_the_old_link()
    {
        var now = clock.UtcNow;
        var meeting = Make("menu", now, now.AddMinutes(10), Meet);
        connection.Meetings.Add(meeting);
        connection.LastRead = null;
        var fail = true;
        var scheduler = NewScheduler(_ =>
        {
            if (!fail)
            {
                connection.LastRead = clock.UtcNow;
            }

            return Task.CompletedTask;
        });
        scheduler.JoinRequested += (_, _, _) => Assert.Fail("Never open a stale or changed link");

        Assert.Equal("Reminder_RefreshFailed", await scheduler.JoinFromMenuAsync(meeting, record: false, cancellationToken: TestContext.Current.CancellationToken));
        fail = false;
        connection.Meetings[0] = meeting with { MeetingUrl = "https://meet.google.com/xyz-abcd-efg" };
        Assert.Equal("Reminder_MeetingChanged", await scheduler.JoinFromMenuAsync(meeting, record: false, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Disconnected_or_stale_connection_gives_no_current_or_agenda_meetings()
    {
        var now = clock.UtcNow;
        connection.Meetings.Add(Make("ended", now.AddHours(-2), now.AddHours(-1)));
        connection.Meetings.Add(Make("next", now.AddHours(1), now.AddHours(2)));
        connection.LastRead = now;
        var scheduler = NewScheduler();

        Assert.Equal(["next"], scheduler.CurrentMeetings.Select(m => m.Id));
        Assert.Equal(["ended", "next"], scheduler.AgendaMeetings.Select(m => m.Id));
        connection.IsConnected = false;
        Assert.Empty(scheduler.CurrentMeetings);
        Assert.Empty(scheduler.AgendaMeetings);
    }
}
