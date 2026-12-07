using Diduny.Win.Core.Audio;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Session;

namespace Diduny.Win.Core.Tests.Presentation;

/// <summary>The library-backed Recordings rows (RecordingRowMapper).</summary>
public sealed class RecordingRowMapperTests
{
    private static readonly DateTimeOffset Created = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    private static Recording Make(ProcessingStatus status, RecordingType type = RecordingType.Voice, string? text = null) => new()
    {
        Id = Guid.NewGuid(),
        CreatedAt = Created,
        Type = type,
        AudioFileName = "a.flac",
        DurationSeconds = 12,
        FileSizeBytes = 100,
        Status = status,
        TranscriptionText = text,
    };

    [Fact]
    public void Transcribed_voice_row_carries_text_times_and_audio()
    {
        var row = RecordingRowMapper.ToRow(Make(ProcessingStatus.Transcribed, text: "hello"), hasPlayableAudio: true);

        Assert.Equal(RecordingRowKind.Voice, row.Kind);
        Assert.Equal(RecordingRowStatus.Transcribed, row.Status);
        Assert.Equal("hello", row.TranscriptText);
        Assert.Equal(Created.AddSeconds(12), row.EndedAt);
        Assert.Equal(12, row.DurationSeconds);
        Assert.True(row.HasPlayableAudio);
        Assert.False(row.Recovered);
        Assert.Equal(RecordingPrimaryAction.Copy, RecordingRowRules.PrimaryAction(row));
    }

    [Fact]
    public void Orphaned_recovery_row_is_needs_processing_with_the_recovered_badge()
    {
        var recording = Make(ProcessingStatus.NeedsRecovery) with { RecoverySource = RecoverySource.OrphanedSession, StatusDetail = "why" };

        var row = RecordingRowMapper.ToRow(recording, hasPlayableAudio: true);

        Assert.Equal(RecordingRowStatus.NeedsRecovery, row.Status);
        Assert.True(row.Recovered);
        Assert.Equal("why", row.StatusDetail);
        Assert.Equal(RecordingPrimaryAction.Hidden, RecordingRowRules.PrimaryAction(row));
    }

    [Fact]
    public void Failed_row_keeps_the_message_key_for_the_app_to_localize()
    {
        var recording = Make(ProcessingStatus.Failed) with { ErrorMessage = "Dictation_NetworkError", StatusDetail = "ignored" };

        var row = RecordingRowMapper.ToRow(recording, hasPlayableAudio: false);

        Assert.Equal("Dictation_NetworkError", row.ErrorMessage);
        Assert.True(RecordingRowMapper.IsMessageKey(row.ErrorMessage));
        Assert.False(RecordingRowMapper.IsMessageKey("Server text"));
        Assert.Null(row.StatusDetail);
        Assert.False(row.HasPlayableAudio);
        Assert.Equal(RecordingPrimaryAction.Transcribe, RecordingRowRules.PrimaryAction(row));
    }

    [Fact]
    public void Recording_row_is_never_playable()
    {
        Assert.False(RecordingRowMapper.ToRow(Make(ProcessingStatus.Recording), hasPlayableAudio: true).HasPlayableAudio);
    }

    [Fact]
    public void Rows_are_newest_first()
    {
        var old = Make(ProcessingStatus.Transcribed) with { CreatedAt = Created.AddDays(-1) };
        var recent = Make(ProcessingStatus.Transcribed);

        var rows = RecordingRowMapper.ToRows([old, recent], _ => true);

        Assert.Equal([recent.Id, old.Id], rows.Select(r => r.Id));
    }

    [Theory]
    [InlineData(RecordingType.Voice, RecordingRowKind.Voice)]
    [InlineData(RecordingType.Translation, RecordingRowKind.Translation)]
    [InlineData(RecordingType.Meeting, RecordingRowKind.Meeting)]
    [InlineData(RecordingType.MeetingTranslation, RecordingRowKind.MeetingTranslation)]
    [InlineData(RecordingType.FileTranscription, RecordingRowKind.FileTranscription)]
    public void Kinds_map_one_to_one(RecordingType type, RecordingRowKind kind) =>
        Assert.Equal(kind, RecordingRowMapper.Kind(type));

    [Fact]
    public void Every_status_maps_to_the_same_name() =>
        Assert.All(Enum.GetValues<ProcessingStatus>(), s => Assert.Equal(s.ToString(), RecordingRowMapper.Status(s).ToString()));

    [Fact]
    public void Stored_type_name_is_not_a_title()
    {
        var recording = Make(ProcessingStatus.Transcribed) with { Title = "Voice" };

        Assert.Null(RecordingRowMapper.ToRow(recording, true).Title);
        Assert.Equal("Standup", RecordingRowMapper.ToRow(recording with { Title = "Standup" }, true).Title);
    }

    [Fact]
    public void Meeting_row_carries_segments_chapters_and_the_cloud_source()
    {
        TimedTranscriptSegment[] segments = [new() { StartMilliseconds = 0, Speaker = "1", Text = "Hi." }];
        MeetingChapter[] chapters = [new() { Id = Guid.NewGuid(), TimestampSeconds = 5, Label = "Chapter 1", CreatedAt = Created }];
        var recording = Make(ProcessingStatus.Transcribed, RecordingType.Meeting, "Hi.") with
        {
            TranscriptSegments = segments,
            Chapters = chapters,
            ProcessedAt = Created.AddMinutes(1),
        };

        var row = RecordingRowMapper.ToRow(recording, true);

        Assert.Same(segments, row.Segments);
        Assert.Same(chapters, row.Chapters);
        Assert.Equal(TranscriptSourceKind.Cloud, row.TranscriptSource);
        Assert.Equal(Created.AddMinutes(1), row.ProcessedAt);
        Assert.Equal("[00:00] Speaker 1: Hi.", row.TranscriptText);
    }

    [Fact]
    public void Translation_row_carries_the_target_and_the_translation_source()
    {
        var recording = Make(ProcessingStatus.Translated, RecordingType.Translation, "Привіт.") with { TranslationTargetLanguageCode = "uk" };

        var row = RecordingRowMapper.ToRow(recording, true);

        Assert.Equal("uk", row.TranslationTarget);
        Assert.Equal(TranscriptSourceKind.Translation, row.TranscriptSource);
        Assert.Equal(Created, row.ProcessedAt);
    }

    [Fact]
    public void Local_provider_is_the_local_source() =>
        Assert.Equal(TranscriptSourceKind.Local, RecordingRowMapper.ToRow(Make(ProcessingStatus.Transcribed, text: "x") with
        {
            GeneratedTranscriptProvenance = new GeneratedTranscriptProvenance { Provider = "whisper-local" },
        }, true).TranscriptSource);
}

/// <summary>The Account page results from AuthService failures (AccountCallMapping).</summary>
public sealed class AccountCallMappingTests
{
    [Fact]
    public void Wrong_code_and_rate_limit_map_to_their_messages()
    {
        Assert.Equal(AccountCallResult.WrongCode, AccountCallMapping.FromException(new AuthException(AuthError.NotAuthenticated), verifying: true));
        Assert.Equal(AccountCallResult.WrongCode, AccountCallMapping.FromException(new AuthException(AuthError.InvalidOtp), verifying: true));
        Assert.Equal(AccountCallResult.TooManyAttempts, AccountCallMapping.FromException(new AuthException(AuthError.ServerError, 429), verifying: false));
        Assert.Equal(AccountCallResult.InvalidEmail, AccountCallMapping.FromException(new AuthException(AuthError.InvalidEmail), verifying: false));
    }

    [Fact]
    public void Other_failures_are_failed()
    {
        Assert.Equal(AccountCallResult.Failed, AccountCallMapping.FromException(new AuthException(AuthError.NotAuthenticated), verifying: false));
        Assert.Equal(AccountCallResult.Failed, AccountCallMapping.FromException(new AuthException(AuthError.ServerError, 500), verifying: true));
        Assert.Equal(AccountCallResult.Failed, AccountCallMapping.FromException(new HttpRequestException(), verifying: true));
        Assert.True(AccountCallMapping.IsExpected(new TimeoutException()));
        Assert.False(AccountCallMapping.IsExpected(new InvalidOperationException()));
    }

    [Fact]
    public void Usage_maps_unlimited_and_the_free_limit_fallback()
    {
        var usage = CloudUsage.From(new UsageResponse { IsWhitelisted = true, UsedHours = 1.5, UsedMs = 5_400_000 });

        Assert.True(usage.Unlimited);
        Assert.Equal(1.5, usage.UsedHours);
        Assert.Equal(CloudUsage.FreeLimitHours, usage.EffectiveLimitHours);
    }
}

/// <summary>100 ms chunks and the 50 ms meter windows of the microphone source (Pcm16Chunker).</summary>
public sealed class Pcm16ChunkerTests
{
    [Fact]
    public void Ten_ms_buffers_become_100_ms_chunks_in_order()
    {
        var chunker = new Pcm16Chunker();
        var chunks = new List<byte[]>();
        short next = 0;
        for (var i = 0; i < 25; i++)
        {
            var buffer = new short[160];
            for (var j = 0; j < buffer.Length; j++)
            {
                buffer[j] = next++;
            }

            chunker.Add(buffer, chunks.Add);
        }

        Assert.Equal(2, chunks.Count);
        Assert.All(chunks, c => Assert.Equal(Pcm16Chunker.ChunkSamples * 2, c.Length));
        var tail = chunker.Flush()!;
        Assert.Equal(1600, tail.Length);
        var all = chunks.Append(tail).SelectMany(c => c).ToArray();
        var samples = new short[all.Length / 2];
        Buffer.BlockCopy(all, 0, samples, 0, all.Length);
        Assert.Equal(Enumerable.Range(0, 4000).Select(i => (short)i), samples);
        Assert.Null(chunker.Flush());
    }

    [Fact]
    public void A_large_buffer_splits_into_several_chunks()
    {
        var chunker = new Pcm16Chunker();
        var chunks = new List<byte[]>();

        chunker.Add(new short[3500], chunks.Add);

        Assert.Equal(2, chunks.Count);
        Assert.Equal(300 * 2, chunker.Flush()!.Length);
    }

    [Fact]
    public void Level_comes_once_per_50_ms_with_the_loudest_buffer()
    {
        var chunker = new Pcm16Chunker();
        var levels = new List<float>();
        var quiet = new short[160];
        var loud = Enumerable.Repeat((short)16000, 160).ToArray();

        for (var i = 0; i < 10; i++)
        {
            chunker.Add(i == 2 ? loud : quiet, _ => { }, levels.Add);
        }

        Assert.Equal(2, levels.Count);
        Assert.Equal(AudioLevel.OfPcm16(loud), levels[0]);
        Assert.Equal(0, levels[1]);
    }
}
