using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Languages;

namespace Diduny.Win.Core.Meetings.Translation;

/// <summary>What the live panel shows for a running Translate meeting (spec 11 section 4.4).</summary>
/// <param name="IsLive">Diduny Cloud translates live both ways; false: the calm box, the translation comes after Stop.</param>
public sealed record TranslateMeetingSession(TranslationLanguagePair Pair, string EngineId, bool IsLive);

/// <summary>The app pieces a Translate meeting needs besides the plain meeting ports (spec 11 section 4). Called on the
/// controller's thread.</summary>
public interface IMeetingTranslationServices
{
    /// <summary>The default pair of Settings › Languages.</summary>
    TranslationLanguagePair ResolvePair();

    /// <summary>Mac <c>markTranslationLanguagePairUsed</c>.</summary>
    void MarkPairUsed(TranslationLanguagePair pair);

    /// <summary>Speech hints of the realtime session: Your languages, then the pair.</summary>
    IReadOnlyList<string> LanguageHints(TranslationLanguagePair pair);

    /// <summary>The Translate meeting engine (<c>sttJobDefault.meetingTranslation</c>), or the request's override.</summary>
    RunTimeRoute Route(string? engineOverride);

    /// <summary>Signed in to Diduny.</summary>
    bool IsSignedIn { get; }

    /// <summary>The Diduny text step can run: signed in and the quota allows it (Mac <c>translationAvailability</c>).</summary>
    bool TranslationAvailable { get; }

    /// <summary><c>meetingTranslationSilenceAutoStopEnabled</c>, unset reads the meeting value.</summary>
    bool SilenceAutoStopEnabled { get; }

    /// <summary><c>meetingTranslationSilenceAutoStopSeconds</c>, unset reads the meeting value.</summary>
    double SilenceAutoStopSeconds { get; }

    /// <summary>Diduny Cloud translates the whole recording within the pair (empty live text after Stop).</summary>
    Task<string> TranslateTwoWayAsync(string audioPath, TranslationLanguagePair pair, CancellationToken cancellationToken);

    /// <summary>Queues <c>translate</c> with an engine override. <paramref name="wavPath"/>: a 16 kHz WAV copy the job
    /// owns and deletes (local engines cannot read the FLAC); null reads the library audio. False: refused.</summary>
    bool EnqueueTranslate(Guid recordingId, string target, string engineId, string? modelId, string? wavPath);
}
