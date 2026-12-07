using System.Security.Cryptography;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Tests.Library.Trim;

// Port of: RecordingTrimTests (DidunyTests/RecordingTrimTests.swift), the 4 storage cases. The 5th case (selected
// export) is AudioRangeExporterTests in Diduny.Win.Native.Tests (Media Foundation).
public sealed class RecordingTrimTests : LibraryTestBase
{
    private static AudioTrimRange R(double start, double end) => new() { StartSeconds = start, EndSeconds = end };

    private static Guid SaveMeeting(RecordingsLibraryStorage storage, byte[] bytes, string? text) =>
        storage.SaveRecording(bytes, new NewRecording { Type = RecordingType.Meeting, DurationSeconds = 100, TranscriptionText = text }, forceSave: true)
        ?? throw new InvalidOperationException("not saved");

    [Fact]
    public void TrimPersistsWithoutChangingOriginalAndCanBeRestored()
    {
        var store = MakeStorage();
        byte[] bytes = [1, 2, 3, 4];
        var id = SaveMeeting(store, bytes, "Original");
        var hashBefore = SHA256.HashData(File.ReadAllBytes(store.AudioFilePath(store.Recordings[0])));
        var range = R(10, 40);
        Assert.True(store.UpdateTrimRange(id, range));
        var reopened = MakeStorage();
        var recording = reopened.Recordings.Single();
        Assert.Equal(range, recording.TrimRange);
        Assert.Equal(30, recording.EffectiveDurationSeconds);
        Assert.Equal(100, recording.DurationSeconds);
        Assert.Equal("Original", recording.TranscriptionText);
        Assert.Equal(bytes, File.ReadAllBytes(reopened.AudioFilePath(recording)));
        Assert.True(reopened.UpdateTrimRange(id, null));
        Assert.Null(MakeStorage().Recordings.Single().TrimRange);

        // 00-plan P7 exit check: "Restore original" gives the same bytes.
        Assert.Equal(hashBefore, SHA256.HashData(File.ReadAllBytes(reopened.AudioFilePath(recording))));
    }

    [Fact]
    public void InvalidRangesAndActiveStatesLeaveRecordingUnchanged()
    {
        var store = MakeStorage();
        var id = SaveMeeting(store, [1], null);
        foreach (var range in new[] { R(-1, 40), R(40, 40), R(40, 20), R(0, 101), R(double.NaN, 40), R(0, double.PositiveInfinity) })
        {
            Assert.False(store.UpdateTrimRange(id, range));
            Assert.Null(store.Recordings.Single().TrimRange);
        }

        Assert.True(store.UpdateTrimRange(id, R(0, 100)));
        Assert.Null(store.Recordings.Single().TrimRange);
        foreach (var status in new[] { ProcessingStatus.Recording, ProcessingStatus.NeedsRecovery, ProcessingStatus.Processing })
        {
            store.UpdateRecording(id, status);
            Assert.False(store.UpdateTrimRange(id, R(10, 40)));
        }
    }

    [Fact]
    public void FailedMetadataWriteRestoresSelectionAndTranscriptHistory()
    {
        var id = SaveMeeting(MakeStorage(), [1], "Original");
        var store = MakeStorage(Options(metadataWriter: (_, _) => false));
        var before = store.Recordings.Single();
        Assert.False(store.UpdateTrimRange(id, R(10, 40)));
        Assert.Same(before, store.Recordings.Single());
        var reread = MakeStorage().Recordings.Single();
        Assert.Null(reread.TrimRange);
        Assert.Null(reread.TranscriptHistory);
    }

    [Fact]
    public void TranscriptionVersionsKeepTheirSourceSelectionAfterRestore()
    {
        var store = MakeStorage();
        var id = SaveMeeting(store, [1], "Original");
        var range = R(10, 40);
        Assert.True(store.UpdateTrimRange(id, range));
        Assert.True(store.CompleteTranscription(id, ProcessingStatus.Transcribed, "Selected", null, TranscriptVersion.VersionKind.Local));
        Assert.True(store.UpdateTrimRange(id, null));
        var history = MakeStorage().Recordings.Single().ResolvedTranscriptHistory;
        Assert.Equal(["Original", "Selected"], history.Select(v => v.Text));
        Assert.Null(history[0].SourceTrimRange);
        Assert.Equal(range, history[1].SourceTrimRange);
    }
}
