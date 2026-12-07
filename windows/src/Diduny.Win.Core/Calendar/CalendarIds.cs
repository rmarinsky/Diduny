using System.Globalization;

namespace Diduny.Win.Core.Calendar;

/// <summary>
/// Provider-prefixed ids (spec 12 section 2.3). OPEN-QUESTION Q54: <c>ms:&lt;accountKey&gt;:&lt;id&gt;</c> and
/// <c>google:&lt;accountKey&gt;:&lt;id&gt;</c>; an event id is <c>&lt;calendarID&gt;/&lt;series or event id&gt;/&lt;occurrence&gt;</c>.
/// </summary>
public static class CalendarIds
{
    public static string Prefix(CalendarProvider provider) => provider == CalendarProvider.Microsoft ? "ms" : "google";

    public static string CalendarId(CalendarAccount account, string rawId) => Prefix(account.Provider) + ":" + account.AccountKey + ":" + rawId;

    /// <summary>The provider's own calendar id, when <paramref name="calendarId"/> belongs to <paramref name="account"/>.</summary>
    public static string? RawCalendarId(CalendarAccount account, string calendarId)
    {
        var prefix = Prefix(account.Provider) + ":" + account.AccountKey + ":";
        return calendarId.StartsWith(prefix, StringComparison.Ordinal) ? calendarId[prefix.Length..] : null;
    }

    public static bool BelongsTo(CalendarAccount account, string calendarId) => RawCalendarId(account, calendarId) is not null;

    /// <summary>An occurrence part: epoch seconds of the original start for a recurring instance, else <c>single</c>.</summary>
    public static string Occurrence(DateTimeOffset? originalStart) =>
        originalStart is { } start ? start.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) : "single";

    public static string EventId(string calendarId, string seriesOrEventId, string occurrence) => calendarId + "/" + seriesOrEventId + "/" + occurrence;
}

// Port of: CalendarChoice.suggested / detailLabel (Diduny/Core/Calendar/CalendarConnection.swift)
public static class CalendarSuggestion
{
    // Exchange can expose these as ordinary editable calendars.
    private static readonly HashSet<string> ServiceNames = new(StringComparer.Ordinal)
    {
        "birthdays", "holidays", "дні народження", "свята", "свята (україна)", "свята в україні",
    };

    /// <summary>Selected after the first connect of an account (section 2.5).</summary>
    public static bool Suggested(CalendarInfo calendar) =>
        !calendar.IsBirthdays && !calendar.IsSubscribed && calendar.CanEdit && !IsServiceName(calendar.Title);

    public static bool IsServiceName(string title) => ServiceNames.Contains(title.Trim().ToLowerInvariant());

    /// <summary>The detail line resource key: Birthday, Subscribed, Read-only or Editable calendar.</summary>
    public static string DetailKey(CalendarInfo calendar) =>
        calendar.IsBirthdays ? "Calendar_BirthdayCalendar"
        : calendar.IsSubscribed ? "Calendar_SubscribedCalendar"
        : !calendar.CanEdit ? "Calendar_ReadOnlyCalendar"
        : "Calendar_EditableCalendar";
}
