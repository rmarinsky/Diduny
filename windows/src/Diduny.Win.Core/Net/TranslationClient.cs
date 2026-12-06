using System.Text.Json;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Session;

namespace Diduny.Win.Core.Net;

// Port of: TranslationError (Diduny/Features/TextTranslation/TextTranslationView.swift)
public enum TranslationError
{
    /// <summary>HTTP 402: the translation quota is used up.</summary>
    QuotaExceeded,

    /// <summary>Any other non-200 answer, or a body that is not a translation.</summary>
    RequestFailed,

    /// <summary>The joined, trimmed translation is empty.</summary>
    EmptyResult,
}

/// <summary>A failed translation. <see cref="ServerMessage"/> is the error body for the Translate window
/// ("Translation failed: %@"); never log it.</summary>
public sealed class TranslationException : Exception
{
    public TranslationException()
    {
    }

    public TranslationException(string message)
        : base(message)
    {
    }

    public TranslationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public TranslationException(TranslationError error, int? statusCode = null, string? serverMessage = null)
        : base($"Translation {error}")
    {
        Error = error;
        StatusCode = statusCode;
        ServerMessage = serverMessage;
    }

    public TranslationError Error { get; }

    public int? StatusCode { get; }

    public string? ServerMessage { get; }
}

// Port of: TextTranslationClient (Diduny/Features/TextTranslation/TextTranslationView.swift). Spec 02 section 3.5,
// spec 07 section 7.
/// <summary>
/// POST /api/v1/translations with <c>{"q","tl","sl"}</c>: the text goes in the body, never in the URL. A 401 refreshes the
/// session and retries once (<see cref="AuthService.PerformWithAuthAsync"/>). The text is never logged.
/// </summary>
public sealed class TranslationClient(AuthService auth, ProxyTransport transport)
{
    /// <summary>The Translate window (Ctrl+Alt+T) and the default.</summary>
    public static readonly TimeSpan WindowTimeout = TimeSpan.FromSeconds(20);

    /// <summary>Translate in place: the whole step (InplaceTranslationService.translationTimeoutSeconds).</summary>
    public static readonly TimeSpan InPlaceTimeout = TimeSpan.FromSeconds(8);

    /// <summary>A 402 arrived: the host shows the quota message with the path to payment (P4).</summary>
    public event EventHandler? UsageLimitReached;

    /// <summary>
    /// Translates <paramref name="text"/> into <paramref name="targetLanguage"/>. <paramref name="sourceLanguage"/> is a
    /// code or "auto"; an unknown code is sent as "auto". <paramref name="timeout"/> covers the whole call, the refresh
    /// and the retry included (default <see cref="WindowTimeout"/>).
    /// </summary>
    /// <exception cref="TranslationException">402, another non-200, a bad body or an empty result.</exception>
    /// <exception cref="TimeoutException">The timeout passed.</exception>
    /// <exception cref="AuthException">No session, or the refresh failed.</exception>
    /// <exception cref="HttpRequestException">No network.</exception>
    public async Task<string> TranslateAsync(
        string text,
        string sourceLanguage,
        string targetLanguage,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(sourceLanguage);
        ArgumentNullException.ThrowIfNull(targetLanguage);
        var limit = timeout ?? WindowTimeout;
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(limit);
        ProxyResponse response;
        try
        {
            var body = MakeRequestBody(text, sourceLanguage, targetLanguage);
            response = await auth.PerformWithAuthAsync(
                () => transport.JsonRequest(HttpMethod.Post, "/api/v1/translations", body.DeepClone()),
                limit,
                timeoutSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Log.Network.Warning($"[Translation] timeout after {limit}");
            throw new TimeoutException();
        }

        if (response.StatusCode == 402)
        {
            Log.Network.Warning($"[Translation] 402 quota exceeded");
            UsageLimitReached?.Invoke(this, EventArgs.Empty);
            throw new TranslationException(TranslationError.QuotaExceeded, 402);
        }

        if (response.StatusCode != 200)
        {
            Log.Network.Warning($"[Translation] HTTP {Log.Public(response.StatusCode)}");
            var message = response.Body.Length > 0 ? System.Text.Encoding.UTF8.GetString(response.Body) : $"status {response.StatusCode}";
            throw new TranslationException(TranslationError.RequestFailed, response.StatusCode, message);
        }

        var translated = ParseTranslation(response.Body)
            ?? throw new TranslationException(TranslationError.RequestFailed, response.StatusCode);
        if (translated.Length == 0)
        {
            throw new TranslationException(TranslationError.EmptyResult, response.StatusCode);
        }

        Log.Network.Info($"[Translation] chars {text.Length} -> {translated.Length}");
        return translated;
    }

    internal static JsonObject MakeRequestBody(string text, string sourceLanguage, string targetLanguage) => new()
    {
        ["q"] = text,
        ["tl"] = targetLanguage,
        ["sl"] = sourceLanguage == "auto" ? "auto" : SupportedLanguage.NormalizedCode(sourceLanguage) ?? "auto",
    };

    /// <summary><c>sentences[].trans</c> joined and trimmed; null when the body has no <c>sentences</c> list.</summary>
    internal static string? ParseTranslation(byte[] body)
    {
        try
        {
            if (JsonNode.Parse(body) is not JsonObject json || json["sentences"] is not JsonArray sentences)
            {
                return null;
            }

            var parts = sentences
                .Select(s => s is JsonObject o && o["trans"] is JsonValue v && v.TryGetValue<string>(out var t) ? t : null)
                .OfType<string>();
            return string.Concat(parts).Trim();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
