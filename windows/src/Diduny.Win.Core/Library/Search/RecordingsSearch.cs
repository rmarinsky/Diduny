using System.Globalization;
using System.Runtime.CompilerServices;
using Diduny.Win.Core.Library.Day;

namespace Diduny.Win.Core.Library.Search;

// Port of: RecordingsSegment (Diduny/Features/RecordingsLibrary/RecordingsDay.swift)
/// <summary>The segments above the day. "Files and links" stays hidden until P9 (OPEN-QUESTION Q62).</summary>
public enum RecordingsSegment
{
    All,
    Meetings,
    Notes,
    FilesAndLinks,
}

// Port of: RecordingsLibraryView.RecordingTypeFilter, the menu cases (Diduny/Features/RecordingsLibrary/RecordingsLibraryView.swift)
/// <summary>Filters of the "More filters" menu. YouTube and Batches stay hidden until P9 (OPEN-QUESTION Q62).</summary>
public enum RecordingsMenuFilter
{
    HasTranslation,
    YouTube,
    Batches,
}

// Port of: CalendarFilterOption (Diduny/Core/Models/Recording.swift)
public sealed record CalendarFilterOption(string Id, string Title, uint? ColorRgb);

// Port of: Recording.matchesSearch / searchableText / matchesCalendars / calendarFilterOptions
// (Diduny/Core/Models/Recording.swift) and the segment and menu filters of RecordingsLibraryView.
public static class RecordingsSearch
{
    private static readonly ConditionalWeakTable<Recording, Indexed> Index = [];

    public static bool Matches(this RecordingsSegment segment, Recording recording) => segment switch
    {
        RecordingsSegment.All => true,
        RecordingsSegment.Meetings => recording.Type.IsMeetingLike(),
        RecordingsSegment.Notes => recording.Type is RecordingType.Voice or RecordingType.Translation,
        _ => recording.Type == RecordingType.FileTranscription,
    };

    public static bool Matches(this RecordingsMenuFilter filter, Recording recording) => filter switch
    {
        RecordingsMenuFilter.HasTranslation => recording.TranslationTargetLanguageCode is not null
            || recording.Type is RecordingType.Translation or RecordingType.MeetingTranslation,
        RecordingsMenuFilter.YouTube => recording.IsYouTubeVideo,
        _ => false,
    };

    /// <summary>Port of: Recording.specificTitle: own title, else the linked meeting's title, else the media title or file name.</summary>
    public static string? SpecificTitle(Recording recording)
    {
        var meetingTitle = RecordingCalendar.Meeting(recording)?.Title;
        return recording.CustomTitle
            ?? (string.IsNullOrWhiteSpace(meetingTitle) ? null : meetingTitle)
            ?? recording.RemoteSource?.Title
            ?? recording.SourceFileName;
    }

    /// <summary>Port of: Recording.displayTitle. <paramref name="typeName"/> is the localized type name (<c>libraryDisplayName</c>).</summary>
    public static string DisplayTitle(Recording recording, string typeName) => SpecificTitle(recording) ?? typeName;

    /// <summary>
    /// Every searchable field, lowercased, joined with NUL so a query never matches across two fields. Cached per
    /// recording instance; a changed row is a new instance, so the cache follows <c>RecordingsLibrary.Changed</c>.
    /// </summary>
    public static string SearchableText(Recording recording, string typeName)
    {
        var cached = Index.GetValue(recording, _ => new Indexed());
        lock (cached)
        {
            if (cached.TypeName != typeName || cached.Text is null)
            {
                cached.TypeName = typeName;
                cached.Text = Build(recording, typeName);
            }

            return cached.Text;
        }
    }

    public static bool Matches(string searchableText, string query)
    {
        var trimmed = query.Trim().ToLowerInvariant();
        return trimmed.Length == 0 || searchableText.Contains(trimmed, StringComparison.Ordinal);
    }

    public static bool MatchesSearch(Recording recording, string query, string typeName) =>
        Matches(SearchableText(recording, typeName), query);

    /// <summary>No calendar chosen shows every recording; otherwise only recordings linked to a chosen calendar.</summary>
    public static bool MatchesCalendars(Recording recording, IReadOnlySet<string> calendarIds) =>
        calendarIds.Count == 0 || (RecordingCalendar.Meeting(recording) is { } meeting && calendarIds.Contains(meeting.CalendarId));

    /// <summary>One option per calendar of a linked recording, sorted by title. <paramref name="fallbackTitle"/> = "Calendar".</summary>
    public static IReadOnlyList<CalendarFilterOption> CalendarFilterOptions(IEnumerable<Recording> recordings, string fallbackTitle, CultureInfo? culture = null)
    {
        var options = new Dictionary<string, CalendarFilterOption>(StringComparer.Ordinal);
        foreach (var meeting in recordings.Select(RecordingCalendar.Meeting).OfType<Calendar.CalendarMeeting>())
        {
            options.TryAdd(meeting.CalendarId, new CalendarFilterOption(meeting.CalendarId, meeting.CalendarTitle ?? fallbackTitle, meeting.CalendarColorRgb));
        }

        var compare = (culture ?? CultureInfo.CurrentCulture).CompareInfo;
        return [.. options.Values.Order(Comparer<CalendarFilterOption>.Create((a, b) =>
            compare.Compare(a.Title, b.Title, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering)))];
    }

    private static string Build(Recording recording, string typeName)
    {
        var meeting = RecordingCalendar.Meeting(recording);
        var fields = new List<string?>
        {
            DisplayTitle(recording, typeName), typeName, recording.Description, recording.SourceFileName,
            recording.RemoteSource?.ChannelName, recording.RemoteSource?.Description,
            meeting?.Title, meeting?.Notes, meeting?.Location, meeting?.CalendarTitle, recording.Project,
        };
        foreach (var attendee in meeting?.Attendees ?? [])
        {
            fields.Add(attendee.Name);
            fields.Add(attendee.Email);
        }

        fields.AddRange(recording.Tags ?? []);
        fields.AddRange(recording.People ?? []);
        fields.AddRange(recording.SpeakerNames?.Values ?? []);
        fields.AddRange(recording.ResolvedTranscriptHistory.Select(v => v.Text));
        return string.Join('\0', fields.OfType<string>().Select(f => f.ToLowerInvariant()));
    }

    private sealed class Indexed
    {
        public string? TypeName { get; set; }

        public string? Text { get; set; }
    }
}
