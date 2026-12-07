using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Calendar.Reminders;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Detection;

namespace Diduny.Win.Core.Tests.Calendar.Reminders;

public sealed class CalendarMeetingRouteTests
{
    [Fact]
    public void Segment_keeps_starts_in_unless_the_pick_differs_from_what_is_shown()
    {
        Assert.Equal(MeetingSegment.Cloud, CalendarMeetingRoute.Segment(null, MeetingSegment.Cloud, showsThisPc: false));
        Assert.Equal(MeetingSegment.Cloud, CalendarMeetingRoute.Segment(false, MeetingSegment.Cloud, showsThisPc: false));
        Assert.Equal(MeetingSegment.ThisPc, CalendarMeetingRoute.Segment(true, MeetingSegment.Cloud, showsThisPc: false));
        Assert.Equal(MeetingSegment.RecordOnly, CalendarMeetingRoute.Segment(true, MeetingSegment.RecordOnly, showsThisPc: true));
        Assert.Equal(MeetingSegment.Cloud, CalendarMeetingRoute.Segment(false, MeetingSegment.RecordOnly, showsThisPc: true));
    }

    [Fact]
    public void Request_uses_the_meeting_defaults_and_the_local_pick()
    {
        var defaults = MeetingPromptDefaults.Standard;
        Assert.False(CalendarMeetingRoute.ShowsThisPc(defaults));
        Assert.Equal(new MeetingStartRequest(), CalendarMeetingRoute.Request(null, defaults));
        Assert.Equal(new MeetingStartRequest(Segment: MeetingSegment.ThisPc), CalendarMeetingRoute.Request(true, defaults));
        var local = defaults with { StartsIn = MeetingSegment.ThisPc };
        Assert.True(CalendarMeetingRoute.ShowsThisPc(local));
        Assert.Equal(new MeetingStartRequest(Segment: MeetingSegment.Cloud), CalendarMeetingRoute.Request(false, local));
    }

    [Fact]
    public void Silence_hold_holds_for_a_call_or_the_running_linked_event()
    {
        var calls = new FakeCalls();
        var start = ReminderMeetings.Epoch1800;
        CalendarMeeting? linked = ReminderMeetings.Make("a", start, start.AddMinutes(30));
        var now = start.AddMinutes(10);
        var hold = new CalendarSilenceHold(calls, () => linked, () => now);

        Assert.True(hold.IsCallActive);
        now = start.AddMinutes(45);
        Assert.False(hold.IsCallActive);
        calls.IsCallActive = true;
        Assert.True(hold.IsCallActive);
        calls.IsCallActive = false;
        linked = null;
        now = start.AddMinutes(10);
        Assert.False(hold.IsCallActive);
    }

    private sealed class FakeCalls : ICallActivity
    {
        public bool IsCallActive { get; set; }

        public event Action<CallEvent>? Changed
        {
            add { }
            remove { }
        }
    }
}
