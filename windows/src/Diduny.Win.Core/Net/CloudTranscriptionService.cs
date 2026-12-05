using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Session;

namespace Diduny.Win.Core.Net;

// Port of: CloudLanguageConfig (Diduny/Core/Services/CloudTranscriptionService.swift)
public sealed record CloudLanguageConfig(IReadOnlyList<string> Hints, bool Strict);

// Port of: TranscriptionError (Diduny/Core/Models/Errors.swift), the cases the proxy call raises.
public enum TranscriptionError
{
    /// <summary>"No speech detected": an empty text from the proxy.</summary>
    EmptyTranscription,
    InvalidResponse,

    /// <summary>A non-2xx answer other than 402; <see cref="TranscriptionException.StatusCode"/> holds it.</summary>
    ApiError,

    /// <summary>402: the cloud quota is used up; see <see cref="UsageLimitExceededException"/>.</summary>
    UsageLimitExceeded,
}

public class TranscriptionException : Exception
{
    public TranscriptionException()
        : this(TranscriptionError.InvalidResponse)
    {
    }

    public TranscriptionException(string message)
        : base(message)
    {
    }

    public TranscriptionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public TranscriptionException(TranscriptionError error, int? statusCode = null)
        : base(statusCode is { } status ? $"{error} ({status})" : error.ToString())
    {
        Error = error;
        StatusCode = statusCode;
    }

    public TranscriptionError Error { get; }

    public int? StatusCode { get; }
}

/// <summary>402: "Cloud usage limit reached (used h / limit h)". 0 and 0 when the body has no numbers.</summary>
public sealed class UsageLimitExceededException(double usedHours, double limitHours)
    : TranscriptionException(TranscriptionError.UsageLimitExceeded, 402)
{
    public double UsedHours { get; } = usedHours;

    public double LimitHours { get; } = limitHours;
}

// Port of: ProxyTranscribeResponse, ProxyTranscribeToken (Diduny/Core/Services/CloudTranscriptionService.swift)
public sealed record TranscriptionResponse
{
    public required string Text { get; init; }

    public required IReadOnlyList<TranscriptionToken> Tokens { get; init; }
}

public sealed record TranscriptionToken
{
    public required string Text { get; init; }

    [JsonPropertyName("start_ms")]
    public required int StartMs { get; init; }

    [JsonPropertyName("end_ms")]
    public required int EndMs { get; init; }

    public required double Confidence { get; init; }

    public string? Speaker { get; init; }

    public string? Language { get; init; }

    [JsonPropertyName("translation_status")]
    public string? TranslationStatus { get; init; }

    [JsonPropertyName("source_language")]
    public string? SourceLanguage { get; init; }
}

// Port of: CloudTranscriptionService (Diduny/Core/Services/CloudTranscriptionService.swift)
// Not ported here: optimizeAudioForUpload (the Windows audio layer hands over 16 kHz mono FLAC) and the
// AudioSpeechDetector pre-check (TODO: the caller skips the call when its speech detector finds no speech).
/// <summary>POST /api/v1/transcriptions: one file, one answer (spec 07 section 6.1).</summary>
public sealed class CloudTranscriptionService(AuthService auth, ProxyTransport transport)
{
    public const long LongRunningBodyThresholdBytes = 10 * 1024 * 1024;

    /// <summary>Large file upload plus processing.</summary>
    public static readonly TimeSpan LongRunningTimeout = TimeSpan.FromMinutes(20);

    // OPEN-QUESTION: the Mac uses the URLSession default (60 s, an idle timeout) for bodies up to 10 MB; HttpClient
    // timeouts are total, so a smaller upload gets 2 minutes.
    public static readonly TimeSpan UploadTimeout = TimeSpan.FromMinutes(2);

    /// <summary>A 402 arrived; the app refreshes GET /usage/me (the Mac calls UsageService.refresh).</summary>
    public event EventHandler? UsageLimitReached;

    /// <summary>Dictation. <paramref name="fillerWords"/>: the server removes them in the same call, so no /clean call follows.</summary>
    public Task<string> TranscribeAsync(
        byte[] audio,
        CloudLanguageConfig languageConfig,
        IReadOnlyList<string>? fillerWords = null,
        SpeechUserContext? userContext = null,
        CancellationToken cancellationToken = default) =>
        TranscribeTextAsync(audio, MakeTranscriptionConfig(languageConfig, fillerWords: fillerWords), userContext, cancellationToken);

    /// <summary>Meeting audio with speaker diarization.</summary>
    public Task<string> TranscribeMeetingAsync(
        byte[] audio,
        CloudLanguageConfig languageConfig,
        SpeechUserContext? userContext = null,
        CancellationToken cancellationToken = default) =>
        TranscribeTextAsync(audio, MakeTranscriptionConfig(languageConfig, enableSpeakerDiarization: true), userContext, cancellationToken);

    /// <summary>Any spoken language, translated into <paramref name="targetLanguage"/>.</summary>
    public Task<string> TranslateOneWayAsync(
        byte[] audio,
        string targetLanguage,
        CloudLanguageConfig languageConfig,
        SpeechUserContext? userContext = null,
        CancellationToken cancellationToken = default)
    {
        // OPEN-QUESTION: the Mac falls back to the voice translation target in Settings for an unknown code; the caller
        // passes a valid one here, and an unknown code is sent as it is.
        var target = SupportedLanguage.NormalizedCode(targetLanguage) ?? targetLanguage;
        return TranscribeTextAsync(audio, MakeOneWayTranslationConfig(target, languageConfig), userContext, cancellationToken);
    }

    /// <summary>Within a two-way pair. <paramref name="languageConfig"/> holds the pair's hints.</summary>
    public Task<string> TranslateTwoWayAsync(
        byte[] audio,
        string languageA,
        string languageB,
        CloudLanguageConfig languageConfig,
        SpeechUserContext? userContext = null,
        CancellationToken cancellationToken = default) =>
        TranscribeTextAsync(audio, MakeTwoWayTranslationConfig(languageA, languageB, languageConfig), userContext, cancellationToken);

    /// <summary>
    /// Sends <paramref name="audio"/> and <paramref name="config"/> (plus <c>user_context</c>) as multipart. 401: one refresh
    /// and one retry. 402: <see cref="UsageLimitExceededException"/>. Other non-2xx: <see cref="TranscriptionError.ApiError"/>.
    /// </summary>
    public async Task<TranscriptionResponse> ProxyTranscribeAsync(
        byte[] audio,
        JsonObject config,
        SpeechUserContext? userContext = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentNullException.ThrowIfNull(config);
        var sent = (JsonObject)config.DeepClone();
        userContext?.Apply(sent);

        var (filename, contentType) = DetectAudioFormat(audio);
        var boundary = MultipartFormDataFile.NewBoundary();
        var body = MultipartFormDataFile.Build(audio, filename, contentType, ProxyJson.Serialize(sent), boundary);

        // user_context holds personal terms and attendee names: log the shape only.
        Log.Network.Info($"proxyTranscribe: mode={Log.Public((string?)sent["mode"])}, format={Log.Public(contentType)}, bytes={audio.Length}, hints={(sent["language_hints"] as JsonArray)?.Count ?? 0}");

        var response = await auth.PerformWithAuthAsync(
            () =>
            {
                var content = new ByteArrayContent(body);
                content.Headers.ContentType = MediaTypeHeaderValue.Parse(MultipartFormDataFile.ContentType(boundary));
                return new HttpRequestMessage(HttpMethod.Post, transport.Url("/api/v1/transcriptions")) { Content = content };
            },
            TimeoutFor(body.Length),
            cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == 402)
        {
            Log.Network.Warning($"proxyTranscribe: 402 usage limit exceeded");
            UsageLimitReached?.Invoke(this, EventArgs.Empty);
            var limit = ProxyJson.Decode<UsageLimitErrorResponse>(response.Body);
            throw new UsageLimitExceededException(limit?.UsedHours ?? 0, limit?.LimitHours ?? 0);
        }

        if (!response.IsSuccess)
        {
            // Deviation: the Mac puts the error body in the message; here only the status, so no server text reaches a log.
            Log.Network.Error($"proxyTranscribe: HTTP {Log.Public(response.StatusCode)}");
            throw new TranscriptionException(TranscriptionError.ApiError, response.StatusCode);
        }

        return ProxyJson.Decode<TranscriptionResponse>(response.Body)
            ?? throw new TranscriptionException(TranscriptionError.InvalidResponse);
    }

    /// <summary>20 minutes for a body above 10 MB.</summary>
    public static TimeSpan TimeoutFor(long bodyLength) =>
        bodyLength > LongRunningBodyThresholdBytes ? LongRunningTimeout : UploadTimeout;

    /// <summary>
    /// Forced hints win (trimmed, empty dropped); else one explicit language; else the "Languages you speak" hints.
    /// Strict whenever hints are present.
    /// </summary>
    public static CloudLanguageConfig ResolveLanguageConfig(
        IReadOnlyList<string> settingsHints,
        string? explicitLanguage = null,
        IReadOnlyList<string>? forcedLanguageHints = null)
    {
        ArgumentNullException.ThrowIfNull(settingsHints);
        if (forcedLanguageHints is not null)
        {
            var forced = forcedLanguageHints.Select(h => h.Trim()).Where(h => h.Length > 0).ToList();
            return new CloudLanguageConfig(forced, forced.Count > 0);
        }

        if (explicitLanguage?.Trim() is { Length: > 0 } trimmed)
        {
            return new CloudLanguageConfig([trimmed], true);
        }

        return new CloudLanguageConfig(settingsHints, settingsHints.Count > 0);
    }

    public static JsonObject MakeTranscriptionConfig(
        CloudLanguageConfig languageConfig,
        bool enableSpeakerDiarization = false,
        IReadOnlyList<string>? fillerWords = null)
    {
        var config = new JsonObject { ["mode"] = "transcribe" };
        if (enableSpeakerDiarization)
        {
            config["enable_speaker_diarization"] = true;
        }

        if (fillerWords is { Count: > 0 })
        {
            config["fillerWords"] = ProxyJson.StringArray(fillerWords);
        }

        ApplyLanguageConfig(languageConfig, config);
        return config;
    }

    /// <summary>The hints are the user hints plus the target, normalized; none when the user has none.</summary>
    public static JsonObject MakeOneWayTranslationConfig(string targetLanguage, CloudLanguageConfig languageConfig)
    {
        ArgumentNullException.ThrowIfNull(languageConfig);
        var config = new JsonObject
        {
            ["mode"] = "translate",
            ["translation"] = new JsonObject { ["type"] = "one_way", ["target_language"] = targetLanguage },
        };
        IReadOnlyList<string> hints = languageConfig.Hints.Count == 0
            ? []
            : SupportedLanguage.NormalizedCodes([.. languageConfig.Hints, targetLanguage]);
        ApplyLanguageConfig(new CloudLanguageConfig(hints, hints.Count > 0), config);
        return config;
    }

    public static JsonObject MakeTwoWayTranslationConfig(string languageA, string languageB, CloudLanguageConfig languageConfig)
    {
        var config = new JsonObject
        {
            ["mode"] = "translate",
            ["translation"] = new JsonObject { ["type"] = "two_way", ["language_a"] = languageA, ["language_b"] = languageB },
        };
        ApplyLanguageConfig(languageConfig, config);
        return config;
    }

    /// <summary>Whenever any hints are present they are strict, whatever the config's own flag (keep the disjunction).</summary>
    public static void ApplyLanguageConfig(CloudLanguageConfig languageConfig, JsonObject config)
    {
        ArgumentNullException.ThrowIfNull(languageConfig);
        ArgumentNullException.ThrowIfNull(config);
        if (languageConfig.Hints.Count == 0)
        {
            return;
        }

        config["language_hints"] = ProxyJson.StringArray(languageConfig.Hints);
        config["language_hints_strict"] = languageConfig.Strict || languageConfig.Hints.Count > 0;
    }

    /// <summary>The filename and content type from the header bytes; WAV when unknown.</summary>
    public static (string Filename, string ContentType) DetectAudioFormat(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12)
        {
            return ("recording.wav", "audio/wav");
        }

        if (data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("WAVE"u8))
        {
            return ("recording.wav", "audio/wav");
        }

        if (data[4..8].SequenceEqual("ftyp"u8))
        {
            return ("recording.m4a", "audio/mp4");
        }

        if (data[..3].SequenceEqual("ID3"u8) || (data[0] == 0xFF && (data[1] & 0xE0) == 0xE0))
        {
            return ("recording.mp3", "audio/mpeg");
        }

        if (data[..4].SequenceEqual("fLaC"u8))
        {
            return ("recording.flac", "audio/flac");
        }

        if (data[..4].SequenceEqual("OggS"u8))
        {
            return ("recording.ogg", "audio/ogg");
        }

        return ("recording.wav", "audio/wav");
    }

    private async Task<string> TranscribeTextAsync(byte[] audio, JsonObject config, SpeechUserContext? userContext, CancellationToken cancellationToken)
    {
        var response = await ProxyTranscribeAsync(audio, config, userContext, cancellationToken).ConfigureAwait(false);
        var text = response.Text.Trim();
        return text.Length > 0 ? text : throw new TranscriptionException(TranscriptionError.EmptyTranscription);
    }
}
