using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Library.Day;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Presentation;

namespace Diduny.Win.Main.Pages.Recordings;

/// <summary>P7 C: the writes of the Recordings page beyond spec 05 (title, description, organize, attach).</summary>
public interface IRecordingsLibraryEditor
{
    /// <summary>Title and description; blank stores null (the derived name returns).</summary>
    Task<bool> UpdateDetailsAsync(Guid id, string title, string description);

    /// <summary>Project, tags, people and speaker names with the storage cleanup (spec 12 section 8.2).</summary>
    Task<bool> UpdateOrganizationAsync(Guid id, Func<Recording, Recording> change);

    /// <summary>Links the recording to the event (day view Attach and drag).</summary>
    Task<bool> AttachAsync(Guid id, CalendarMeeting meeting);

    /// <summary>Unlinks it and remembers the choice (<c>calendarLinkDeclined</c>), as Detach in the detail.</summary>
    Task<bool> DetachAsync(Guid id);
}

/// <summary>The row's library recording; demo rows without one get a stand-in built from the row.</summary>
public static class RecordingRowSource
{
    public static Recording Of(RecordingRowItem item) => item.Source ?? new Recording
    {
        Id = item.Id,
        CreatedAt = item.CreatedAt,
        EndedAt = item.EndedAt,
        Type = item.Kind switch
        {
            RecordingRowKind.Translation => RecordingType.Translation,
            RecordingRowKind.Meeting => RecordingType.Meeting,
            RecordingRowKind.MeetingTranslation => RecordingType.MeetingTranslation,
            RecordingRowKind.FileTranscription => RecordingType.FileTranscription,
            _ => RecordingType.Voice,
        },
        AudioFileName = string.Empty,
        DurationSeconds = item.DurationSeconds,
        FileSizeBytes = 0,
        Status = item.Status switch
        {
            RecordingRowStatus.Processing => ProcessingStatus.Processing,
            RecordingRowStatus.Transcribed => ProcessingStatus.Transcribed,
            RecordingRowStatus.Translated => ProcessingStatus.Translated,
            RecordingRowStatus.Failed => ProcessingStatus.Failed,
            RecordingRowStatus.PartiallyRecovered => ProcessingStatus.PartiallyRecovered,
            RecordingRowStatus.Recording => ProcessingStatus.Recording,
            RecordingRowStatus.NeedsRecovery => ProcessingStatus.NeedsRecovery,
            _ => ProcessingStatus.Unprocessed,
        },
        TranscriptionText = item.TranscriptText,
        TranscriptSegments = item.Segments,
        Title = item.Title,
        TranslationTargetLanguageCode = item.TranslationTarget,
    };
}

/// <summary>P7 C: the live library behind <see cref="IRecordingsLibraryEditor"/>.</summary>
public sealed class LibraryRecordingsEditor(RecordingsLibrary library) : IRecordingsLibraryEditor
{
    public Task<bool> UpdateDetailsAsync(Guid id, string title, string description) => library.UpdateDetailsAsync(id, title, description);

    public Task<bool> UpdateOrganizationAsync(Guid id, Func<Recording, Recording> change) => library.UpdateOrganizationAsync(id, change);

    // P7 C: integration swaps these two for stream B's LinkCalendarMeeting once A types Recording.CalendarMeeting.
    public async Task<bool> AttachAsync(Guid id, CalendarMeeting meeting)
    {
        var saved = await library.UpdateAsync(id, r => r with { CalendarMeeting = RecordingCalendar.ToJson(meeting), CalendarCandidates = null });
        Log.Ui.Info($"recording attach saved={saved}");
        return saved;
    }

    public async Task<bool> DetachAsync(Guid id)
    {
        var saved = await library.UpdateAsync(id, r => r with { CalendarMeeting = null, CalendarLinkDeclined = true });
        Log.Ui.Info($"recording detach saved={saved}");
        return saved;
    }
}

/// <summary>The --main-demo calendar: today's demo events (demo data only).</summary>
public sealed class DemoCalendarConnection : ICalendarConnection
{
    private readonly List<CalendarMeeting> meetings;

    public DemoCalendarConnection(DateTimeOffset now)
    {
        var today = DayTime.StartOfDay(now, TimeZoneInfo.Local);
        CalendarMeeting At(string id, string title, int hour, int minute, int minutes, uint color) => new()
        {
            Id = "demo:" + id,
            CalendarId = "demo:work",
            Title = title,
            Start = today.AddHours(hour).AddMinutes(minute),
            End = today.AddHours(hour).AddMinutes(minute + minutes),
            CalendarTitle = "Work",
            CalendarColorRgb = color,
        };
        meetings =
        [
            At("standup", "Team standup", 10, 0, 30, 0x3B82F6),
            At("review", "Design review", 13, 0, 60, 0xE0457B),
            At("office", "Office hours", 16, 30, 60, 0x10B981),
        ];
    }

    public bool IsConnected => true;

    public IReadOnlyList<CalendarMeeting> CurrentMeetings => meetings;

    public DateTimeOffset? LastRead => DateTimeOffset.Now;

    public event Action? Changed
    {
        add { }
        remove { }
    }

    public Task<IReadOnlyList<CalendarMeeting>> ReadMeetingsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyList<CalendarMeeting>>([.. meetings.Where(m => m.Start < to && m.End > from)]);
    }
}
