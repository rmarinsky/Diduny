using System.Text.Json.Nodes;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Session;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Net;

// Port of: AuthServiceTests (DidunyTests/AuthServiceTests.swift)
// Skipped: test_legacySessionRequiresNewSignInBeforeLocalAccess (Supabase migration, Mac only),
// test_authErrorDescriptions (UI text lives in the app resources), all Google and messenger tests
// (not ported yet; add-email and Telegram are in AccountExtrasAuthServiceTests.cs), test_learningTheAccountIdKeepsAPendingAnalyticsWithdrawal (analytics not ported),
// testEmailCodeRowFitsTheOnboardingColumn (UI), ClientIdentityTests (Infrastructure/ClientIdentityTests.cs),
// OptionalAnalyticsTests and AppLaunchLifecycleTests (other types).
// Added: the 401 retry, sign-out and single-flight rules of spec 07 section 3, and the auth fixtures of shared/api.
public sealed class AuthServiceTests
{
    private const string TokenBody = """{"accessToken":"new-access","accessTokenExpiresAt":2000000,"refreshToken":"new-refresh"}""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Init_clears_preexisting_partial_credentials()
    {
        var store = new MemorySecretStore(new() { [SecretKeys.AccessToken] = "orphaned-access" });
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("{}"), store);

        Assert.Equal(AuthState.LoggedOut, proxy.Auth.State);
        Assert.Null(store.Read(SecretKeys.AccessToken));
    }

    [Fact]
    public async Task SendOtp_posts_the_fixture_body_and_moves_to_otp_sent()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"message":"OTP sent"}"""));

        await proxy.Auth.SendOtpAsync("  olena.test@example.com ", Ct);

        var request = Assert.Single(proxy.Handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/api/v1/auth/send-otp", request.Path);
        Assert.Null(request.Authorization);
        Assert.StartsWith("application/json", request.ContentType, StringComparison.Ordinal);
        SharedFiles.AssertJsonEqual(SharedFiles.ApiFixture("auth.send-otp.request.json"), JsonNode.Parse(request.Body));
        Assert.Equal(AuthState.OtpSent, proxy.Auth.State);
        Assert.Equal("olena.test@example.com", proxy.Auth.PendingOtpEmail);
    }

    [Fact]
    public void Request_builders_equal_the_auth_fixtures()
    {
        SharedFiles.AssertJsonEqual(SharedFiles.ApiFixture("auth.send-otp.request.json"), AuthService.SendOtpBody("olena.test@example.com"));
        SharedFiles.AssertJsonEqual(
            SharedFiles.ApiFixture("auth.verify-otp.request.json"),
            AuthService.VerifyOtpBody("olena.test@example.com", "482913"));
        SharedFiles.AssertJsonEqual(SharedFiles.ApiFixture("auth.refresh.request.json"), AuthService.RefreshBody("test-refresh-token-not-real"));
    }

    [Fact]
    public async Task SendOtp_rejects_a_malformed_email_before_any_request()
    {
        var proxy = new FakeProxy(_ => throw new InvalidOperationException("unexpected request"));

        foreach (var email in new[] { "", "roman", "@example.com", "roman@", "roman@example" })
        {
            var error = await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.SendOtpAsync(email, Ct));
            Assert.Equal(AuthError.InvalidEmail, error.Error);
        }

        Assert.Empty(proxy.Handler.Requests);
    }

    [Fact]
    public async Task VerifyOtp_rejects_a_malformed_code_before_any_request()
    {
        var proxy = new FakeProxy(_ => throw new InvalidOperationException("unexpected request"));

        foreach (var code in new[] { "", "12345", "1234567", "12A456", "١٢٣٤٥٦" })
        {
            var error = await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.VerifyOtpAsync("roman@example.com", code, Ct));
            Assert.Equal(AuthError.InvalidOtp, error.Error);
        }

        Assert.Empty(proxy.Handler.Requests);
    }

    [Fact]
    public async Task Resend_uses_the_shared_destination_and_cancel_clears_it()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"message":"OTP sent"}"""));

        await proxy.Auth.SendOtpAsync("roman@example.com", Ct);
        await proxy.Auth.ResendOtpAsync(Ct);

        Assert.All(proxy.Handler.Requests, r => Assert.Equal("""{"email":"roman@example.com"}""", r.BodyText));
        Assert.Equal("roman@example.com", proxy.Auth.PendingOtpEmail);

        proxy.Auth.CancelOtpFlow();

        Assert.Equal(AuthState.LoggedOut, proxy.Auth.State);
        Assert.Null(proxy.Auth.PendingOtpEmail);
    }

    [Fact]
    public async Task Cancel_ignores_a_late_resend_response()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"message":"OTP sent"}"""));
        await proxy.Auth.SendOtpAsync("roman@example.com", Ct);

        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        proxy.Handler.Handler = async (_, _) =>
        {
            started.SetResult();
            await release.Task;
            return FakeProxyHandler.Json("""{"message":"OTP sent"}""");
        };

        var resend = proxy.Auth.ResendOtpAsync(Ct);
        await started.Task.WaitAsync(Ct);
        proxy.Auth.CancelOtpFlow();
        release.SetResult();
        await resend;

        Assert.Equal(AuthState.LoggedOut, proxy.Auth.State);
        Assert.Null(proxy.Auth.PendingOtpEmail);
    }

    [Fact]
    public async Task Cancel_ignores_a_late_verification_response()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"message":"OTP sent"}"""));
        await proxy.Auth.SendOtpAsync("roman@example.com", Ct);

        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        proxy.Handler.Handler = async (_, _) =>
        {
            started.SetResult();
            await release.Task;
            return FakeProxyHandler.Json("""{"accessToken":"access","accessTokenExpiresAt":2000000,"refreshToken":"refresh"}""");
        };

        var verification = proxy.Auth.VerifyOtpAsync("roman@example.com", "123456", Ct);
        await started.Task.WaitAsync(Ct);
        proxy.Auth.CancelOtpFlow();
        release.SetResult();
        await verification;

        Assert.Equal(AuthState.LoggedOut, proxy.Auth.State);
        Assert.Null(proxy.Store.Read(SecretKeys.AccessToken));
        Assert.Null(proxy.Store.Read(SecretKeys.RefreshToken));
    }

    [Fact]
    public async Task VerifyOtp_stores_the_tokens_and_user_of_the_token_fixture()
    {
        var proxy = new FakeProxy(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(SharedFiles.ApiFixtureBytes("auth.token.response.json")),
        });

        await proxy.Auth.VerifyOtpAsync("olena.test@example.com", "482913", Ct);

        var request = Assert.Single(proxy.Handler.Requests);
        Assert.Equal("/api/v1/auth/verify-otp", request.Path);
        SharedFiles.AssertJsonEqual(SharedFiles.ApiFixture("auth.verify-otp.request.json"), JsonNode.Parse(request.Body));
        Assert.Equal("test-access-token-not-real", proxy.Store.Read(SecretKeys.AccessToken));
        Assert.Equal("test-refresh-token-not-real", proxy.Store.Read(SecretKeys.RefreshToken));
        Assert.Equal("1764755400000", proxy.Store.Read(SecretKeys.AccessTokenExpiresAt));
        Assert.Equal("olena.test@example.com", proxy.Store.Read(SecretKeys.UserEmail));
        Assert.Equal("usr_7f3c2a91", proxy.Store.Read(SecretKeys.UserId));
        Assert.Equal(AuthState.LoggedIn, proxy.Auth.State);
        Assert.Null(proxy.Auth.GoogleAccount);
    }

    [Fact]
    public async Task User_email_is_cached_and_cleared_on_logout()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("{}"), FakeProxy.SignedIn());
        Assert.Equal("roman@example.com", proxy.Auth.UserEmail);

        await proxy.Auth.LogoutAsync();

        Assert.Null(proxy.Auth.UserEmail);
    }

    [Fact]
    public async Task GetAccessToken_refreshes_when_the_expiry_is_under_60_seconds_away()
    {
        // Now is 1 000 000 ms; the token expires 50 s later.
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json(TokenBody), FakeProxy.SignedIn(expiresAt: 1_050_000, access: "old-access"));

        var token = await proxy.Auth.GetAccessTokenAsync(Ct);

        var request = Assert.Single(proxy.Handler.Requests);
        Assert.Equal("/api/v1/auth/refresh", request.Path);
        Assert.Null(request.Authorization);
        Assert.Equal("""{"refreshToken":"refresh"}""", request.BodyText);
        Assert.Equal("new-access", token);
        Assert.Equal("new-refresh", proxy.Store.Read(SecretKeys.RefreshToken));
        Assert.Equal("roman@example.com", proxy.Store.Read(SecretKeys.UserEmail));
    }

    [Theory]
    [InlineData(1_060_000L, true)]
    [InlineData(1_060_001L, false)]
    public async Task The_pre_refresh_boundary_is_60_seconds(long expiresAt, bool refreshes)
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json(TokenBody), FakeProxy.SignedIn(expiresAt));

        var token = await proxy.Auth.GetAccessTokenAsync(Ct);

        Assert.Equal(refreshes ? 1 : 0, proxy.Handler.Requests.Count);
        Assert.Equal(refreshes ? "new-access" : "access", token);
    }

    [Fact]
    public async Task Refresh_clears_partial_credentials_when_saving_the_rotated_token_fails()
    {
        var store = new MemorySecretStore(
            new()
            {
                [SecretKeys.AccessToken] = "old-access",
                [SecretKeys.AccessTokenExpiresAt] = "1050000",
                [SecretKeys.RefreshToken] = "old-refresh",
                [SecretKeys.UserEmail] = "roman@example.com",
            },
            failOnWriteKey: SecretKeys.AccessToken);
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json(TokenBody), store);

        Assert.Null(await proxy.Auth.GetAccessTokenAsync(Ct));

        AssertSignedOut(proxy);
    }

    [Fact]
    public async Task Refresh_clears_credentials_when_the_rotated_response_cannot_be_decoded()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"accessToken":"new-access"}"""), FakeProxy.SignedIn(1_050_000));

        Assert.Null(await proxy.Auth.GetAccessTokenAsync(Ct));

        AssertSignedOut(proxy);
    }

    [Fact]
    public async Task A_401_on_refresh_signs_out_and_a_server_error_keeps_the_session()
    {
        var unauthorized = new FakeProxy(_ => FakeProxyHandler.Status(401), FakeProxy.SignedIn(1_050_000));
        Assert.Null(await unauthorized.Auth.GetAccessTokenAsync(Ct));
        AssertSignedOut(unauthorized);

        var outage = new FakeProxy(_ => FakeProxyHandler.Status(503), FakeProxy.SignedIn(1_050_000));
        Assert.Null(await outage.Auth.GetAccessTokenAsync(Ct));
        Assert.Equal(AuthState.LoggedIn, outage.Auth.State);
        Assert.Equal("refresh", outage.Store.Read(SecretKeys.RefreshToken));
    }

    [Fact]
    public async Task Logout_clears_local_tokens_first_then_revokes_the_bearer_session()
    {
        MemorySecretStore? seenStore = null;
        string? tokenDuringCall = "not-called";
        var proxy = new FakeProxy(
            request =>
            {
                tokenDuringCall = seenStore!.Read(SecretKeys.AccessToken);
                return FakeProxyHandler.Json("""{"message":"Logged out"}""");
            },
            FakeProxy.SignedIn());
        seenStore = proxy.Store;

        await proxy.Auth.LogoutAsync();

        var request = Assert.Single(proxy.Handler.Requests);
        Assert.Equal("/api/v1/auth/logout", request.Path);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("Bearer access", request.Authorization);
        Assert.Null(tokenDuringCall);
        AssertSignedOut(proxy);
        Assert.Equal(TimeSpan.FromSeconds(10), AuthService.LogoutTimeout);
    }

    [Fact]
    public async Task A_426_throws_and_asks_for_one_update_check_per_launch()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"error":"upgrade_required","minBuild":900}""", 426));
        var updateChecks = 0;
        proxy.Transport.UpgradeRequired = () => updateChecks++;

        for (var i = 0; i < 2; i++)
        {
            await Assert.ThrowsAsync<AppUpgradeRequiredException>(() => proxy.Auth.SendOtpAsync("roman@example.com", Ct));
        }

        Assert.Equal(1, updateChecks);
        Assert.Equal(AuthState.LoggedOut, proxy.Auth.State);
    }

    [Fact]
    public async Task A_401_refreshes_once_and_retries_once_with_the_new_token()
    {
        var proxy = new FakeProxy(
            r => r.Path switch
            {
                "/api/v1/auth/refresh" => FakeProxyHandler.Json(TokenBody),
                _ when r.Authorization == "Bearer access" => FakeProxyHandler.Status(401),
                _ => FakeProxyHandler.Json("""{"ok":true}"""),
            },
            FakeProxy.SignedIn());

        var response = await proxy.Auth.PerformWithAuthAsync(() => new HttpRequestMessage(HttpMethod.Get, proxy.Transport.Url("/api/v1/usage/me")), cancellationToken: Ct);

        Assert.Equal(200, response.StatusCode);
        Assert.Equal(["/api/v1/usage/me", "/api/v1/auth/refresh", "/api/v1/usage/me"], proxy.Handler.Paths);
        Assert.Equal(["Bearer access", null, "Bearer new-access"], proxy.Handler.Requests.Select(r => r.Authorization));
        Assert.Equal(AuthState.LoggedIn, proxy.Auth.State);
    }

    [Fact]
    public async Task A_second_401_after_the_refresh_signs_out()
    {
        var proxy = new FakeProxy(
            r => r.Path == "/api/v1/auth/refresh" ? FakeProxyHandler.Json(TokenBody) : FakeProxyHandler.Status(401),
            FakeProxy.SignedIn());
        var changes = 0;
        proxy.Auth.Changed += (_, _) => changes++;

        var response = await proxy.Auth.PerformWithAuthAsync(() => new HttpRequestMessage(HttpMethod.Get, proxy.Transport.Url("/api/v1/usage/me")), cancellationToken: Ct);

        Assert.Equal(401, response.StatusCode);
        Assert.Equal(3, proxy.Handler.Requests.Count);
        AssertSignedOut(proxy);
        Assert.True(changes > 0);
    }

    [Fact]
    public async Task Concurrent_callers_share_one_refresh()
    {
        var release = new TaskCompletionSource();
        var handler = new FakeProxyHandler(async (r, _) =>
        {
            await release.Task;
            return FakeProxyHandler.Json(TokenBody);
        });
        var proxy = new FakeProxy(handler, FakeProxy.SignedIn(1_050_000));

        var callers = Enumerable.Range(0, 5).Select(_ => proxy.Auth.GetAccessTokenAsync(Ct)).ToList();
        await Task.Delay(50, Ct);
        release.SetResult();
        var tokens = await Task.WhenAll(callers);

        Assert.Single(proxy.Handler.Requests);
        Assert.All(tokens, t => Assert.Equal("new-access", t));

        // The next refresh is a new request.
        proxy.Store.Write(SecretKeys.AccessTokenExpiresAt, "1050000");
        await proxy.Auth.GetAccessTokenAsync(Ct);
        Assert.Equal(2, proxy.Handler.Requests.Count);
    }

    [Fact]
    public async Task Me_fixture_updates_the_account_and_runs_at_most_once_a_minute()
    {
        var proxy = new FakeProxy(
            _ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(SharedFiles.ApiFixtureBytes("auth.me.response.json")),
            },
            FakeProxy.SignedIn());

        await proxy.Auth.RefreshAccountAsync(Ct);
        await proxy.Auth.RefreshAccountAsync(Ct);

        var request = Assert.Single(proxy.Handler.Requests);
        Assert.Equal("/api/v1/auth/me", request.Path);
        Assert.Equal("Bearer access", request.Authorization);
        Assert.Equal("usr_7f3c2a91", proxy.Auth.UserId);
        Assert.Equal("olena.test@example.com", proxy.Auth.UserEmail);
        Assert.Equal(new GoogleAccount("olena.test@example.com", "Olena Test", "https://example.com/avatar/olena.png"), proxy.Auth.GoogleAccount);
        Assert.Contains("\"pictureURL\"", proxy.Store.Read(SecretKeys.GoogleAccount), StringComparison.Ordinal);

        proxy.Clock.Now += TimeSpan.FromSeconds(61);
        await proxy.Auth.RefreshAccountAsync(Ct);
        Assert.Equal(2, proxy.Handler.Requests.Count);
    }

    [Fact]
    public void Token_response_fixture_decodes()
    {
        var response = ProxyJson.Decode<TokenResponse>(SharedFiles.ApiFixtureBytes("auth.token.response.json"));

        Assert.NotNull(response);
        Assert.Equal("test-access-token-not-real", response.AccessToken);
        Assert.Equal(1764755400000, response.AccessTokenExpiresAt);
        Assert.Equal("test-refresh-token-not-real", response.RefreshToken);
        Assert.Equal("usr_7f3c2a91", response.User?.Id);
        Assert.Null(response.User?.PictureUrl);
        Assert.Null(ProxyJson.Decode<TokenResponse>("""{"accessToken":"a"}"""u8.ToArray()));
    }

    private static void AssertSignedOut(FakeProxy proxy)
    {
        foreach (var key in SecretKeys.All)
        {
            Assert.Null(proxy.Store.Read(key));
        }

        Assert.Equal(AuthState.LoggedOut, proxy.Auth.State);
        Assert.Null(proxy.Auth.UserEmail);
    }
}
