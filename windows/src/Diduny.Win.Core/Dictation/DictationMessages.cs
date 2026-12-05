using System.Net.Sockets;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Session;

namespace Diduny.Win.Core.Dictation;

/// <summary>A message for the UI: a resource key (the app localizes it, composite format <c>{0}</c>), its
/// arguments and, for info messages, how long it shows.</summary>
public sealed record DictationMessage(string Key, TimeSpan? Duration = null, IReadOnlyList<object>? Args = null)
{
    public IReadOnlyList<object> Arguments => Args ?? [];
}

/// <summary>Resource keys of the dictation messages (spec 01 section 1.3). EN and UK texts live in the .resw files.</summary>
public static class DictationMessageKeys
{
    /// <summary>"Microphone access required".</summary>
    public const string MicrophoneAccessRequired = "Dictation_MicrophoneAccessRequired";

    /// <summary>"No microphone found. Please connect a microphone."</summary>
    public const string NoMicrophone = "Dictation_NoMicrophone";

    /// <summary>"Stop current recording first", 1.5 s.</summary>
    public const string StopCurrentRecordingFirst = "Dictation_StopCurrentRecordingFirst";

    /// <summary>"No speech detected. Recording cancelled.", 2.5 s.</summary>
    public const string NoSpeechDetected = "Dictation_NoSpeechDetected";

    /// <summary>"Press {0} 1 more time to cancel", 1.5 s. {0} = key name.</summary>
    public const string EscapeProgressOne = "Dictation_EscapeProgressOne";

    /// <summary>"Press {0} {1} more times to cancel", 1.5 s. {0} = key name, {1} = count.</summary>
    public const string EscapeProgressMany = "Dictation_EscapeProgressMany";

    /// <summary>"Recording cancelled and saved", 1.5 s.</summary>
    public const string CancelledAndSaved = "Dictation_CancelledAndSaved";

    /// <summary>"Recording cancelled", 1.5 s.</summary>
    public const string Cancelled = "Dictation_Cancelled";

    /// <summary>"Cloud limit reached. Download a local model in Settings to continue."</summary>
    public const string CloudLimitNoLocalModel = "Dictation_CloudLimitNoLocalModel";

    /// <summary>"Microphone disconnected", 2.0 s.</summary>
    public const string MicrophoneDisconnected = "Dictation_MicrophoneDisconnected";

    /// <summary>"Selected microphone unavailable. Using {0}" (warning line). {0} = device name.</summary>
    public const string MicrophoneFallback = "Dictation_MicrophoneFallback";

    /// <summary>Existing key: "Copied. Press Ctrl+V: this app runs as administrator.", toast 4 s.</summary>
    public const string PasteElevated = "Toast_PasteElevated";

    /// <summary>"Sign in to use Diduny Cloud." (cloud only in v1: start refused when signed out).</summary>
    public const string SignInRequired = "Dictation_SignInRequired";

    /// <summary>"This may indicate an audio device issue. Please try again or select a different microphone."</summary>
    public const string AudioDeviceError = "Dictation_AudioDeviceError";

    /// <summary>"Network error".</summary>
    public const string NetworkError = "Dictation_NetworkError";

    /// <summary>"API error: {0}". {0} = HTTP status code.</summary>
    public const string ApiError = "Dictation_ApiError";

    /// <summary>"Invalid response from server".</summary>
    public const string InvalidResponse = "Dictation_InvalidResponse";

    /// <summary>"Transcription failed" (any other error).</summary>
    public const string TranscriptionFailed = "Dictation_TranscriptionFailed";
}

public static class DictationMessages
{
    public static readonly TimeSpan ShortInfo = TimeSpan.FromSeconds(1.5);
    public static readonly TimeSpan NoSpeechDuration = TimeSpan.FromSeconds(2.5);
    public static readonly TimeSpan MicrophoneLostDuration = TimeSpan.FromSeconds(2.0);
    public static readonly TimeSpan PasteElevatedDuration = TimeSpan.FromSeconds(4.0);

    public static DictationMessage StopCurrentRecordingFirst { get; } = new(DictationMessageKeys.StopCurrentRecordingFirst, ShortInfo);

    public static DictationMessage NoSpeechDetected { get; } = new(DictationMessageKeys.NoSpeechDetected, NoSpeechDuration);

    public static DictationMessage MicrophoneDisconnected { get; } = new(DictationMessageKeys.MicrophoneDisconnected, MicrophoneLostDuration);

    public static DictationMessage PasteElevated { get; } = new(DictationMessageKeys.PasteElevated, PasteElevatedDuration);

    // Port of: the escapeService.onCancel message (AppDelegate+Recording.setupEscapeCancelHandler).
    public static DictationMessage CancelledMessage(bool audioKept) =>
        new(audioKept ? DictationMessageKeys.CancelledAndSaved : DictationMessageKeys.Cancelled, ShortInfo);

    // Port of: SettingsStorage.escapeCancelRepeatHint(afterPressCount:)
    public static DictationMessage EscapeCancelRepeatHint(int pressCount, int requiredPressCount, string keyName)
    {
        var remaining = Math.Max(requiredPressCount - pressCount, 0);
        return remaining <= 1
            ? new(DictationMessageKeys.EscapeProgressOne, ShortInfo, [keyName])
            : new(DictationMessageKeys.EscapeProgressMany, ShortInfo, [keyName, remaining]);
    }

    /// <summary>
    /// The error state message for an exception. The Mac shows <c>localizedDescription</c>; Windows shows a fixed,
    /// localized text, so no server or OS text reaches the UI or the logs.
    /// </summary>
    public static DictationMessage ForError(Exception error) => error switch
    {
        MicrophoneAccessDeniedException => new(DictationMessageKeys.MicrophoneAccessRequired),
        NoMicrophoneException => new(DictationMessageKeys.NoMicrophone),
        UsageLimitExceededException => new(DictationMessageKeys.CloudLimitNoLocalModel),
        TranscriptionException { Error: TranscriptionError.ApiError, StatusCode: { } status } => new(DictationMessageKeys.ApiError, null, [status]),
        TranscriptionException { Error: TranscriptionError.InvalidResponse } => new(DictationMessageKeys.InvalidResponse),
        AuthException => new(DictationMessageKeys.SignInRequired),
        HttpRequestException or SocketException or IOException or TimeoutException => new(DictationMessageKeys.NetworkError),
        _ => new(DictationMessageKeys.TranscriptionFailed),
    };
}
