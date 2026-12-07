using Diduny.Win.Core.Calendar;

namespace Diduny.Win.Core.Tests.Calendar;

/// <summary>A provider over in-memory calendars and meetings, for the connection tests. Fake data only.</summary>
internal sealed class FakeCalendarProvider(CalendarProvider provider = CalendarProvider.Microsoft) : ICalendarProvider
{
    public CalendarProvider Provider { get; } = provider;

    public bool IsConfigured { get; set; } = true;

    /// <summary>The next account ConnectAsync returns.</summary>
    public CalendarAccount NextAccount { get; set; } = new(provider, "acct-1", "person@example.com", null);

    public Exception? ConnectFailure { get; set; }

    /// <summary>Raw calendar ids (without the account prefix) and whether each is editable.</summary>
    public List<(string Id, string Title, bool CanEdit, bool Birthdays, bool Subscribed)> CalendarRows { get; } = [("work", "Work", true, false, false)];

    /// <summary>Meetings by raw calendar id; their CalendarId is rewritten to the prefixed id on read.</summary>
    public List<(string RawCalendarId, CalendarMeeting Meeting)> MeetingRows { get; } = [];

    public Func<CalendarAccount, Exception?> ReadFailure { get; set; } = _ => null;

    /// <summary>When set, each read waits for it.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public List<IReadOnlyCollection<string>> Scopes { get; } = [];

    public List<CalendarAccount> Removed { get; } = [];

    public int Reads { get; private set; }

    public Task<CalendarAccount> ConnectAsync(CancellationToken cancellationToken) =>
        ConnectFailure is { } failure ? Task.FromException<CalendarAccount>(failure) : Task.FromResult(NextAccount);

    public Task RemoveAsync(CalendarAccount account, CancellationToken cancellationToken)
    {
        Removed.Add(account);
        return Task.CompletedTask;
    }

    public async Task<IReadOnlyList<CalendarInfo>> ListCalendarsAsync(CalendarAccount account, CancellationToken cancellationToken)
    {
        Reads++;
        ReadStarted.TrySetResult();
        if (Gate is { } gate)
        {
            await gate.Task;
        }

        if (ReadFailure(account) is { } failure)
        {
            throw failure;
        }

        return [.. CalendarRows.Select(r => new CalendarInfo(CalendarIds.CalendarId(account, r.Id), r.Title, account, null, r.CanEdit, r.Birthdays, r.Subscribed))];
    }

    public Task<IReadOnlyList<CalendarMeeting>> ReadMeetingsAsync(CalendarAccount account, IReadOnlyCollection<string> calendarIds, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        Scopes.Add([.. calendarIds]);
        if (ReadFailure(account) is { } failure)
        {
            return Task.FromException<IReadOnlyList<CalendarMeeting>>(failure);
        }

        IReadOnlyList<CalendarMeeting> result = [.. MeetingRows
            .Select(r => r.Meeting with { CalendarId = CalendarIds.CalendarId(account, r.RawCalendarId) })
            .Where(m => calendarIds.Contains(m.CalendarId) && m.End > from && m.Start < to)];
        return Task.FromResult(result);
    }
}
