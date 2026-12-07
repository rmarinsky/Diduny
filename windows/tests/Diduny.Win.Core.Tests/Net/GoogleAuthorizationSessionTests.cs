using System.Net;
using System.Net.Sockets;
using System.Text;
using Diduny.Win.Core.Session;

namespace Diduny.Win.Core.Tests.Net;

// Port of: GoogleAuthorizationSessionTests (DidunyTests/GoogleAuthorizationSessionTests.swift):
// testRedirectToTheLoopbackListenerReturnsTheCode.
// Added: the authorization URL (spec 07 section 4.3), the PKCE challenge (RFC 7636 appendix B), 404 for a request without
// the state, cancel on the Google page and in the app. The "browser" is a fake that records the URL: no browser starts.
public sealed class GoogleAuthorizationSessionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Redirect_to_the_loopback_listener_returns_the_code()
    {
        var opened = new List<Uri>();
        using var session = GoogleAuthorizationSession.Start("client", opened.Add);
        session.Open();
        var query = Query(Assert.Single(opened));
        var redirect = query["redirect_uri"];
        var state = query["state"];

        using var http = new HttpClient();
        var response = await http.GetAsync(new Uri($"{redirect}?state={state}&code=the-code&scope=email"), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Go back to Diduny", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        var grant = await session.GrantAsync().WaitAsync(Ct);
        Assert.Equal("the-code", grant.Code);
        Assert.Equal(redirect, grant.RedirectUri);
        Assert.Equal(query["code_challenge"], GoogleAuthorizationSession.CodeChallenge(grant.CodeVerifier));
    }

    [Fact]
    public void The_authorization_url_has_the_spec_parameters()
    {
        using var session = GoogleAuthorizationSession.Start("app-client.apps.googleusercontent.com", _ => throw new InvalidOperationException("no browser"));
        var url = session.AuthorizationUrl;
        var query = Query(url);

        Assert.Equal("https://accounts.google.com/o/oauth2/v2/auth", url.GetLeftPart(UriPartial.Path));
        Assert.Equal("app-client.apps.googleusercontent.com", query["client_id"]);
        Assert.Matches(@"^http://127\.0\.0\.1:\d+/$", query["redirect_uri"]);
        Assert.Equal(session.RedirectUri, query["redirect_uri"]);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("openid email profile", query["scope"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal("select_account", query["prompt"]);
        Assert.Matches("^[A-Za-z0-9_-]{22}$", query["state"]); // 16 random bytes, base64url
        Assert.Matches("^[A-Za-z0-9_-]{43}$", query["code_challenge"]);
    }

    [Fact]
    public void The_code_challenge_is_s256_base64url()
    {
        // RFC 7636 appendix B.
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", GoogleAuthorizationSession.CodeChallenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
        Assert.Matches("^[A-Za-z0-9_-]{43}$", GoogleAuthorizationSession.RandomToken(32));
    }

    [Fact]
    public async Task A_request_without_the_state_gets_404_and_the_wait_goes_on()
    {
        using var session = GoogleAuthorizationSession.Start("client", _ => { });
        var query = Query(session.AuthorizationUrl);
        using var http = new HttpClient();

        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(new Uri(session.RedirectUri + "favicon.ico"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(new Uri($"{session.RedirectUri}?state=other&code=x"), Ct)).StatusCode);
        Assert.False(session.GrantAsync().IsCompleted);

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(new Uri($"{session.RedirectUri}?state={query["state"]}&code=c%2F1"), Ct)).StatusCode);
        Assert.Equal("c/1", (await session.GrantAsync().WaitAsync(Ct)).Code);
    }

    [Fact]
    public async Task Cancel_on_the_google_page_finishes_with_cancelled()
    {
        using var session = GoogleAuthorizationSession.Start("client", _ => { }, new GoogleRedirectTexts("done", "Скасовано"));
        var state = Query(session.AuthorizationUrl)["state"];
        using var http = new HttpClient();

        var response = await http.GetAsync(new Uri($"{session.RedirectUri}?state={state}&error=access_denied"), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Скасовано", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        var error = await Assert.ThrowsAsync<AuthException>(() => session.GrantAsync().WaitAsync(Ct));
        Assert.Equal(AuthError.GoogleCancelled, error.Error);
    }

    [Fact]
    public async Task Cancel_in_the_app_stops_the_listener()
    {
        var session = GoogleAuthorizationSession.Start("client", _ => { });
        var port = new Uri(session.RedirectUri).Port;

        session.Cancel();

        Assert.Equal(AuthError.GoogleCancelled, (await Assert.ThrowsAsync<AuthException>(() => session.GrantAsync().WaitAsync(Ct))).Error);
        using var client = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(() => client.ConnectAsync(IPAddress.Loopback, port, Ct).AsTask());
    }

    [Fact]
    public async Task The_page_text_is_html_encoded()
    {
        using var session = GoogleAuthorizationSession.Start("client", _ => { }, new GoogleRedirectTexts("<b>done</b>", "x"));
        var state = Query(session.AuthorizationUrl)["state"];
        using var http = new HttpClient();

        var body = Encoding.UTF8.GetString(await http.GetByteArrayAsync(new Uri($"{session.RedirectUri}?state={state}&code=1"), Ct));

        Assert.Contains("&lt;b&gt;done&lt;/b&gt;", body, StringComparison.Ordinal);
    }

    private static Dictionary<string, string> Query(Uri url) => url.Query.TrimStart('?')
        .Split('&')
        .Select(pair => pair.Split('=', 2))
        .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1]));
}
