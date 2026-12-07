using System.Globalization;

namespace Diduny.Win.Core.Batches;

// Port of: ImportedMediaAudioPreparer.validate, maximumDurationSeconds and PreparationError
// (Diduny/Core/Services/ImportedMediaAudioPreparer.swift)
/// <summary>
/// The pure rules of media preparation (spec 14 section 5): the 300-minute limit, the duration check and the message
/// of each failure. The decoder itself is <c>Diduny.Win.Native.Media.ImportedMediaDecoder</c>.
/// </summary>
public static class ImportedMediaRules
{
    public const double MaximumDurationSeconds = 300 * 60;

    public const int MaximumMinutes = (int)(MaximumDurationSeconds / 60);

    /// <summary>The prepared WAV is 16 kHz mono 16-bit (spec 14 section 5.1).</summary>
    public const int OutputSampleRate = 16000;

    /// <summary>The temp folder of the batch work: <c>%TEMP%\Diduny</c> (spec 14 section 15.2).</summary>
    public static string DefaultTemporaryDirectory => Path.Combine(Path.GetTempPath(), "Diduny");

    /// <summary><c>import-&lt;uuid&gt;.wav</c>.</summary>
    public static string NewImportFileName() => "import-" + Guid.NewGuid().ToString("D") + ".wav";

    /// <summary>Throws <see cref="MediaPreparationException"/> for a duration that is not finite, not positive or over the limit.</summary>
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

    /// <summary>True once <paramref name="frames"/> at <paramref name="sampleRate"/> pass the limit (the decoder stops there).</summary>
    public static bool ExceedsLimit(long frames, int sampleRate, double maximumDurationSeconds = MaximumDurationSeconds) =>
        sampleRate > 0 && (double)frames / sampleRate > maximumDurationSeconds;

    /// <summary>The <c>ExtractionFailed</c> detail: the HRESULT in hex only, never system text (it can hold the path).</summary>
    public static string HresultDetail(int hresult) => "0x" + hresult.ToString("X8", CultureInfo.InvariantCulture);

    /// <summary>The .resw key of the failure (prefix <c>Media_</c>).</summary>
    public static string MessageKey(MediaPreparationFailure failure) => failure switch
    {
        MediaPreparationFailure.NoAudioTrack => MediaMessageKeys.NoAudioTrack,
        MediaPreparationFailure.InvalidDuration => MediaMessageKeys.InvalidDuration,
        MediaPreparationFailure.DurationLimitExceeded => MediaMessageKeys.DurationLimitExceeded,
        MediaPreparationFailure.UnsupportedFormat => MediaMessageKeys.UnsupportedFormat,
        MediaPreparationFailure.MediaFoundationMissing => MediaMessageKeys.MediaFoundationMissing,
        _ => MediaMessageKeys.ExtractionFailed,
    };

    /// <summary>The format arguments of the message: the minutes for the limit, the HRESULT for an extraction failure.</summary>
    public static IReadOnlyList<object> MessageArguments(MediaPreparationException exception) => exception.Failure switch
    {
        MediaPreparationFailure.DurationLimitExceeded => [MaximumMinutes],
        MediaPreparationFailure.ExtractionFailed => [exception.Detail ?? "-"],
        _ => [],
    };
}

/// <summary>Resource keys of the media preparation messages (spec 14 section 5.4).</summary>
public static class MediaMessageKeys
{
    /// <summary>"The selected file does not contain an audio track."</summary>
    public const string NoAudioTrack = "Media_NoAudioTrack";

    /// <summary>"The selected file has an invalid duration."</summary>
    public const string InvalidDuration = "Media_InvalidDuration";

    /// <summary>"The selected file is longer than the {0}-minute transcription limit."</summary>
    public const string DurationLimitExceeded = "Media_DurationLimitExceeded";

    /// <summary>"Could not extract audio: this file format is not supported." [Win text]</summary>
    public const string UnsupportedFormat = "Media_UnsupportedFormat";

    /// <summary>"Windows media features are missing on this PC. Install the Media Feature Pack, then try again." [new]</summary>
    public const string MediaFoundationMissing = "Media_MediaFoundationMissing";

    /// <summary>"Could not extract audio: {0}" ({0} = HRESULT in hex).</summary>
    public const string ExtractionFailed = "Media_ExtractionFailed";
}
