using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Engines.Switch;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Tests.Library;
using Xunit;

namespace Diduny.Win.Core.Tests.Batches;

// Port of: FileTranscriptionBatchServiceTests.test_fullImportDoesNotReuseTrimmedOrPreviouslyTrimmedTranscript and
// YouTubeRemoteMediaSourceTests.test_remoteDuplicateMatcher_… (DidunyTests/RemoteMediaTests.swift)
public sealed class LibraryBatchRecordingStoreTests : LibraryTestBase
{
    private static readonly RemoteMediaSourceMetadata Remote = new()
    {
        Provider = "youtube",
        MediaId = "trim-test",
        CanonicalUrl = "https://youtube.com/watch?v=trim-test",
        Title = "Whole",
    };

    [Fact]
    public async Task Full_import_does_not_reuse_trimmed_or_previously_trimmed_transcript()
    {
        using var library = new RecordingsLibrary(Paths, Options());
        await library.LoadAsync(TestContext.Current.CancellationToken);
        var original = Path.Combine(Root, "whole-source.wav");
        await File.WriteAllBytesAsync(original, [1, 2, 3, 4], TestContext.Current.CancellationToken);
        var identity = BatchItems.Identity(original);
        var id = await library.AddAsync([1, 2, 3, 4], new NewRecording
        {
            Type = RecordingType.FileTranscription,
            DurationSeconds = 100,
            TranscriptionText = "Whole transcript",
            SourceFileName = identity.FileName,
            SourceFileSizeBytes = identity.FileSizeBytes,
            RemoteSource = Remote,
        }, forceSave: true) ?? throw new InvalidOperationException("not saved");
        var store = new LibraryBatchRecordingStore(library);
        Assert.NotNull(store.CompletedDuplicate(identity));
        Assert.NotNull(store.CompletedDuplicate(Remote.Provider, Remote.MediaId));

        Assert.True(await library.UpdateTrimRangeAsync(id, new AudioTrimRange { StartSeconds = 10, EndSeconds = 40 }));
        Assert.Null(store.CompletedDuplicate(identity));
        Assert.Null(store.CompletedDuplicate(Remote.Provider, Remote.MediaId));
        Assert.Null(store.CompletedDuplicate(Remote, 100));

        await library.CompleteTranscriptionAsync(id, ProcessingStatus.Transcribed, "Selected transcript", null, TranscriptVersion.VersionKind.Local);
        Assert.True(await library.UpdateTrimRangeAsync(id, null));
        Assert.Null(store.CompletedDuplicate(identity));
        Assert.Null(store.CompletedDuplicate(Remote.Provider, Remote.MediaId));
        Assert.Null(store.CompletedDuplicate(Remote, 100));
    }

    [Fact]
    public void Remote_duplicate_matcher_prefers_provider_identity_and_supports_legacy_title_duration_fallback()
    {
        var source = new RemoteMediaSourceMetadata
        {
            Provider = YouTubeRemoteMediaSource.Provider,
            MediaId = "dQw4w9WgXcQ",
            CanonicalUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
            Title = "A Useful Video",
            ChannelName = "Channel",
        };
        var exact = RemoteRecording("different.mov", 10, source);
        var legacy = RemoteRecording("A Useful Video.mp4", 121.4, null);

        Assert.True(LibraryBatchRecordingStore.MatchesRemote(exact, source, 999));
        Assert.True(LibraryBatchRecordingStore.MatchesRemote(legacy, source, 120));
        Assert.False(LibraryBatchRecordingStore.MatchesRemote(legacy, source, 124));

        legacy = legacy with
        {
            Status = ProcessingStatus.Failed,
            TranscriptionText = null,
            SourceCaptionArtifacts = [BatchServiceTestSupport.Caption("Reusable captions", "en")],
        };
        Assert.True(LibraryBatchRecordingStore.MatchesRemote(legacy, source, 120));
    }

    /// <summary>Windows: a prepared WAV is stored as FLAC (Q98); a local result is a local version.</summary>
    [Fact]
    public async Task Saved_prepared_audio_is_flac_and_a_local_result_is_a_local_version()
    {
        using var library = new RecordingsLibrary(Paths, Options());
        await library.LoadAsync(TestContext.Current.CancellationToken);
        var wav = Path.Combine(Root, "prepared.wav");
        await File.WriteAllBytesAsync(wav, WavSlice.WavFile(Enumerable.Repeat((short)1000, 16000).ToArray()), TestContext.Current.CancellationToken);
        var store = new LibraryBatchRecordingStore(library);

        var id = await store.SavePreparedAudioAsync(wav, 1, new ImportedMediaIdentity("talk.mp4", 1234)) ?? throw new InvalidOperationException("not saved");
        await store.MarkProcessingAsync(id);
        await store.MarkCompletedAsync(id, new BatchTranscript("Hello"), new GeneratedTranscriptProvenance { Provider = "local" }, "local-whisper:ggml-small");

        var row = Assert.Single(library.Items);
        Assert.EndsWith(".flac", row.AudioFileName, StringComparison.Ordinal);
        Assert.NotNull(store.AudioFilePath(id));
        Assert.Equal(ProcessingStatus.Transcribed, row.Status);
        Assert.Equal("talk.mp4", row.SourceFileName);
        Assert.Equal(1234, row.SourceFileSizeBytes);
        var version = Assert.Single(row.ResolvedTranscriptHistory);
        Assert.Equal(TranscriptVersion.VersionKind.Local, version.Kind);
        Assert.Equal("local", version.Provider);
        Assert.NotNull(store.CompletedDuplicate(new ImportedMediaIdentity("TALK.mp4", 1234)));
    }

    private static Recording RemoteRecording(string sourceFileName, double duration, RemoteMediaSourceMetadata? remoteSource) => new()
    {
        Id = Guid.NewGuid(),
        CreatedAt = DateTimeOffset.UtcNow,
        Type = RecordingType.FileTranscription,
        AudioFileName = "audio.m4a",
        DurationSeconds = duration,
        FileSizeBytes = 10,
        Status = ProcessingStatus.Translated,
        TranscriptionText = "Existing",
        SourceFileName = sourceFileName,
        RemoteSource = remoteSource,
    };
}
