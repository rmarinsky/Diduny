using System.Text.Json;
using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Calendar.Reminders;
using static Diduny.Win.Core.Tests.Calendar.Reminders.ReminderMeetings;

namespace Diduny.Win.Core.Tests.Calendar.Reminders;

// Port of: the CalendarReminderLedger cases of CalendarMeetingTests (DidunyTests/CalendarMeetingTests.swift):
// testReminderUsesOccurrenceAndStartTimeAndRejectsStaleOrCancelledEvents,
// testDeliveredReminderSurvivesRestartAndIgnoresAllDayDeclinedAndEnded,
// testRunningMeetingIsShownAgainUntilJoinedOrDismissedAndSnoozeDelaysIt,
// testHeadsUpComesOnceBeforeTheStartAndDismissingItKeepsTheStartReminder,
// testPendingRemindersMergeStaggeredOccurrencesAndPruneRemovedEvents.
public sealed class CalendarReminderLedgerTests
{
    private const string Meet = "https://meet.google.com/abc-defg-hij";
    private static readonly HashSet<string> Work = ["work"];

    private static CalendarReminderLedger Restore(CalendarReminderLedger ledger) =>
        JsonSerializer.Deserialize<CalendarReminderLedger>(JsonSerializer.Serialize(ledger))!;

    [Fact]
    public void Reminder_uses_occurrence_and_start_time_and_rejects_stale_or_cancelled_events()
    {
        var now = Epoch1800;
        var meeting = Make("account/event/occurrence", now.AddSeconds(300), now.AddSeconds(1800), Meet);
        var reminders = new CalendarReminderLedger();
        Assert.Equal([meeting.Id], reminders.Due([meeting], Work, now, now, 15).Select(m => m.Id));
        Assert.Empty(reminders.Due([meeting], Work, now, now, 15));

        var moved = meeting with { Start = now.AddSeconds(600) };
        Assert.Single(reminders.Due([moved], Work, now, now, 15));
        moved = moved with { Start = now.AddSeconds(700), Cancelled = true };
        Assert.Empty(reminders.Due([moved], Work, now, now, 15));

        var fresh = new CalendarReminderLedger();
        Assert.Empty(fresh.Due([meeting], Work, now, now.AddSeconds(-301), 15));
        Assert.Empty(fresh.Due([meeting], new HashSet<string>(), now, now, 15));
    }

    [Fact]
    public void Delivered_reminder_survives_restart_and_ignores_all_day_declined_and_ended()
    {
        var now = Epoch1800;
        var meeting = Make("event", now, now.AddSeconds(1800));
        var ledger = new CalendarReminderLedger();
        Assert.Single(ledger.Due([meeting], Work, now, now, 0));
        Assert.Empty(Restore(ledger).Due([meeting], Work, now, now, 0));

        var fresh = new CalendarReminderLedger();
        Assert.Empty(fresh.Due([meeting with { AllDay = true }], Work, now, now, 0));
        Assert.Empty(fresh.Due([meeting with { Declined = true }], Work, now, now, 0));
        Assert.Empty(fresh.Due([meeting with { End = now }], Work, now, now, 0));
    }

    [Fact]
    public void Running_meeting_is_shown_again_until_joined_or_dismissed_and_snooze_delays_it()
    {
        var now = Epoch1800;
        var meeting = Make("m", now.AddSeconds(-600), now.AddSeconds(1200), Meet);
        var ledger = new CalendarReminderLedger();
        IEnumerable<string> Due(CalendarReminderLedger l, DateTimeOffset at) =>
            l.Due([meeting], Work, at, at, 0, repeatDuringMeeting: true).Select(m => m.Id);

        Assert.Empty(ledger.Due([meeting], Work, now, now, 0)); // Without the setting a meeting that started 10 minutes ago is not shown.
        Assert.Equal(["m"], Due(ledger, now));
        Assert.Empty(Due(ledger, now)); // Shown once per session.
        var restored = Restore(ledger);
        Assert.Equal(["m"], Due(restored, now)); // Shown again after relaunch while not joined or dismissed.
        ledger.ResetSession();
        Assert.Equal(["m"], Due(ledger, now)); // Shown again after wake or unlock.

        ledger.Snooze(meeting, now.AddSeconds(60));
        Assert.Empty(Due(ledger, now.AddSeconds(30)));
        Assert.Equal(["m"], Due(ledger, now.AddSeconds(61)));

        ledger.Acknowledge(meeting, now);
        ledger.ResetSession();
        Assert.Empty(Due(ledger, now.AddSeconds(90))); // Joined or dismissed meetings stay quiet.
        restored = Restore(ledger);
        Assert.Empty(Due(restored, now.AddSeconds(90)));
        meeting = meeting with { LastModified = now };
        Assert.Empty(Due(ledger, now.AddSeconds(90))); // An RSVP or note edit does not re-arm a dismissed meeting.
        meeting = meeting with { MeetingUrl = "https://meet.google.com/xyz-abcd-efg" };
        Assert.Equal(["m"], Due(ledger, now.AddSeconds(90))); // A new link re-arms it.

        var focus = Make("focus", now.AddSeconds(-600), now.AddSeconds(3600), title: "Focus time");
        var freshLedger = new CalendarReminderLedger();
        Assert.Empty(freshLedger.Due([focus], Work, now, now, 0, repeatDuringMeeting: true)); // Blocks without a link or attendees.
        focus = focus with { Attendees = [new CalendarAttendee { Name = "Olena", Email = "olena@example.com" }] };
        Assert.Equal(["focus"], freshLedger.Due([focus], Work, now, now, 0, repeatDuringMeeting: true).Select(m => m.Id));
    }

    [Fact]
    public void Heads_up_comes_once_before_the_start_and_dismissing_it_keeps_the_start_reminder()
    {
        var now = Epoch1800;
        var meeting = Make("m", now.AddSeconds(240), now.AddSeconds(2040), Meet);
        var ledger = new CalendarReminderLedger();
        IEnumerable<string> Early(CalendarReminderLedger l, DateTimeOffset at, int lead) =>
            l.DueEarly([meeting], Work, at, at, lead).Select(m => m.Id);

        Assert.Empty(Early(ledger, now.AddSeconds(-120), 5)); // Not before the lead time.
        Assert.Empty(Early(ledger, now, 0)); // Off.
        Assert.Equal(["m"], Early(ledger, now, 5));
        Assert.Empty(Early(ledger, now.AddSeconds(30), 5)); // Once per occurrence.
        Assert.Empty(Early(Restore(ledger), now.AddSeconds(30), 5)); // Also after relaunch.
        Assert.Equal(["m"], ledger.Due([meeting], Work, meeting.Start, meeting.Start, 0).Select(m => m.Id)); // The start reminder still comes.

        Assert.Empty(Early(new CalendarReminderLedger(), meeting.Start.AddSeconds(-59), 5)); // Under a minute: only the start reminder.
        var joined = new CalendarReminderLedger();
        joined.Acknowledge(meeting, now);
        Assert.Empty(Early(joined, now, 5)); // Joined already.
    }

    [Fact]
    public void Pending_reminders_merge_staggered_occurrences_and_prune_removed_events()
    {
        var now = Epoch1800;
        var a = Make("a", now, now.AddSeconds(600));
        var b = Make("b", now.AddSeconds(15), now.AddSeconds(900));

        Assert.Equal([a, b], ReminderMeetingRules.PendingReminders([a], [b], [a, b]));
        Assert.Equal([b], ReminderMeetingRules.PendingReminders([a], [b], [b]));
    }

    [Fact]
    public void Reminder_key_prints_the_start_as_swift_prints_a_double()
    {
        var meeting = Make("id", Epoch1800, Epoch1800.AddSeconds(60), Meet);

        Assert.Equal("id|1800000000.0", meeting.ReminderKey());
        Assert.Equal("id|1800000000.0|" + Meet, meeting.AcknowledgementKey());
    }
}
