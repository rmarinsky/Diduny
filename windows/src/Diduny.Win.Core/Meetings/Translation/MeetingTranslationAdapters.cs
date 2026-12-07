using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Session;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Meetings.Translation;

/// <summary><see cref="IMeetingTranslationServices"/> over settings.json, the engines and the proxy clients.</summary>
/// <param name="translateText">Diduny text translation: (text, target) → translation (<c>POST /api/v1/translations</c>).</param>
public sealed class MeetingTranslationServices(
    SettingsStore settings,
    TranscriptionEngines engines,
    AuthService auth,
    CloudTranscriptionService transcription,
    Func<string, string, CancellationToken, Task<string>> translateText,
    Func<SpeechUserContext?>? userContext = null) : IMeetingTranslationServices
{
    private MeetingTranslationQueue? queue;

    public bool IsSignedIn => auth.IsLoggedIn;

    // OPEN-QUESTION: Windows keeps no usage cache yet (as CloudMeetingServices): "quota allows" reads as signed in.
    public bool TranslationAvailable => UsageService.CanOfferCloudTranscription(auth.IsLoggedIn, null);

    public bool SilenceAutoStopEnabled => settings.MeetingTranslationSilenceAutoStopEnabled;

    public double SilenceAutoStopSeconds => settings.MeetingTranslationSilenceAutoStopSeconds;

    /// <summary>Set by the composition after the queue is built.</summary>
    public MeetingTranslationQueue Queue
    {
        get => queue ?? throw new InvalidOperationException("The meeting translation queue is not set.");
        set => queue = value;
    }

    public TranslationLanguagePair ResolvePair() => settings.TranslationPair ?? settings.DefaultTranslationLanguagePair;

    public void MarkPairUsed(TranslationLanguagePair pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        settings.LastUsedTranslationLanguagePairId = pair.Id;
    }

    public IReadOnlyList<string> LanguageHints(TranslationLanguagePair pair) => settings.TranslationLanguageHints(pair);

    public RunTimeRoute Route(string? engineOverride) =>
        engines.Route(SttJob.MeetingTranslation, auth.IsLoggedIn, engineOverride is null ? null : new JobProviderSelection(engineOverride));

    public async Task<string> TranslateTwoWayAsync(string audioPath, TranslationLanguagePair pair, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pair);
        var audio = await File.ReadAllBytesAsync(audioPath, cancellationToken).ConfigureAwait(false);
        var config = CloudTranscriptionService.ResolveLanguageConfig(settings.SpeechLanguageHints, forcedLanguageHints: LanguageHints(pair));
        return await transcription.TranslateTwoWayAsync(audio, pair.LanguageA, pair.LanguageB, config, userContext?.Invoke(), cancellationToken).ConfigureAwait(false);
    }

    public bool EnqueueTranslate(Guid recordingId, string target, string engineId, string? modelId, string? wavPath) =>
        Queue.EnqueueTranslate(recordingId, target, engineId, modelId, wavPath);

    /// <summary>A recovered row: the saved target, else the pair's Language B, on the current route.</summary>
    public (string Target, RunTimeRoute Route) RecoveryJob(Recording recording)
    {
        ArgumentNullException.ThrowIfNull(recording);
        return (MeetingTranslationRouting.RecoveryTarget(recording.TranslationTargetLanguageCode, ResolvePair()), Route(null));
    }

    /// <summary>The engines of one job: Diduny Cloud one way, Whisper, ElevenLabs batch, Diduny text step.</summary>
    public MeetingTranslationRunner RunnerFor(MeetingTranslationJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var choice = new EngineChoice(job.EngineId, job.ModelId);
        var request = DictationEngines.RequestFor(job.EngineId, settings);
        async Task<string> Batch(EngineRequest engineRequest, CancellationToken token)
        {
            var batch = engines.Batch(choice) ?? throw new EngineFailureException(EngineFailure.Other);
            return (await batch.TranscribeAsync(job.AudioPath, engineRequest, null, token).ConfigureAwait(false)).Text.Trim();
        }

        return new MeetingTranslationRunner
        {
            CloudOneWay = async (target, token) =>
            {
                var audio = await File.ReadAllBytesAsync(job.AudioPath, token).ConfigureAwait(false);
                var config = CloudTranscriptionService.ResolveLanguageConfig(settings.SpeechLanguageHints);
                return await transcription.TranslateOneWayAsync(audio, target, config, userContext?.Invoke(), token).ConfigureAwait(false);
            },
            Whisper = token => Batch(request, token),
            WhisperTranslateToEnglish = token => Batch(request with { TranslateToEnglish = true }, token),
            OnDevice = (_, token) => Batch(request, token),
            ElevenLabs = token => Batch(request, token),
            TranslateText = (text, target, token) => translateText(text, target, token),
        };
    }
}
