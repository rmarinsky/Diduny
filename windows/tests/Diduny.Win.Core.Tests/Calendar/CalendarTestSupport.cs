using System.Globalization;
using System.Xml.Linq;
using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Calendar;

/// <summary>Calendar test helpers: the English resource strings and meeting builders. Fake data only.</summary>
internal static class CalendarTestSupport
{
    private static readonly Lazy<Dictionary<string, string>> English = new(() =>
    {
        var path = Path.Combine(Path.GetDirectoryName(SharedFiles.Path("x"))!, "..", "windows", "src", "Diduny.Win", "Strings", "en-US", "Resources.resw");
        return XDocument.Load(path).Root!.Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string)d.Element("value")!);
    });

    public static CultureInfo Culture { get; } = CultureInfo.GetCultureInfo("en-US");

    public static string Text(string key) => English.Value[key];

    public static string Format(string key, params object[] args) => string.Format(Culture, Text(key), args);

    public static TimeZoneInfo Kyiv { get; } = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "FLE Standard Time" : "Europe/Kyiv");

    public static DateTimeOffset Epoch(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds);

    /// <summary>A local time in <paramref name="zone"/> as an instant.</summary>
    public static DateTimeOffset At(TimeZoneInfo zone, int year, int month, int day, int hour, int minute)
    {
        var local = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }

    public static CalendarMeeting Meeting(string id, DateTimeOffset start, DateTimeOffset end, string? url = null, string calendarId = "work") => new()
    {
        Id = id,
        CalendarId = calendarId,
        Title = id,
        Start = start,
        End = end,
        MeetingUrl = url,
    };

    public static HashSet<string> Work { get; } = new(StringComparer.Ordinal) { "work" };

    public static HashSet<string> None { get; } = new(StringComparer.Ordinal);
}
