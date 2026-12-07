using System.Text.Json.Nodes;
using Diduny.Win.Core.Session;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Net;

// Port of: AuthServiceTests (DidunyTests/AuthServiceTests.swift), the Google and messenger tests:
// test_googleSignInSendsTheCodeAndStoresNameAndPhoto, test_googleSignInIsUnavailableWhenTheServerHasNoClient,
// test_cancelWhileWaitingForGoogleKeepsTheUserSignedOut, test_emailUserLinksAndUnlinksGoogle,
// test_telegramSignInOpensTheBotAndTheCodeSignsInAnAccountWithoutEmail,
// test_telegramSignInRejectsAWrongCodeLocallyAndAFailedVerifyKeepsYouSignedOut,
// test_telegramSignInTellsAWrongCodeFromAnExpiredSignIn, test_aServerOutageDuringVerifyKeepsTheSignInGoing,
// test_telegramSignInSaysItIsUnavailableWhenTheServerHasNoBot, test_telegramSignInStartRefusesALinkThatIsNotHttpsTelegram,
// and the 409 link test (linking a Google account of another account says so).
// Added: the shared/api fixtures, X-App-Platform on each call, 403 and 429 mappings, Google availability.
public sealed class SignInMethodsAuthServiceTests
{
    private const string TokenBody = """
        {"accessToken":"a","accessTokenExpiresAt":4102444800000,"refreshToken":"r",
         "user":{"id":"u","email":"roman@gmail.com","name":"Roman M","pictureUrl":"https://lh3.example/p.jpg","googleEmail":"roman@gmail.com"}}
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MemorySecretStore SignedInEmailUser() => new(new()
    {
        [SecretKeys.AccessToken] = "access",
        [SecretKeys.RefreshToken] = "refresh",
        [SecretKeys.AccessTokenExpiresAt] = "4102444800000",
        [SecretKeys.UserEmail] = "roman@acme.ua",
    });

    [Fact]
    public async Task Google_sign_in_sends_the_code_and_stores_name_and_photo()
    {
        var google = new FakeGoogleSession();
        var store = new MemorySecretStore();
        var proxy = new FakeProxy(
            request =>
            {
                if (request.Path == "/api/v1/auth/google/config")
                {
                    Assert.Equal(HttpMethod.Get, request.Method);
                    return FakeProxyHandler.Json("""{"clientId":"app-client"}""");
                }

                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Null(request.Authorization);
                SharedFiles.AssertJsonEqual(
                    JsonNode.Parse("""{"code":"auth-code","codeVerifier":"verifier","redirectUri":"http://127.0.0.1:5000/"}""")!,
                    JsonNode.Parse(request.Body));
                return FakeProxyHandler.Json(TokenBody);
            },
            store,
            google.Factory);

        await proxy.Auth.SignInWithGoogleAsync(Ct);

        Assert.Equal(["/api/v1/auth/google/config", "/api/v1/auth/google"], proxy.Handler.Paths);
        Assert.Equal("app-client", google.ClientId);
        Assert.Equal(1, google.Opened);
        Assert.True(proxy.Auth.IsLoggedIn);
        Assert.False(proxy.Auth.IsWaitingForGoogle);
        Assert.Equal("roman@gmail.com", proxy.Auth.UserEmail);
        Assert.Equal(new GoogleAccount("roman@gmail.com", "Roman M", "https://lh3.example/p.jpg"), proxy.Auth.GoogleAccount);

        // The profile survives a relaunch.
        Assert.Equal("Roman M", new FakeProxy(_ => FakeProxyHandler.Json("{}"), store).Auth.GoogleAccount?.Name);
    }

    [Fact]
    public async Task Google_request_equals_the_fixture_and_every_call_says_windows()
    {
        var fixture = SharedFiles.ApiFixture("auth.google.request.json");
        var google = new FakeGoogleSession
        {
            Grant = new GoogleGrant((string)fixture["code"]!, (string)fixture["codeVerifier"]!, (string)fixture["redirectUri"]!),
        };
        var config = System.Text.Encoding.UTF8.GetString(SharedFiles.ApiFixtureBytes("auth.google.config.response.json"));
        var token = System.Text.Encoding.UTF8.GetString(SharedFiles.ApiFixtureBytes("auth.token.response.json"));
        var proxy = new FakeProxy(
            request => FakeProxyHandler.Json(request.Path == "/api/v1/auth/google/config" ? config : token),
            google: google.Factory);

        await proxy.Auth.SignInWithGoogleAsync(Ct);

        var requests = proxy.Handler.Requests.ToArray();
        Assert.Equal("000000000000-testclientid.apps.googleusercontent.com", google.ClientId);
        Assert.StartsWith("application/json", requests[1].ContentType, StringComparison.Ordinal);
        SharedFiles.AssertJsonEqual(fixture, JsonNode.Parse(requests[1].Body));
        Assert.All(requests, r => Assert.Equal("windows", r.Platform));
    }

    [Theory]
    [InlineData(404, """{"error":"off"}""")]
    [InlineData(200, """{"other":"x"}""")]
    [InlineData(200, """{"clientId":""}""")]
    public async Task Google_sign_in_is_unavailable_when_the_server_has_no_client(int status, string body)
    {
        var google = new FakeGoogleSession();
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json(body, status), google: google.Factory);

        var error = await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.SignInWithGoogleAsync(Ct));

        Assert.Equal(AuthError.GoogleUnavailable, error.Error);
        Assert.Equal(0, google.Opened);
        Assert.False(proxy.Auth.IsLoggedIn);
        Assert.False(await proxy.Auth.IsGoogleAvailableAsync(Ct));
    }

    [Fact]
    public async Task Google_is_available_only_with_a_client_id_and_a_browser()
    {
        var withBrowser = new FakeProxy(_ => FakeProxyHandler.Json("""{"clientId":"app-client"}"""), google: new FakeGoogleSession().Factory);
        var withoutBrowser = new FakeProxy(_ => FakeProxyHandler.Json("""{"clientId":"app-client"}"""));
        var down = new FakeProxy(_ => throw new HttpRequestException("down"), google: new FakeGoogleSession().Factory);

        Assert.True(await withBrowser.Auth.IsGoogleAvailableAsync(Ct));
        Assert.False(await withoutBrowser.Auth.IsGoogleAvailableAsync(Ct));
        Assert.Empty(withoutBrowser.Handler.Requests);
        Assert.False(await down.Auth.IsGoogleAvailableAsync(Ct));
        Assert.Equal(AuthError.GoogleUnavailable, (await Assert.ThrowsAsync<AuthException>(() => withoutBrowser.Auth.SignInWithGoogleAsync(Ct))).Error);
    }

    [Fact]
    public async Task Cancel_while_waiting_for_google_keeps_the_user_signed_out()
    {
        var google = new FakeGoogleSession { Waits = true };
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"clientId":"app-client"}"""), google: google.Factory);

        var attempt = proxy.Auth.SignInWithGoogleAsync(Ct);
        await google.Started.Task.WaitAsync(Ct);
        Assert.True(proxy.Auth.IsWaitingForGoogle);
        Assert.Equal(google.AuthorizationUrl, proxy.Auth.GoogleAuthorizationUrl);
        proxy.Auth.ReopenGoogle();
        Assert.Equal(2, google.Opened);
        proxy.Auth.CancelGoogle();

        var error = await Assert.ThrowsAsync<AuthException>(() => attempt);
        Assert.Equal(AuthError.GoogleCancelled, error.Error);
        Assert.False(proxy.Auth.IsWaitingForGoogle);
        Assert.Null(proxy.Auth.GoogleAuthorizationUrl);
        Assert.False(proxy.Auth.IsLoggedIn);
        Assert.Equal(["/api/v1/auth/google/config"], proxy.Handler.Paths);
    }

    [Theory]
    [InlineData(403, AuthError.GoogleCannotConfirm)]
    [InlineData(500, AuthError.GoogleFailed)]
    [InlineData(401, AuthError.GoogleFailed)]
    public async Task Google_exchange_failures_map_to_the_mac_messages(int status, AuthError expected)
    {
        var proxy = new FakeProxy(
            request => request.Path == "/api/v1/auth/google/config"
                ? FakeProxyHandler.Json("""{"clientId":"app-client"}""")
                : FakeProxyHandler.Json("""{"error":"x"}""", status),
            google: new FakeGoogleSession().Factory);

        var error = await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.SignInWithGoogleAsync(Ct));

        Assert.Equal(expected, error.Error);
        Assert.False(proxy.Auth.IsLoggedIn);
    }

    [Fact]
    public async Task Email_user_links_and_unlinks_google()
    {
        var calls = new List<string>();
        var link = System.Text.Encoding.UTF8.GetString(SharedFiles.ApiFixtureBytes("auth.google.link.response.json"));
        var proxy = new FakeProxy(
            request =>
            {
                calls.Add($"{request.Method} {request.Path}");
                switch (request.Method.Method, request.Path)
                {
                    case ("GET", "/api/v1/auth/google/config"):
                        return FakeProxyHandler.Json("""{"clientId":"app-client"}""");
                    case ("POST", "/api/v1/auth/google/link"):
                        Assert.Equal("Bearer access", request.Authorization);
                        return FakeProxyHandler.Json(link);
                    default:
                        Assert.Equal("Bearer access", request.Authorization);
                        return FakeProxyHandler.Json("""{"user":{"id":"u","email":"roman@acme.ua"}}""");
                }
            },
            SignedInEmailUser(),
            new FakeGoogleSession().Factory);

        await proxy.Auth.LinkGoogleAsync(Ct);
        Assert.Equal("olena.google@example.com", proxy.Auth.GoogleAccount?.Email);
        Assert.Equal("Olena Test", proxy.Auth.GoogleAccount?.Name);
        Assert.Equal("roman@acme.ua", proxy.Auth.UserEmail);
        Assert.NotNull(proxy.Store.Read(SecretKeys.GoogleAccount));

        await proxy.Auth.UnlinkGoogleAsync(Ct);
        Assert.Null(proxy.Auth.GoogleAccount);
        Assert.Null(proxy.Store.Read(SecretKeys.GoogleAccount));
        Assert.Equal("DELETE /api/v1/auth/google/link", calls[^1]);
        Assert.True(proxy.Auth.IsLoggedIn);
    }

    [Fact]
    public async Task Linking_a_google_account_of_another_account_says_so()
    {
        var proxy = new FakeProxy(
            request => request.Path == "/api/v1/auth/google/config"
                ? FakeProxyHandler.Json("""{"clientId":"app-client"}""")
                : FakeProxyHandler.Json("""{"error":"taken"}""", 409),
            SignedInEmailUser(),
            new FakeGoogleSession().Factory);

        var error = await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.LinkGoogleAsync(Ct));

        Assert.Equal(AuthError.GoogleAccountTaken, error.Error);
        Assert.Null(proxy.Auth.GoogleAccount);
    }

    [Fact]
    public async Task A_failed_unlink_keeps_google()
    {
        var store = SignedInEmailUser();
        store.Write(SecretKeys.GoogleAccount, """{"email":"g@example.com","name":"G","pictureURL":null}""");
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("{}", 500), store);

        var error = await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.UnlinkGoogleAsync(Ct));

        Assert.Equal(AuthError.GoogleUnlinkFailed, error.Error);
        Assert.Equal("g@example.com", proxy.Auth.GoogleAccount?.Email);
    }

    [Fact]
    public async Task Telegram_sign_in_opens_the_bot_and_the_code_signs_in_an_account_without_email()
    {
        var store = new MemorySecretStore();
        var calls = new List<string>();
        var proxy = new FakeProxy(
            request =>
            {
                calls.Add($"{request.Method} {request.Path}");
                Assert.Null(request.Authorization);
                switch (request.Path)
                {
                    case "/api/v1/auth/messenger/start":
                        SharedFiles.AssertJsonEqual(SharedFiles.ApiFixture("auth.messenger.start.request.json"), JsonNode.Parse(request.Body));
                        return FakeProxyHandler.Json(System.Text.Encoding.UTF8.GetString(SharedFiles.ApiFixtureBytes("auth.messenger.start.response.json")));
                    case "/api/v1/auth/messenger/verify":
                        SharedFiles.AssertJsonEqual(SharedFiles.ApiFixture("auth.messenger.verify.request.json"), JsonNode.Parse(request.Body));
                        return FakeProxyHandler.Json(System.Text.Encoding.UTF8.GetString(SharedFiles.ApiFixtureBytes("auth.messenger.verify.response.json")));
                    default:
                        return FakeProxyHandler.Status(404);
                }
            },
            store);

        var start = await proxy.Auth.StartMessengerSignInAsync("telegram", Ct);
        Assert.Equal("https://t.me/example_test_bot?start=login_test_0001", start.Url.AbsoluteUri);
        Assert.Equal("login_test_0001", start.LoginId);
        Assert.Equal(1764755400000, start.ExpiresAt);

        await proxy.Auth.VerifyMessengerSignInAsync(start.LoginId, "482913", Ct);

        Assert.True(proxy.Auth.IsLoggedIn);
        Assert.Null(proxy.Auth.UserEmail);
        Assert.Null(proxy.Auth.GoogleAccount);
        Assert.Equal("usr_tg_5b21c0de", proxy.Auth.AccountId);
        Assert.Equal("usr_tg_5b21c0de", store.Read(SecretKeys.UserId));
        Assert.Equal(["POST /api/v1/auth/messenger/start", "POST /api/v1/auth/messenger/verify"], calls);
        Assert.All(proxy.Handler.Requests, r => Assert.Equal("windows", r.Platform));
    }

    [Fact]
    public async Task Telegram_sign_in_rejects_a_wrong_code_locally_and_a_failed_verify_keeps_you_signed_out()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"error":"Invalid or expired code"}""", 401));

        Assert.Equal(AuthError.InvalidOtp, (await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.VerifyMessengerSignInAsync("L1", "12ab56", Ct))).Error);
        Assert.Empty(proxy.Handler.Requests);
        Assert.Equal(AuthError.MessengerExpired, (await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.VerifyMessengerSignInAsync("L1", "123456", Ct))).Error);
        Assert.False(proxy.Auth.IsLoggedIn);
    }

    [Theory]
    [InlineData("wrong_code", AuthError.MessengerWrongCode)]
    [InlineData("not_started", AuthError.MessengerNotStarted)]
    [InlineData("expired", AuthError.MessengerExpired)]
    [InlineData("locked", AuthError.MessengerExpired)]
    public async Task Telegram_sign_in_tells_a_wrong_code_from_an_expired_sign_in(string reason, AuthError expected)
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json($$"""{"error":"Invalid or expired code","reason":"{{reason}}"}""", 401));

        var error = await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.VerifyMessengerSignInAsync("L1", "123456", Ct));

        Assert.Equal(expected, error.Error);
        Assert.Single(proxy.Handler.Requests); // no refresh: there is no session yet
    }

    [Fact]
    public async Task The_verify_error_fixture_is_a_wrong_code()
    {
        var body = System.Text.Encoding.UTF8.GetString(SharedFiles.ApiFixtureBytes("auth.messenger.verify.error.response.json"));
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json(body, 401));

        var error = await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.VerifyMessengerSignInAsync("L1", "123456", Ct));

        Assert.Equal(AuthError.MessengerWrongCode, error.Error);
    }

    [Theory]
    [InlineData(503, AuthError.CodeCheckFailed)]
    [InlineData(500, AuthError.CodeCheckFailed)]
    [InlineData(429, AuthError.TooManyAttempts)]
    public async Task A_server_outage_during_verify_keeps_the_sign_in_going(int status, AuthError expected)
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"error":"down"}""", status));

        var error = await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.VerifyMessengerSignInAsync("L1", "123456", Ct));

        Assert.Equal(expected, error.Error);
        Assert.False(proxy.Auth.IsLoggedIn);
    }

    [Theory]
    [InlineData(404, """{"error":"Not found"}""", AuthError.TelegramSignInUnavailable)]
    [InlineData(429, """{"error":"slow down"}""", AuthError.TooManyAttempts)]
    [InlineData(500, """{"error":"x"}""", AuthError.TelegramOpenFailed)]
    [InlineData(200, """{"loginId":"L1","url":"http://t.me/x?start=login_a","expiresAt":4102444800000}""", AuthError.TelegramOpenFailed)]
    [InlineData(200, """{"loginId":"L1","url":"https://evil.example/x","expiresAt":4102444800000}""", AuthError.TelegramOpenFailed)]
    [InlineData(200, """{"url":"https://t.me/x","expiresAt":4102444800000}""", AuthError.TelegramOpenFailed)]
    public async Task Telegram_sign_in_start_refusals(int status, string body, AuthError expected)
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json(body, status));

        var error = await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.StartMessengerSignInAsync("telegram", Ct));

        Assert.Equal(expected, error.Error);
    }

    [Fact]
    public async Task Sign_out_cancels_a_google_wait()
    {
        var google = new FakeGoogleSession { Waits = true };
        var proxy = new FakeProxy(
            request => request.Path == "/api/v1/auth/google/config" ? FakeProxyHandler.Json("""{"clientId":"c"}""") : FakeProxyHandler.Json("{}"),
            SignedInEmailUser(),
            google.Factory);

        var attempt = proxy.Auth.LinkGoogleAsync(Ct);
        await google.Started.Task.WaitAsync(Ct);
        await proxy.Auth.LogoutAsync();

        Assert.Equal(AuthError.GoogleCancelled, (await Assert.ThrowsAsync<AuthException>(() => attempt)).Error);
        Assert.False(proxy.Auth.IsWaitingForGoogle);
    }

    /// <summary>Port of: FakeGoogleSession (DidunyTests/AuthServiceTests.swift). Opens no browser.</summary>
    private sealed class FakeGoogleSession : IGoogleAuthorization
    {
        private readonly TaskCompletionSource<GoogleGrant> waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string? ClientId { get; private set; }

        public int Opened { get; private set; }

        /// <summary>Wait until <see cref="Cancel"/> (the Mac fake with result nil).</summary>
        public bool Waits { get; init; }

        public GoogleGrant Grant { get; init; } = new("auth-code", "verifier", "http://127.0.0.1:5000/");

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Uri AuthorizationUrl { get; } = new("https://accounts.google.com/o/oauth2/v2/auth?state=fake");

        public Func<string, IGoogleAuthorization> Factory => clientId =>
        {
            ClientId = clientId;
            return this;
        };

        public void Open()
        {
            Opened++;
            Started.TrySetResult();
        }

        public Task<GoogleGrant> GrantAsync() => Waits ? waiting.Task : Task.FromResult(Grant);

        public void Cancel() => waiting.TrySetException(new AuthException(AuthError.GoogleCancelled));
    }
}
