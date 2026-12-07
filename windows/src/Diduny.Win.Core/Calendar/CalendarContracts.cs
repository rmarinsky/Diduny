using System.Text.Json.Serialization;

namespace Diduny.Win.Core.Calendar;

// Port of: CalendarAttendee.Response (Diduny/Core/Calendar/CalendarMeeting.swift)
[JsonConverter(typeof(JsonStringEnumConverter<CalendarResponse>))]
public enum CalendarResponse
{
    [JsonStringEnumMemberName("accepted")] Accepted,
    [JsonStringEnumMemberName("declined")] Declined,
    [JsonStringEnumMemberName("tentative")] Tentative,
    [JsonStringEnumMemberName("pending")] Pending,
    [JsonStringEnumMemberName("unknown")] Unknown,
}

// Port of: CalendarAttendee (Diduny/Core/Calendar/CalendarMeeting.swift)
public sealed record CalendarAttendee
{
    [JsonPropertyName("name")] public string? Name { get; init; }
    [JsonPropertyName("email")] public string? Email { get; init; }
    [JsonPropertyName("response")] public CalendarResponse Response { get; init; } = CalendarResponse.Unknown;
    [JsonPropertyName("isOrganizer")] public bool IsOrganizer { get; init; }
    [JsonPropertyName("isCurrentUser")] public bool IsCurrentUser { get; init; }
}

// Port of: CalendarMeeting (Diduny/Core/Calendar/CalendarMeeting.swift). JSON keys are the Mac Codable keys;
// dates use the recordings_metadata date format (LibraryJson). Always write cancelled, declined and allDay.
public sealed record CalendarMeeting
{
    [JsonPropertyName("id")] public required string Id { get; init; }
    [JsonPropertyName("calendarID")] public required string CalendarId { get; init; }
    [JsonPropertyName("title")] public required string Title { get; init; }
    [JsonPropertyName("start")] public required DateTimeOffset Start { get; init; }
    [JsonPropertyName("end")] public required DateTimeOffset End { get; init; }
    [JsonPropertyName("meetingURL")] public string? MeetingUrl { get; init; }
    [JsonPropertyName("cancelled")] public bool Cancelled { get; init; }
    [JsonPropertyName("declined")] public bool Declined { get; init; }
    [JsonPropertyName("allDay")] public bool AllDay { get; init; }
    [JsonPropertyName("notes")] public string? Notes { get; init; }
    [JsonPropertyName("location")] public string? Location { get; init; }
    [JsonPropertyName("attendees")] public IReadOnlyList<CalendarAttendee>? Attendees { get; init; }
    [JsonPropertyName("calendarTitle")] public string? CalendarTitle { get; init; }
    [JsonPropertyName("calendarColorRGB")] public uint? CalendarColorRgb { get; init; }
    [JsonPropertyName("eventIdentifier")] public string? EventIdentifier { get; init; }
    [JsonPropertyName("lastModified")] public DateTimeOffset? LastModified { get; init; }
    [JsonPropertyName("myResponse")] public CalendarResponse? MyResponse { get; init; }
}

public enum CalendarProvider { Microsoft, Google }

public sealed record CalendarAccount(CalendarProvider Provider, string AccountKey, string Email, string? DisplayName);

public sealed record CalendarInfo(string CalendarId, string Title, CalendarAccount Account, uint? ColorRgb, bool CanEdit, bool IsBirthdays, bool IsSubscribed);

public enum CalendarReadError { NotConfigured, Cancelled, SignInAgain, AdminConsentRequired, Throttled, Network, Other }

public sealed class CalendarReadException(CalendarReadError error, TimeSpan? retryAfter = null) : Exception(error.ToString())
{
    public CalendarReadError Error { get; } = error;

    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>One provider (Microsoft Graph or Google Calendar). Throws <see cref="CalendarReadException"/>.</summary>
public interface ICalendarProvider
{
    CalendarProvider Provider { get; }

    bool IsConfigured { get; }

    Task<CalendarAccount> ConnectAsync(CancellationToken cancellationToken);

    Task RemoveAsync(CalendarAccount account, CancellationToken cancellationToken);

    Task<IReadOnlyList<CalendarInfo>> ListCalendarsAsync(CalendarAccount account, CancellationToken cancellationToken);

    Task<IReadOnlyList<CalendarMeeting>> ReadMeetingsAsync(CalendarAccount account, IReadOnlyCollection<string> calendarIds, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);
}

/// <summary>Port of the reading side of CalendarConnection (Diduny/Core/Calendar/CalendarConnection.swift).</summary>
public interface ICalendarConnection
{
    bool IsConnected { get; }

    /// <summary>Meetings of the fresh snapshot (empty when stale), filtered by the selected calendars.</summary>
    IReadOnlyList<CalendarMeeting> CurrentMeetings { get; }

    DateTimeOffset? LastRead { get; }

    event Action? Changed;

    Task<IReadOnlyList<CalendarMeeting>> ReadMeetingsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);
}
