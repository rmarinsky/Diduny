namespace Diduny.Win.Core.Calendar;

/// <summary>
/// An in-memory <see cref="ICalendarConnection"/> for tests, DEV demos and the streams that build on the calendar
/// before a provider is registered (spec 12 section 14.2). Fake data only.
/// </summary>
public sealed class FakeCalendarConnection : ICalendarConnection
{
    private readonly List<CalendarMeeting> meetings = [];

    public event Action? Changed;

    public bool IsConnected { get; set; } = true;

    /// <summary>"Show agendas and people"; the automatic linker skips when off.</summary>
    public bool EventDetails { get; set; } = true;

    /// <summary>Selected calendar ids; empty means every calendar of <see cref="Meetings"/>.</summary>
    public HashSet<string> Selected { get; } = new(StringComparer.Ordinal);

    public DateTimeOffset? LastRead { get; set; }

    /// <summary>When set, <see cref="ReadMeetingsAsync"/> throws it.</summary>
    public CalendarReadException? ReadFailure { get; set; }

    /// <summary>Every range read, in order.</summary>
    public List<(DateTimeOffset From, DateTimeOffset To)> Reads { get; } = [];

    public IReadOnlyList<CalendarMeeting> Meetings => meetings;

    public IReadOnlyList<CalendarMeeting> CurrentMeetings => IsConnected && LastRead is not null ? [.. Visible().OrderBy(m => m.Start)] : [];

    public CalendarLinkerState LinkerState => new(IsConnected, EventDetails, Selected.Count == 0 ? [.. meetings.Select(m => m.CalendarId).Distinct()] : [.. Selected]);

    public void SetMeetings(IEnumerable<CalendarMeeting> values, DateTimeOffset? readAt = null)
    {
        meetings.Clear();
        meetings.AddRange(values);
        LastRead = readAt ?? DateTimeOffset.UtcNow;
        Changed?.Invoke();
    }

    public Task<IReadOnlyList<CalendarMeeting>> ReadMeetingsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        Reads.Add((from, to));
        if (ReadFailure is { } failure)
        {
            return Task.FromException<IReadOnlyList<CalendarMeeting>>(failure);
        }

        IReadOnlyList<CalendarMeeting> result = IsConnected ? [.. Visible().Where(m => m.End > from && m.Start < to)] : [];
        return Task.FromResult(result);
    }

    private IEnumerable<CalendarMeeting> Visible() => meetings.Where(m => Selected.Count == 0 || Selected.Contains(m.CalendarId));
}
