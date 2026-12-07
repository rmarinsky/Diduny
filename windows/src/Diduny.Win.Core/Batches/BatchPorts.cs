using Diduny.Win.Core.Engines.Switch;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Meetings.Engine;

namespace Diduny.Win.Core.Batches;

// Port of: BatchTranscriptionDuplicate (Diduny/Core/Services/FileTranscriptionBatchService.swift)
public sealed record BatchTranscriptionDuplicate(
    Guid RecordingId, string? TranscriptionText, double DurationSeconds, IReadOnlyList<TranscriptArtifact> SourceCaptionArtifacts)
{
    public BatchTranscriptionDuplicate(Guid recordingId, string? transcriptionText, double durationSeconds)
        : this(recordingId, transcriptionText, durationSeconds, [])
    {
    }
}

// Port of: FileTranscriptionBatchRecordingStoring (Diduny/Core/Services/FileTranscriptionBatchService.swift)
/// <summary>The library rows a batch makes and reuses. Lookups read the current snapshot; writes are async.</summary>
public interface IBatchRecordingStore
{
    BatchTranscriptionDuplicate? CompletedDuplicate(ImportedMediaIdentity sourceIdentity);

    BatchTranscriptionDuplicate? CompletedDuplicate(string remoteProvider, string mediaId);

    BatchTranscriptionDuplicate? CompletedDuplicate(RemoteMediaSourceMetadata remoteMetadata, double durationSeconds);

    Task<Guid?> SavePreparedAudioAsync(string audioPath, double durationSeconds, ImportedMediaIdentity sourceIdentity);

    Task<Guid?> SavePreparedAudioAsync(
        string audioPath, double durationSeconds, RemoteMediaSourceMetadata remoteMetadata, IReadOnlyList<TranscriptArtifact> sourceCaptionArtifacts);

    /// <summary>The row's audio file when it exists on disk.</summary>
    string? AudioFilePath(Guid recordingId);

    Recording? StoredRecording(Guid recordingId);

    Task MarkProcessingAsync(Guid recordingId);

    Task MarkCompletedAsync(Guid recordingId, BatchTranscript transcript, GeneratedTranscriptProvenance? provenance, string? engine);

    Task MarkFailedAsync(Guid recordingId, string error);

    Task MarkUnprocessedAsync(Guid recordingId);

    Task UpdateSourceCaptionArtifactsAsync(Guid recordingId, IReadOnlyList<TranscriptArtifact> artifacts);
}

// Port of: AudioTrimService.prepareAudio(fileURL:range:) (Diduny/Core/Services/AudioTrimService.swift)
/// <summary>The audio the engine reads: a 16 kHz mono WAV, cut to the row's trim. Returns
/// <paramref name="audioPath"/> itself when nothing changes; any other path is a temporary copy the caller deletes.</summary>
public interface IBatchAudio
{
    Task<string> PrepareSelectedAsync(string audioPath, AudioTrimRange? range, CancellationToken cancellationToken);
}

/// <summary>
/// Windows: library rows keep FLAC (Q98) and the engines read 16 kHz WAV, so a stored row is decoded; a trim cuts it
/// by sample offset (<see cref="WavSlice"/>). Temporary copies go to <c>%TEMP%\Diduny\cut-&lt;uuid&gt;.wav</c>.
/// </summary>
public sealed class WavSelectionAudio : IBatchAudio
{
    public const int SampleRate = 16000;

    public async Task<string> PrepareSelectedAsync(string audioPath, AudioTrimRange? range, CancellationToken cancellationToken)
    {
        var isFlac = string.Equals(Path.GetExtension(audioPath), ".flac", StringComparison.OrdinalIgnoreCase);
        if (range is null && !isFlac)
        {
            return audioPath;
        }

        return await Task.Run(
            () =>
            {
                var wav = isFlac ? MeetingFlacReader.ReadAsWav(audioPath) : File.ReadAllBytes(audioPath);
                cancellationToken.ThrowIfCancellationRequested();
                if (range is { } selection)
                {
                    var start = (int)Math.Round(selection.StartSeconds * SampleRate);
                    var end = (int)Math.Round(selection.EndSeconds * SampleRate);
                    wav = WavSlice.Slice(wav, start, end) ?? throw new InvalidDataException("Empty selection.");
                }

                var directory = Path.Combine(Path.GetTempPath(), "Diduny");
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, $"cut-{Guid.NewGuid():N}.wav");
                File.WriteAllBytes(path, wav);
                return path;
            },
            cancellationToken).ConfigureAwait(true);
    }
}

/// <summary>The browser session the YouTube work uses. Null choice: none picked yet (the batch refuses URLs). A
/// choice with a null session is Windows' "No browser (public videos only)" (OPEN-QUESTION Q96).</summary>
public sealed record BrowserSessionChoice(BrowserSession? Session)
{
    public static readonly BrowserSessionChoice PublicAccess = new((BrowserSession?)null);
}
