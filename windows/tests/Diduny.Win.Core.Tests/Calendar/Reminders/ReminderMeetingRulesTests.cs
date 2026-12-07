using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Calendar.Reminders;
using static Diduny.Win.Core.Tests.Calendar.Reminders.ReminderMeetings;

namespace Diduny.Win.Core.Tests.Calendar.Reminders;

// Stream B cases that CalendarMeetingTests (stream A's port of DidunyTests/CalendarMeetingTests.swift) does not hold:
// the short countdown, the meeting-ended prompt (Mac AppDelegate+Calendar) and the reminder settings over the blob.
public sealed class ReminderMeetingRulesTests
{
    [Fact]
    public void Short_countdown_reads_now_minutes_and_hours()
    {
        var start = Epoch1800;
        var meeting = Make("m", start, start.AddSeconds(1800));
        static string Text(string key) => key == "Calendar_Now" ? "Now" : key;

        Assert.Equal("Now", meeting.ShortCountdown(start, Text));
        Assert.Equal("12m", meeting.ShortCountdown(start.AddMinutes(-12), Text));
        Assert.Equal("1h", meeting.ShortCountdown(start.AddMinutes(-60), Text));
        Assert.Equal("1h 20m", meeting.ShortCountdown(start.AddMinutes(-80), Text));
    }

    [Fact]
    public void Meeting_ended_prompt_comes_once_per_recording_and_the_newer_end_wins()
    {
        var end = Epoch1800;
        var meeting = Make("m", end.AddSeconds(-1800), end);
        var id = Guid.NewGuid();
        var prompt = new MeetingEndedPrompt();
        var extended = meeting with { End = end.AddSeconds(1800) };

        Assert.Null(prompt.Due(true, id, meeting, [extended], false, end.AddSeconds(120)));
        Assert.Equal(extended, prompt.Due(true, id, meeting, [extended], false, end.AddSeconds(1900)));
        Assert.Null(prompt.Due(true, id, meeting, [extended], false, end.AddSeconds(2000)));
        Assert.Null(new MeetingEndedPrompt().Due(false, id, meeting, [], false, end.AddSeconds(600)));
        Assert.Null(new MeetingEndedPrompt().Due(true, id, meeting, [], true, end.AddSeconds(600))); // The call detector offers it.
        var called = new MeetingEndedPrompt();
        called.MarkOffered(id);
        Assert.Null(called.Due(true, id, meeting, [], false, end.AddSeconds(600)));
    }

    [Fact]
    public void Reminder_preferences_map_to_the_connection_blob_both_ways()
    {
        var configuration = new CalendarConfiguration();
        var preferences = new CalendarReminderPreferences
        {
            ReminderMinutes = 15,
            Style = CalendarReminderStyle.Window,
            RepeatDuringMeeting = false,
            RecordOnJoin = false,
            OpenInApps = true,
            BrowserKey = "Firefox-308046B0AF4A39CB",
            HideNames = true,
            ShowTomorrow = false,
            ShowWithoutLink = false,
            DisplayMinutes = 1440,
        };

        ConnectionReminderSettings.Apply(preferences, configuration);

        Assert.Equal(15, configuration.ReminderMinutes);
        Assert.True(configuration.Popup);
        Assert.False(configuration.FullScreen);
        Assert.Equal("Firefox-308046B0AF4A39CB", configuration.BrowserBundleId);
        Assert.Equal(preferences, ConnectionReminderSettings.From(configuration));
        Assert.Equal(new CalendarReminderPreferences(), ConnectionReminderSettings.From(new CalendarConfiguration())); // Same defaults.
    }
}
