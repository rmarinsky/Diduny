using Diduny.Win.Core.Engines.ElevenLabs;
using Diduny.Win.Core.Engines.Whisper;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Engines;

/// <summary>ElevenLabs batch as the shared batch contract. The provider-side transcript is queued for delete.</summary>
public sealed class ElevenLabsBatchTranscriber(ElevenLabsBatchService service, RemoteDeletionQueue? deletes) : IBatchTranscriber
{
    public async Task<EngineTranscript> TranscribeAsync(string wavPath, EngineRequest request, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            var result = await service.TranscribeAsync(wavPath, request.Language, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (result.TranscriptionId is { } id && deletes is not null)
            {
                deletes.Enqueue(MeetingEngineIds.ElevenLabs, id);
                _ = deletes.ProcessAsync();
            }

            return new EngineTranscript(result.Text, [], MeetingEngineIds.ElevenLabs, ElevenLabsProvider.BatchModelId);
        }
        catch (ElevenLabsException ex)
        {
            throw new EngineFailureException(ex.Failure);
        }
    }
}

/// <summary>
/// The engines of spec 10 §8.1 for the shared contract (§17.3). Diduny Cloud keeps its own path
/// (<c>IDictationRealtimeSession</c>, <c>IDictationCloud</c>): <see cref="CreateLive"/> and <see cref="Batch"/> return
/// null for it. Apple Speech is dropped; Parakeet stays hidden (Q20 spike did not pass, see the PR).
/// </summary>
public sealed class TranscriptionEngines(
    SettingsStore settings,
    WhisperModelManager whisperModels,
    IWhisperRuntime whisperRuntime,
    ProviderKeyStore keys,
    HttpClient http,
    RemoteDeletionQueue? remoteDeletes = null) : ITranscriptionEngines
{
    private readonly ModeDefaults modes = new(settings);

    public ModeDefaults Modes => modes;

    public WhisperModelManager WhisperModels => whisperModels;

    public EngineReadiness Readiness(string engineId, SttJob job) => engineId switch
    {
        // Mac LiveEngineReadinessSource: Diduny Cloud reads ready; sign-in is checked at Start.
        MeetingEngineIds.DidunyCloud => new EngineReadiness(EngineReadinessState.Ready),
        MeetingEngineIds.ElevenLabs => keys.HasKey(MeetingEngineIds.ElevenLabs)
            ? new EngineReadiness(EngineReadinessState.Ready)
            : new EngineReadiness(EngineReadinessState.NeedsKey),
        MeetingEngineIds.Whisper => whisperModels.Downloaded.Count > 0
            ? new EngineReadiness(EngineReadinessState.Ready)
            : new EngineReadiness(EngineReadinessState.NotDownloaded, WhisperModelCatalog.Find(WhisperModelCatalog.RecommendedName)!.SizeBytes),

        // OPEN-QUESTION Q20: Parakeet ships only when the spike passes the gate; until then hidden on every PC.
        MeetingEngineIds.Parakeet => new EngineReadiness(EngineReadinessState.UnsupportedHardware),
        _ => new EngineReadiness(EngineReadinessState.Unavailable),
    };

    public EngineChoice DefaultFor(SttJob job) => modes.Selection(job).ToChoice();

    /// <summary>The route of a dictation or voice translation at Start (spec 10 §8.4).</summary>
    public RunTimeRoute Route(SttJob job, bool signedIn, JobProviderSelection? @override = null) =>
        RunTimeRouting.Route(job, modes, id => Readiness(id, job), whisperModels.State, signedIn, @override);

    public ILiveTranscriber? CreateLive(EngineChoice choice, SttJob job)
    {
        ArgumentNullException.ThrowIfNull(choice);
        switch (choice.EngineId)
        {
            case MeetingEngineIds.ElevenLabs when keys.Key(MeetingEngineIds.ElevenLabs) is { } key:
                return new ElevenLabsRealtimeTranscriber(key, settings.SpeechLanguageHints);

            // DictationSwitchPlan.target: Whisper → after Stop when translating, else the live preview. P6 S1: a meeting's This PC
            // segment uses the same preview (Mac WhisperEngineSession).
            case MeetingEngineIds.Whisper when job is SttJob.Dictation or SttJob.Meeting && ModelFor(choice) is { } model:
                return new WhisperPreviewTranscriber(
                    whisperRuntime, whisperModels.ModelPath(model), WhisperBatchTranscriber.WhisperLanguage(settings.WhisperLanguage), settings.WhisperPrompt);
            default:
                return null;
        }
    }

    public IBatchTranscriber? Batch(EngineChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        return choice.EngineId switch
        {
            MeetingEngineIds.Whisper => new WhisperBatchTranscriber(whisperRuntime, whisperModels, choice.ModelId),
            MeetingEngineIds.ElevenLabs => new ElevenLabsBatchTranscriber(
                new ElevenLabsBatchService(http, () => keys.Key(MeetingEngineIds.ElevenLabs)), remoteDeletes),
            _ => null,
        };
    }

    /// <summary>Loads the Whisper model at recording start (Mac <c>beginRecordingHold</c>).</summary>
    public void PreloadWhisper(EngineChoice choice)
    {
        if (choice.EngineId == MeetingEngineIds.Whisper && ModelFor(choice) is { } model)
        {
            whisperRuntime.Preload(whisperModels.ModelPath(model));
            Log.Transcription.Info($"Whisper preload {Log.Public(model.Name)}");
        }
    }

    private WhisperModel? ModelFor(EngineChoice choice) =>
        WhisperModelCatalog.Find(choice.ModelId) is { } named && whisperModels.IsDownloaded(named) ? named : whisperModels.SelectedModel();
}
