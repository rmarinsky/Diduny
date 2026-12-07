using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Net;

/// <summary>A proxy answer with the body read in full. The proxy bodies are small JSON documents.</summary>
public sealed record ProxyResponse(int StatusCode, byte[] Body)
{
    public bool IsSuccess => StatusCode is >= 200 and <= 299;
}

// Port of: AppUpgradeRequiredError (Diduny/Core/Utilities/HTTPLogger.swift)
/// <summary>426: this app version is below the proxy minimum (spec 07 section 3). The UI shows "Update Diduny to continue".</summary>
public sealed class AppUpgradeRequiredException : Exception
{
    public AppUpgradeRequiredException()
        : base("upgrade_required")
    {
    }

    public AppUpgradeRequiredException(string message)
        : base(message)
    {
    }

    public AppUpgradeRequiredException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

// Port of: the transport parts of HTTPLogger and AuthService.data(for:session:) (Diduny/Core/Utilities/HTTPLogger.swift,
// Diduny/Core/Services/AuthService.swift)
/// <summary>
/// Sends one request to the proxy: resolves the URL against the base URL (spec 07 section 1), applies a per-request
/// timeout, reads the body, logs the request id, status and duration only, and turns a 426 into
/// <see cref="AppUpgradeRequiredException"/>. The first 426 of a launch calls <see cref="UpgradeRequired"/> once.
/// </summary>
public sealed class ProxyTransport(HttpClient client, Func<Uri> baseUrl)
{
    /// <summary>The URLSession default request timeout on the Mac.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    private int upgradeRequested;

    /// <summary>Starts one update check per launch (Velopack on Windows).</summary>
    public Action? UpgradeRequired { get; set; }

    /// <summary>
    /// The HttpClient for the proxy: identity headers on every request and no client-wide timeout, because
    /// <see cref="SendAsync"/> applies the timeout of each call (20 minutes for a large upload).
    /// </summary>
    public static HttpClient CreateHttpClient(ClientIdentity identity, HttpMessageHandler? inner = null) =>
        new(new ClientIdentityHandler(identity, inner ?? new SocketsHttpHandler()))
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

    /// <summary>The proxy base URL for a channel: the override only in dev and test builds (spec 07 section 1).</summary>
    public static Uri ResolveBaseUrl(AppChannel channel, string? overrideUrl)
    {
        if (channel.AllowsEndpointOverride()
            && !string.IsNullOrWhiteSpace(overrideUrl)
            && Uri.TryCreate(overrideUrl.Trim(), UriKind.Absolute, out var custom))
        {
            return custom;
        }

        return channel.DefaultProxyBaseUrl();
    }

    /// <summary>The base URL with its trailing <c>/</c> trimmed, plus <paramref name="path"/> (which starts with <c>/api/v1/</c>).</summary>
    public Uri Url(string path) => new(baseUrl().OriginalString.TrimEnd('/') + path);

    /// <summary>Sends and disposes <paramref name="request"/>. A timeout throws <see cref="TimeoutException"/>.</summary>
    public async Task<ProxyResponse> SendAsync(HttpRequestMessage request, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using (request)
        {
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout ?? DefaultTimeout);
            var started = Stopwatch.GetTimestamp();
            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutSource.Token)
                    .ConfigureAwait(false);
                var body = await response.Content.ReadAsByteArrayAsync(timeoutSource.Token).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                var requestId = request.Headers.TryGetValues("X-Request-Id", out var ids) ? ids.FirstOrDefault() : null;
                Log.Network.Info($"HTTP {Log.Public(status)} request {Log.Public(requestId ?? "-")} in {Stopwatch.GetElapsedTime(started)}");
                if (status == 426)
                {
                    if (Interlocked.Exchange(ref upgradeRequested, 1) == 0)
                    {
                        UpgradeRequired?.Invoke();
                    }

                    throw new AppUpgradeRequiredException();
                }

                return new ProxyResponse(status, body);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Log.Network.Warning($"HTTP timeout after {Stopwatch.GetElapsedTime(started)}");
                throw new TimeoutException();
            }
        }
    }

    /// <summary>
    /// P9 jobs: sends <paramref name="request"/> and returns once the headers arrive; the caller reads and disposes the
    /// body (an event stream). Logs the status only. A 426 throws <see cref="AppUpgradeRequiredException"/>.
    /// </summary>
    public async Task<HttpResponseMessage> SendStreamingAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using (request)
        {
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            Log.Network.Info($"HTTP {Log.Public(status)} stream opened");
            if (status == 426)
            {
                response.Dispose();
                if (Interlocked.Exchange(ref upgradeRequested, 1) == 0)
                {
                    UpgradeRequired?.Invoke();
                }

                throw new AppUpgradeRequiredException();
            }

            return response;
        }
    }

    /// <summary>A POST with a JSON body (<c>Content-Type: application/json</c>).</summary>
    public HttpRequestMessage JsonRequest(HttpMethod method, string path, JsonNode? body) => new(method, Url(path))
    {
        Content = body is null ? null : ProxyJson.Content(body),
    };

    public static void SetBearer(HttpRequestMessage request, string? accessToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Headers.Authorization = accessToken is null ? null : new AuthenticationHeaderValue("Bearer", accessToken);
    }
}

/// <summary>JSON for proxy bodies: camelCase models, UTF-8 text kept as it is (as JSONSerialization does on the Mac).</summary>
public static class ProxyJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        RespectNullableAnnotations = true,
    };

    public static string Serialize(JsonNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.ToJsonString(Options);
    }

    public static ByteArrayContent Content(JsonNode node)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(Serialize(node)));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return content;
    }

    /// <summary>Decodes a body; a missing required field, a null in a non-null field or bad JSON returns null.</summary>
    public static T? Decode<T>(byte[] body)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(body, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static JsonArray StringArray(IEnumerable<string> values) => [.. values.Select(v => (JsonNode?)JsonValue.Create(v))];
}
