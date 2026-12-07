using Diduny.Win.Core.Engines;

namespace Diduny.Win.Core.Batches;

/// <summary>
/// The texts the batch core stores and shows (Mac <c>String(localized:)</c>). The app passes its resource lookup
/// (<c>Batch_*</c> keys in the .resw files); without one, or for a missing key, the English text is used.
/// Media and YouTube failures come from <c>describe</c> (S2's texts), else the English texts of spec 14 sections 5.4
/// and 7.7.
/// </summary>
public sealed class BatchText(Func<string, string?>? lookup = null, Func<Exception, string?>? describe = null)
{
    public static readonly BatchText English = new();

    public const string RightsRequiredKey = "Batch_RightsRequired";
    public const string SelectBrowserSessionKey = "Batch_SelectBrowserSession";
    public const string CreateFailedKey = "Batch_CreateFailed";
    public const string UpdateFailedKey = "Batch_UpdateFailed";
    public const string ReopenFailedKey = "Batch_ReopenFailed";
    public const string SaveFailedKey = "Batch_SaveFailed";
    public const string FinishSaveFailedKey = "Batch_FinishSaveFailed";
    public const string NotFoundKey = "Batch_NotFound";
    public const string MembershipClosedKey = "Batch_MembershipClosed";
    public const string UnreadableKey = "Batch_Unreadable";
    public const string CaptionsUnavailableKey = "Batch_CaptionsUnavailable";
    public const string NothingReadyKey = "Batch_NothingReady";
    public const string SignInRequiredKey = "Batch_SignInRequired";
    public const string DownloadWhisperKey = "Batch_DownloadWhisper";
    public const string FailedKey = "Batch_Failed";

    /// <summary>Existing P5 key: the selected local engine is not ready.</summary>
    public const string LocalEngineNotReadyKey = "Engines_LocalEngineNotReady";

    private static readonly Dictionary<string, string> EnglishTexts = new(StringComparer.Ordinal)
    {
        [RightsRequiredKey] = "Confirm that you own this content or have permission to transcribe it.",
        [SelectBrowserSessionKey] = "Select a browser session to transcribe YouTube URLs.",
        [CreateFailedKey] = "Could not create the transcription batch.",
        [UpdateFailedKey] = "Could not update the transcription batch.",
        [ReopenFailedKey] = "Could not reopen the transcription batch.",
        [SaveFailedKey] = "Could not save the transcription batch.",
        [FinishSaveFailedKey] = "Could not finish saving the transcription batch.",
        [NotFoundKey] = "Batch not found.",
        [MembershipClosedKey] = "Completed batch membership cannot be changed.",
        [UnreadableKey] = "Batch data could not be loaded, so it was left unchanged.",
        [CaptionsUnavailableKey] = "Source captions could not be retrieved.",

        // [Win text] Mac: "Download Parakeet V3 or a Whisper model in Settings › Local models." Parakeet is hidden (Q20).
        [NothingReadyKey] = "No on-device engine is ready for files. Download a Whisper model in Settings › Engines › Local models.",
        [SignInRequiredKey] = "Sign in to use Diduny transcription.",
        [DownloadWhisperKey] = "Download a local Whisper model in Settings to transcribe files and YouTube.",
        [FailedKey] = "The file could not be transcribed.",
        [LocalEngineNotReadyKey] = "The selected local engine isn't ready on this PC. Download it in Local models, or choose another engine in Settings › Modes.",
    };

    public string RightsRequired => Text(RightsRequiredKey);

    public string SelectBrowserSession => Text(SelectBrowserSessionKey);

    public string CreateFailed => Text(CreateFailedKey);

    public string UpdateFailed => Text(UpdateFailedKey);

    public string ReopenFailed => Text(ReopenFailedKey);

    public string SaveFailed => Text(SaveFailedKey);

    public string FinishSaveFailed => Text(FinishSaveFailedKey);

    public string NotFound => Text(NotFoundKey);

    public string MembershipClosed => Text(MembershipClosedKey);

    public string Unreadable => Text(UnreadableKey);

    public string CaptionsUnavailable => Text(CaptionsUnavailableKey);

    public string NothingReady => Text(NothingReadyKey);

    public string SignInRequired => Text(SignInRequiredKey);

    public string DownloadWhisper => Text(DownloadWhisperKey);

    public string LocalEngineNotReady => Text(LocalEngineNotReadyKey);

    public string Text(string key) =>
        lookup?.Invoke(key) is { Length: > 0 } localized ? localized : EnglishTexts.GetValueOrDefault(key, key);

    /// <summary>The message an item or a row stores for a failure (Mac <c>error.localizedDescription</c>). Never a
    /// system message: those can hold a path.</summary>
    public string Describe(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (describe?.Invoke(error) is { Length: > 0 } described)
        {
            return described;
        }

        return error switch
        {
            BatchStorageException storage => storage.Message,
            MediaPreparationException media => MediaText(media),
            RemoteMediaException remote => RemoteText(remote.Failure),
            EngineFailureException engine when engine.Failure == EngineFailure.NoModel => DownloadWhisper,
            _ => Text(FailedKey),
        };
    }

    private static string MediaText(MediaPreparationException error) => error.Failure switch
    {
        MediaPreparationFailure.NoAudioTrack => "The selected file does not contain an audio track.",
        MediaPreparationFailure.InvalidDuration => "The selected file has an invalid duration.",
        MediaPreparationFailure.DurationLimitExceeded =>
            $"The selected file is longer than the {ImportedMediaLimits.MaximumDurationMinutes}-minute transcription limit.",
        MediaPreparationFailure.UnsupportedFormat => "Could not extract audio: this file format is not supported.",
        MediaPreparationFailure.MediaFoundationMissing =>
            "Windows media features are missing on this PC. Install the Media Feature Pack, then try again.",
        _ => $"Could not extract audio: {error.Detail}",
    };

    private static string RemoteText(RemoteMediaFailure failure) => failure switch
    {
        RemoteMediaFailure.MalformedMetadata or RemoteMediaFailure.SourceIdentityMismatch => "Diduny could not verify this YouTube video.",
        RemoteMediaFailure.UnsupportedLiveStream => "Active YouTube livestreams are not supported.",
        RemoteMediaFailure.UnsupportedDrm => "This rental or DRM-protected video is not supported.",
        RemoteMediaFailure.NoAudioOnlyStream => "Unsupported — no audio-only stream available.",
        RemoteMediaFailure.AuthorizationRequired =>
            "YouTube requires sign-in. Open the video in the selected browser profile, sign in, then check access.",
        RemoteMediaFailure.BrowserCookiesUnavailable =>
            "Diduny cannot read this browser profile’s cookies. Choose another profile, or close the browser and check access again.",
        RemoteMediaFailure.BotVerificationRequired =>
            "YouTube requires a verification check. Open the video in the selected browser profile, complete the check, then check access again.",
        RemoteMediaFailure.SourceUnavailable =>
            "This video is private, removed, or unavailable in your region. Open YouTube to check whether the selected profile can play it.",
        RemoteMediaFailure.ExtractorOutdated => "YouTube compatibility requires a Diduny update.",
        RemoteMediaFailure.InsufficientDiskSpace => "There is not enough free disk space to prepare this audio.",
        RemoteMediaFailure.RuntimeUnavailable => "Diduny could not start the YouTube tools on this PC.",
        _ => "Diduny could not retrieve audio from this video.",
    };
}

// Port of: ImportedMediaAudioPreparer.maximumDurationSeconds and validate(durationSeconds:)
// (Diduny/Core/Services/ImportedMediaAudioPreparer.swift). S2 owns the decoder; the limit is shared.
public static class ImportedMediaLimits
{
    public const int MaximumDurationMinutes = 300;

    public const double MaximumDurationSeconds = MaximumDurationMinutes * 60;

    /// <summary>Throws <see cref="MediaPreparationException"/> for a duration that is not finite, 0 or over the limit.</summary>
    public static void Validate(double durationSeconds)
    {
        if (!double.IsFinite(durationSeconds) || durationSeconds <= 0)
        {
            throw new MediaPreparationException(MediaPreparationFailure.InvalidDuration);
        }

        if (durationSeconds > MaximumDurationSeconds)
        {
            throw new MediaPreparationException(MediaPreparationFailure.DurationLimitExceeded);
        }
    }
}
