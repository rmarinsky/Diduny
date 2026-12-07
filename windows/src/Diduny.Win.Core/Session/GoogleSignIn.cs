using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Session;

// Port of: GoogleGrant (Diduny/Core/Services/GoogleSignIn.swift)
/// <summary>What the backend needs to finish Google sign-in: the code from the loopback redirect and its PKCE verifier.</summary>
public sealed record GoogleGrant(string Code, string CodeVerifier, string RedirectUri);

// Port of: GoogleAuthorizing (Diduny/Core/Services/GoogleSignIn.swift)
/// <summary>One Google authorization: the page in a browser, and the redirect back to this PC.</summary>
public interface IGoogleAuthorization
{
    /// <summary>The Google page. Private: never log it.</summary>
    Uri AuthorizationUrl { get; }

    /// <summary>Opens <see cref="AuthorizationUrl"/> in the default browser (again).</summary>
    void Open();

    /// <summary>The grant once the browser comes back; throws <see cref="AuthException"/> GoogleCancelled or GoogleFailed.</summary>
    Task<GoogleGrant> GrantAsync();

    void Cancel();
}

/// <summary>The texts of the page the browser shows after the redirect (the Mac localizes them).</summary>
public sealed record GoogleRedirectTexts(string Done, string Cancelled)
{
    public static readonly GoogleRedirectTexts English = new(
        "Done. Go back to Diduny. You can close this tab.",
        "Google sign-in was cancelled. You can close this tab.");
}

// Port of: GoogleAuthorizationSession (Diduny/Core/Services/GoogleSignIn.swift)
/// <summary>
/// Authorization code flow with PKCE and a loopback redirect (RFC 8252, spec 07 section 4.3). Google sends the browser to
/// <c>http://127.0.0.1:&lt;port&gt;/</c>; only the request with this session's <c>state</c> is answered, anything else
/// (a favicon, another page) gets 404. The browser is opened through <paramref name="openBrowser"/>, so tests never
/// start one. Never log the URL, the code or the verifier.
/// </summary>
public sealed class GoogleAuthorizationSession : IGoogleAuthorization, IDisposable
{
    public const string AuthorizationEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";

    private const int MaxRequestBytes = 8192;

    private readonly TcpListener listener;
    private readonly Action<Uri> openBrowser;
    private readonly GoogleRedirectTexts texts;
    private readonly string state;
    private readonly string codeVerifier;
    private readonly TaskCompletionSource<GoogleGrant> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource stop = new();

    private GoogleAuthorizationSession(TcpListener listener, string clientId, Action<Uri> openBrowser, GoogleRedirectTexts texts)
    {
        this.listener = listener;
        this.openBrowser = openBrowser;
        this.texts = texts;
        state = RandomToken(16);
        codeVerifier = RandomToken(32);
        RedirectUri = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
        AuthorizationUrl = BuildAuthorizationUrl(clientId, RedirectUri, CodeChallenge(codeVerifier), state);
        _ = AcceptLoopAsync();
    }

    public Uri AuthorizationUrl { get; }

    /// <summary><c>http://127.0.0.1:&lt;port&gt;/</c>, with the trailing slash.</summary>
    public string RedirectUri { get; }

    /// <summary>Listens on 127.0.0.1 on a free port. The browser is not opened yet (<see cref="Open"/>).</summary>
    public static GoogleAuthorizationSession Start(string clientId, Action<Uri> openBrowser, GoogleRedirectTexts? texts = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(clientId);
        ArgumentNullException.ThrowIfNull(openBrowser);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            listener.Start();
        }
        catch (SocketException ex)
        {
            Log.Network.Error($"Google sign-in: listener failed: {Log.Error(ex)}");
            listener.Dispose();
            throw new AuthException(AuthError.GoogleFailed);
        }

        return new GoogleAuthorizationSession(listener, clientId, openBrowser, texts ?? GoogleRedirectTexts.English);
    }

    /// <summary>S256: base64url(SHA-256(verifier)) without padding.</summary>
    public static string CodeChallenge(string verifier) =>
        Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static Uri BuildAuthorizationUrl(string clientId, string redirectUri, string challenge, string state)
    {
        (string Name, string Value)[] query =
        [
            ("client_id", clientId),
            ("redirect_uri", redirectUri),
            ("response_type", "code"),
            ("scope", "openid email profile"),
            ("code_challenge", challenge),
            ("code_challenge_method", "S256"),
            ("state", state),
            ("prompt", "select_account"),
        ];
        return new Uri(AuthorizationEndpoint + "?" + string.Join('&', query.Select(q => q.Name + "=" + Uri.EscapeDataString(q.Value))));
    }

    public void Open() => openBrowser(AuthorizationUrl);

    public Task<GoogleGrant> GrantAsync() => result.Task;

    public void Cancel() => Finish(null, new AuthException(AuthError.GoogleCancelled));

    public void Dispose() => Cancel();

    internal static string RandomToken(int bytes) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    /// <summary>The query values of the request line's target (<c>GET /?state=..&amp;code=.. HTTP/1.1</c>).</summary>
    private static Dictionary<string, string> QueryOf(string requestLine)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var parts = requestLine.Split(' ');
        if (parts.Length < 2)
        {
            return values;
        }

        var target = parts[1];
        var mark = target.IndexOf('?', StringComparison.Ordinal);
        if (mark < 0)
        {
            return values;
        }

        foreach (var pair in target[(mark + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            var name = Uri.UnescapeDataString((equals < 0 ? pair : pair[..equals]).Replace('+', ' '));
            var value = equals < 0 ? string.Empty : Uri.UnescapeDataString(pair[(equals + 1)..].Replace('+', ' '));
            values.TryAdd(name, value);
        }

        return values;
    }

    private async Task AcceptLoopAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }

            _ = HandleAsync(client);
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var stream = client.GetStream();
                var requestLine = await ReadRequestLineAsync(stream, timeout.Token).ConfigureAwait(false);
                var query = QueryOf(requestLine);

                // Anything without this session's state (a favicon request, another page) gets no answer.
                if (!query.TryGetValue("state", out var sentState) || sentState != state)
                {
                    await ReplyAsync(stream, "404 Not Found", string.Empty).ConfigureAwait(false);
                    return;
                }

                if (query.TryGetValue("code", out var code) && code.Length > 0)
                {
                    await ReplyAsync(stream, "200 OK", texts.Done).ConfigureAwait(false);
                    Finish(new GoogleGrant(code, codeVerifier, RedirectUri), null);
                }
                else
                {
                    await ReplyAsync(stream, "200 OK", texts.Cancelled).ConfigureAwait(false);
                    Finish(null, new AuthException(AuthError.GoogleCancelled));
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                Log.Network.Warning($"Google sign-in: loopback request failed: {Log.Error(ex)}");
            }
        }
    }

    private static async Task<string> ReadRequestLineAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxRequestBytes];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            length += read;
            var text = Encoding.UTF8.GetString(buffer, 0, length);
            var end = text.IndexOf("\r\n", StringComparison.Ordinal);
            if (end >= 0)
            {
                return text[..end];
            }
        }

        return Encoding.UTF8.GetString(buffer, 0, length).Split("\r\n")[0];
    }

    private static async Task ReplyAsync(NetworkStream stream, string status, string text)
    {
        var page = "<!doctype html><meta charset=\"utf-8\"><meta name=\"color-scheme\" content=\"light dark\"><title>Diduny</title>"
            + "<body style=\"font:16px 'Segoe UI',sans-serif;margin:20vh auto;max-width:28em;padding:0 16px;text-align:center\">"
            + "<p>" + WebUtility.HtmlEncode(text) + "</p>";
        var body = Encoding.UTF8.GetBytes(page);
        var head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(head).ConfigureAwait(false);
        await stream.WriteAsync(body).ConfigureAwait(false);
        await stream.FlushAsync().ConfigureAwait(false);
    }

    private void Finish(GoogleGrant? grant, Exception? error)
    {
        var done = grant is not null ? result.TrySetResult(grant) : result.TrySetException(error!);
        if (!done)
        {
            return;
        }

        stop.Cancel();
        listener.Stop();
    }
}
