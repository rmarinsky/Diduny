using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.OAuth;

/// <summary>A PKCE pair (RFC 7636): the verifier stays in the app, the S256 challenge goes into the browser link.</summary>
public sealed record PkcePair(string Verifier, string Challenge)
{
    public static PkcePair Create()
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        return new PkcePair(verifier, ChallengeFor(verifier));
    }

    public static string ChallengeFor(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    internal static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>What the browser brought back to the loopback listener.</summary>
public sealed record LoopbackResponse(string? Code, string? Error);

/// <summary>
/// The shared loopback part of an OAuth sign-in (spec 12 section 2.2, spec 07 section 4.3): an <see cref="HttpListener"/>
/// on <c>http://127.0.0.1:&lt;free port&gt;/</c>, the PKCE pair and the <c>state</c> check. A request with another path
/// or a wrong <c>state</c> gets 404 and the listener keeps waiting. Times out after five minutes.
/// [new for Windows] The future Google sign-in reuses it.
/// </summary>
public sealed class LoopbackAuthorization
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);

    private readonly TimeSpan timeout;
    private readonly string successPage;

    /// <param name="successPageText">"You can close this tab and go back to Diduny." in the app language.</param>
    public LoopbackAuthorization(string successPageText, TimeSpan? timeout = null)
    {
        this.timeout = timeout ?? DefaultTimeout;
        successPage = "<!doctype html><html><head><meta charset=\"utf-8\"><title>Diduny</title></head><body style=\"font-family:sans-serif;margin:48px\"><p>"
            + WebUtility.HtmlEncode(successPageText) + "</p></body></html>";
    }

    public string State { get; } = PkcePair.Base64Url(RandomNumberGenerator.GetBytes(16));

    public PkcePair Pkce { get; } = PkcePair.Create();

    /// <summary>
    /// Opens the listener, builds the browser link with <paramref name="buildUrl"/> (it gets the redirect URI, with the
    /// trailing slash), hands it to <paramref name="openBrowser"/> and waits for the redirect. Returns the redirect URI
    /// and the response. Throws <see cref="TimeoutException"/> after the timeout and
    /// <see cref="OperationCanceledException"/> when cancelled.
    /// </summary>
    public async Task<(string RedirectUri, LoopbackResponse Response)> AuthorizeAsync(
        Func<string, string> buildUrl,
        Func<string, Task> openBrowser,
        CancellationToken cancellationToken)
    {
        using var listener = new HttpListener();
        var redirectUri = StartOnFreePort(listener);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        using var registration = timeoutSource.Token.Register(() =>
        {
            try
            {
                listener.Stop();
            }
            catch (ObjectDisposedException)
            {
            }
        });

        await openBrowser(buildUrl(redirectUri)).ConfigureAwait(false);
        while (true)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException("The browser sign-in timed out.");
            }

            var request = context.Request;
            var query = ParseQuery(request.Url?.Query);
            var code = query.GetValueOrDefault("code");
            var error = query.GetValueOrDefault("error");
            if (request.Url?.AbsolutePath != "/" || query.GetValueOrDefault("state") != State || (code is null && error is null))
            {
                Log.Network.Info($"loopback ignored a request status={404}");
                Respond(context, 404, "text/plain; charset=utf-8", "Not found");
                continue;
            }

            Respond(context, 200, "text/html; charset=utf-8", successPage);
            return (redirectUri, new LoopbackResponse(code, error));
        }
    }

    /// <summary><c>key=value&amp;…</c> with percent-decoding; later duplicates are ignored.</summary>
    public static Dictionary<string, string> ParseQuery(string? query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(query))
        {
            return result;
        }

        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            var key = Uri.UnescapeDataString(pair[0].Replace('+', ' '));
            var value = pair.Length > 1 ? Uri.UnescapeDataString(pair[1].Replace('+', ' ')) : string.Empty;
            result.TryAdd(key, value);
        }

        return result;
    }

    private static string StartOnFreePort(HttpListener listener)
    {
        for (var attempt = 0; ; attempt++)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            var prefix = $"http://127.0.0.1:{port}/";
            listener.Prefixes.Clear();
            listener.Prefixes.Add(prefix);
            try
            {
                listener.Start();
                return prefix;
            }
            catch (HttpListenerException) when (attempt < 5)
            {
                // The port was taken between the probe and the start: try another.
            }
        }
    }

    private static void Respond(HttpListenerContext context, int status, string contentType, string body)
    {
        try
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            context.Response.StatusCode = status;
            context.Response.ContentType = contentType;
            context.Response.ContentLength64 = bytes.Length;
            context.Response.OutputStream.Write(bytes);
            context.Response.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException)
        {
            Log.Network.Info($"loopback response failed {Log.Error(ex)}");
        }
    }
}
