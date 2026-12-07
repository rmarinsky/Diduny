using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Library;

/// <summary>
/// Thread-safe front of <see cref="RecordingsLibraryStorage"/> for the app. Every call runs off the caller's thread
/// on one serial queue (the Mac's single metadata writer). <see cref="Items"/> is an immutable snapshot, newest
/// first; <see cref="Changed"/> fires on a pool thread after each call that changed it (marshal to the UI thread).
/// </summary>
public sealed class RecordingsLibrary : IDisposable
{
    private readonly AppPaths paths;
    private readonly RecordingsLibraryStorageOptions options;
    private readonly SemaphoreSlim queue = new(1, 1);
    private RecordingsLibraryStorage? storage;
    private volatile IReadOnlyList<Recording> items = [];
    private volatile IReadOnlyList<UsageStatRow> usageStatRows = [];

    private static readonly string[] TracksExtensions = ["flac", "wav"];

    public RecordingsLibrary(AppPaths paths, RecordingsLibraryStorageOptions? options = null)
    {
        this.paths = paths;
        this.options = options ?? new RecordingsLibraryStorageOptions();
    }

    public event EventHandler? Changed;

    public IReadOnlyList<Recording> Items => items;

    /// <summary>Overview rows: saved recordings plus deleted ones (spec 08 section 3.5).</summary>
    public IReadOnlyList<UsageStatRow> UsageStatRows => usageStatRows;

    public bool IsLoaded { get; private set; }

    public bool LoadIsComplete { get; private set; }

    /// <summary>Runs the start-up rules: delete-journal recovery, interrupted rows, missing audio, retention.</summary>
    public Task LoadAsync(CancellationToken cancellationToken = default) => RunAsync(
        _ =>
        {
            storage = new RecordingsLibraryStorage(paths, options);
            return true;
        },
        requireLoaded: false,
        cancellationToken);

    public Task<Guid?> AddAsync(byte[] audioData, NewRecording details, bool forceSave = false) =>
        RunAsync(s => s.SaveRecording(audioData, details, forceSave));

    public Task<Guid?> AddFromFileAsync(string audioPath, NewRecording details, bool forceSave = false) =>
        RunAsync(s => s.SaveRecording(audioPath, details, forceSave));

    public Task<Guid?> BeginMeetingRecordingAsync(Guid id, RecordingType type, DateTimeOffset? createdAt = null, RecordingDeviceInfo? sourceDevice = null, string? translationTargetLanguageCode = null) =>
        RunAsync(s => s.BeginMeetingRecording(id, type, createdAt, sourceDevice, translationTargetLanguageCode));

    public Task<bool> FinalizeInProgressRecordingAsync(Guid id, string audioPath, double durationSeconds, DateTimeOffset endedAt, ProcessingStatus status, RecoverySource? recoverySource = null) =>
        RunAsync(s => s.FinalizeInProgressRecording(id, audioPath, durationSeconds, endedAt, status, recoverySource));

    public Task<bool> MarkNeedsRecoveryAsync(Guid id, DateTimeOffset? endedAt = null, double? durationSeconds = null) =>
        RunAsync(s => s.MarkNeedsRecovery(id, endedAt, durationSeconds));

    /// <summary>Keeps a meeting's <c>tracks.wav</c> as <c>Recordings\&lt;uuid&gt;.tracks.flac</c>.</summary>
    public Task<bool> AttachTracksAsync(Guid id, string tracksWavPath) => RunAsync(s => s.AttachTracks(id, tracksWavPath));

    /// <summary>The meeting's kept 2-channel file, if any.</summary>
    public string? TracksPath(Guid id) =>
        TracksExtensions
            .Select(ext => Path.Combine(paths.RecordingsDirectory, $"{RecordingsLibraryStorage.UuidString(id)}.tracks.{ext}"))
            .FirstOrDefault(File.Exists);

    /// <summary>Changes one row and saves it; false when the row is missing, the library is locked or the write failed.</summary>
    public Task<bool> UpdateAsync(Guid id, Func<Recording, Recording> change) => RunAsync(s => s.Update(id, change));

    // P7 A
    /// <summary>Stores calendar links and candidates for meeting rows (<see cref="RecordingsLibraryStorage.ApplyCalendarMatches"/>).</summary>
    public Task<bool> ApplyCalendarMatchesAsync(IReadOnlyDictionary<Guid, Calendar.CalendarRecordingMatch> matches) =>
        RunAsync(s => s.ApplyCalendarMatches(matches));
    // P7 C

    /// <summary>Title and description (detail header); blank values store null.</summary>
    public Task<bool> UpdateDetailsAsync(Guid id, string title, string description) => RunAsync(s => s.UpdateDetails(id, title, description));

    /// <summary>Project, tags, people and speaker names with the storage cleanup rules (spec 12 section 8.2).</summary>
    public Task<bool> UpdateOrganizationAsync(Guid id, Func<Recording, Recording> change) => RunAsync(s => s.UpdateOrganization(id, change));

    // End P7 C

    public Task<bool> UpdateStatusAsync(Guid id, ProcessingStatus status, string? text = null, string? error = null, string? translationTargetLanguageCode = null) =>
        RunAsync(s =>
        {
            s.UpdateRecording(id, status, text, error, translationTargetLanguageCode);
            return true;
        });

    public Task<bool> UpdateStatusDetailAsync(Guid id, string? detail) =>
        RunAsync(s =>
        {
            s.UpdateStatusDetail(id, detail);
            return true;
        });

    public Task<bool> CompleteTranscriptionAsync(Guid id, ProcessingStatus status, string text, IReadOnlyList<TimedTranscriptSegment>? segments, TranscriptVersion.VersionKind kind, string? translationTargetLanguageCode = null, GeneratedTranscriptProvenance? provenance = null, string? provider = null) =>
        RunAsync(s => s.CompleteTranscription(id, status, text, segments, kind, translationTargetLanguageCode, provenance, provider));

    // P7 D
    /// <summary>Saves the trim selection (null: the full original). False when refused or not saved.</summary>
    public Task<bool> UpdateTrimRangeAsync(Guid id, AudioTrimRange? range) => RunAsync(s => s.UpdateTrimRange(id, range));

    /// <summary>A translation of a version's text (the result's Translate menu) as a new translation version.</summary>
    public Task<bool> AddTranslationVersionAsync(Guid id, string text, string targetLanguageCode, string? sourceLanguageCode) =>
        RunAsync(s => s.CompleteTranscription(id, ProcessingStatus.Translated, text, null, TranscriptVersion.VersionKind.Translation, targetLanguageCode, sourceLanguageCode: sourceLanguageCode));

    /// <summary>Deletes rows with their files (spec 08 section 6). False = nothing changed.</summary>
    public Task<bool> DeleteAsync(IReadOnlyCollection<Guid> ids) => RunAsync(s => s.DeleteRecordings(ids));

    /// <summary>P9: deletes a batch with its rows (spec 14 section 13). False = nothing changed, or no batch storage.</summary>
    public Task<bool> DeleteBatchAsync(Batches.TranscriptionBatch batch) => RunAsync(s => s.DeleteBatch(batch));

    /// <summary>Discard of a cancelled live meeting row and its in-progress folder.</summary>
    public Task<bool> DeleteCancelledInProgressAsync(Guid id) => RunAsync(s => s.DeleteCancelledInProgressRecording(id));

    public Task ApplyRetentionAsync(DateTimeOffset now) => RunAsync(s =>
    {
        s.PruneExpiredRecordings(now);
        return true;
    });

    // P7 B: the calendar link (spec 12 sections 4.5, 6.3).

    /// <summary>
    /// Port of: RecordingsLibraryStorage.linkCalendarMeeting: sets <c>calendarMeeting</c> (full copy with attendees),
    /// clears the candidates; null unlinks and sets <c>calendarLinkDeclined</c>.
    /// </summary>
    public Task<bool> LinkCalendarMeetingAsync(Guid id, Calendar.CalendarMeeting? meeting) => RunAsync(s => s.LinkCalendarMeeting(id, meeting));

    /// <summary>The linked calendar meeting of a row, or null.</summary>
    public static Calendar.CalendarMeeting? LinkedCalendarMeeting(Recording recording)
    {
        ArgumentNullException.ThrowIfNull(recording);
        return recording.CalendarMeeting;
    }

    // P7 B end.

    /// <summary>The audio file of a row (it may not exist; see <see cref="Recording.HasAttachedAudio"/>).</summary>
    public string AudioPath(Recording recording) => Path.Combine(paths.RecordingsDirectory, recording.AudioFileName);

    public void Dispose() => queue.Dispose();

    private Task<T> RunAsync<T>(Func<RecordingsLibraryStorage, T> work) => RunAsync(work, requireLoaded: true, CancellationToken.None);

    private async Task<T> RunAsync<T>(Func<RecordingsLibraryStorage, T> work, bool requireLoaded, CancellationToken cancellationToken)
    {
        await queue.WaitAsync(cancellationToken).ConfigureAwait(false);
        bool changed;
        T result;
        try
        {
            result = await Task.Run(
                () =>
                {
                    if (requireLoaded && storage is null)
                    {
                        throw new InvalidOperationException("Call LoadAsync first.");
                    }

                    var value = work(storage!);
                    return value;
                },
                cancellationToken).ConfigureAwait(false);
            changed = Publish();
        }
        finally
        {
            queue.Release();
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    private bool Publish()
    {
        if (storage is null)
        {
            return false;
        }

        var next = storage.Recordings.ToArray();
        var nextUsage = storage.UsageStatRows;
        var changed = !next.SequenceEqual(items, ReferenceEqualityComparer.Instance)
            || !nextUsage.SequenceEqual(usageStatRows)
            || IsLoaded != storage.HasLoadedLibrary;
        items = next;
        usageStatRows = nextUsage;
        IsLoaded = storage.HasLoadedLibrary;
        LoadIsComplete = storage.LoadIsComplete;
        return changed;
    }
}
