using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Meetings.Translation;

/// <summary>One after-Stop translation job.</summary>
/// <param name="AudioPath">The audio the engine reads: the job's WAV copy, else the library file.</param>
public sealed record MeetingTranslationJob(Guid RecordingId, string AudioPath, string Target, string EngineId, string? ModelId);

/// <summary>
/// The <c>translate</c> action of the meeting queue (spec 11 sections 4.2 and 4.5, Q45): a Translate meeting recorded on
/// an engine without live two-way translation, a Translate meeting with no live text, and a recovered Translate meeting
/// ("Recover and transcribe now"). Every other action goes to the inner queue. A job runs at once and is not journaled
/// (as the P3 queue).
/// <para>OPEN-QUESTION Q45: the spec asks to journal <c>translate</c> with <c>engineOverride</c> in S1's queue journal
/// (section 3.4); this decorator does not journal until S1's <c>MeetingTranscriptionQueue</c> merges.</para>
/// <para>OPEN-QUESTION: Windows has no FLAC decoder, so Whisper cannot read a library FLAC; a recovered meeting keeps its
/// stitched WAV and works, a FLAC row on Whisper fails with the engine error.</para>
/// </summary>
/// <param name="recoveryJob">A recovered row: its target (<see cref="MeetingTranslationRouting.RecoveryTarget"/>) and the
/// current Translate meeting route.</param>
public sealed class MeetingTranslationQueue(
    IMeetingTranscriptionQueue inner,
    RecordingsLibrary library,
    Func<MeetingTranslationJob, MeetingTranslationRunner> runnerFor,
    Func<Recording, (string Target, RunTimeRoute Route)> recoveryJob,
    Action<Action> post,
    IProcessingBoard? board = null) : IMeetingTranscriptionQueue
{
    private readonly IProcessingBoard board = board ?? NoProcessingBoard.Instance;

    /// <summary>The last job's task (tests wait on it).</summary>
    public Task LastJob { get; private set; } = Task.CompletedTask;

    public bool Enqueue(Guid recordingId, QueueJournalEntry.QueueAction action, string? textIfItFails = null)
    {
        if (action != QueueJournalEntry.QueueAction.Translate)
        {
            return inner.Enqueue(recordingId, action, textIfItFails);
        }

        var recording = library.Items.FirstOrDefault(r => r.Id == recordingId);
        if (recording is null || !recording.HasAttachedAudio)
        {
            Log.App.Warning($"Meeting translation queue refused {recordingId}");
            return false;
        }

        var (target, route) = recoveryJob(recording);
        if (RunTimeRouting.StartError(route) is { } refusal)
        {
            Log.App.Warning($"Meeting translation queue refused {recordingId}: {Log.Public(route.EngineId)} {Log.Public(refusal)}");
            return false;
        }

        return EnqueueTranslate(recordingId, target, route.EngineId, route.ModelId, wavPath: null);
    }

    /// <summary>Queues a translation of <paramref name="recordingId"/> into <paramref name="target"/> on an engine.
    /// <paramref name="wavPath"/> is a WAV copy the job deletes when it ends.</summary>
    public bool EnqueueTranslate(Guid recordingId, string target, string engineId, string? modelId, string? wavPath)
    {
        var recording = library.Items.FirstOrDefault(r => r.Id == recordingId);
        if (recording is null || (wavPath is null && !recording.HasAttachedAudio))
        {
            Log.App.Warning($"Meeting translation queue refused {recordingId}");
            DeleteCopy(wavPath);
            return false;
        }

        var job = new MeetingTranslationJob(recordingId, wavPath ?? library.AudioPath(recording), target, engineId, modelId);
        var started = new TaskCompletionSource();
        LastJob = started.Task;
        post(() => _ = RunAsync(job, wavPath, started));
        Log.App.Info($"Meeting translation queued {recordingId} engine={Log.Public(engineId)} target={Log.Public(target)}");
        return true;
    }

    private async Task RunAsync(MeetingTranslationJob job, string? copy, TaskCompletionSource done)
    {
        var id = job.RecordingId;
        var lane = MeetingEngineIds.IsLocal(job.EngineId) ? WorkLane.OnThisPc : WorkLane.Cloud;
        board.Start(id, WorkKind.Translation, lane);
        try
        {
            await library.UpdateStatusAsync(id, ProcessingStatus.Processing, translationTargetLanguageCode: job.Target);
            var text = await runnerFor(job).TranslateAsync(job.EngineId, job.Target, job.ModelId, CancellationToken.None);
            await library.CompleteTranscriptionAsync(
                id,
                ProcessingStatus.Translated,
                text,
                segments: null,
                TranscriptVersion.VersionKind.Translation,
                translationTargetLanguageCode: job.Target,
                provenance: new GeneratedTranscriptProvenance { Provider = job.EngineId },
                provider: job.EngineId == MeetingEngineIds.DidunyCloud ? "cloud" : "local");
            Log.App.Info($"Meeting translation queue: translated {id} chars={text.Length}");
        }
        catch (Exception ex)
        {
            Log.App.Error($"Meeting translation queue: failed {id} {Log.Error(ex)}");
            var key = ex is MeetingTranslationStepException ? MeetingTranslationKeys.StepFailed : Dictation.DictationMessages.ForError(ex).Key;
            await library.UpdateStatusAsync(id, ProcessingStatus.Failed, error: key);
        }
        finally
        {
            board.Finish(id, WorkKind.Translation);
            DeleteCopy(copy);
            done.TrySetResult();
        }
    }

    private static void DeleteCopy(string? path)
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
            Log.App.Warning($"Meeting translation: WAV copy not deleted {Log.Error(ex)}");
        }
    }
}
