namespace Diduny.Win.Core.Calendar;

/// <summary>
/// "Open in Calendar" (spec 12 section 2.6): the provider's web page of an event (Graph <c>webLink</c>, Google
/// <c>htmlLink</c>), kept in memory only so the <see cref="CalendarMeeting"/> JSON stays the Mac shape. Never log it.
/// </summary>
public interface ICalendarWebLinks
{
    string? WebLink(string meetingId);
}
