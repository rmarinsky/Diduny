using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.Switch;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings.Engine;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Processing;
using Diduny.Win.Core.Realtime;

using Diduny.Win.Core.Session;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Meetings;

/// <summary><see cref="IMeetingRealtimeSession"/> over a <see cref="CloudRealtimeClient"/>.</summary>
/// <param name="userContext">P5: the vocabulary sent as <c>user_context</c> when the options carry none.</param>
public sealed class CloudMeetingRealtimeSession(CloudRealtimeClient client, Func<SpeechUserContext?>? userContext = null) : IMeetingRealtimeSession
{
    public event Action<IReadOnlyList<RealtimeToken>>? TokensReceived
    {
        add => client.TokensReceived += value;
        remove => client.TokensReceived -= value;
    }

    public event Action<RealtimeSegmentBoundary>? SegmentBoundaryReceived
    {
        add => client.SegmentBoundaryReceived += value;
        remove => client.SegmentBoundaryReceived -= value;
    }

    public event Action<RealtimeConnectionStatus>? StatusChanged
    {
        add => client.StatusChanged += value;
        remove => client.StatusChanged -= value;
    }

    public bool DidDropAudio => client.DidDropAudio;

    public Task ConnectAsync(RealtimeSessionOptions options) =>
        client.ConnectAsync(options.UserContext is null ? options with { UserContext = userContext?.Invoke() } : options);

    public void SendAudio(ReadOnlySpan<byte> chunk) => client.SendAudio(chunk);

    public Task<RealtimeFinalizeResult> FinalizeAsync(RealtimeFinalizeProfile profile) => client.FinalizeAsync(profile);

    public Task DisconnectAsync() => client.DisconnectAsync();
}

/// <summary><see cref="IMeetingCloud"/> over the Core proxy clients.</summary>
public sealed class CloudMeetingServices(
    AuthService auth,
    TranscriptCleanupService cleanup,
    Func<CloudRealtimeClient> realtimeClientFactory,
    Func<SpeechUserContext?>? userContext = null) : IMeetingCloud
{
    // OPEN-QUESTION: Windows keeps no usage cache yet, so "usage allows" is the Mac rule with no cached usage
    // (UsageService.CanOfferCloudTranscription(session, null)): signed in. A 402 on the socket still ends the live text.
    public bool CanOfferCloudTranscription => UsageService.CanOfferCloudTranscription(auth.IsLoggedIn, null);

    public void PrefetchAccessToken() => _ = auth.GetAccessTokenAsync().ContinueWith(
        t => _ = t.Exception,
        CancellationToken.None,
        TaskContinuationOptions.OnlyOnFaulted,
        TaskScheduler.Default);

    public IMeetingRealtimeSession CreateRealtimeSession() => new CloudMeetingRealtimeSession(realtimeClientFactory(), userContext);

    public async Task<string> CleanAsync(string rawText, IReadOnlyList<string> fillerWords, CancellationToken cancellationToken)
    {
        try
        {
            return await cleanup.CleanAsync(rawText, fillerWords, TranscriptCleanupService.DefaultTimeout, serverCleanup: true, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            Log.Network.Warning($"Meeting cleanup failed, raw text kept {Log.Error(ex)}");
            return rawText;
        }
    }
}

/// <summary>What <see cref="MeetingTranscriptionQueue"/> needs.</summary>
public sealed class MeetingQueueDependencies
{
    public required RecordingsLibrary Library { get; init; }

    public required MeetingQueueEngineRunner Runner { get; init; }

    /// <summary>A Diduny session (signed in).</summary>
    public required Func<bool> HasSession { get; init; }

    /// <summary>The Whisper model (null: the selected one) is downloaded.</summary>
    public Func<string?, bool> LocalModelIsAvailable { get; init; } = _ => false;

    public Func<bool> HasElevenLabsKey { get; init; } = () => false;

    public Func<IReadOnlyList<string>> LanguageHints { get; init; } = () => [];

    /// <summary><c>processing_queue.json</c>; null: no journal (tests).</summary>
    public QueueJournal? Journal { get; init; }

    public IProcessingBoard Board { get; init; } = NoProcessingBoard.Instance;

    public IMeetingSpeakerLabeler Labeler { get; init; } = PassThroughSpeakerLabeler.Instance;

    /// <summary>The localized "[part not transcribed]" (spec 10 §10.1); it is saved text, so the app words it.</summary>
    public Func<string> PartNotTranscribed { get; init; } = () => "[part not transcribed]";

    /// <summary>Where the slices and WAV copies go. Default: the temp folder.</summary>
    public string? WorkDirectory { get; init; }

    // P7 D
    /// <summary>
    /// A trimmed recording's selected audio as a new temp 16 kHz mono WAV, <c>(stored file, range)</c> (spec 12
    /// section 9.1, Native <c>AudioRangeExporter</c>). The queue deletes it after the job, also on failure. Null: the
    /// whole file is transcribed.
    /// </summary>
    public Func<string, AudioTrimRange, CancellationToken, Task<string>>? TrimmedAudio { get; init; }

    // P9 jobs
    /// <summary>
    /// Diduny Cloud whole-file transcriptions through <c>POST /api/v1/jobs</c> (spec 14 section 12): the job id goes into
    /// the journal after the upload, so a restart waits for the same job. Null: the runner's cloud call (tests).
    /// </summary>
    public IMeetingCloudJobs? CloudJobs { get; init; }
}

// P9 jobs
/// <summary>The cloud jobs the meeting queue runs (spec 14 section 12).</summary>
public interface IMeetingCloudJobs
{
    /// <summary>Uploads <paramref name="audioPath"/>, reports the job id, then waits for the transcript.</summary>
    Task<GeneratedTranscript> TranscribeAsync(
        string audioPath,
        bool diarize,
        IReadOnlyList<string> hints,
        Calendar.CalendarMeeting? calendarMeeting,
        Action<string> onSubmitted,
        CancellationToken cancellationToken);

    /// <summary>Waits for a job submitted before; 404/410 throw <see cref="JobGoneException"/>.</summary>
    Task<GeneratedTranscript> ResumeAsync(string jobId, bool diarize, CancellationToken cancellationToken);
}

// Port of: RecordingQueueService.transcribeViaJobs, the config half (Diduny/Core/Services/RecordingQueueService.swift)
/// <summary><see cref="IMeetingCloudJobs"/> over <see cref="AsyncTranscriptionJobService"/>: the meeting config with the
/// language hints, diarization and <c>user_context</c> (the linked calendar meeting's title and names).</summary>
public sealed class CloudMeetingJobs(
    AsyncTranscriptionJobService service,
    Func<Calendar.CalendarMeeting?, SpeechUserContext?> userContext) : IMeetingCloudJobs
{
    public Task<GeneratedTranscript> TranscribeAsync(
        string audioPath,
        bool diarize,
        IReadOnlyList<string> hints,
        Calendar.CalendarMeeting? calendarMeeting,
        Action<string> onSubmitted,
        CancellationToken cancellationToken)
    {
        var config = CloudTranscriptionService.MakeTranscriptionConfig(CloudTranscriptionService.ResolveLanguageConfig(hints), enableSpeakerDiarization: diarize);
        userContext(calendarMeeting)?.Apply(config);
        return service.TranscribeFileDetailedWithRetryAsync(audioPath, config, onSubmitted, cancellationToken: cancellationToken);
    }

    public Task<GeneratedTranscript> ResumeAsync(string jobId, bool diarize, CancellationToken cancellationToken) =>
        service.ResumeFileDetailedAsync(
            jobId,
            CloudTranscriptionService.MakeTranscriptionConfig(new CloudLanguageConfig([], false), enableSpeakerDiarization: diarize),
            cancellationToken: cancellationToken);
}

// Port of: RecordingQueueService (Diduny/Core/Services/RecordingQueueService.swift), the meeting part: the actions,
// the lanes, the journal, the preflight, the usage-limit fall-back, processParts and the board.
/// <summary>
/// The after-Stop queue of meetings (spec 11 section 3.4). Engines on this PC take one recording at a time, the cloud
/// up to <see cref="ProcessingBoard.CloudLaneLimit"/> (the lane rule is <see cref="ProcessingBoard.LaneHasRoom"/>). Only <c>transcribe</c>, <c>transcribeDiarize</c> and <c>translate</c> are journalled:
/// they can be redone from the recording alone. A parts job that a closed app interrupts leaves the row
/// <c>processing</c>, and the library makes it <c>unprocessed</c> at the next launch, so "Transcribe again" works.
/// Thread-safe; jobs run on the thread pool.
/// </summary>
public sealed class MeetingTranscriptionQueue : IMeetingTranscriptionQueue
{
    private readonly MeetingQueueDependencies deps;
    private readonly Lock gate = new();
    private readonly List<Item> pending = [];
    private readonly List<Item> running = [];
    private readonly List<QueueJournalEntry> journal = [];

    public MeetingTranscriptionQueue(MeetingQueueDependencies dependencies)
    {
        deps = dependencies;
        journal.AddRange(deps.Journal?.Load() ?? []);
    }

    /// <summary>Completes when nothing is queued or running (tests and app exit).</summary>
    public bool IsIdle
    {
        get
        {
            lock (gate)
            {
                return pending.Count == 0 && running.Count == 0;
            }
        }
    }

    /// <summary>P10 CLI: recordings waiting to run (<c>diduny status</c> "waiting to be transcribed").</summary>
    public int PendingCount
    {
        get
        {
            lock (gate)
            {
                return pending.Count;
            }
        }
    }

    public static WorkLane LaneFor(MeetingQueueRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Action is MeetingQueueAction.TranscribeParts or MeetingQueueAction.TranslateParts
            || MeetingEngineIds.IsLocal(request.EngineOverride ?? MeetingEngineIds.DidunyCloud)
            ? WorkLane.OnThisPc
            : WorkLane.Cloud;
    }


    public bool Enqueue(Guid recordingId, QueueJournalEntry.QueueAction action, string? textIfItFails = null) =>
        Enqueue(recordingId, new MeetingQueueRequest(action switch
        {
            QueueJournalEntry.QueueAction.Transcribe => MeetingQueueAction.Transcribe,
            QueueJournalEntry.QueueAction.Translate => MeetingQueueAction.Translate,
            _ => MeetingQueueAction.TranscribeDiarize,
        })
        { TextIfItFails = textIfItFails });

    public bool Enqueue(Guid recordingId, MeetingQueueRequest request) => Enqueue(recordingId, request, resumeCloudJobId: null);

    /// <summary>P9 jobs: <paramref name="resumeCloudJobId"/> is a cloud job submitted before a restart.</summary>
    private bool Enqueue(Guid recordingId, MeetingQueueRequest request, string? resumeCloudJobId)
    {
        ArgumentNullException.ThrowIfNull(request);
        var recording = deps.Library.Items.FirstOrDefault(r => r.Id == recordingId);
        if (recording is null || !recording.HasAttachedAudio)
        {
            Log.App.Warning($"Meeting queue refused {recordingId} action={Log.Public(request.Action)}: no audio");
            return false;
        }

        if (PreflightError(request) is { } error)
        {
            Log.App.Warning($"Meeting queue refused {recordingId} action={Log.Public(request.Action)}: {Log.Public(error)}");
            _ = deps.Library.UpdateStatusAsync(recordingId, ProcessingStatus.Failed, text: request.TextIfItFails, error: error);
            return false;
        }

        lock (gate)
        {
            if (pending.Any(i => i.Id == recordingId) || running.Any(i => i.Id == recordingId))
            {
                return true;
            }

            pending.Add(new Item(recordingId, request));

            // P9 jobs: a cloud job whose wait was interrupted is picked up again instead of uploading twice.
            WriteJournal(recordingId, request, resumeCloudJobId ?? JournalledCloudJobId(recordingId, request));
        }

        _ = deps.Library.UpdateStatusAsync(recordingId, ProcessingStatus.Processing);
        Schedule();
        return true;
    }

    /// <summary>Launch: the journalled items run again (Swift <c>resumeInterrupted</c>).</summary>
    public int ResumeInterrupted()
    {
        List<QueueJournalEntry> entries;
        lock (gate)
        {
            entries = [.. journal];
        }

        var resumed = 0;
        foreach (var entry in entries)
        {
            var request = new MeetingQueueRequest(entry.Action switch
            {
                QueueJournalEntry.QueueAction.Transcribe => MeetingQueueAction.Transcribe,
                QueueJournalEntry.QueueAction.Translate => MeetingQueueAction.Translate,
                _ => MeetingQueueAction.TranscribeDiarize,
            })
            {
                EngineOverride = entry.EngineOverride,
                WhisperModelOverride = entry.WhisperModelOverride,
                TargetLanguage = entry.TargetLanguage,
                SpeakerLabels = entry.SpeakerLabels,
            };
            lock (gate)
            {
                RemoveFromJournal(entry.RecordingId);
            }

            if (Enqueue(entry.RecordingId, request, entry.CloudJobId))
            {
                resumed++;
            }
        }

        Log.App.Info($"Meeting queue resumed {resumed} of {entries.Count}");
        return resumed;
    }

    /// <summary>The journal entries now (tests).</summary>
    public IReadOnlyList<QueueJournalEntry> JournalEntries()
    {
        lock (gate)
        {
            return [.. journal];
        }
    }

    // MARK: - Preflight

    /// <summary>Why an item cannot run now, as a message key; null when it can. Parts report per part.</summary>
    public string? PreflightError(MeetingQueueRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Action is MeetingQueueAction.TranscribeParts or MeetingQueueAction.TranslateParts)
        {
            return null;
        }

        var engine = request.EngineOverride ?? MeetingEngineIds.DidunyCloud;
        if (engine == MeetingEngineIds.ElevenLabs)
        {
            // The user's key transcribes; only the Diduny text step needs sign-in.
            if (!deps.HasElevenLabsKey())
            {
                return EngineMessageKeys.EngineUnavailable;
            }

            return request.Action == MeetingQueueAction.Translate && !deps.HasSession() ? DictationMessageKeys.SignInRequired : null;
        }

        var local = MeetingEngineIds.IsLocal(engine);

        // C22: an engine named for this run that works on this PC needs no Diduny session.
        if (!deps.HasSession() && !(request.EngineOverride is not null && local))
        {
            return DictationMessageKeys.SignInRequired;
        }

        return local && !deps.LocalModelIsAvailable(request.WhisperModelOverride) ? EngineMessageKeys.LocalEngineNotReady : null;
    }

    // MARK: - Lanes

    private void Schedule()
    {
        var start = new List<Item>();
        lock (gate)
        {
            foreach (var item in pending.ToList())
            {
                var lane = LaneFor(item.Request);
                if (ProcessingBoard.LaneHasRoom(lane, running.Select(r => LaneFor(r.Request))))
                {
                    pending.Remove(item);
                    running.Add(item);
                    start.Add(item);
                }
            }
        }

        foreach (var item in start)
        {
            _ = Task.Run(() => RunAsync(item));
        }
    }

    private async Task RunAsync(Item item)
    {
        var kind = item.Request.Action is MeetingQueueAction.Translate or MeetingQueueAction.TranslateParts ? WorkKind.Translation : WorkKind.Transcription;
        deps.Board.Start(item.Id, kind, LaneFor(item.Request));
        Item? retry = null;
        var keepJournal = false;
        try
        {
            retry = await ProcessAsync(item);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // P9 jobs: a network failure or an interrupted wait keeps the entry (and its job id) for the next try.
            keepJournal = JobWaitInterruptedException.JobMayStillFinish(ex);
            Log.App.Error($"Meeting queue: {item.Id} failed {Log.Error(ex)}");
            await deps.Library.UpdateStatusAsync(item.Id, ProcessingStatus.Failed, text: item.Request.TextIfItFails, error: ErrorKey(ex));
        }
        finally
        {
            deps.Board.Finish(item.Id, kind);
            lock (gate)
            {
                running.Remove(item);
                if (retry is not null)
                {
                    pending.Insert(0, retry);
                    WriteJournal(retry.Id, retry.Request, cloudJobId: null);
                }
                else if (!keepJournal)
                {
                    RemoveFromJournal(item.Id);
                }
            }

            Schedule();
        }
    }

    // MARK: - Work

    /// <summary>Runs one item; a new item when it must run again on this PC (the usage-limit fall-back).</summary>
    private async Task<Item?> ProcessAsync(Item item)
    {
        var request = item.Request;
        var recording = deps.Library.Items.FirstOrDefault(r => r.Id == item.Id);
        if (recording is null)
        {
            return null;
        }

        var audioPath = deps.Library.AudioPath(recording);
        if (!File.Exists(audioPath))
        {
            await deps.Library.UpdateStatusAsync(item.Id, ProcessingStatus.Failed, error: "AudioFileNotFound");
            return null;
        }

        if (request.Action is MeetingQueueAction.TranscribeParts or MeetingQueueAction.TranslateParts)
        {
            await ProcessPartsAsync(item, audioPath, recording.CalendarMeeting);
            return null;
        }

        var engine = request.EngineOverride ?? MeetingEngineIds.DidunyCloud;
        string? wavCopy = null;
        string? trimmed = null;
        try
        {
            var path = audioPath;

            // P7 D: a trimmed recording sends only its selection (16 kHz mono WAV: every engine takes it as is).
            if (deps.TrimmedAudio is not null && Library.Trim.RecordingTrimRules.ValidTrimRange(recording) is { } range)
            {
                trimmed = await deps.TrimmedAudio(audioPath, range, CancellationToken.None);
                path = trimmed;
            }
            else if (engine != MeetingEngineIds.DidunyCloud)
            {
                wavCopy = WriteWork(MeetingFlacReader.ReadAsWav(audioPath));
                path = wavCopy;
            }

            MeetingRunTranscript transcript;
            ProcessingStatus status;
            var viaJobs = false;
            if (request.Action == MeetingQueueAction.Translate)
            {
                transcript = await deps.Runner.TranslateAsync(engine, request.WhisperModelOverride, path, request.TargetLanguage ?? "en", CancellationToken.None);
                status = ProcessingStatus.Translated;
            }
            else
            {
                var diarize = request.Action == MeetingQueueAction.TranscribeDiarize;
                if (engine == MeetingEngineIds.DidunyCloud && deps.CloudJobs is { } jobs)
                {
                    // P9 jobs
                    transcript = await TranscribeViaJobsAsync(jobs, item.Id, path, diarize, recording.CalendarMeeting);
                    viaJobs = true;
                }
                else
                {
                    transcript = await deps.Runner.TranscribeAsync(engine, request.WhisperModelOverride, path, diarize, deps.LanguageHints(), CancellationToken.None, recording.CalendarMeeting);
                }

                status = ProcessingStatus.Transcribed;
            }

            var local = MeetingEngineIds.IsLocal(engine);
            // P7 D, OPEN-QUESTION: the Me / Others labeler reads the whole tracks file, so a trimmed run has no local labels.
            if (local && status == ProcessingStatus.Transcribed && request.SpeakerLabels != false && trimmed is null)
            {
                var labelled = await deps.Labeler.LabelAsync(recording, transcript.Text, transcript.Segments, CancellationToken.None);
                transcript = new MeetingRunTranscript(labelled.Text, labelled.Segments);
            }

            // P9 jobs: a cloud job's text is already formatted (Mac DiarizedTranscriptFormatter); its segments are kept.
            var text = viaJobs ? transcript.Text : TimedTranscriptRenderer.Render(transcript.Segments, transcript.Text);
            await deps.Library.CompleteTranscriptionAsync(
                item.Id,
                status,
                text,
                status == ProcessingStatus.Transcribed && transcript.Segments.Count > 0 ? transcript.Segments : null,
                status == ProcessingStatus.Translated ? TranscriptVersion.VersionKind.Translation
                    : local ? TranscriptVersion.VersionKind.Local : TranscriptVersion.VersionKind.Cloud,
                translationTargetLanguageCode: status == ProcessingStatus.Translated ? request.TargetLanguage : null,
                provenance: new GeneratedTranscriptProvenance { Provider = engine },
                provider: engine == MeetingEngineIds.DidunyCloud ? "cloud" : engine);
            Log.App.Info($"Meeting queue: {item.Id} done by {Log.Public(engine)}");
            return null;
        }
        catch (UsageLimitExceededException) when (engine == MeetingEngineIds.DidunyCloud && request.LocalFallbackOnUsageLimit && deps.LocalModelIsAvailable(null))
        {
            // C16: the cloud ran out at Stop time; the meeting is transcribed on this PC instead.
            Log.App.Info($"Meeting queue: cloud usage limit for {item.Id}, retrying on this PC");
            return new Item(item.Id, request with
            {
                Action = request.Action == MeetingQueueAction.TranscribeDiarize ? MeetingQueueAction.Transcribe : request.Action,
                EngineOverride = MeetingEngineIds.Whisper,
                LocalFallbackOnUsageLimit = false,
            });
        }
        finally
        {
            DeleteWork(wavCopy);
            DeleteWork(trimmed);
        }
    }

    // Port of: processParts. Each range is cut from the 16 kHz WAV and run on its engine; cloud ranges keep their turns.
    private async Task ProcessPartsAsync(Item item, string audioPath, Calendar.CalendarMeeting? calendarMeeting)
    {
        var request = item.Request;
        var target = request.Action == MeetingQueueAction.TranslateParts ? request.TargetLanguage ?? "en" : null;
        var wav = MeetingFlacReader.ReadAsWav(audioPath);
        var parts = request.Parts ?? [];
        var (text, error) = await MeetingQueueEngineRunner.ComposePartsAsync(
            parts,
            async (range, engine) =>
            {
                var model = engine == MeetingEngineIds.Whisper ? request.WhisperModelOverride : null;
                var start = (int)Math.Round((range?.StartSeconds ?? 0) * MeetingWav.SampleRate);
                int? end = range is { } r ? (int)Math.Round(r.EndSeconds * MeetingWav.SampleRate) : null;
                var slice = WavSlice.Slice(wav, start, end) ?? throw new InvalidDataException("Empty part.");
                var path = WriteWork(slice);
                try
                {
                    if (target is not null)
                    {
                        return (await deps.Runner.TranslateAsync(engine, model, path, target, CancellationToken.None)).Text;
                    }

                    var transcript = await deps.Runner.TranscribeAsync(engine, model, path, diarize: true, deps.LanguageHints(), CancellationToken.None, calendarMeeting);
                    var offset = (int)Math.Round((range?.StartSeconds ?? 0) * 1000);
                    var segments = transcript.Segments.Select(s => s with
                    {
                        StartMilliseconds = s.StartMilliseconds + offset,
                        EndMilliseconds = s.EndMilliseconds + offset,
                    }).ToList();
                    return TimedTranscriptRenderer.Render(segments, transcript.Text);
                }
                finally
                {
                    DeleteWork(path);
                }
            },
            deps.PartNotTranscribed());
        var cloud = parts.Any(p => p is MeetingTranscriptPart.AfterStop { Engine: MeetingEngineIds.DidunyCloud or MeetingEngineIds.ElevenLabs });
        var partsEngine = parts.OfType<MeetingTranscriptPart.AfterStop>().Select(p => p.Engine).FirstOrDefault() ?? MeetingEngineIds.DidunyCloud;
        if (error is OperationCanceledException)
        {
            await deps.Library.UpdateStatusAsync(item.Id, ProcessingStatus.Unprocessed);
        }
        else if (error is not null)
        {
            Log.App.Error($"Meeting queue: a part of {item.Id} failed {Log.Error(error)}");
            await deps.Library.UpdateStatusAsync(item.Id, ProcessingStatus.Failed, text: text.Length == 0 ? request.TextIfItFails : text, error: ErrorKey(error));
        }
        else if (target is not null)
        {
            await deps.Library.CompleteTranscriptionAsync(item.Id, ProcessingStatus.Translated, text, null, TranscriptVersion.VersionKind.Translation, target, provider: partsEngine);
        }
        else
        {
            await deps.Library.CompleteTranscriptionAsync(
                item.Id,
                ProcessingStatus.Transcribed,
                text,
                null,
                cloud ? TranscriptVersion.VersionKind.Cloud : TranscriptVersion.VersionKind.Local,
                provenance: new GeneratedTranscriptProvenance { Provider = partsEngine },
                provider: cloud ? "cloud" : partsEngine);
            Log.App.Info($"Meeting queue: {item.Id} parts done ({parts.Count})");
        }
    }

    /// <summary>The row's error key; a failed Diduny text step has its own (Mac "Translation failed. Try again from the
    /// recording.").</summary>
    private static string ErrorKey(Exception error) =>
        error is Translation.MeetingTranslationStepException ? Translation.MeetingTranslationKeys.StepFailed
            : JobMessageKeys.For(error) ?? DictationMessages.ForError(error).Key; // P9 jobs

    // MARK: - Journal


    private void WriteJournal(Guid id, MeetingQueueRequest request, string? cloudJobId)
    {
        // Only actions that can be redone from the recording alone (Swift QueueJournal.Entry.Action).
        // OPEN-QUESTION Q45: translate is journalled with its engineOverride, so a recovered translation can run again.
        QueueJournalEntry.QueueAction? action = request.Action switch
        {
            MeetingQueueAction.Transcribe => QueueJournalEntry.QueueAction.Transcribe,
            MeetingQueueAction.TranscribeDiarize => QueueJournalEntry.QueueAction.TranscribeDiarize,
            MeetingQueueAction.Translate => QueueJournalEntry.QueueAction.Translate,
            _ => null,
        };
        if (action is not { } journalled || deps.Journal is null)
        {
            return;
        }

        journal.RemoveAll(e => e.RecordingId == id);
        journal.Add(new QueueJournalEntry
        {
            RecordingId = id,
            Action = journalled,
            EngineOverride = request.EngineOverride,
            WhisperModelOverride = request.WhisperModelOverride,
            TargetLanguage = request.TargetLanguage,
            SpeakerLabels = request.SpeakerLabels,
            CloudJobId = cloudJobId,
        });
        deps.Journal.Save(journal);
    }

    // P9 jobs. Callers hold the gate.
    /// <summary>The job id journalled for this recording and action on Diduny Cloud (Swift: same recording, same action).</summary>
    private string? JournalledCloudJobId(Guid id, MeetingQueueRequest request) =>
        (request.EngineOverride ?? MeetingEngineIds.DidunyCloud) == MeetingEngineIds.DidunyCloud
            ? journal.FirstOrDefault(e => e.RecordingId == id && e.Action == JournalAction(request.Action))?.CloudJobId
            : null;

    private static QueueJournalEntry.QueueAction? JournalAction(MeetingQueueAction action) => action switch
    {
        MeetingQueueAction.Transcribe => QueueJournalEntry.QueueAction.Transcribe,
        MeetingQueueAction.TranscribeDiarize => QueueJournalEntry.QueueAction.TranscribeDiarize,
        MeetingQueueAction.Translate => QueueJournalEntry.QueueAction.Translate,
        _ => null,
    };

    // Port of: RecordingQueueService.recordSubmittedJob (Diduny/Core/Services/RecordingQueueService.swift)
    private void RecordSubmittedJob(Guid id, string? jobId)
    {
        lock (gate)
        {
            var index = journal.FindIndex(e => e.RecordingId == id);
            if (index < 0 || deps.Journal is null || !running.Any(i => i.Id == id))
            {
                return;
            }

            journal[index] = journal[index] with { CloudJobId = jobId };
            deps.Journal.Save(journal);
        }
    }

    // Port of: RecordingQueueService.transcribeViaJobs (Diduny/Core/Services/RecordingQueueService.swift)
    /// <summary>A journalled job id is waited for (no upload); a job the server dropped (404/410) is uploaded again.</summary>
    private async Task<MeetingRunTranscript> TranscribeViaJobsAsync(IMeetingCloudJobs jobs, Guid id, string audioPath, bool diarize, Calendar.CalendarMeeting? calendarMeeting)
    {
        string? jobId;
        lock (gate)
        {
            jobId = journal.FirstOrDefault(e => e.RecordingId == id)?.CloudJobId;
        }

        if (jobId is not null)
        {
            try
            {
                Log.App.Info($"Meeting queue waits for cloud job {Log.Public(jobId)} submitted before, {id}");
                return ToRun(await jobs.ResumeAsync(jobId, diarize, CancellationToken.None));
            }
            catch (JobGoneException ex)
            {
                // The server dropped the job: upload again below.
                Log.App.Warning($"Meeting queue: cloud job {Log.Public(jobId)} is gone ({Log.Public(ex.StatusCode)}), uploading again");
                RecordSubmittedJob(id, null);
            }
        }

        var generated = await jobs.TranscribeAsync(audioPath, diarize, deps.LanguageHints(), calendarMeeting, submitted => RecordSubmittedJob(id, submitted), CancellationToken.None);
        return ToRun(generated);

        static MeetingRunTranscript ToRun(GeneratedTranscript transcript) => new(transcript.Text, transcript.Segments);
    }

    // Callers hold the gate.
    private void RemoveFromJournal(Guid id)
    {
        if (deps.Journal is not null && journal.RemoveAll(e => e.RecordingId == id) > 0)
        {
            deps.Journal.Save(journal);
        }
    }

    private string WriteWork(byte[] wav)
    {
        var directory = deps.WorkDirectory ?? Path.GetTempPath();
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "meeting-part-" + Guid.NewGuid().ToString("N") + ".wav");
        File.WriteAllBytes(path, wav);
        return path;
    }

    private static void DeleteWork(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.App.Warning($"Meeting queue: a work file stays {Log.Error(ex)}");
        }
    }

    private sealed record Item(Guid Id, MeetingQueueRequest Request);
}

/// <summary><see cref="IMeetingSettings"/> over settings.json.</summary>
public sealed class SettingsStoreMeetingSettings(SettingsStore store, Dictation.IDictationSettings dictation) : IMeetingSettings
{
    public MeetingAudioSource AudioSource => store.MeetingAudioSource;

    public double MicGain => store.MeetingMicGain;

    public double SystemGain => store.MeetingSystemGain;

    public bool SilenceAutoStopEnabled => store.MeetingSilenceAutoStopEnabled;

    public double SilenceAutoStopSeconds => store.MeetingSilenceAutoStopSeconds;

    // OPEN-QUESTION: settings.json has no meetingRealtimeTranscriptionEnabled toggle on Windows yet; the Mac default (on).
    public bool RealtimeTranscriptionEnabled => store.GetBool("meetingRealtimeTranscriptionEnabled") ?? true;

    public bool AutoPaste => dictation.AutoPaste;

    public bool EscapeCancelSaveAudio => dictation.EscapeCancelSaveAudio;

    public bool PlaySoundOnCompletion => dictation.PlaySoundOnCompletion;

    public string? PreferredDeviceUid => dictation.PreferredDeviceUid;

    public IReadOnlyList<string> FillerWords => dictation.FillerWords;

    public IReadOnlyList<string> SpeechLanguageHints => store.SpeechLanguageHints;
}
