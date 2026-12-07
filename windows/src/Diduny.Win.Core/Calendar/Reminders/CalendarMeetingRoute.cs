using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Detection;

namespace Diduny.Win.Core.Calendar.Reminders;

// Port of: RunTimeRouting.calendarSegment and calendarShowsThisMac (Diduny/Core/Providers/RunTimeRouting.swift:122-131)
/// <summary>
/// The segment a calendar meeting starts in (spec 12 section 4.3): Settings › Modes › Meeting "Starts in", unless the
/// start reminder's "Change" picked the other one for this meeting only. OPEN-QUESTION (P5 8.4): the Mac
/// <c>modeDefaults.calendarStart</c> is not ported (<c>ModeDefaults</c>), so "Starts in" is the meeting's.
/// </summary>
public static class CalendarMeetingRoute
{
    /// <summary>Port of: calendarShowsThisMac: the "Starts in" engine runs on this PC.</summary>
    public static bool ShowsThisPc(MeetingPromptDefaults defaults)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        return defaults.StartsIn != MeetingSegment.RecordOnly && MeetingEngineIds.IsLocal(defaults.Engine(defaults.StartsIn));
    }

    /// <summary>Port of: calendarSegment: a pick that matches what is shown keeps "Starts in".</summary>
    public static MeetingSegment Segment(bool? localOverride, MeetingSegment startsIn, bool showsThisPc) =>
        localOverride is not { } local || local == showsThisPc ? startsIn : local ? MeetingSegment.ThisPc : MeetingSegment.Cloud;

    /// <summary>The start request of a calendar meeting.</summary>
    public static MeetingStartRequest Request(bool? localOverride, MeetingPromptDefaults defaults)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        var segment = Segment(localOverride, defaults.StartsIn, ShowsThisPc(defaults));
        return segment == defaults.StartsIn ? new MeetingStartRequest() : new MeetingStartRequest(Segment: segment);
    }
}

/// <summary>
/// The meeting silence hold of spec 12 section 4.5 (Q2) as the controller's <see cref="ICallActivity"/>: a detected
/// call, or the linked calendar event still running (<see cref="CalendarMeetingRules.SilenceStopHeld"/>), holds the
/// silence stop. Changes come from the call detector.
/// </summary>
public sealed class CalendarSilenceHold(ICallActivity calls, Func<CalendarMeeting?> linkedMeeting, Func<DateTimeOffset> now) : ICallActivity
{
    public event Action<CallEvent>? Changed
    {
        add => calls.Changed += value;
        remove => calls.Changed -= value;
    }

    public bool IsCallActive => CalendarMeetingRules.SilenceStopHeld(linkedMeeting(), calls.IsCallActive, now());
}
