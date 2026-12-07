using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Engines.ElevenLabs;

// Port of: ElevenLabsProvider constants (Diduny/Core/Providers/BuiltInProviders.swift)
public static class ElevenLabsProvider
{
    public static readonly Uri BaseUrl = new("https://api.elevenlabs.io/");
    public static readonly Uri RealtimeUrl = new("wss://api.elevenlabs.io/v1/speech-to-text/realtime");

    public const string BatchModelId = "scribe_v2";
    public const string RealtimeModelId = "scribe_v2_realtime";
}

/// <summary>Provider usage as ElevenLabs reports it: credits, not hours.</summary>
public sealed record ProviderUsage(string PlanName, long CreditsUsed, long CreditsLimit, DateTimeOffset? ResetsAt);

/// <summary>"Test connection": a plan name ("" for a key without User (read)), or the failure.</summary>
public sealed record ProviderHealth(bool Ok, string PlanName, ElevenLabsException? Failure)
{
    public static ProviderHealth Healthy(string planName) => new(true, planName, null);

    public static ProviderHealth Failed(ElevenLabsException error) => new(false, string.Empty, error);
}

// Port of: ElevenLabsAccountService (Diduny/Core/Providers/ElevenLabs/ElevenLabsAccount.swift)
/// <summary><c>GET /v1/user/subscription</c>: one call serves the key check and the usage line. Direct to ElevenLabs
/// with the user's own key (Q19).</summary>
public sealed class ElevenLabsAccountService(HttpClient http, Uri? baseUrl = null)
{
    private readonly Uri baseUrl = baseUrl ?? ElevenLabsProvider.BaseUrl;

    public async Task<ProviderHealth> TestConnectionAsync(string apiKey, CancellationToken cancellationToken = default)
    {
        try
        {
            return ProviderHealth.Healthy((await FetchUsageAsync(apiKey, cancellationToken).ConfigureAwait(false)).PlanName);
        }
        catch (ElevenLabsException ex) when (ex.Kind == ElevenLabsErrorKind.UserReadNotGranted)
        {
            // The subscription call needs User (read); a key restricted to Speech to Text still transcribes.
            return ProviderHealth.Healthy(string.Empty);
        }
        catch (ElevenLabsException ex)
        {
            return ProviderHealth.Failed(ex);
        }
    }

    public async Task<ProviderUsage> FetchUsageAsync(string apiKey, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUrl, "v1/user/subscription"));
        request.Headers.Add("xi-api-key", apiKey);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            throw new ElevenLabsException(ElevenLabsErrorKind.Network);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ElevenLabsException(ElevenLabsErrorKind.Network);
        }

        using (response)
        {
            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            Log.Network.Info($"ElevenLabs subscription HTTP {status}");
            if (status is < 200 or >= 300)
            {
                // Only the explicit code means "valid key without User (read)"; any other 403 stays a failure.
                throw ElevenLabsException.IsMissingPermissionsCode(body)
                    ? new ElevenLabsException(ElevenLabsErrorKind.UserReadNotGranted)
                    : ElevenLabsException.FromHttp(status, body);
            }

            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                DateTimeOffset? resets = root.TryGetProperty("next_character_count_reset_unix", out var r) && r.ValueKind == JsonValueKind.Number
                    ? DateTimeOffset.FromUnixTimeSeconds(r.GetInt64())
                    : null;
                return new ProviderUsage(
                    root.GetProperty("tier").GetString() ?? string.Empty,
                    root.GetProperty("character_count").GetInt64(),
                    root.GetProperty("character_limit").GetInt64(),
                    resets);
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
            {
                throw new ElevenLabsException(ElevenLabsErrorKind.InvalidResponse);
            }
        }
    }
}

/// <summary>A batch result. <see cref="TranscriptionId"/>: enqueue its delete after the text is saved locally.</summary>
public sealed record ElevenLabsBatchResult(string Text, string? TranscriptionId, string? LanguageCode);

// Port of: ElevenLabsBatchService (Diduny/Core/Providers/ElevenLabs/ElevenLabsBatchService.swift)
/// <summary><c>POST /v1/speech-to-text</c> with the user's key. One retry on 429, none on auth or quota errors.
/// Word tokens and speaker labels (meetings, P6) are not mapped in P5: dictation needs the text.</summary>
public sealed class ElevenLabsBatchService(HttpClient http, Func<string?> apiKey, Func<TimeSpan, Task>? sleep = null, Uri? baseUrl = null)
{
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    private readonly Func<TimeSpan, Task> sleep = sleep ?? (d => Task.Delay(d));
    private readonly Uri baseUrl = baseUrl ?? ElevenLabsProvider.BaseUrl;

    /// <param name="languageCode">null or "auto" lets ElevenLabs detect the language.</param>
    public async Task<ElevenLabsBatchResult> TranscribeAsync(string audioPath, string? languageCode = null, bool diarize = false, CancellationToken cancellationToken = default)
    {
        var key = apiKey() ?? throw new ElevenLabsException(ElevenLabsErrorKind.InvalidKey);
        var fields = new List<(string, string)>
        {
            ("model_id", ElevenLabsProvider.BatchModelId),
            ("timestamps_granularity", "word"),
            ("tag_audio_events", "false"),
        };
        if (languageCode is { Length: > 0 } && !languageCode.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            fields.Add(("language_code", languageCode));
        }

        if (diarize)
        {
            fields.Add(("diarize", "true"));
        }

        var (body, status) = await SendAsync(key, fields, audioPath, cancellationToken).ConfigureAwait(false);
        if (status == 429)
        {
            await sleep(RetryDelay).ConfigureAwait(false);
            (body, status) = await SendAsync(key, fields, audioPath, cancellationToken).ConfigureAwait(false);
        }

        Log.Network.Info($"ElevenLabs batch HTTP {status}");
        if (status is < 200 or >= 300)
        {
            throw ElevenLabsException.FromHttp(status, body);
        }

        return Parse(body);
    }

    private async Task<(byte[] Body, int Status)> SendAsync(string key, List<(string, string)> fields, string audioPath, CancellationToken token)
    {
        using var content = MultipartBody(fields, audioPath, "diduny-" + Guid.NewGuid().ToString("N"));
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUrl, "v1/speech-to-text")) { Content = content };
        request.Headers.Add("xi-api-key", key);
        try
        {
            using var response = await http.SendAsync(request, token).ConfigureAwait(false);
            return (await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false), (int)response.StatusCode);
        }
        catch (HttpRequestException)
        {
            throw new ElevenLabsException(ElevenLabsErrorKind.Network);
        }
        catch (TaskCanceledException) when (!token.IsCancellationRequested)
        {
            throw new ElevenLabsException(ElevenLabsErrorKind.Network);
        }
    }

    /// <summary>The multipart body; the audio streams from the file.</summary>
    public static MultipartFormDataContent MultipartBody(IEnumerable<(string Name, string Value)> fields, string audioPath, string boundary)
    {
        var content = new MultipartFormDataContent(boundary);
        foreach (var (name, value) in fields)
        {
            var part = new StringContent(value, Encoding.UTF8);
            part.Headers.ContentType = null;
            content.Add(part, name);
        }

        var file = new StreamContent(File.OpenRead(audioPath));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(file, "file", Path.GetFileName(audioPath));
        return content;
    }

    /// <summary>Multichannel responses are merged in channel order; audio events are dropped.</summary>
    public static ElevenLabsBatchResult Parse(ReadOnlySpan<byte> body)
    {
        try
        {
            var reader = new Utf8JsonReader(body);
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new ElevenLabsException(ElevenLabsErrorKind.InvalidResponse);
            }

            var parts = root.TryGetProperty("transcripts", out var transcripts) && transcripts.ValueKind == JsonValueKind.Array
                ? transcripts.EnumerateArray().ToList()
                : [root];
            var text = string.Join('\n', parts.Select(p => Str(p, "text")).OfType<string>());
            var language = Str(root, "language_code") ?? parts.Select(p => Str(p, "language_code")).FirstOrDefault(c => c is not null);
            var id = Str(root, "transcription_id") ?? parts.Select(p => Str(p, "transcription_id")).FirstOrDefault(c => c is not null);
            return new ElevenLabsBatchResult(text, id, language is null ? null : NormalizeLanguage(language));
        }
        catch (JsonException)
        {
            throw new ElevenLabsException(ElevenLabsErrorKind.InvalidResponse);
        }
    }

    /// <summary>ISO-639-3 → ISO-639-1 (<c>eng</c> → <c>en</c>) when .NET knows the language.</summary>
    public static string NormalizeLanguage(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        var lower = code.ToLowerInvariant();
        if (lower.Length != 3)
        {
            return lower;
        }

        var match = CultureInfo.GetCultures(CultureTypes.NeutralCultures)
            .FirstOrDefault(c => c.ThreeLetterISOLanguageName == lower && c.TwoLetterISOLanguageName.Length == 2);
        return match?.TwoLetterISOLanguageName ?? lower;
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

// Port of: ElevenLabsTranscriptDeleter (Diduny/Core/Providers/ElevenLabs/ElevenLabsBatchService.swift)
/// <summary><c>DELETE /v1/speech-to-text/transcripts/{id}</c>, driven by <see cref="RemoteDeletionQueue"/>.</summary>
public sealed class ElevenLabsTranscriptDeleter(HttpClient http, Uri? baseUrl = null) : IRemoteTranscriptDeleter
{
    private readonly Uri baseUrl = baseUrl ?? ElevenLabsProvider.BaseUrl;

    public async Task<RemoteDeleteResult> DeleteTranscriptAsync(string remoteId, string apiKey)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, new Uri(baseUrl, "v1/speech-to-text/transcripts/" + Uri.EscapeDataString(remoteId)));
        request.Headers.Add("xi-api-key", apiKey);
        try
        {
            using var response = await http.SendAsync(request).ConfigureAwait(false);
            return (int)response.StatusCode switch
            {
                >= 200 and < 300 => RemoteDeleteResult.Deleted,
                404 => RemoteDeleteResult.NotFound,
                401 or 403 => RemoteDeleteResult.Unauthorized,
                _ => RemoteDeleteResult.RetryLater,
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return RemoteDeleteResult.RetryLater;
        }
    }
}
