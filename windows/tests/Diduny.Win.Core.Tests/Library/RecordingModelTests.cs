using System.Text;
using System.Text.Json;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Tests.Library;

// Port of: RecordingModelMigrationTests (DidunyTests/RecordingModelMigrationTests.swift)
// Port of: TimedTranscriptRendererTests (DidunyTests/TimedTranscriptRendererTests.swift)
// Plus the spec 08 section 8 fixture round-trip and the JSON encoding rules of section 3.
// Skipped from RecordingModelMigrationTests:
//   test_processingStatus_switchIsExhaustive - a Swift compiler check; C# switch expressions on enums are not exhaustive.
//   test_meetingTranslationType_roundTripsAndUsesMeetingBucket: the clipboardCopyBehavior assertion (UI behavior, not ported).
public sealed class RecordingModelTests
{
    private const string LegacyJson = """
        [
          {
            "id": "12345678-1234-1234-1234-123456789ABC",
            "createdAt": "2025-11-01T10:00:00Z",
            "type": "meeting",
            "audioFileName": "12345678-1234-1234-1234-123456789ABC.wav",
            "durationSeconds": 3600.0,
            "fileSizeBytes": 675000000,
            "status": "transcribed",
            "transcriptionText": "Hello world.",
            "processedAt": "2025-11-01T11:00:00Z"
          }
        ]
        """;

    private static List<Recording> Decode(string json) => LibraryJson.Deserialize<List<Recording>>(Encoding.UTF8.GetBytes(json))!;

    private static Recording RoundTrip(Recording recording) =>
        LibraryJson.Deserialize<List<Recording>>(LibraryJson.Serialize(new List<Recording> { recording }))![0];

    private static Recording Make(RecordingType type, ProcessingStatus status, string? text = null) => new()
    {
        Id = Guid.NewGuid(),
        CreatedAt = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000),
        Type = type,
        AudioFileName = "a.flac",
        DurationSeconds = 120,
        FileSizeBytes = 42,
        Status = status,
        TranscriptionText = text,
    };

    [Fact]
    public void Fixture_decodes_and_encodes_back_to_the_same_JSON()
    {
        var json = File.ReadAllText(Fixture("recordings_metadata.example.json"));
        var decoded = Decode(json);

        Assert.Equal(5, decoded.Count);
        Assert.Equal(ProcessingStatus.Transcribed, decoded[0].Status);
        Assert.Equal("usb", decoded[0].SourceDevice!.TransportType);
        Assert.Equal("Budget", decoded[1].Chapters![0].Label);
        Assert.Equal("Olena Test", decoded[1].SpeakerNames!["Speaker 1"]);
        Assert.Equal(ProcessingStatus.NeedsRecovery, decoded[2].Status);
        Assert.Equal(string.Empty, decoded[2].AudioFileName);
        Assert.Equal("Weekly sync", decoded[3].CalendarMeeting!.Title);
        Assert.Equal("Weekly sync", decoded[3].SpecificTitle);
        Assert.Equal(Diduny.Win.Core.Calendar.CalendarResponse.Tentative, decoded[3].CalendarMeeting!.Attendees![1].Response);
        Assert.Null(decoded[3].CalendarCandidates);
        Assert.Equal(["Vendor call", "Design review"], decoded[4].CalendarCandidates!.Select(m => m.Title));
        Assert.Null(decoded[4].CalendarMeeting);

        JsonAssert.Equivalent(json, Encoding.UTF8.GetString(LibraryJson.Serialize(decoded)));
    }

    [Fact]
    public void Encoding_uses_uppercase_UUIDs_whole_second_UTC_dates_and_leaves_out_nulls()
    {
        var recording = Make(RecordingType.MeetingTranslation, ProcessingStatus.NeedsRecovery) with
        {
            Id = Guid.Parse("aabbccdd-aabb-ccdd-aabb-ccddaabbccdd"),
            CreatedAt = new DateTimeOffset(2026, 12, 3, 11, 41, 7, 654, TimeSpan.FromHours(2)),
            RecoverySource = RecoverySource.OrphanedSession,
        };

        var json = JsonDocument.Parse(LibraryJson.Serialize(recording)).RootElement;

        Assert.Equal("AABBCCDD-AABB-CCDD-AABB-CCDDAABBCCDD", json.GetProperty("id").GetString());
        Assert.Equal("2026-12-03T09:41:07Z", json.GetProperty("createdAt").GetString());
        Assert.Equal("meetingTranslation", json.GetProperty("type").GetString());
        Assert.Equal("needsRecovery", json.GetProperty("status").GetString());
        Assert.Equal("orphanedSession", json.GetProperty("recoverySource").GetString());
        Assert.False(json.TryGetProperty("transcriptionText", out _));
        Assert.False(json.TryGetProperty("endedAt", out _));
        Assert.False(json.TryGetProperty("hasAttachedAudio", out _));
    }

    [Fact]
    public void Unknown_keys_are_ignored_and_a_missing_required_key_fails()
    {
        var withUnknown = LegacyJson.Replace("\"status\"", "\"futureField\": {\"x\": 1}, \"status\"", StringComparison.Ordinal);
        Assert.Single(Decode(withUnknown));

        var withoutStatus = LegacyJson.Replace("\"status\": \"transcribed\",", string.Empty, StringComparison.Ordinal);
        Assert.ThrowsAny<JsonException>(() => Decode(withoutStatus));

        var unknownStatus = LegacyJson.Replace("\"transcribed\"", "\"exploded\"", StringComparison.Ordinal);
        Assert.ThrowsAny<JsonException>(() => Decode(unknownStatus));
    }

    [Fact]
    public void Calendar_fields_pass_through_a_round_trip()
    {
        const string json = """
            [{"id":"12345678-1234-1234-1234-123456789ABC","createdAt":"2025-11-01T10:00:00Z","type":"meeting",
              "audioFileName":"","durationSeconds":0,"fileSizeBytes":0,"status":"needsRecovery",
              "calendarMeeting":{"id":"e1","calendarID":"c1","title":"Sync","start":"2025-11-01T10:00:00Z","end":"2025-11-01T11:00:00Z","cancelled":false,"declined":false,"allDay":false,"attendees":[{"name":"A","response":"accepted","isOrganizer":true,"isCurrentUser":false}]},
              "calendarCandidates":[{"id":"e2","calendarID":"c1","title":"Other","start":"2025-11-01T10:00:00Z","end":"2025-11-01T11:00:00Z","cancelled":false,"declined":false,"allDay":false}],
              "calendarLinkDeclined":false,
              "remoteSource":{"provider":"youtube","mediaID":"x","canonicalURL":"https://example.test/v","title":"T"},
              "sourceCaptionArtifacts":[{"text":"c","languageCode":"uk","provenance":"youtubeAutomatic"}],
              "trimRange":{"startSeconds":1,"endSeconds":2}}]
            """;
        JsonAssert.Equivalent(json, Encoding.UTF8.GetString(LibraryJson.Serialize(Decode(json))));
        Assert.True(Decode(json)[0].IsYouTubeVideo);
    }

    [Fact]
    public void LegacyJson_decodesWithoutError() => Assert.Single(Decode(LegacyJson));

    [Fact]
    public void LegacyJson_newFieldsAreNil()
    {
        var recording = Decode(LegacyJson)[0];
        Assert.Null(recording.RecoverySource);
        Assert.Null(recording.TranslationTargetLanguageCode);
        Assert.Null(recording.SourceFileName);
        Assert.Null(recording.SourceFileSizeBytes);
        Assert.Null(recording.RemoteSource);
        Assert.Null(recording.SourceCaptionArtifacts);
        Assert.Null(recording.GeneratedTranscriptProvenance);
        Assert.Null(recording.TranscriptSegments);
        Assert.Null(recording.EndedAt);
        Assert.Null(recording.StatusDetail);
    }

    [Fact]
    public void LegacyJson_originalFieldsIntact()
    {
        var recording = Decode(LegacyJson)[0];
        Assert.Equal("12345678-1234-1234-1234-123456789ABC", recording.Id.ToString().ToUpperInvariant());
        Assert.Equal(RecordingType.Meeting, recording.Type);
        Assert.Equal("12345678-1234-1234-1234-123456789ABC.wav", recording.AudioFileName);
        Assert.Equal(3600.0, recording.DurationSeconds, 3);
        Assert.Equal(675_000_000, recording.FileSizeBytes);
        Assert.Equal(ProcessingStatus.Transcribed, recording.Status);
        Assert.Equal("Hello world.", recording.TranscriptionText);
    }

    // Port of: MeetingLiveLibraryRowTests.test_legacyJSON_endedAtIsNil
    [Fact]
    public void LegacyJson_resolvedEndedAtIsCreatedPlusDuration()
    {
        var recording = Decode(LegacyJson)[0];
        Assert.Equal(recording.CreatedAt.AddSeconds(3600), recording.ResolvedEndedAt);
    }

    [Fact]
    public void LegacyJson_surfacesScalarTranscriptAsHistoryWithoutDataLoss()
    {
        var recording = Decode(LegacyJson)[0];
        var version = Assert.Single(recording.ResolvedTranscriptHistory);
        Assert.Equal(recording.Id, version.Id);
        Assert.Equal(recording.ProcessedAt, version.CreatedAt);
        Assert.Equal(TranscriptVersion.VersionKind.Cloud, version.Kind);
        Assert.Equal("Hello world.", version.Text);
    }

    [Fact]
    public void RoundTrip_orphanedSession_partiallyRecovered()
    {
        var original = Make(RecordingType.Meeting, ProcessingStatus.PartiallyRecovered) with { RecoverySource = RecoverySource.OrphanedSession };
        var decoded = RoundTrip(original);
        Assert.Equal(original.Id, decoded.Id);
        Assert.Equal(ProcessingStatus.PartiallyRecovered, decoded.Status);
        Assert.Equal(RecoverySource.OrphanedSession, decoded.RecoverySource);
        Assert.Null(decoded.TranscriptionText);
    }

    [Fact]
    public void RoundTrip_preservesRemoteSourceAndSeparateTranscriptArtifacts()
    {
        var remote = new RemoteMediaSourceMetadata
        {
            Provider = RemoteMediaSourceMetadata.YouTubeProvider,
            MediaId = "dQw4w9WgXcQ",
            CanonicalUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
            Title = "A video",
            ChannelName = "A channel",
        };
        var captions = new TranscriptArtifact { Text = "Source caption text", LanguageCode = "uk", Provenance = TranscriptArtifact.ArtifactProvenance.YoutubeAutomatic };
        var segment = new TimedTranscriptSegment { StartMilliseconds = 1200, EndMilliseconds = 2300, Speaker = "1", Text = "Generated transcript" };
        var original = Make(RecordingType.FileTranscription, ProcessingStatus.Transcribed, "Generated transcript") with
        {
            RemoteSource = remote,
            SourceCaptionArtifacts = [captions],
            GeneratedTranscriptProvenance = new GeneratedTranscriptProvenance { Provider = "cloud" },
            TranscriptSegments = [segment],
        };

        var decoded = RoundTrip(original);
        Assert.Equal(remote, decoded.RemoteSource);
        Assert.Equal([captions], decoded.SourceCaptionArtifacts!);
        Assert.Equal("cloud", decoded.GeneratedTranscriptProvenance!.Provider);
        Assert.Equal([segment], decoded.TranscriptSegments!);
        Assert.Equal("Generated transcript", decoded.TranscriptionText);
    }

    [Fact]
    public void DisplayTranscriptText_includesStoredPhraseTimestamps()
    {
        var recording = Make(RecordingType.FileTranscription, ProcessingStatus.Transcribed, "First phrase. Later phrase.") with
        {
            TranscriptSegments =
            [
                new TimedTranscriptSegment { StartMilliseconds = 1200, EndMilliseconds = 2300, Text = "First phrase." },
                new TimedTranscriptSegment { StartMilliseconds = 3_661_000, EndMilliseconds = 3_662_000, Text = "Later phrase." },
            ],
        };
        Assert.Equal("[00:01] First phrase.\n\n[1:01:01] Later phrase.", recording.DisplayTranscriptText);
    }

    [Fact]
    public void DisplayTranscriptText_includesStoredSpeakerLabels()
    {
        var recording = Make(RecordingType.Meeting, ProcessingStatus.Transcribed, "Hello. Hi.") with
        {
            TranscriptSegments =
            [
                new TimedTranscriptSegment { StartMilliseconds = 1_200, EndMilliseconds = 2_300, Speaker = "1", Text = "Hello." },
                new TimedTranscriptSegment { StartMilliseconds = 4_500, EndMilliseconds = 5_100, Speaker = "2", Text = "Hi." },
            ],
        };
        Assert.Equal("[00:01] Speaker 1: Hello.\n\n[00:04] Speaker 2: Hi.", recording.DisplayTranscriptText);
        Assert.Equal("[00:01] Speaker 1: Hello.\n\n[00:04] Speaker 2: Hi.", recording.ResolvedTranscriptHistory[0].DisplayText);
    }

    [Fact]
    public void RoundTrip_nilRecoverySource_normalStop()
    {
        var decoded = RoundTrip(Make(RecordingType.Voice, ProcessingStatus.Transcribed, "Test text."));
        Assert.Equal(ProcessingStatus.Transcribed, decoded.Status);
        Assert.Null(decoded.RecoverySource);
    }

    [Fact]
    public void RoundTrip_importedSourceFileName()
    {
        var decoded = RoundTrip(Make(RecordingType.FileTranscription, ProcessingStatus.Transcribed, "Imported") with
        {
            SourceFileName = "Product walkthrough.mov",
            SourceFileSizeBytes = 81920,
        });
        Assert.Equal("Product walkthrough.mov", decoded.SourceFileName);
        Assert.Equal(81920, decoded.SourceFileSizeBytes);
    }

    [Fact]
    public void RoundTrip_preservesEditableDetailsAndTranscriptHistory()
    {
        var version = new TranscriptVersion
        {
            Id = Guid.NewGuid(),
            CreatedAt = DateTimeOffset.FromUnixTimeSeconds(1_700_100_100),
            Kind = TranscriptVersion.VersionKind.Translation,
            Provider = "cloud",
            SourceLanguageCode = "en",
            TargetLanguageCode = "es",
            Text = "Hola",
        };
        var decoded = RoundTrip(Make(RecordingType.FileTranscription, ProcessingStatus.Translated, "Hola") with
        {
            Title = "Customer interview",
            Description = "Onboarding research",
            TranscriptHistory = [version],
        });
        Assert.Equal("Customer interview", decoded.Title);
        Assert.Equal("Onboarding research", decoded.Description);
        Assert.Equal("Customer interview", decoded.CustomTitle);
        Assert.Equal([version], decoded.ResolvedTranscriptHistory);
    }

    [Fact]
    public void Stored_type_name_is_not_a_custom_title()
    {
        Assert.Null((Make(RecordingType.Meeting, ProcessingStatus.Transcribed) with { Title = "Зустріч" }).CustomTitle);
        Assert.Equal("Sync", (Make(RecordingType.Meeting, ProcessingStatus.Transcribed) with { Title = "Sync" }).CustomTitle);
    }

    [Fact]
    public void MeetingTranslationType_roundTripsAndUsesMeetingBucket()
    {
        var decoded = RoundTrip(Make(RecordingType.MeetingTranslation, ProcessingStatus.Translated, "Translated meeting.") with
        {
            TranslationTargetLanguageCode = "fr",
        });
        Assert.Equal(RecordingType.MeetingTranslation, decoded.Type);
        Assert.Equal("fr", decoded.TranslationTargetLanguageCode);
        Assert.True(decoded.Type.IsMeetingLike());
        Assert.True(decoded.Type.UsesTranslatedStatusWhenSavedWithText());
    }

    [Fact]
    public void RawValues_are_the_Swift_strings()
    {
        Assert.Equal(
            ["unprocessed", "processing", "transcribed", "translated", "failed", "partiallyRecovered", "recording", "needsRecovery"],
            Enum.GetValues<ProcessingStatus>().Select(s => s.RawValue()));
        Assert.Equal(
            ["voice", "translation", "meeting", "meetingTranslation", "fileTranscription"],
            Enum.GetValues<RecordingType>().Select(t => t.RawValue()));
        Assert.Equal(
            ["never", "days7", "days30", "days90", "year1", "forever"],
            Enum.GetValues<HistoryRetentionPolicy>().Select(p => p.RawValue()));
        Assert.Equal("\"orphanedSession\"", Encoding.UTF8.GetString(LibraryJson.Serialize(RecoverySource.OrphanedSession)));
    }

    [Fact]
    public void RecoveryFailureMessage_shows_only_while_recovery_is_pending()
    {
        var live = Make(RecordingType.Meeting, ProcessingStatus.Recording) with { StatusDetail = "Reconnecting" };
        Assert.Null(live.RecoveryFailureMessage);
        Assert.Equal("Reconnecting", (live with { Status = ProcessingStatus.NeedsRecovery }).RecoveryFailureMessage);
    }

    // MARK: - TimedTranscriptRendererTests

    private static TimedTranscriptSegment Segment(int start, string? speaker, string text) =>
        new() { StartMilliseconds = start, EndMilliseconds = start + 1000, Speaker = speaker, Text = text };

    [Fact]
    public void Render_includesTimestampsAndSpeakerLabels() => Assert.Equal(
        "[00:00] Speaker 1: Hello team.\n\n[01:05] Speaker 2: Hi there.",
        TimedTranscriptRenderer.Render([Segment(0, "1", "Hello team."), Segment(65_000, "2", "Hi there.")], "Hello team. Hi there."));

    // Windows rule (spec 11 section 6.3): only a bare number gets "Speaker "; local Me / Others stay as stored.
    [Theory]
    [InlineData("1", "Speaker 1")]
    [InlineData(" 12 ", "Speaker 12")]
    [InlineData("Speaker 3", "Speaker 3")]
    [InlineData("Me", "Me")]
    [InlineData("Others", "Others")]
    [InlineData("Я", "Я")]
    [InlineData("Інші", "Інші")]
    [InlineData("-1", "-1")]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void SpeakerLabel_prefixesOnlyABareNumber(string? speaker, string? expected) =>
        Assert.Equal(expected, Segment(0, speaker, "x").SpeakerLabel);

    [Fact]
    public void Render_showsMeAndOthersWithoutSpeakerPrefix() => Assert.Equal(
        "[00:00] Me: Hi.\n\n[00:05] Others: Hello.",
        TimedTranscriptRenderer.Render([Segment(0, "Me", "Hi."), Segment(5_000, "Others", "Hello.")], "Hi. Hello."));

    [Fact]
    public void Render_keepsProviderSuppliedSpeakerNameAsIs() => Assert.Equal(
        "[1:00:00] Speaker A: Wrapping up.",
        TimedTranscriptRenderer.Render([Segment(3_600_000, "Speaker A", "Wrapping up.")], "Wrapping up."));

    [Fact]
    public void Render_omitsSpeakerPrefixWhenDiarizationIsMissing() => Assert.Equal(
        "[00:02] Solo note.\n\n[00:04] Blank speaker.",
        TimedTranscriptRenderer.Render([Segment(2000, null, "Solo note."), Segment(4000, "   ", "Blank speaker.")], "x"));

    [Fact]
    public void Render_fallsBackToPlainTextWithoutSegments()
    {
        Assert.Equal("Plain transcript.", TimedTranscriptRenderer.Render(null, "Plain transcript."));
        Assert.Equal("Plain transcript.", TimedTranscriptRenderer.Render([], "Plain transcript."));
    }

    [Fact]
    public void TranscriptVersion_displayTextMatchesRenderedSegments()
    {
        var version = new TranscriptVersion
        {
            Id = Guid.NewGuid(),
            CreatedAt = DateTimeOffset.UtcNow,
            Kind = TranscriptVersion.VersionKind.Cloud,
            Text = "Hello team.",
            Segments = [Segment(0, "1", "Hello team.")],
        };
        Assert.Equal("[00:00] Speaker 1: Hello team.", version.DisplayText);
    }

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", name);
}
