using Diduny.Win.Core.Audio;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Meetings;

// Port of: MeetingRecoveryService (Diduny/Core/Services/MeetingRecoveryService.swift) and
// AppDelegate.promoteOrphanedInProgressMeetings (launch).
/// <summary>
/// Turns an interrupted meeting's chunks into library audio (spec 08 section 5.3, spec 03 section 2.4). The
/// in-progress folder is the only copy of the audio: it is removed only after the library file holds every frame.
/// Call on one thread (the UI thread).
/// </summary>
public sealed class MeetingRecoveryService(
    RecordingsLibrary library,
    InProgressRecordingStore store,
    IMeetingTranscriptionQueue queue,
    IWallClock? clock = null)
{
    private readonly IWallClock clock = clock ?? SystemWallClock.Instance;
    private readonly HashSet<Guid> inFlight = [];

    public enum Outcome
    {
        Completed,
        Failed,
        AlreadyRunning,
    }

    public enum RecoveryAction
    {
        /// <summary>"Recover and transcribe now".</summary>
        ProcessNow,

        /// <summary>"Recover audio".</summary>
        SaveAudioOnly,

        /// <summary>"Discard…".</summary>
        Discard,
    }

    /// <summary>Recover, Recover and transcribe now, or Discard. A second call for the same id while one runs is
    /// <see cref="Outcome.AlreadyRunning"/>.</summary>
    public async Task<Outcome> ResolveAsync(Guid recordingId, RecoveryAction action)
    {
        if (!inFlight.Add(recordingId))
        {
            Log.App.Info($"Meeting recovery already running for {recordingId}");
            return Outcome.AlreadyRunning;
        }

        try
        {
            if (action == RecoveryAction.Discard)
            {
                if (library.Items.Any(r => r.Id == recordingId) && !await library.DeleteAsync([recordingId]))
                {
                    return Outcome.Failed;
                }

                TryCleanup(recordingId);
                return Outcome.Completed;
            }

            var stitched = await Task.Run(() => StitchInProgressAudio(recordingId));
            if (stitched is null)
            {
                await ReportFailureAsync(recordingId);
                return Outcome.Failed;
            }

            var recording = library.Items.FirstOrDefault(r => r.Id == recordingId);
            var endedAt = recording?.EndedAt ?? clock.UtcNow;
            var status = action == RecoveryAction.ProcessNow ? ProcessingStatus.Processing : ProcessingStatus.Unprocessed;
            if (!await library.FinalizeInProgressRecordingAsync(recordingId, stitched.Path, stitched.DurationSeconds, endedAt, status, RecoverySource.OrphanedSession))
            {
                await ReportFailureAsync(recordingId);
                return Outcome.Failed;
            }

            var saved = library.Items.FirstOrDefault(r => r.Id == recordingId);
            if (saved is null || MeetingWav.FrameCount(library.AudioPath(saved)) != stitched.Frames)
            {
                Log.App.Error($"Meeting recovery: library file does not hold the expected audio; chunks kept");
                await library.MarkNeedsRecoveryAsync(recordingId, endedAt);
                await ReportFailureAsync(recordingId);
                return Outcome.Failed;
            }

            var tracks = Path.Combine(store.DirectoryPath(recordingId), InProgressRecordingStore.TracksFileName);
            await library.AttachTracksAsync(recordingId, tracks);
            TryCleanup(recordingId);

            if (action == RecoveryAction.ProcessNow)
            {
                var queueAction = recording?.Type == RecordingType.MeetingTranslation
                    ? QueueJournalEntry.QueueAction.Translate
                    : QueueJournalEntry.QueueAction.TranscribeDiarize;
                queue.Enqueue(recordingId, queueAction);
            }

            return Outcome.Completed;
        }
        finally
        {
            inFlight.Remove(recordingId);
        }
    }

    /// <summary>
    /// Launch (spec 03 section 2.4): for each in-progress folder, a row with playable audio that is not
    /// needsRecovery → delete the folder; a <c>recording</c> row → needsRecovery; no row → a needsRecovery row from the
    /// manifest (type, start, end = <c>lastWriteAt</c>). A folder of a needsRecovery row is never deleted. Run after
    /// <see cref="RecordingsLibrary.LoadAsync"/>. Returns the ids now needing recovery.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> PromoteOrphanedInProgressMeetingsAsync(Guid? activeRecordingId = null)
    {
        var promoted = new List<Guid>();
        foreach (var id in store.AllInProgressRecordingIds())
        {
            if (id == activeRecordingId)
            {
                continue;
            }

            var row = library.Items.FirstOrDefault(r => r.Id == id);
            if (row is not null)
            {
                if (row.Status != ProcessingStatus.NeedsRecovery && !row.Status.IsInProgressCapture() && row.HasAttachedAudio
                    && File.Exists(library.AudioPath(row)))
                {
                    TryCleanup(id);
                    continue;
                }

                if (row.Status == ProcessingStatus.Recording)
                {
                    await library.MarkNeedsRecoveryAsync(id, row.EndedAt ?? clock.UtcNow);
                }

                if (library.Items.FirstOrDefault(r => r.Id == id) is { Status: ProcessingStatus.NeedsRecovery })
                {
                    promoted.Add(id);
                }

                continue;
            }

            InProgressRecordingManifest? manifest = null;
            try
            {
                manifest = store.ReadManifest(id);
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
            {
                Log.App.Warning($"Meeting recovery: damaged manifest for {id} {Log.Error(ex)}");
            }

            var startedAt = manifest?.StartedAt ?? Directory.GetCreationTimeUtc(store.DirectoryPath(id));
            var endedAt = manifest?.LastWriteAt ?? clock.UtcNow;
            if (await library.BeginMeetingRecordingAsync(id, manifest?.LibraryType ?? RecordingType.Meeting, startedAt) is null)
            {
                continue;
            }

            if (await library.MarkNeedsRecoveryAsync(id, endedAt, Math.Max(0, (endedAt - startedAt).TotalSeconds)))
            {
                promoted.Add(id);
            }
        }

        return promoted;
    }

    /// <summary>Every chunk the manifest lists or the disk holds, in index order. A failed rotation update leaves the
    /// newest chunk out of the manifest; a damaged manifest must not block what the disk scan finds.</summary>
    public static IReadOnlyList<string> ChunkPaths(string directory, InProgressRecordingManifest? manifest)
    {
        var byIndex = new SortedDictionary<int, string>();
        if (Directory.Exists(directory))
        {
            foreach (var path in Directory.EnumerateFiles(directory, "chunk_*.wav"))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (int.TryParse(name.AsSpan("chunk_".Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index))
                {
                    byIndex[index] = path;
                }
            }
        }

        foreach (var chunk in manifest?.Chunks ?? [])
        {
            var path = Path.Combine(directory, chunk.Filename);
            if (File.Exists(path))
            {
                byIndex[chunk.Index] = path;
            }
        }

        return [.. byIndex.Values];
    }

    private sealed record StitchOutput(string Path, double DurationSeconds, long Frames);

    private StitchOutput? StitchInProgressAudio(Guid recordingId)
    {
        var repaired = new List<string>();
        try
        {
            if (!store.Exists(recordingId))
            {
                return null;
            }

            var directory = store.DirectoryPath(recordingId);
            InProgressRecordingManifest? manifest = null;
            try
            {
                manifest = store.ReadManifest(recordingId);
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException)
            {
                Log.App.Warning($"Meeting recovery: manifest unreadable, using the disk scan {Log.Error(ex)}");
            }

            var sources = ChunkPaths(directory, manifest);
            if (sources.Count == 0)
            {
                return null;
            }

            // An interrupted chunk is read through a repaired copy; the original stays until the audio is safe.
            var readable = new List<string>();
            long expectedFrames = 0;
            foreach (var chunk in sources)
            {
                if (MeetingChunkStitcher.HasNoAudio(chunk))
                {
                    continue;
                }

                var copy = Path.Combine(directory, "repaired-" + Path.GetFileName(chunk));
                repaired.Add(copy);
                var source = MeetingChunkStitcher.WriteRepairedCopy(chunk, copy) ? copy : chunk;
                if (MeetingWav.FrameCount(source) is not { } frames)
                {
                    Log.App.Error($"Meeting recovery: a chunk is unreadable; chunks kept");
                    return null;
                }

                expectedFrames += frames;
                readable.Add(source);
            }

            var target = Path.Combine(directory, InProgressRecordingStore.StitchedRecoveryFileName);
            var result = MeetingChunkStitcher.Stitch(readable, target);
            var written = MeetingWav.FrameCount(target);
            if (result.SkippedChunks.Count > 0 || expectedFrames <= 0 || written != expectedFrames)
            {
                Log.App.Error($"Meeting recovery: stitch incomplete (skipped {result.SkippedChunks.Count}); chunks kept");
                return null;
            }

            var flac = Path.ChangeExtension(target, ".flac");
            try
            {
                FlacWriter.EncodeWav(target, flac);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Log.App.Warning($"Meeting recovery: FLAC failed, keeping the WAV {Log.Error(ex)}");
            }

            var output = MeetingWav.FrameCount(flac) == expectedFrames ? flac : target;
            return new StitchOutput(output, result.TotalDurationSeconds, expectedFrames);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MeetingChunkStitcher.StitchException or MeetingChunkStitcher.RepairException)
        {
            Log.App.Error($"Meeting recovery stitch failed, chunks kept: {Log.Error(ex)}");
            return null;
        }
        finally
        {
            foreach (var copy in repaired)
            {
                try
                {
                    File.Delete(copy);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    /// <summary>Stays on the row and in the detail, so a failed attempt is never silent.</summary>
    private Task<bool> ReportFailureAsync(Guid recordingId) => library.UpdateStatusDetailAsync(recordingId, MeetingMessageKeys.RecoveryFailed);

    private void TryCleanup(Guid recordingId)
    {
        try
        {
            store.Cleanup(recordingId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.App.Warning($"Meeting in-progress cleanup failed: {Log.Error(ex)}");
        }
    }
}
