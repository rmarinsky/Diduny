using System.Globalization;
using System.Text;
using Diduny.Win.Core.Audio;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Batches;

// Port of: LiveFileTranscriptionBatchRecordingStore (Diduny/Core/Services/FileTranscriptionBatchService.swift)
/// <summary>
/// The batch's rows in the recordings library. Lookups read the library snapshot; writes go through its serial queue.
/// A prepared WAV is saved as FLAC (Q98). Only rows that cover the full source are reused as duplicates.
/// </summary>
public sealed class LibraryBatchRecordingStore(RecordingsLibrary library) : IBatchRecordingStore
{
    public Recording? StoredRecording(Guid recordingId) => library.Items.FirstOrDefault(r => r.Id == recordingId);

    public BatchTranscriptionDuplicate? CompletedDuplicate(ImportedMediaIdentity sourceIdentity)
    {
        ArgumentNullException.ThrowIfNull(sourceIdentity);
        if (sourceIdentity.FileSizeBytes is not { } size)
        {
            return null;
        }

        var recording = library.Items.FirstOrDefault(r =>
            r.Type == RecordingType.FileTranscription
            && RepresentsFullSource(r)
            && r.Status is ProcessingStatus.Transcribed or ProcessingStatus.Translated
            && string.Equals(r.SourceFileName, sourceIdentity.FileName, StringComparison.CurrentCultureIgnoreCase)
            && r.SourceFileSizeBytes == size
            && !string.IsNullOrEmpty(r.TranscriptionText));
        return recording is null ? null : new BatchTranscriptionDuplicate(recording.Id, recording.TranscriptionText, recording.DurationSeconds);
    }

    public BatchTranscriptionDuplicate? CompletedDuplicate(string remoteProvider, string mediaId)
    {
        var recording = library.Items.FirstOrDefault(r =>
            RepresentsFullSource(r)
            && r.RemoteSource?.Provider == remoteProvider
            && r.RemoteSource?.MediaId == mediaId
            && HasReusableArtifact(r));
        return recording is null ? null : Duplicate(recording);
    }

    public BatchTranscriptionDuplicate? CompletedDuplicate(RemoteMediaSourceMetadata remoteMetadata, double durationSeconds)
    {
        ArgumentNullException.ThrowIfNull(remoteMetadata);
        var recording = library.Items.FirstOrDefault(r => RepresentsFullSource(r) && MatchesRemote(r, remoteMetadata, durationSeconds));
        if (recording is null)
        {
            return null;
        }

        if (recording.RemoteSource is null)
        {
            // The Mac writes this from the lookup too; the batch does not wait for it.
            _ = library.UpdateAsync(recording.Id, r => r with { RemoteSource = remoteMetadata });
        }

        return Duplicate(recording);
    }

    public Task<Guid?> SavePreparedAudioAsync(string audioPath, double durationSeconds, ImportedMediaIdentity sourceIdentity)
    {
        ArgumentNullException.ThrowIfNull(sourceIdentity);
        return SaveAsFlacAsync(audioPath, new NewRecording
        {
            Type = RecordingType.FileTranscription,
            DurationSeconds = durationSeconds,
            SourceFileName = sourceIdentity.FileName,
            SourceFileSizeBytes = sourceIdentity.FileSizeBytes,
        });
    }

    public Task<Guid?> SavePreparedAudioAsync(
        string audioPath, double durationSeconds, RemoteMediaSourceMetadata remoteMetadata, IReadOnlyList<TranscriptArtifact> sourceCaptionArtifacts)
    {
        ArgumentNullException.ThrowIfNull(remoteMetadata);
        return SaveAsFlacAsync(audioPath, new NewRecording
        {
            Type = RecordingType.FileTranscription,
            DurationSeconds = durationSeconds,
            SourceFileName = remoteMetadata.Title,
            RemoteSource = remoteMetadata,
            SourceCaptionArtifacts = sourceCaptionArtifacts,
        });
    }

    public string? AudioFilePath(Guid recordingId)
    {
        if (StoredRecording(recordingId) is not { } recording)
        {
            return null;
        }

        var path = library.AudioPath(recording);
        return File.Exists(path) ? path : null;
    }

    public Task MarkProcessingAsync(Guid recordingId) => library.UpdateStatusAsync(recordingId, ProcessingStatus.Processing);

    /// <param name="engine">Mac: an analytics label only; Windows has no file analytics, so it is not stored.</param>
    public Task MarkCompletedAsync(Guid recordingId, BatchTranscript transcript, GeneratedTranscriptProvenance? provenance, string? engine)
    {
        ArgumentNullException.ThrowIfNull(transcript);
        var provider = provenance?.Provider ?? "cloud";
        return library.CompleteTranscriptionAsync(
            recordingId,
            ProcessingStatus.Transcribed,
            transcript.Text,
            transcript.Segments.Count == 0 ? null : transcript.Segments,
            provider == "local" ? TranscriptVersion.VersionKind.Local : TranscriptVersion.VersionKind.Cloud,
            provenance: provenance,
            provider: provider);
    }

    public Task MarkFailedAsync(Guid recordingId, string error) => library.UpdateStatusAsync(recordingId, ProcessingStatus.Failed, error: error);

    public Task MarkUnprocessedAsync(Guid recordingId) => library.UpdateStatusAsync(recordingId, ProcessingStatus.Unprocessed);

    public Task UpdateSourceCaptionArtifactsAsync(Guid recordingId, IReadOnlyList<TranscriptArtifact> artifacts) =>
        library.UpdateAsync(recordingId, r => r with { SourceCaptionArtifacts = artifacts });

    // Port of: RemoteRecordingDuplicateMatcher.matches (Diduny/Core/Services/RemoteMediaService.swift)
    /// <summary>The provider id when the row has one; else an older import with the same title (no extension, case,
    /// accents or extra spaces) and a duration within 2 seconds.</summary>
    public static bool MatchesRemote(Recording recording, RemoteMediaSourceMetadata metadata, double durationSeconds)
    {
        ArgumentNullException.ThrowIfNull(recording);
        ArgumentNullException.ThrowIfNull(metadata);
        if (recording.Type != RecordingType.FileTranscription || !HasReusableArtifact(recording))
        {
            return false;
        }

        if (recording.RemoteSource is { } remote)
        {
            return remote.Provider == metadata.Provider && remote.MediaId == metadata.MediaId;
        }

        return recording.SourceFileName is { } sourceFileName
            && NormalizedTitle(sourceFileName) == NormalizedTitle(metadata.Title)
            && Math.Abs(recording.DurationSeconds - durationSeconds) <= 2;
    }

    private async Task<Guid?> SaveAsFlacAsync(string wavPath, NewRecording details)
    {
        var directory = Path.Combine(Path.GetTempPath(), "Diduny");
        var flacPath = Path.Combine(directory, $"import-{Guid.NewGuid():N}.flac");
        try
        {
            await Task.Run(() =>
            {
                Directory.CreateDirectory(directory);
                FlacWriter.EncodeWav(wavPath, flacPath);
            });
            return await library.AddFromFileAsync(flacPath, details);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            Log.App.Error($"Failed to save batch audio: {Log.Error(ex)}");
            return null;
        }
        finally
        {
            try
            {
                File.Delete(flacPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.App.Warning($"Could not remove temporary batch FLAC: {Log.Error(ex)}");
            }
        }
    }

    private static bool RepresentsFullSource(Recording recording) =>
        recording.TrimRange is null && (recording.ResolvedTranscriptHistory.Count == 0 || recording.ResolvedTranscriptHistory[^1].SourceTrimRange is null);

    private static bool HasReusableArtifact(Recording recording) =>
        !string.IsNullOrEmpty(recording.TranscriptionText) || recording.SourceCaptionArtifacts is { Count: > 0 };

    private static BatchTranscriptionDuplicate Duplicate(Recording recording) =>
        new(recording.Id, recording.TranscriptionText, recording.DurationSeconds, recording.SourceCaptionArtifacts ?? []);

    private static string NormalizedTitle(string value)
    {
        var withoutExtension = Path.GetExtension(value).Length > 0 ? Path.ChangeExtension(value, null) : value;
        var decomposed = withoutExtension.Normalize(NormalizationForm.FormD);
        var folded = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                folded.Append(character);
            }
        }

        var words = folded.ToString().Normalize(NormalizationForm.FormC).ToUpperInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words);
    }
}
