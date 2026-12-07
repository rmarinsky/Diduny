using Diduny.Win.Core.Calendar;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Library.Day;
using Diduny.Win.Core.Library.Search;

namespace Diduny.Win.Core.Tests.Library;

// Port of: RecordingsLibraryFilterTests (DidunyTests/RecordingsLibraryFilterTests.swift), the search, has-translation
// and calendar-filter cases. The files, YouTube, batches, batch composer and persisted-library cases wait for P9
// (OPEN-QUESTION Q62) or test SwiftUI controllers.
public sealed class RecordingsLibraryFilterTests
{
    private static Recording Make(RecordingType type = RecordingType.FileTranscription) => new()
    {
        Id = Guid.NewGuid(),
        CreatedAt = DateTimeOffset.UtcNow,
        Type = type,
        AudioFileName = "video.m4a",
        DurationSeconds = 120,
        FileSizeBytes = 42,
        Status = ProcessingStatus.Transcribed,
        TranscriptionText = "Transcript",
        SourceFileName = "Video",
    };

    [Fact]
    public void HasTranslationMatchesAttachedTranslationArtifact()
    {
        var recording = Make();
        Assert.False(RecordingsMenuFilter.HasTranslation.Matches(recording));
        Assert.True(RecordingsMenuFilter.HasTranslation.Matches(recording with { TranslationTargetLanguageCode = "en" }));
        Assert.True(RecordingsMenuFilter.HasTranslation.Matches(Make(RecordingType.Translation)));
        Assert.True(RecordingsMenuFilter.HasTranslation.Matches(Make(RecordingType.MeetingTranslation)));
        Assert.False(RecordingsMenuFilter.HasTranslation.Matches(Make(RecordingType.Meeting)));
    }

    [Fact]
    public void MeetingSearchMatchesPeopleEmailsAgendaAndWordsSaid()
    {
        var meeting = new CalendarMeeting
        {
            Id = "e",
            CalendarId = "work",
            Title = "Neovolta: BA AI Automation",
            Start = DateTimeOffset.UtcNow,
            End = DateTimeOffset.UtcNow.AddMinutes(30),
            CalendarTitle = "Work",
            Notes = "Scope the automation pilot",
            Location = "Room 4",
            Attendees = [new CalendarAttendee { Name = "Olena Kovalenko", Email = "olena.k@neovolta.com", Response = CalendarResponse.Accepted }],
        };
        var recording = Make(RecordingType.Meeting) with
        {
            TranscriptionText = "we agreed to ship the pilot on Friday",
            CalendarMeeting = RecordingCalendar.ToJson(meeting),
        };
        foreach (var query in new[] { "olena", "KOVALENKO", "olena.k@neovolta", "neovolta: ba", "automation pilot", "room 4", "ship the pilot" })
        {
            Assert.True(RecordingsSearch.MatchesSearch(recording, query, "Meeting"), query);
        }

        Assert.False(RecordingsSearch.MatchesSearch(recording, "taras", "Meeting"));
        Assert.True(RecordingsSearch.MatchesSearch(recording, string.Empty, "Meeting"));
    }

    [Fact]
    public void CalendarFilterListsCalendarsOfLinkedRecordingsAndNarrowsResults()
    {
        Recording Linked(string id, string title) => Make(RecordingType.Meeting) with
        {
            CalendarMeeting = RecordingCalendar.ToJson(new CalendarMeeting
            {
                Id = id + "-event",
                CalendarId = id,
                Title = title,
                Start = DateTimeOffset.UtcNow,
                End = DateTimeOffset.UtcNow.AddMinutes(10),
                CalendarTitle = title,
                CalendarColorRgb = 0x112233,
            }),
        };
        Recording work = Linked("work", "Work"), training = Linked("training", "Training"), work2 = Linked("work", "Work");
        var unlinked = Make(RecordingType.Meeting);
        var options = RecordingsSearch.CalendarFilterOptions([work, training, unlinked, work2], "Calendar");
        Assert.Equal(["training", "work"], options.Select(o => o.Id)); // sorted by name, one per calendar
        Assert.Equal(0x112233u, options[0].ColorRgb);
        HashSet<string> none = [], onlyWork = ["work"];
        Assert.True(RecordingsSearch.MatchesCalendars(work, none)); // no calendar chosen shows everything
        Assert.True(RecordingsSearch.MatchesCalendars(unlinked, none));
        Assert.True(RecordingsSearch.MatchesCalendars(work, onlyWork));
        Assert.False(RecordingsSearch.MatchesCalendars(training, onlyWork));
        Assert.False(RecordingsSearch.MatchesCalendars(unlinked, onlyWork));
    }

    // Windows: spec 12 section 8.1 acceptance cases.

    [Fact]
    public void SearchFindsAWordThatIsOnlyInAnOlderTranscriptVersion()
    {
        var recording = Make(RecordingType.Voice) with
        {
            TranscriptionText = "newest text",
            TranscriptHistory =
            [
                new TranscriptVersion { Id = Guid.NewGuid(), CreatedAt = DateTimeOffset.UtcNow.AddHours(-1), Kind = TranscriptVersion.VersionKind.Cloud, Text = "the old pineapple draft" },
                new TranscriptVersion { Id = Guid.NewGuid(), CreatedAt = DateTimeOffset.UtcNow, Kind = TranscriptVersion.VersionKind.Local, Text = "newest text" },
            ],
        };
        Assert.True(RecordingsSearch.MatchesSearch(recording, "Pineapple", "Voice"));
    }

    [Fact]
    public void SearchCoversOrganizeFieldsAndNeverMatchesAcrossFields()
    {
        var recording = Make(RecordingType.Meeting) with
        {
            Title = "Budget",
            Description = "With finance",
            Project = "Apollo",
            Tags = ["q3"],
            People = ["Taras"],
            SpeakerNames = new Dictionary<string, string> { ["Speaker 1"] = "Olena" },
        };
        foreach (var query in new[] { "budget", "finance", "apollo", "Q3", "taras", "olena", "  video  " })
        {
            Assert.True(RecordingsSearch.MatchesSearch(recording, query, "Meeting"), query);
        }
    }

    [Fact]
    public void SearchIndexFollowsAChangedRow()
    {
        var recording = Make(RecordingType.Voice);
        Assert.False(RecordingsSearch.MatchesSearch(recording, "zebra", "Voice"));
        Assert.True(RecordingsSearch.MatchesSearch(recording with { Description = "zebra" }, "zebra", "Voice"));
    }
}
