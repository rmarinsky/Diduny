using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Languages;

namespace Diduny.Win.Core.Meetings.Translation;

/// <summary>The Diduny text step failed: the recording is not saved as translated.</summary>
public sealed class MeetingTranslationStepException(Exception? inner = null)
    : Exception("The translation step failed.", inner);

// Port of: QueueEngineRunner.translate (Diduny/Core/Services/QueueEngineRunner.swift) and ByokTranslationStep.translate
// (Diduny/Core/Providers/BuiltInProviders.swift). Apple Speech is dropped on Windows (DECISIONS 7).
/// <summary>
/// Runs one after-Stop translation of a recording on a named engine. Diduny Cloud translates the audio one way; Whisper
/// itself only into English on a model that can; every other case transcribes, then the Diduny text step translates
/// into the target. A failed text step throws, so the recording is not saved as translated. The delegates are the
/// engines; tests pass fakes.
/// </summary>
public sealed class MeetingTranslationRunner
{
    /// <summary>Diduny Cloud: the audio translated one way into the target (<c>POST /api/v1/transcriptions</c>).</summary>
    public required Func<string, CancellationToken, Task<string>> CloudOneWay { get; init; }

    public required Func<CancellationToken, Task<string>> Whisper { get; init; }

    /// <summary>Whisper's own translation into English.</summary>
    public required Func<CancellationToken, Task<string>> WhisperTranslateToEnglish { get; init; }

    /// <summary>Parakeet V3 on this PC (the engine id).</summary>
    public required Func<string, CancellationToken, Task<string>> OnDevice { get; init; }

    public required Func<CancellationToken, Task<string>> ElevenLabs { get; init; }

    /// <summary>Diduny text translation: (text, target) → translation, source <c>auto</c> (<c>POST /api/v1/translations</c>).</summary>
    public required Func<string, string, CancellationToken, Task<string>> TranslateText { get; init; }

    public async Task<string> TranslateAsync(string engineId, string target, string? whisperModel, CancellationToken cancellationToken)
    {
        if (engineId == MeetingEngineIds.DidunyCloud)
        {
            return await CloudOneWay(target, cancellationToken).ConfigureAwait(false);
        }

        if (engineId == MeetingEngineIds.Whisper && RunTimeRouting.WhisperTranslationUsable(whisperModel, target))
        {
            return await WhisperTranslateToEnglish(cancellationToken).ConfigureAwait(false);
        }

        var original = await TranscribeAsync(engineId, cancellationToken).ConfigureAwait(false);
        var (text, translated) = await TextStepAsync(original, target, cancellationToken).ConfigureAwait(false);
        return translated ? text : throw new MeetingTranslationStepException();
    }

    private Task<string> TranscribeAsync(string engineId, CancellationToken cancellationToken) => engineId switch
    {
        MeetingEngineIds.ElevenLabs => ElevenLabs(cancellationToken),
        MeetingEngineIds.Whisper => Whisper(cancellationToken),
        _ => OnDevice(engineId, cancellationToken),
    };

    // Port of: ByokTranslationStep.translate: an empty transcript counts as translated; a failure keeps it untranslated.
    private async Task<(string Text, bool Translated)> TextStepAsync(string transcript, string target, CancellationToken cancellationToken)
    {
        var trimmed = transcript.Trim();
        if (trimmed.Length == 0)
        {
            return (transcript, true);
        }

        try
        {
            return (await TranslateText(trimmed, target, cancellationToken).ConfigureAwait(false), true);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return (transcript, false);
        }
    }
}

// Port of: MeetingStartRoute (Diduny/Core/Providers/RunTimeRouting.swift), the fields a Translate meeting uses.
/// <summary>How a Translate meeting on an engine without live two-way translation starts.</summary>
public sealed record MeetingTranslationStartRoute(
    MeetingSegment Segment,
    string Engine,
    string? ModelId,
    bool IsCloudProvider,
    bool LocalPreview,
    string? AfterStopEngineId,
    EngineReadiness? Unavailable);

// Port of: RunTimeRouting.meetingTranslationAfterStop and meetingTranslationRecoveryTarget
// (Diduny/Core/Providers/RunTimeRouting.swift).
public static class MeetingTranslationRouting
{
    /// <summary>Parakeet runs on the device (Mac <c>STTProviderID.onDeviceEngines</c> without Apple Speech).</summary>
    public static string? OnDeviceEngineId(string engineId) => engineId == MeetingEngineIds.Parakeet ? engineId : null;

    /// <summary>An engine that cannot translate live: audio only, the engine transcribes after Stop and Diduny translates.</summary>
    public static MeetingTranslationStartRoute AfterStop(RunTimeRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);
        return new MeetingTranslationStartRoute(
            MeetingSegment.RecordOnly,
            route.EngineId,
            route.ModelId,
            IsCloudProvider: false,
            LocalPreview: false,
            OnDeviceEngineId(route.EngineId),
            route.Unavailable);
    }

    /// <summary>The target saved with the session, else the pair's Language B.</summary>
    public static string RecoveryTarget(string? saved, TranslationLanguagePair pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        return saved ?? pair.LanguageB;
    }
}
