using System.Text.Json;
using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Library;

/// <summary>Dependencies of <see cref="RecordingsLibraryStorage"/>. The writer and remover hooks exist for tests.</summary>
public sealed class RecordingsLibraryStorageOptions
{
    public IWallClock Clock { get; init; } = SystemWallClock.Instance;

    /// <summary>Retention per type (settings <c>*HistoryRetentionPolicy</c>). Default: keep forever.</summary>
    public Func<RecordingType, HistoryRetentionPolicy> RetentionPolicy { get; init; } = _ => HistoryRetentionPolicy.Forever;

    /// <summary>Time zone of the retention calendar; null = local.</summary>
    public TimeZoneInfo? TimeZone { get; init; }

    public Action<string>? DeletionRecoveryRemover { get; init; }

    public Func<RecordingDeletionRecovery, string, bool>? DeletionCommitWriter { get; init; }

    public Func<IReadOnlyList<Recording>, string, bool>? MetadataWriter { get; init; }

    public Func<IReadOnlyList<UsageStatRow>, string, bool>? UsageStatsArchiveWriter { get; init; }

    // P9 S1
    /// <summary>Batches and groups that lose the ids of deleted rows (spec 14 section 13). Null: no batches (tests).</summary>
    public TranscriptionBatchStorage? BatchStorage { get; init; }
}

// Port of: RecordingsLibraryStorage (Diduny/Core/Storage/RecordingsLibraryStorage.swift)
/// <summary>
/// The recordings library on disk (spec 08 sections 3 and 6). Not thread-safe: one writer. The app calls it through
/// <see cref="RecordingsLibrary"/>, which runs every call on one serial queue. Not ported: the other build's
/// read-only library, calendar links, trim, audio compression and tracks attachment (later phases).
/// </summary>
public sealed class RecordingsLibraryStorage
{
    private readonly AppPaths paths;
    private readonly IWallClock clock;
    private readonly Func<RecordingType, HistoryRetentionPolicy> retentionPolicy;
    private readonly TimeZoneInfo? timeZone;
    private readonly Action<string> deletionRecoveryRemover;
    private readonly Func<RecordingDeletionRecovery, string, bool> deletionCommitWriter;
    private readonly Func<IReadOnlyList<Recording>, string, bool> metadataWriter;
    private readonly Func<IReadOnlyList<UsageStatRow>, string, bool> usageStatsArchiveWriter;
    private readonly TranscriptionBatchStorage? batchStorage;
    private static readonly string[] TracksExtensions = ["flac", "wav"];
    private readonly List<Recording> recordings = [];
    private List<UsageStatRow> archivedUsageStats = [];

    /// <summary>False when an existing archive could not be read nor moved aside: writing would destroy it.</summary>
    private bool usageStatsArchiveWritable = true;

    /// <summary>Windows: the metadata file exists but could not be read; nothing may overwrite it.</summary>
    private bool metadataUnreadable;

    public RecordingsLibraryStorage(AppPaths paths, RecordingsLibraryStorageOptions? options = null)
    {
        options ??= new RecordingsLibraryStorageOptions();
        this.paths = paths;
        clock = options.Clock;
        retentionPolicy = options.RetentionPolicy;
        timeZone = options.TimeZone;
        deletionRecoveryRemover = options.DeletionRecoveryRemover ?? File.Delete;
        deletionCommitWriter = options.DeletionCommitWriter ?? WriteDeletionRecovery;
        metadataWriter = options.MetadataWriter ?? WriteMetadataSnapshot;
        usageStatsArchiveWriter = options.UsageStatsArchiveWriter ?? WriteUsageStatsArchive;
        batchStorage = options.BatchStorage;

        TryCreateDirectory(paths.Root);
        TryCreateDirectory(paths.RecordingsDirectory);

        if (LoadUsageStatsArchive(paths.UsageStatsArchiveFile, clock) is { } archived)
        {
            archivedUsageStats = archived;
        }
        else
        {
            usageStatsArchiveWritable = false;
        }

        LoadAndPrune();
    }

    public AppPaths Paths => paths;

    public IReadOnlyList<Recording> Recordings => recordings;

    /// <summary>
    /// True once the metadata file was read and decoded (or did not exist yet). While false, an empty list says nothing
    /// about what is on disk.
    /// </summary>
    public bool HasLoadedLibrary { get; private set; }

    /// <summary>True when the last load kept every decoded row. Rows hidden because their audio is missing make it false.</summary>
    public bool LoadIsComplete { get; private set; }

    public IReadOnlyList<UsageStatRow> ArchivedUsageStats => archivedUsageStats;

    /// <summary>Rows for Overview: saved recordings plus archived rows; a saved recording wins.</summary>
    public IReadOnlyList<UsageStatRow> UsageStatRows
    {
        get
        {
            var savedIds = recordings.Select(r => r.Id).ToHashSet();
            return [.. recordings.Select(UsageStatRow.From), .. archivedUsageStats.Where(r => !savedIds.Contains(r.Id))];
        }
    }

    // MARK: - Save

    /// <summary>Saves audio bytes as a new row (voice, translation). Null when not saved (retention <c>never</c> or an error).</summary>
    public Guid? SaveRecording(byte[] audioData, NewRecording details, bool forceSave = false) =>
        SaveRecording(details, forceSave, DetectedAudioFileExtension(audioData), destination =>
        {
            File.WriteAllBytes(destination, audioData);
            return audioData.LongLength;
        });

    /// <summary>Copies an audio file into the library as a new row (meetings, imports).</summary>
    public Guid? SaveRecording(string audioPath, NewRecording details, bool forceSave = false)
    {
        var ext = Path.GetExtension(audioPath).TrimStart('.');
        return SaveRecording(details, forceSave, ext.Length == 0 ? "wav" : ext, destination =>
        {
            File.Copy(audioPath, destination, overwrite: false);
            return new FileInfo(destination).Length;
        });
    }

    private Guid? SaveRecording(NewRecording details, bool forceSave, string extension, Func<string, long> writeAudio)
    {
        if (!AllowsLibraryMutation())
        {
            return null;
        }

        var createdAt = details.CreatedAt ?? clock.UtcNow;
        if (!forceSave && !ShouldSaveRecording(details.Type))
        {
            // Retention "Never" skips the content, not the stats.
            ArchiveUsageStats([UsageStatRow.From(
                details.Id ?? Guid.NewGuid(), createdAt, details.Type, details.DurationSeconds, details.TranscriptionText,
                details.RemoteSource?.Provider == RemoteMediaSourceMetadata.YouTubeProvider)]);
            return null;
        }

        var recordingId = details.Id ?? Guid.NewGuid();
        var fileName = $"{UuidString(recordingId)}.{extension}";
        var destination = Path.Combine(paths.RecordingsDirectory, fileName);
        long fileSize;
        try
        {
            fileSize = writeAudio(destination);
        }
        catch (Exception ex) when (FsItem.IsIoError(ex))
        {
            Log.App.Error($"Failed to save recording audio: {Log.Error(ex)}");
            return null;
        }

        var status = details.TranscriptionText is null
            ? ProcessingStatus.Unprocessed
            : details.Type.UsesTranslatedStatusWhenSavedWithText() ? ProcessingStatus.Translated : ProcessingStatus.Transcribed;
        var recording = new Recording
        {
            Id = recordingId,
            CreatedAt = createdAt,
            EndedAt = createdAt.AddSeconds(details.DurationSeconds),
            Type = details.Type,
            AudioFileName = fileName,
            DurationSeconds = details.DurationSeconds,
            FileSizeBytes = fileSize,
            Status = status,
            TranscriptionText = details.TranscriptionText,
            ProcessedAt = details.TranscriptionText is null ? null : clock.UtcNow,
            SourceDevice = details.SourceDevice,
            TranslationTargetLanguageCode = details.TranslationTargetLanguageCode,
            RecoverySource = details.RecoverySource,
            SourceFileName = details.SourceFileName,
            SourceFileSizeBytes = details.SourceFileSizeBytes,
            RemoteSource = details.RemoteSource,
            SourceCaptionArtifacts = details.SourceCaptionArtifacts,
            GeneratedTranscriptProvenance = details.GeneratedTranscriptProvenance,
            TranscriptSegments = details.TranscriptSegments,
        };

        recordings.Insert(0, recording);
        if (forceSave)
        {
            if (!SaveMetadataSynchronously())
            {
                recordings.RemoveAll(r => r.Id == recordingId);
                TryRemove(destination);
                return null;
            }
        }
        else
        {
            SaveMetadata();
            PruneExpiredRecordings(clock.UtcNow);
        }

        Log.App.Info($"Recording saved: {Log.Public(details.Type.RawValue())}, {fileSize} bytes");
        return recordingId;
    }

    // MARK: - Live meeting session (row from start)

    /// <summary>Creates the library row at meeting start; <paramref name="id"/> is the in-progress folder id. Always force-saved.</summary>
    public Guid? BeginMeetingRecording(
        Guid id,
        RecordingType type,
        DateTimeOffset? createdAt = null,
        RecordingDeviceInfo? sourceDevice = null,
        string? translationTargetLanguageCode = null)
    {
        if (!AllowsLibraryMutation())
        {
            return null;
        }

        if (!type.IsMeetingLike())
        {
            Log.App.Error($"BeginMeetingRecording called with non-meeting type: {Log.Public(type.RawValue())}");
            return null;
        }

        var index = IndexOf(id);
        if (index >= 0)
        {
            var previous = recordings[index];
            recordings[index] = previous with
            {
                Status = ProcessingStatus.Recording,
                EndedAt = null,
                StatusDetail = null,
                ErrorMessage = null,
            };
            if (!SaveMetadataSynchronously())
            {
                recordings[index] = previous;
                return null;
            }

            return id;
        }

        recordings.Insert(0, new Recording
        {
            Id = id,
            CreatedAt = createdAt ?? clock.UtcNow,
            Type = type,
            AudioFileName = string.Empty,
            DurationSeconds = 0,
            FileSizeBytes = 0,
            Status = ProcessingStatus.Recording,
            SourceDevice = sourceDevice,
            TranslationTargetLanguageCode = translationTargetLanguageCode,
        });
        if (!SaveMetadataSynchronously())
        {
            recordings.RemoveAll(r => r.Id == id);
            return null;
        }

        Log.App.Info($"Meeting library row begun: {id}");
        return id;
    }

    /// <summary>Attaches durable audio to an existing live or recovery row and sets its status.</summary>
    public bool FinalizeInProgressRecording(
        Guid id,
        string audioPath,
        double durationSeconds,
        DateTimeOffset endedAt,
        ProcessingStatus status,
        RecoverySource? recoverySource = null,
        bool forceSave = true)
    {
        if (!AllowsLibraryMutation())
        {
            return false;
        }

        var index = IndexOf(id);
        if (index < 0)
        {
            return false;
        }

        var ext = Path.GetExtension(audioPath).TrimStart('.');
        var fileName = $"{UuidString(id)}.{(ext.Length == 0 ? "wav" : ext)}";
        var destination = Path.Combine(paths.RecordingsDirectory, fileName);
        long fileSize;
        try
        {
            File.Copy(audioPath, destination, overwrite: true);
            fileSize = new FileInfo(destination).Length;
        }
        catch (Exception ex) when (FsItem.IsIoError(ex))
        {
            Log.App.Error($"Failed to finalize recording audio: {Log.Error(ex)}");
            return false;
        }

        var previous = recordings[index];
        recordings[index] = previous with
        {
            EndedAt = endedAt,
            AudioFileName = fileName,
            DurationSeconds = durationSeconds,
            FileSizeBytes = fileSize,
            Status = status,
            ErrorMessage = null,
            StatusDetail = null,
            RecoverySource = recoverySource ?? previous.RecoverySource,
        };

        if (forceSave)
        {
            if (!SaveMetadataSynchronously())
            {
                recordings[index] = previous;
                TryRemove(destination);
                return false;
            }
        }
        else
        {
            SaveMetadata();
        }

        Log.App.Info($"Meeting library row finalized: {id}, status={Log.Public(status.RawValue())}");
        return true;
    }

    public bool MarkNeedsRecovery(
        Guid id,
        DateTimeOffset? endedAt = null,
        double? durationSeconds = null,
        RecoverySource recoverySource = Library.RecoverySource.OrphanedSession)
    {
        if (!AllowsLibraryMutation())
        {
            return false;
        }

        var index = IndexOf(id);
        if (index < 0)
        {
            return false;
        }

        var previous = recordings[index];
        recordings[index] = previous with
        {
            Status = ProcessingStatus.NeedsRecovery,
            EndedAt = endedAt ?? clock.UtcNow,
            RecoverySource = previous.RecoverySource ?? recoverySource,
            StatusDetail = null,
            DurationSeconds = durationSeconds ?? previous.DurationSeconds,
        };
        if (!SaveMetadataSynchronously())
        {
            recordings[index] = previous;
            return false;
        }

        return true;
    }

    public void UpdateStatusDetail(Guid id, string? detail)
    {
        if (!AllowsLibraryMutation())
        {
            return;
        }

        var index = IndexOf(id);
        if (index < 0)
        {
            return;
        }

        recordings[index] = recordings[index] with { StatusDetail = detail };
        SaveMetadata();
    }

    public bool HasPlayableAudio(Recording recording) =>
        recording.HasAttachedAudio && File.Exists(AudioFilePath(recording));

    // MARK: - Update

    /// <summary>
    /// Windows: one general update, saved synchronously; a failed write restores the row. The id cannot change.
    /// Returns false when the row is missing, the library is locked or the write failed.
    /// </summary>
    public bool Update(Guid id, Func<Recording, Recording> change)
    {
        if (!AllowsLibraryMutation())
        {
            return false;
        }

        var index = IndexOf(id);
        if (index < 0)
        {
            return false;
        }

        var previous = recordings[index];
        var updated = change(previous);
        if (updated.Id != id)
        {
            throw new InvalidOperationException("An update cannot change the recording id.");
        }

        recordings[index] = updated;
        if (!SaveMetadataSynchronously())
        {
            recordings[index] = previous;
            return false;
        }

        return true;
    }

    // P7 A
    // Port of: RecordingsLibraryStorage.applyCalendarMatches(_:). Links each unlinked meeting row to its event, or keeps
    // the candidates when two or more events overlap it. A row the person already linked or declined is left alone.
    public bool ApplyCalendarMatches(IReadOnlyDictionary<Guid, Calendar.CalendarRecordingMatch> matches)
    {
        if (!AllowsLibraryMutation())
        {
            return false;
        }

        var previous = recordings.ToList();
        var changed = false;
        foreach (var (id, match) in matches)
        {
            var index = IndexOf(id);
            if (index < 0 || !recordings[index].Type.IsMeetingLike() || recordings[index].CalendarMeeting is not null
                || recordings[index].CalendarLinkDeclined == true)
            {
                continue;
            }

            if (match.Meeting is { } meeting)
            {
                recordings[index] = recordings[index] with { CalendarMeeting = meeting, CalendarCandidates = null };
            }
            else if (match.Candidates is { Count: > 0 } candidates)
            {
                if (recordings[index].CalendarCandidates is { } current && current.SequenceEqual(candidates))
                {
                    continue;
                }

                recordings[index] = recordings[index] with { CalendarCandidates = candidates };
            }
            else
            {
                continue;
            }

            changed = true;
        }

        if (!changed)
        {
            return true;
        }

        if (!SaveMetadataSynchronously())
        {
            recordings.Clear();
            recordings.AddRange(previous);
            return false;
        }

        return true;
    }

    // P7 B
    // Port of: RecordingsLibraryStorage.linkCalendarMeeting (Diduny/Core/Storage/RecordingsLibraryStorage.swift).
    /// <summary>
    /// Links <paramref name="meeting"/> (null unlinks and marks the row declined, so automatic linking leaves it). A row
    /// linked to another event is refused; only meeting-like rows link.
    /// </summary>
    public bool LinkCalendarMeeting(Guid id, Calendar.CalendarMeeting? meeting)
    {
        var index = AllowsLibraryMutation() ? IndexOf(id) : -1;
        if (index < 0 || !recordings[index].Type.IsMeetingLike())
        {
            return false;
        }

        var previous = recordings[index];
        if (meeting is not null && previous.CalendarMeeting is { } linked && Calendar.CalendarMeetingRules.ReminderKey(linked) != Calendar.CalendarMeetingRules.ReminderKey(meeting))
        {
            return false;
        }

        recordings[index] = previous with
        {
            CalendarMeeting = meeting,
            CalendarCandidates = null,
            CalendarLinkDeclined = meeting is null ? true : null,
        };
        if (!SaveMetadataSynchronously())
        {
            recordings[index] = previous;
            return false;
        }

        return true;
    }

    // End P7 B

    // P7 A end

    public bool UpdateDetails(Guid id, string title, string description)
    {
        var trimmedTitle = title.Trim();
        var trimmedDescription = description.Trim();
        return Update(id, r => r with
        {
            Title = trimmedTitle.Length == 0 ? null : trimmedTitle,
            Description = trimmedDescription.Length == 0 ? null : trimmedDescription,
        });
    }

    // P7 C
    // Port of: RecordingsLibraryStorage.updateOrganization (Diduny/Core/Storage/RecordingsLibraryStorage.swift)

    /// <summary>
    /// Project, tags, linked people and speaker names. Values are trimmed, empty ones dropped, repeats removed
    /// (case-insensitive); an empty list is stored as null. No write when nothing changed. A failed write restores the
    /// row and returns false.
    /// </summary>
    public bool UpdateOrganization(Guid id, Func<Recording, Recording> change)
    {
        if (!AllowsLibraryMutation())
        {
            return false;
        }

        var index = IndexOf(id);
        if (index < 0)
        {
            return false;
        }

        var previous = recordings[index];
        var changed = change(previous);
        if (changed.Id != id)
        {
            throw new InvalidOperationException("An update cannot change the recording id.");
        }

        var project = changed.Project?.Trim();
        var speakers = (changed.SpeakerNames ?? new Dictionary<string, string>())
            .Select(p => (p.Key, Value: p.Value.Trim()))
            .Where(p => p.Value.Length > 0)
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var cleaned = changed with
        {
            Project = string.IsNullOrEmpty(project) ? null : project,
            Tags = CleanNames(changed.Tags),
            People = CleanNames(changed.People),
            SpeakerNames = speakers.Count == 0 ? null : speakers,
        };
        var sameOtherFields = previous with
        {
            Project = cleaned.Project,
            Tags = cleaned.Tags,
            People = cleaned.People,
            SpeakerNames = cleaned.SpeakerNames,
        } == cleaned;
        if (sameOtherFields && previous.Project == cleaned.Project && SameList(previous.Tags, cleaned.Tags)
            && SameList(previous.People, cleaned.People) && SameMap(previous.SpeakerNames, cleaned.SpeakerNames))
        {
            return true;
        }

        recordings[index] = cleaned;
        if (!SaveMetadataSynchronously())
        {
            recordings[index] = previous;
            return false;
        }

        return true;
    }

    /// <summary>Port of: RecordingsLibraryStorage.cleanNames: trim, drop blanks, case-insensitive dedupe, empty → null.</summary>
    public static IReadOnlyList<string>? CleanNames(IEnumerable<string>? names)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var cleaned = (names ?? [])
            .Select(n => n.Trim())
            .Where(n => n.Length > 0 && seen.Add(n.ToLowerInvariant()))
            .ToList();
        return cleaned.Count == 0 ? null : cleaned;
    }

    private static bool SameList(IReadOnlyList<string>? a, IReadOnlyList<string>? b) =>
        (a ?? []).SequenceEqual(b ?? [], StringComparer.Ordinal) && (a is null) == (b is null);

    private static bool SameMap(IReadOnlyDictionary<string, string>? a, IReadOnlyDictionary<string, string>? b) =>
        (a is null) == (b is null) && (a is null || (a.Count == b!.Count && a.All(p => b.TryGetValue(p.Key, out var v) && v == p.Value)));

    // End P7 C

    public void UpdateRecording(
        Guid id,
        ProcessingStatus status,
        string? text = null,
        string? error = null,
        string? translationTargetLanguageCode = null)
    {
        if (!AllowsLibraryMutation())
        {
            return;
        }

        var index = IndexOf(id);
        if (index < 0)
        {
            return;
        }

        var current = recordings[index];
        recordings[index] = current with
        {
            Status = status,
            TranscriptionText = text ?? current.TranscriptionText,
            ErrorMessage = error,
            TranslationTargetLanguageCode = translationTargetLanguageCode ?? current.TranslationTargetLanguageCode,
            ProcessedAt = status is ProcessingStatus.Transcribed or ProcessingStatus.Translated ? clock.UtcNow : current.ProcessedAt,
        };
        SaveMetadata();
    }

    /// <summary>Adds a transcript version and makes it current. False when it was not saved.</summary>
    public bool CompleteTranscription(
        Guid id,
        ProcessingStatus status,
        string text,
        IReadOnlyList<TimedTranscriptSegment>? segments,
        TranscriptVersion.VersionKind kind,
        string? translationTargetLanguageCode = null,
        GeneratedTranscriptProvenance? generatedTranscriptProvenance = null,
        string? provider = null,
        string? modelIdentifier = null,
        string? sourceLanguageCode = null)
    {
        var completedAt = clock.UtcNow;
        return Update(id, previous => previous with
        {
            TranscriptHistory =
            [
                .. previous.ResolvedTranscriptHistory,
                new TranscriptVersion
                {
                    Id = Guid.NewGuid(),
                    CreatedAt = completedAt,
                    Kind = kind,
                    Provider = provider,
                    ModelIdentifier = modelIdentifier,
                    SourceLanguageCode = sourceLanguageCode,
                    TargetLanguageCode = translationTargetLanguageCode,
                    Text = text,
                    Segments = segments,
                    Provenance = generatedTranscriptProvenance,
                    SourceTrimRange = previous.TrimRange,
                },
            ],
            Status = status,
            TranscriptionText = text,
            ErrorMessage = null,
            ProcessedAt = completedAt,
            TranscriptSegments = segments,
            TranslationTargetLanguageCode = translationTargetLanguageCode,
            GeneratedTranscriptProvenance = generatedTranscriptProvenance,
        });
    }

    // P7 D
    // Port of: RecordingsLibraryStorage.updateTrimRange (Diduny/Core/Storage/RecordingsLibraryStorage.swift)
    /// <summary>
    /// Saves the non-destructive selection; the audio file is never written. The full range is saved as null. Refused
    /// (false) while recording, needing recovery or processing, for an invalid range and when the write failed (the row
    /// stays as it was). A legacy scalar transcript becomes a version first, so it keeps its source selection.
    /// </summary>
    public bool UpdateTrimRange(Guid id, AudioTrimRange? range)
    {
        if (!AllowsLibraryMutation())
        {
            return false;
        }

        var index = IndexOf(id);
        if (index < 0 || !Trim.RecordingTrimRules.CanTrimAudio(recordings[index]))
        {
            return false;
        }

        var previous = recordings[index];
        if (range is { } candidate && !candidate.IsValid(previous.DurationSeconds))
        {
            return false;
        }

        var normalized = range is { StartSeconds: 0 } full && full.EndSeconds == previous.DurationSeconds ? null : range;
        if (previous.TrimRange == normalized)
        {
            return true;
        }

        recordings[index] = previous with { TranscriptHistory = previous.ResolvedTranscriptHistory, TrimRange = normalized };
        if (!SaveMetadataSynchronously())
        {
            recordings[index] = previous;
            return false;
        }

        return true;
    }

    // MARK: - Audio file access

    public string AudioFilePath(Recording recording) => Path.Combine(paths.RecordingsDirectory, recording.AudioFileName);

    /// <summary>The meeting's 2-channel file (channel 1 mic, channel 2 system), if one was kept.</summary>
    public string? TracksFilePath(Guid id) =>
        TracksExtensions
            .Select(ext => Path.Combine(paths.RecordingsDirectory, $"{UuidString(id)}.tracks.{ext}"))
            .FirstOrDefault(File.Exists);

    /// <summary>
    /// Keeps a meeting's 2-channel file as <c>Recordings\&lt;uuid&gt;.tracks.flac</c> (spec 08 section 5.1): header
    /// repaired, compressed; a failed compression copies the WAV. Best effort, logged; false when nothing was kept.
    /// </summary>
    public bool AttachTracks(Guid id, string tracksWavPath)
    {
        if (!File.Exists(tracksWavPath) || !AllowsLibraryMutation())
        {
            return false;
        }

        Meetings.MeetingTracksWriter.RepairHeader(tracksWavPath);
        var flac = Path.Combine(paths.RecordingsDirectory, $"{UuidString(id)}.tracks.flac");
        try
        {
            Directory.CreateDirectory(paths.RecordingsDirectory);
            Audio.FlacWriter.EncodeWav(tracksWavPath, flac);
            return true;
        }
        catch (Exception ex) when (FsItem.IsIoError(ex) || ex is InvalidDataException)
        {
            Log.App.Warning($"Tracks compression failed, keeping the WAV: {Log.Error(ex)}");
        }

        try
        {
            File.Copy(tracksWavPath, Path.Combine(paths.RecordingsDirectory, $"{UuidString(id)}.tracks.wav"), overwrite: true);
            return true;
        }
        catch (Exception ex) when (FsItem.IsIoError(ex))
        {
            Log.App.Error($"Tracks file could not be kept: {Log.Error(ex)}");
            return false;
        }
    }

    // MARK: - Delete

    /// <summary>Deletes rows with their audio; their numbers stay in Overview. A <c>recording</c> row is refused.</summary>
    public bool DeleteRecordings(IReadOnlyCollection<Guid> ids)
    {
        if (ids.Count == 0)
        {
            return true;
        }

        // Archived first: a crash after the delete commits must not lose the numbers.
        if (!ArchiveUsageStats([.. recordings.Where(r => ids.Contains(r.Id)).Select(UsageStatRow.From)]))
        {
            return false;
        }

        return DeleteStoredRecordings(ids, allowInProgressCapture: false, () => RemoveBatchReferences(ids));
    }

    /// <summary>Removes a cancelled live meeting row and its in-progress folder (allowed while <c>recording</c>).</summary>
    public bool DeleteCancelledInProgressRecording(Guid id) =>
        DeleteStoredRecordings([id], allowInProgressCapture: true, () => RemoveBatchReferences([id]));

    // P9 S1
    // Port of: RecordingsLibraryStorage.deleteBatch (Diduny/Core/Storage/RecordingsLibraryStorage.swift)
    /// <summary>Deletes a batch with its rows; their numbers stay in Overview. False without batch storage.</summary>
    public bool DeleteBatch(TranscriptionBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batchStorage is null)
        {
            return false;
        }

        if (!ArchiveUsageStats([.. recordings.Where(r => batch.RecordingIds.Contains(r.Id)).Select(UsageStatRow.From)]))
        {
            return false;
        }

        return DeleteStoredRecordings(
            batch.RecordingIds.ToHashSet(),
            allowInProgressCapture: false,
            () => batchStorage.Delete(batch.Id, allowDuringRecordingRecovery: true, deferDownloadedArtifactRemoval: true).RemovedItems);
    }

    private IReadOnlyList<BatchTranscriptionItem> RemoveBatchReferences(IReadOnlyCollection<Guid> ids) =>
        batchStorage?.RemoveRecordingReferences(ids.ToHashSet(), allowDuringRecordingRecovery: true, deferDownloadedArtifactRemoval: true) ?? [];

    private bool DeleteStoredRecordings(
        IReadOnlyCollection<Guid> ids, bool allowInProgressCapture, Func<IReadOnlyList<BatchTranscriptionItem>> updateBatchMetadata)
    {
        if (File.Exists(paths.DeleteCommitJournalFile))
        {
            FinishCommittedDeletion();
            if (File.Exists(paths.DeleteCommitJournalFile))
            {
                return false;
            }
        }

        if (!AllowsLibraryMutation())
        {
            return false;
        }

        var previousRecordings = recordings.ToList();
        var previousBatches = batchStorage?.Batches;
        var targets = recordings.Where(r => ids.Contains(r.Id)).ToList();
        if (!allowInProgressCapture && targets.Any(r => r.Status == ProcessingStatus.Recording))
        {
            return false;
        }

        var stagedFiles = new List<RecordingDeletionStagedFile>();
        foreach (var recording in targets)
        {
            var originals = new List<string>();
            if (recording.HasAttachedAudio)
            {
                originals.Add(AudioFilePath(recording));
            }

            if (TracksFilePath(recording.Id) is { } tracks)
            {
                originals.Add(tracks);
            }

            stagedFiles.AddRange(originals.Where(FsItem.Exists).Select(original => new RecordingDeletionStagedFile
            {
                OriginalPath = original,
                StagedPath = Path.Combine(paths.RecordingsDirectory, $".{Path.GetFileName(original)}.deleting-{UuidString(Guid.NewGuid())}"),
            }));
        }

        foreach (var recording in targets.Where(r => r.Status.IsInProgressCapture()))
        {
            var original = Path.Combine(paths.InProgressRecordingsDirectory, UuidString(recording.Id));
            if (Directory.Exists(original))
            {
                stagedFiles.Add(new RecordingDeletionStagedFile
                {
                    OriginalPath = original,
                    StagedPath = Path.Combine(paths.InProgressRecordingsDirectory, $".{UuidString(recording.Id)}.deleting-{UuidString(Guid.NewGuid())}"),
                });
            }
        }

        var recovery = new RecordingDeletionRecovery { Recordings = previousRecordings, Batches = previousBatches, StagedFiles = stagedFiles };

        // Step 1: the journal with the whole library before the delete.
        if (!WriteDeletionRecovery(recovery, paths.DeleteRecoveryJournalFile))
        {
            return false;
        }

        void FinishRollback(bool restored)
        {
            if (!restored || !WriteDeletionRecovery(recovery.AppliedRollback(), paths.DeleteRecoveryJournalFile))
            {
                return;
            }

            try
            {
                deletionRecoveryRemover(paths.DeleteRecoveryJournalFile);
            }
            catch (Exception ex) when (FsItem.IsIoError(ex))
            {
                Log.App.Warning($"Failed to remove rolled-back deletion journal: {Log.Error(ex)}");
            }
        }

        bool RestoreStagedFiles()
        {
            foreach (var file in Enumerable.Reverse(stagedFiles).Where(f => FsItem.Exists(f.StagedPath)))
            {
                try
                {
                    FsItem.Move(file.StagedPath, file.OriginalPath);
                }
                catch (Exception ex) when (FsItem.IsIoError(ex))
                {
                    Log.App.Error($"Failed to restore staged recording file: {Log.Error(ex)}");
                }
            }

            return stagedFiles.All(f => FsItem.Exists(f.OriginalPath) && !FsItem.Exists(f.StagedPath));
        }

        // Step 2: move each file and folder to its staged name.
        try
        {
            foreach (var file in stagedFiles)
            {
                FsItem.Move(file.OriginalPath, file.StagedPath);
            }
        }
        catch (Exception ex) when (FsItem.IsIoError(ex))
        {
            FinishRollback(RestoreStagedFiles());
            Log.App.Error($"Failed to stage recording deletion: {Log.Error(ex)}");
            return false;
        }

        // Step 3: the staged paths to remove.
        if (stagedFiles.Count > 0 && !WriteDeletionCleanup([.. stagedFiles.Select(f => f.StagedPath)]))
        {
            FinishRollback(RestoreStagedFiles());
            return false;
        }

        // Step 4: the library without the rows, then the batches without their ids.
        recordings.RemoveAll(r => ids.Contains(r.Id));
        if (!SaveMetadataSynchronously())
        {
            ReplaceRecordings(previousRecordings);
            var restoredMetadata = SaveMetadataSynchronously();
            var restoredFiles = RestoreStagedFiles();
            FinishRollback(restoredMetadata && restoredFiles);
            return false;
        }

        bool RestoreBatches()
        {
            if (batchStorage is null || previousBatches is null)
            {
                return true;
            }

            try
            {
                batchStorage.RestoreSnapshot(previousBatches);
                return true;
            }
            catch (Exception ex) when (ex is BatchStorageException || FsItem.IsIoError(ex))
            {
                Log.App.Error($"Failed to restore transcription batches: {Log.Error(ex)}");
                return false;
            }
        }

        IReadOnlyList<BatchTranscriptionItem> deferredBatchArtifacts;
        try
        {
            deferredBatchArtifacts = updateBatchMetadata();
        }
        catch (Exception ex) when (ex is BatchStorageException || FsItem.IsIoError(ex))
        {
            ReplaceRecordings(previousRecordings);
            var restoredMetadata = SaveMetadataSynchronously();
            var restoredBatches = RestoreBatches();
            var restoredFiles = RestoreStagedFiles();
            var restored = restoredMetadata && restoredBatches && restoredFiles;
            FinishRollback(restored);
            if (!restored)
            {
                Log.App.Error($"Failed to restore recording deletion transaction");
            }

            Log.App.Error($"Failed to update transcription batches during deletion: {Log.Error(ex)}");
            return false;
        }

        // Step 5: the commit journal, with the downloaded checkpoints of the removed batch items.
        var committedRecovery = recovery with
        {
            DeferredBatchArtifactPaths = [.. deferredBatchArtifacts
                .Select(i => i.DownloadedAudioUrl)
                .OfType<Uri>()
                .Select(TranscriptionBatchStorage.ArtifactPath)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)],
        };
        if (!deletionCommitWriter(committedRecovery, paths.DeleteCommitJournalFile))
        {
            ReplaceRecordings(previousRecordings);
            var restoredMetadata = SaveMetadataSynchronously();
            var restoredBatches = RestoreBatches();
            var restoredFiles = RestoreStagedFiles();
            var restored = restoredMetadata && restoredBatches && restoredFiles;
            FinishRollback(restored);
            if (!restored)
            {
                Log.App.Error($"Failed to restore recording deletion transaction");
            }

            return false;
        }

        // Step 6: remove the staged files, then the journals.
        FinishCommittedDeletion();
        Log.App.Info($"Deleted {targets.Count} recordings");
        return true;
    }

    // MARK: - Retention

    /// <summary>Removes expired rows (spec 08 section 3.5). Live and recovery rows are never removed.</summary>
    public void PruneExpiredRecordings(DateTimeOffset now)
    {
        if (!AllowsLibraryMutation())
        {
            return;
        }

        var expiredIds = recordings
            .Where(r => !r.Status.IsInProgressCapture())
            .Where(r => retentionPolicy(r.Type).ExpirationCutoff(now, timeZone) is { } cutoff && r.CreatedAt <= cutoff)
            .Select(r => r.Id)
            .ToHashSet();
        if (expiredIds.Count == 0 || !DeleteRecordings(expiredIds))
        {
            return;
        }

        Log.App.Info($"Pruned {expiredIds.Count} expired recording entries");
    }

    /// <summary>Persists the rows; a delete goes ahead only when this returns true, so stats are never lost.</summary>
    private bool ArchiveUsageStats(IReadOnlyList<UsageStatRow> rows)
    {
        // Upsert: a row archived by an earlier, refused delete is replaced with current values.
        var updated = archivedUsageStats.ToList();
        foreach (var row in rows)
        {
            var index = updated.FindIndex(r => r.Id == row.Id);
            if (index >= 0)
            {
                updated[index] = row;
            }
            else
            {
                updated.Add(row);
            }
        }

        if (updated.SequenceEqual(archivedUsageStats))
        {
            return true;
        }

        if (!usageStatsArchiveWritable || !usageStatsArchiveWriter(updated, paths.UsageStatsArchiveFile))
        {
            Log.App.Error($"Usage stats archive not saved; keeping the recordings");
            return false;
        }

        archivedUsageStats = updated;
        return true;
    }

    private static bool WriteUsageStatsArchive(IReadOnlyList<UsageStatRow> rows, string path) =>
        AtomicFile.TryWriteJson(path, rows, "usage stats archive");

    /// <summary>Null when an existing archive is unreadable and could not be moved aside.</summary>
    private static List<UsageStatRow>? LoadUsageStatsArchive(string path, IWallClock clock)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            if (LibraryJson.Deserialize<List<UsageStatRow>>(File.ReadAllBytes(path)) is { } rows)
            {
                return rows;
            }
        }
        catch (Exception ex) when (ex is JsonException || FsItem.IsIoError(ex))
        {
        }

        // Keep an unreadable archive instead of overwriting it with the next write.
        var aside = Path.Combine(
            Path.GetDirectoryName(path) ?? string.Empty,
            $"{Path.GetFileNameWithoutExtension(path)}.unreadable-{clock.UtcNow.ToUnixTimeSeconds()}.json");
        try
        {
            File.Move(path, aside, overwrite: false);
            Log.App.Error($"Usage stats archive was unreadable; moved it aside");
            return [];
        }
        catch (Exception ex) when (FsItem.IsIoError(ex))
        {
            Log.App.Error($"Usage stats archive is unreadable and could not be moved aside; not writing it");
            return null;
        }
    }

    // MARK: - Persistence

    private void LoadAndPrune()
    {
        var hasCommittedDeletion = FinishCommittedDeletion();
        var result = ReadLibrary(hasCommittedDeletion);
        if (!hasCommittedDeletion && !File.Exists(paths.DeleteRecoveryJournalFile))
        {
            RetryPendingDeletionCleanup();
        }

        if (result is not { } loaded)
        {
            return;
        }

        ReplaceRecordings(loaded.Recordings);
        HasLoadedLibrary = true;
        LoadIsComplete = loaded.Complete;
        if (loaded.ResetInterrupted)
        {
            SaveMetadata();
        }

        PruneExpiredRecordings(clock.UtcNow);
    }

    private (List<Recording> Recordings, bool ResetInterrupted, bool Complete)? ReadLibrary(bool hasCommittedDeletion)
    {
        byte[]? data;
        var recovery = hasCommittedDeletion ? null : TryReadJournal(paths.DeleteRecoveryJournalFile);
        if (recovery is not null)
        {
            if (recovery.RollbackApplied == true)
            {
                TryRemoveRecoveryJournal();
                data = ReadMetadataFile();
            }
            else
            {
                data = ReplayDeletionRecovery(recovery);
            }

            if (data is null)
            {
                return null;
            }
        }
        else
        {
            data = ReadMetadataFile();
            if (data is null)
            {
                return null;
            }
        }

        List<Recording> loaded;
        try
        {
            loaded = LibraryJson.Deserialize<List<Recording>>(data) ?? throw new JsonException("null library");
        }
        catch (JsonException ex)
        {
            // Spec 08 section 2: the library stays not loaded and the file is never overwritten.
            metadataUnreadable = true;
            Log.App.Error($"Failed to load recordings metadata: {Log.Error(ex)}");
            return null;
        }

        var resetInterrupted = ResetInterruptedProcessingStates(loaded, clock.UtcNow);
        var complete = true;
        try
        {
            var names = Directory.EnumerateFileSystemEntries(paths.RecordingsDirectory)
                .Select(Path.GetFileName)
                .OfType<string>()
                .ToHashSet(FsItem.PathComparer);
            var decodedCount = loaded.Count;

            // Live / needs-recovery rows may have no durable audio yet.
            loaded.RemoveAll(r => r.AudioFileName.Length == 0 ? !r.Status.IsInProgressCapture() : !names.Contains(r.AudioFileName));
            complete = loaded.Count == decodedCount;
            if (!complete)
            {
                Log.App.Warning($"Hid {decodedCount - loaded.Count} recordings whose audio is missing");
            }
        }
        catch (Exception ex) when (FsItem.IsIoError(ex))
        {
            Log.App.Warning($"Recordings folder not listed: {Log.Error(ex)}");
        }

        return (loaded, resetInterrupted, complete);
    }

    /// <summary>
    /// Bytes of <c>recordings_metadata.json</c>. A missing file is an empty library (Windows; the Mac leaves the library
    /// not loaded). A file that cannot be read leaves it not loaded and locks every change.
    /// </summary>
    private byte[]? ReadMetadataFile()
    {
        // OPEN-QUESTION: the Mac treats a missing metadata file as "not loaded"; Windows loads an empty library.
        if (!File.Exists(paths.RecordingsMetadataFile))
        {
            return "[]"u8.ToArray();
        }

        try
        {
            return File.ReadAllBytes(paths.RecordingsMetadataFile);
        }
        catch (Exception ex) when (FsItem.IsIoError(ex))
        {
            metadataUnreadable = true;
            Log.App.Error($"Failed to read recordings metadata: {Log.Error(ex)}");
            return null;
        }
    }

    /// <summary>Start-up rollback of an unfinished delete. Null while a staged file cannot come back yet.</summary>
    private byte[]? ReplayDeletionRecovery(RecordingDeletionRecovery recovery)
    {
        // Spec 08 section 6: refuse any path outside Recordings\ and InProgressRecordings\. The journal stays,
        // so the library stays locked.
        if (!recovery.StagedFiles.All(f => DeletionJournalPaths.IsOwnedStagedPath(f.StagedPath, paths)
                && DeletionJournalPaths.IsOwnedOriginalPath(f.OriginalPath, paths)))
        {
            Log.App.Error($"Recording deletion recovery contains invalid paths");
            return null;
        }

        foreach (var file in recovery.StagedFiles)
        {
            if (FsItem.Exists(file.StagedPath) && !FsItem.Exists(file.OriginalPath))
            {
                try
                {
                    FsItem.Move(file.StagedPath, file.OriginalPath);
                }
                catch (Exception ex) when (FsItem.IsIoError(ex))
                {
                    Log.App.Error($"Failed to move a staged recording file back: {Log.Error(ex)}");
                }
            }
        }

        var missing = recovery.StagedFiles.Where(f => !FsItem.Exists(f.OriginalPath)).ToList();

        // A file still waiting in the staging name can be restored next time: keep the recovery pending.
        if (missing.Any(f => FsItem.Exists(f.StagedPath)))
        {
            Log.App.Error($"Recording deletion recovery could not move media files back; will retry");
            return null;
        }

        // Files lost from both places must not hide the whole library: the orphan scan drops their rows.
        if (missing.Count > 0)
        {
            Log.App.Error($"Recording deletion recovery has {missing.Count} missing media files; restoring the rest");
        }

        if (recovery.Batches is { } batches && batchStorage is not null)
        {
            try
            {
                batchStorage.RestoreSnapshot(batches);
            }
            catch (Exception ex) when (ex is BatchStorageException || FsItem.IsIoError(ex))
            {
                Log.App.Error($"Failed to restore batch deletion recovery: {Log.Error(ex)}");
                return null;
            }
        }

        var restoredData = LibraryJson.Serialize(recovery.Recordings);
        try
        {
            AtomicFile.WriteAllBytes(paths.RecordingsMetadataFile, restoredData);
            if (!WriteDeletionRecovery(recovery.AppliedRollback(), paths.DeleteRecoveryJournalFile))
            {
                return null;
            }

            deletionRecoveryRemover(paths.DeleteRecoveryJournalFile);
        }
        catch (Exception ex) when (FsItem.IsIoError(ex))
        {
            Log.App.Error($"Failed to restore recording deletion recovery: {Log.Error(ex)}");
        }

        return restoredData;
    }

    private void TryRemoveRecoveryJournal()
    {
        try
        {
            deletionRecoveryRemover(paths.DeleteRecoveryJournalFile);
        }
        catch (Exception ex) when (FsItem.IsIoError(ex))
        {
            Log.App.Warning($"Failed to remove rolled-back deletion journal: {Log.Error(ex)}");
        }
    }

    /// <summary>Finishes a committed delete. True when a readable commit journal existed.</summary>
    private bool FinishCommittedDeletion()
    {
        if (!File.Exists(paths.DeleteCommitJournalFile))
        {
            return false;
        }

        if (TryReadJournal(paths.DeleteCommitJournalFile) is not { } commit)
        {
            Log.App.Error($"Failed to load committed recording deletion");
            return false;
        }

        var stagedPaths = commit.StagedFiles.Select(f => f.StagedPath).ToList();
        var batchArtifactPaths = commit.DeferredBatchArtifactPaths ?? [];
        if (!stagedPaths.All(p => DeletionJournalPaths.IsOwnedStagedPath(p, paths))
            || !batchArtifactPaths.All(TranscriptionBatchStorage.IsValidDownloadedArtifactPath))
        {
            Log.App.Error($"Committed recording deletion contains invalid paths");
            return false;
        }

        if (stagedPaths.Count > 0 && !WriteDeletionCleanup(stagedPaths))
        {
            return true;
        }

        try
        {
            if (File.Exists(paths.DeleteRecoveryJournalFile))
            {
                deletionRecoveryRemover(paths.DeleteRecoveryJournalFile);
            }
        }
        catch (Exception ex) when (FsItem.IsIoError(ex))
        {
            Log.App.Warning($"Failed to remove committed recording deletion journal: {Log.Error(ex)}");
        }

        RetryPendingDeletionCleanup();
        var removedBatchArtifacts = TranscriptionBatchStorage.RemoveDownloadedArtifacts(batchArtifactPaths);
        if (!File.Exists(paths.DeleteRecoveryJournalFile) && stagedPaths.All(p => !FsItem.Exists(p)) && removedBatchArtifacts)
        {
            TryRemove(paths.DeleteCommitJournalFile);
        }

        return true;
    }

    private bool WriteDeletionCleanup(IReadOnlyList<string> stagedPaths)
    {
        if (!stagedPaths.All(p => DeletionJournalPaths.IsOwnedStagedPath(p, paths)) || PendingDeletionCleanupPaths() is not { } pending)
        {
            return false;
        }

        List<string> merged = [.. pending.Concat(stagedPaths).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        return AtomicFile.TryWriteJson(paths.DeleteCleanupJournalFile, merged, "pending recording cleanup");
    }

    private void RetryPendingDeletionCleanup()
    {
        if (PendingDeletionCleanupPaths() is not { } pending)
        {
            return;
        }

        foreach (var path in pending.Where(FsItem.Exists))
        {
            try
            {
                FsItem.Remove(path);
            }
            catch (Exception ex) when (FsItem.IsIoError(ex))
            {
                Log.App.Warning($"Failed to retry pending recording cleanup: {Log.Error(ex)}");
            }
        }

        if (pending.All(p => !FsItem.Exists(p)))
        {
            TryRemove(paths.DeleteCleanupJournalFile);
        }
    }

    private List<string>? PendingDeletionCleanupPaths()
    {
        if (!File.Exists(paths.DeleteCleanupJournalFile))
        {
            return [];
        }

        try
        {
            var pending = LibraryJson.Deserialize<List<string>>(File.ReadAllBytes(paths.DeleteCleanupJournalFile));
            if (pending is not null && pending.All(p => DeletionJournalPaths.IsOwnedStagedPath(p, paths)))
            {
                return pending;
            }
        }
        catch (Exception ex) when (ex is JsonException || FsItem.IsIoError(ex))
        {
        }

        Log.App.Error($"Pending recording cleanup contains invalid paths");
        return null;
    }

    // Port of: RecordingsLibraryStorage.allowsMutations(in:)
    /// <summary>False while a delete journal is unresolved or cannot be read (spec 08 section 6).</summary>
    public static bool AllowsMutations(AppPaths paths)
    {
        if (File.Exists(paths.DeleteCommitJournalFile))
        {
            return TryReadJournal(paths.DeleteCommitJournalFile) is { } commit
                && commit.StagedFiles.All(f => DeletionJournalPaths.IsOwnedStagedPath(f.StagedPath, paths))
                && (commit.DeferredBatchArtifactPaths ?? []).All(TranscriptionBatchStorage.IsValidDownloadedArtifactPath);
        }

        if (!File.Exists(paths.DeleteRecoveryJournalFile))
        {
            return true;
        }

        return TryReadJournal(paths.DeleteRecoveryJournalFile)?.RollbackApplied == true;
    }

    /// <summary>False while a delete journal blocks changes, or the metadata file could not be read.</summary>
    public bool AllowsLibraryMutation()
    {
        var allowed = !metadataUnreadable && AllowsMutations(paths);
        if (!allowed)
        {
            Log.App.Warning($"Recording library mutation blocked by pending deletion recovery or unreadable metadata");
        }

        return allowed;
    }

    /// <summary>
    /// Start rules (spec 08 section 3.3): <c>processing</c> becomes <c>unprocessed</c> with no error;
    /// <c>recording</c> becomes <c>needsRecovery</c> with <c>endedAt</c> (old value or now) and a duration from the dates.
    /// </summary>
    public static bool ResetInterruptedProcessingStates(List<Recording> recordings, DateTimeOffset now)
    {
        var didReset = false;
        for (var i = 0; i < recordings.Count; i++)
        {
            var previous = recordings[i];
            switch (previous.Status)
            {
                case ProcessingStatus.Processing:
                    recordings[i] = previous with { Status = ProcessingStatus.Unprocessed, ErrorMessage = null };
                    didReset = true;
                    break;
                case ProcessingStatus.Recording:
                    var endedAt = previous.EndedAt ?? now;
                    var duration = Math.Max(0, (endedAt - previous.CreatedAt).TotalSeconds);
                    recordings[i] = previous with
                    {
                        EndedAt = endedAt,
                        DurationSeconds = previous.DurationSeconds > 0 ? previous.DurationSeconds : duration,
                        Status = ProcessingStatus.NeedsRecovery,
                        ErrorMessage = null,
                        StatusDetail = null,
                        RecoverySource = previous.RecoverySource ?? Library.RecoverySource.OrphanedSession,
                    };
                    didReset = true;
                    break;
                default:
                    break;
            }
        }

        return didReset;
    }

    /// <summary>The Mac queues this write and ignores a failure; here the caller's queue already serializes it.</summary>
    private void SaveMetadata() => metadataWriter(recordings.ToList(), paths.RecordingsMetadataFile);

    private bool SaveMetadataSynchronously() => metadataWriter(recordings.ToList(), paths.RecordingsMetadataFile);

    private static bool WriteMetadataSnapshot(IReadOnlyList<Recording> snapshot, string path) =>
        AtomicFile.TryWriteJson(path, snapshot, "recordings metadata");

    private static bool WriteDeletionRecovery(RecordingDeletionRecovery recovery, string path) =>
        AtomicFile.TryWriteJson(path, recovery, "recording deletion journal");

    private static RecordingDeletionRecovery? TryReadJournal(string path)
    {
        try
        {
            return File.Exists(path) ? LibraryJson.Deserialize<RecordingDeletionRecovery>(File.ReadAllBytes(path)) : null;
        }
        catch (Exception ex) when (ex is JsonException || FsItem.IsIoError(ex))
        {
            return null;
        }
    }

    private bool ShouldSaveRecording(RecordingType type)
    {
        if (retentionPolicy(type).SavesNewRecordings())
        {
            return true;
        }

        Log.App.Info($"Skipping recording history save because {Log.Public(type.RawValue())} retention is Never");
        return false;
    }

    private int IndexOf(Guid id) => recordings.FindIndex(r => r.Id == id);

    private void ReplaceRecordings(IEnumerable<Recording> rows)
    {
        var copy = rows.ToList();
        recordings.Clear();
        recordings.AddRange(copy);
    }

    internal static string UuidString(Guid id) => id.ToString("D").ToUpperInvariant();

    private static string DetectedAudioFileExtension(byte[] data)
    {
        if (data.Length >= 4 && data.AsSpan(0, 4).SequenceEqual("fLaC"u8))
        {
            return "flac";
        }

        return "wav";
    }

    private static void TryCreateDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception ex) when (FsItem.IsIoError(ex))
        {
            Log.App.Warning($"Library folder not created: {Log.Error(ex)}");
        }
    }

    private static void TryRemove(string path)
    {
        try
        {
            if (FsItem.Exists(path))
            {
                FsItem.Remove(path);
            }
        }
        catch (Exception ex) when (FsItem.IsIoError(ex))
        {
        }
    }
}

/// <summary>The details of a new library row (the parameters of the Swift <c>saveRecording</c>).</summary>
public sealed record NewRecording
{
    public Guid? Id { get; init; }

    public required RecordingType Type { get; init; }

    public required double DurationSeconds { get; init; }

    public string? TranscriptionText { get; init; }

    public RecordingDeviceInfo? SourceDevice { get; init; }

    public string? TranslationTargetLanguageCode { get; init; }

    public string? SourceFileName { get; init; }

    public long? SourceFileSizeBytes { get; init; }

    public RemoteMediaSourceMetadata? RemoteSource { get; init; }

    public IReadOnlyList<TranscriptArtifact>? SourceCaptionArtifacts { get; init; }

    public GeneratedTranscriptProvenance? GeneratedTranscriptProvenance { get; init; }

    public IReadOnlyList<TimedTranscriptSegment>? TranscriptSegments { get; init; }

    /// <summary>Null = now.</summary>
    public DateTimeOffset? CreatedAt { get; init; }

    public RecoverySource? RecoverySource { get; init; }
}
