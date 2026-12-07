using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Meetings.Translation;

/// <summary>One after-Stop translation job (the runner's inputs).</summary>
/// <param name="AudioPath">The audio the engine reads (a 16 kHz WAV for an engine on this PC).</param>
public sealed record MeetingTranslationJob(Guid RecordingId, string AudioPath, string Target, string EngineId, string? ModelId);

/// <summary>
/// The <c>translate</c> entry of the meeting queue (spec 11 sections 4.2 and 4.5, Q45): a Translate meeting recorded on
/// an engine without live two-way translation, and a recovered Translate meeting ("Recover and transcribe now"), which
/// gets its saved target and the current Translate meeting route here. The meeting queue
/// (<see cref="MeetingTranscriptionQueue"/>) runs the job: journal with <c>engineOverride</c>, lanes, the processing
/// board, the FLAC read for an engine on this PC. Every other action goes to it unchanged.
/// </summary>
/// <param name="recoveryJob">A recovered row: its target (<see cref="MeetingTranslationRouting.RecoveryTarget"/>) and the
/// current Translate meeting route.</param>
public sealed class MeetingTranslationQueue(
    IMeetingTranscriptionQueue inner,
    RecordingsLibrary library,
    Func<Recording, (string Target, RunTimeRoute Route)> recoveryJob) : IMeetingTranscriptionQueue
{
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

        return EnqueueTranslate(recordingId, target, route.EngineId, route.ModelId);
    }

    public bool Enqueue(Guid recordingId, MeetingQueueRequest request) => inner.Enqueue(recordingId, request);

    /// <summary>Queues a translation of <paramref name="recordingId"/> into <paramref name="target"/> on an engine.</summary>
    public bool EnqueueTranslate(Guid recordingId, string target, string engineId, string? modelId)
    {
        var queued = inner.Enqueue(recordingId, new MeetingQueueRequest(MeetingQueueAction.Translate)
        {
            EngineOverride = engineId,
            WhisperModelOverride = modelId,
            TargetLanguage = target,
        });
        Log.App.Info($"Meeting translation queued={queued} {recordingId} engine={Log.Public(engineId)} target={Log.Public(target)}");
        return queued;
    }
}
