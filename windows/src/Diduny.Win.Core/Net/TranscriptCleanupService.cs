using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Session;

namespace Diduny.Win.Core.Net;

// Port of: TranscriptCleanupService (Diduny/Core/Services/TranscriptCleanupService.swift)
// Not ported: the NWPathMonitor reachability guard (an offline call fails fast and falls back the same way).
/// <summary>
/// POST /api/v1/transcriptions/clean (spec 07 section 6.2). Returns the raw text on any failure: no session, empty input,
/// timeout (3 s), network error, non-2xx, a bad shape. No retry after a 401. Never throws for a failed call.
/// </summary>
public sealed partial class TranscriptCleanupService(AuthService auth, ProxyTransport transport)
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(3);

    public async Task<string> CleanAsync(
        string rawText,
        IReadOnlyList<string> fillerWords,
        TimeSpan? timeout = null,
        bool serverCleanup = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rawText);
        ArgumentNullException.ThrowIfNull(fillerWords);
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return rawText;
        }

        // Text from a bring-your-own-key provider never goes to the Diduny server.
        if (!serverCleanup)
        {
            return LocalLexiconPostprocess(rawText);
        }

        if (!auth.IsLoggedIn)
        {
            Log.Network.Info($"[Cleanup] No auth session: skipping server cleanup");
            return LocalLexiconPostprocess(rawText);
        }

        var started = Stopwatch.GetTimestamp();
        try
        {
            var request = transport.JsonRequest(HttpMethod.Post, "/api/v1/transcriptions/clean", MakeRequestBody(rawText, fillerWords));
            await auth.AuthenticateAsync(request, cancellationToken).ConfigureAwait(false);
            var response = await transport.SendAsync(request, timeout ?? DefaultTimeout, cancellationToken).ConfigureAwait(false);
            var duration = Stopwatch.GetElapsedTime(started);
            if (!response.IsSuccess)
            {
                Log.Network.Warning($"[Cleanup] Server returned {Log.Public(response.StatusCode)} after {duration}: using raw text");
                return LocalLexiconPostprocess(rawText);
            }

            if (ParseText(response.Body) is not { } cleaned)
            {
                Log.Network.Warning($"[Cleanup] Unexpected response shape after {duration}: using raw text");
                return LocalLexiconPostprocess(rawText);
            }

            Log.Network.Info($"[Cleanup] Server cleanup in {duration}, chars {rawText.Length} -> {cleaned.Length}");
            return LocalLexiconPostprocess(cleaned);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or OperationCanceledException
            or AppUpgradeRequiredException or AuthException or IOException)
        {
            Log.Network.Warning($"[Cleanup] Request failed after {Stopwatch.GetElapsedTime(started)} ({Log.Error(ex)}): using raw text");
            return LocalLexiconPostprocess(rawText);
        }
    }

    internal static JsonObject MakeRequestBody(string text, IReadOnlyList<string> fillerWords)
    {
        var body = new JsonObject { ["text"] = text };
        if (fillerWords.Count > 0)
        {
            body["fillerWords"] = ProxyJson.StringArray(fillerWords);
        }

        return body;
    }

    /// <summary><c>{"text", "applied"}</c>: the text, or null for any other shape.</summary>
    internal static string? ParseText(byte[] body)
    {
        try
        {
            return JsonNode.Parse(body) is JsonObject json && json["text"] is JsonValue value && value.TryGetValue<string>(out var text)
                ? text
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Translation models join clauses with "; " where a comma reads better.</summary>
    public static string ReplaceSemicolonsWithCommas(string text) => SemicolonRegex().Replace(text, ",");

    // Port of: TranscriptCleanupService.localLexiconPostprocess: the protected lexicon on every path.
    public static string LocalLexiconPostprocess(string text) => Vocabulary.ProtectedLexiconService.Shared.PostprocessTranscript(text);

    [GeneratedRegex("[ \t]*;")]
    private static partial Regex SemicolonRegex();
}
