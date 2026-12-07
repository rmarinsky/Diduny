using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Tests.Calendar.Reminders;

/// <summary>Test-local connection until stream A publishes its <c>FakeCalendarConnection</c>.</summary>
internal sealed class ReminderFakeConnection : ICalendarConnection
{
    public bool IsConnected { get; set; } = true;

    public List<CalendarMeeting> Meetings { get; } = [];

    public IReadOnlyList<CalendarMeeting> CurrentMeetings => Meetings;

    public DateTimeOffset? LastRead { get; set; }

    public event Action? Changed;

    public void RaiseChanged() => Changed?.Invoke();

    public Task<IReadOnlyList<CalendarMeeting>> ReadMeetingsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CalendarMeeting>>([.. Meetings.Where(m => m.End > from && m.Start < to)]);
}

internal sealed class ReminderClock(DateTimeOffset now) : IWallClock
{
    public DateTimeOffset UtcNow { get; set; } = now;
}

internal static class ReminderMeetings
{
    public static readonly DateTimeOffset Epoch1800 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    public static CalendarMeeting Make(string id, DateTimeOffset start, DateTimeOffset end, string? url = null, string calendar = "work", string? title = null) => new()
    {
        Id = id,
        CalendarId = calendar,
        Title = title ?? id,
        Start = start,
        End = end,
        MeetingUrl = url,
    };

    public static TimeZoneInfo Kyiv => TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "FLE Standard Time" : "Europe/Kiev");

    /// <summary>A local time in Kyiv as an instant (2026-10-<paramref name="day"/>).</summary>
    public static DateTimeOffset Kyiv2026(int month, int day, int hour, int minute)
    {
        var local = new DateTime(2026, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Kyiv.GetUtcOffset(local));
    }
}
