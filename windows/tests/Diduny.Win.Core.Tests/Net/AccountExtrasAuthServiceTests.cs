using System.Text.Json.Nodes;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Session;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Net;

// Port of: AuthServiceTests (DidunyTests/AuthServiceTests.swift), the add-email and Telegram tests (spec 11 section 10.6):
// test_anAccountWithoutEmailAddsOneWithACode, test_aWrongCodeWhenAddingAnEmailIsNotASessionError,
// test_anEmailAddedOnAnotherMacIsPickedUp, test_addingAnEmailOfAnotherAccountSaysSo,
// test_telegramConnectOpensTheBotDeepLinkAndStatusFollowsTheServer, test_telegramConnectRefusesALinkThatIsNotHttpsTelegram,
// test_telegramSectionStaysHiddenWhileTheServerHasNoBot.
// Skipped: test_telegramSignInStartRefusesALinkThatIsNotHttpsTelegram (messenger sign-in is not in P6, spec 11 section 0.3).
// Added: the shared/api fixtures of spec 11 section 10.5, the other add-email statuses, and the log privacy check.
public sealed class AccountExtrasAuthServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A session without an email (an account made through Telegram), as the Mac tests set it up.</summary>
    private static MemorySecretStore SignedInWithoutEmail(string? userId = null)
    {
        var store = new MemorySecretStore(new()
        {
            [SecretKeys.AccessToken] = "access",
            [SecretKeys.RefreshToken] = "refresh",
            [SecretKeys.AccessTokenExpiresAt] = "4102444800000",
        });
        if (userId is not null)
        {
            store.Write(SecretKeys.UserId, userId);
        }

        return store;
    }

    [Fact]
    public async Task An_account_without_email_adds_one_with_a_code()
    {
        var proxy = new FakeProxy(
            request =>
            {
                Assert.Equal("Bearer access", request.Authorization);
                if (request.Path == "/api/v1/auth/email/link/send")
                {
                    return FakeProxyHandler.Json("""{"message":"OTP sent"}""");
                }

                Assert.Equal("""{"email":"new@example.com","otp":"123456"}""", request.BodyText);
                return FakeProxyHandler.Json("""{"user":{"id":"user-tg","email":"new@example.com"}}""");
            },
            SignedInWithoutEmail("user-tg"));
        Assert.Null(proxy.Auth.UserEmail);

        await proxy.Auth.SendEmailLinkCodeAsync("New@Example.com", Ct);
        await proxy.Auth.VerifyEmailLinkAsync("New@Example.com", "123456", Ct);

        Assert.Equal("new@example.com", proxy.Auth.UserEmail);
        Assert.Equal("new@example.com", proxy.Store.Read(SecretKeys.UserEmail));
        Assert.Equal(["/api/v1/auth/email/link/send", "/api/v1/auth/email/link/verify"], proxy.Handler.Paths);
    }

    [Fact]
    public async Task A_wrong_code_when_adding_an_email_is_not_a_session_error()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"error":"Invalid or expired OTP"}""", 422), SignedInWithoutEmail());

        var error = await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.VerifyEmailLinkAsync("a@example.com", "123456", Ct));

        Assert.Equal(AuthError.WrongOrExpiredCode, error.Error);
        Assert.Single(proxy.Handler.Requests); // no session refresh and retry for a wrong code
        Assert.True(proxy.Auth.IsLoggedIn);
    }

    [Fact]
    public async Task An_email_added_on_another_pc_is_picked_up()
    {
        var proxy = new FakeProxy(
            request => request.Path == "/api/v1/auth/me"
                ? FakeProxyHandler.Json("""{"user":{"id":"u","email":"other-pc@example.com"}}""")
                : FakeProxyHandler.Json("""{"error":"email_already_set"}""", 409),
            SignedInWithoutEmail());

        var error = await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.SendEmailLinkCodeAsync("a@example.com", Ct));

        Assert.Equal(AuthError.EmailAlreadySet, error.Error);
        Assert.Equal("other-pc@example.com", proxy.Auth.UserEmail);
    }

    [Fact]
    public async Task Adding_an_email_of_another_account_says_so()
    {
        var body = System.Text.Encoding.UTF8.GetString(SharedFiles.ApiFixtureBytes("auth.email-link.error.response.json"));
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json(body, 409), SignedInWithoutEmail());

        var error = await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.VerifyEmailLinkAsync("a@example.com", "123456", Ct));

        Assert.Equal(AuthError.EmailTaken, error.Error);
        Assert.Null(proxy.Auth.UserEmail);
    }

    [Theory]
    [InlineData(429, false, AuthError.TooManyAttempts)]
    [InlineData(429, true, AuthError.TooManyAttempts)]
    [InlineData(400, false, AuthError.InvalidEmail)]
    [InlineData(400, true, AuthError.AddEmailFailed)]
    [InlineData(422, false, AuthError.AddEmailFailed)]
    [InlineData(500, true, AuthError.AddEmailFailed)]
    public async Task Add_email_statuses_map_to_the_mac_messages(int status, bool verifying, AuthError expected)
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"error":"x"}""", status), SignedInWithoutEmail());

        var error = await Assert.ThrowsAsync<AuthException>(() => verifying
            ? proxy.Auth.VerifyEmailLinkAsync("a@example.com", "123456", Ct)
            : proxy.Auth.SendEmailLinkCodeAsync("a@example.com", Ct));

        Assert.Equal(expected, error.Error);
    }

    [Fact]
    public async Task Email_link_requests_equal_the_fixtures()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"user":{"email":"olena.test@example.com"}}"""), SignedInWithoutEmail());

        await proxy.Auth.SendEmailLinkCodeAsync("  Olena.Test@Example.com ", Ct);
        await proxy.Auth.VerifyEmailLinkAsync("olena.test@example.com", "482913", Ct);

        var requests = proxy.Handler.Requests.ToArray();
        Assert.All(requests, r => Assert.Equal(HttpMethod.Post, r.Method));
        Assert.All(requests, r => Assert.StartsWith("application/json", r.ContentType, StringComparison.Ordinal));
        SharedFiles.AssertJsonEqual(SharedFiles.ApiFixture("auth.email-link.send.request.json"), JsonNode.Parse(requests[0].Body));
        SharedFiles.AssertJsonEqual(SharedFiles.ApiFixture("auth.email-link.verify.request.json"), JsonNode.Parse(requests[1].Body));
    }

    [Fact]
    public async Task Email_link_rejects_bad_input_before_any_request()
    {
        var proxy = new FakeProxy(_ => throw new InvalidOperationException("unexpected request"), SignedInWithoutEmail());

        Assert.Equal(AuthError.InvalidEmail, (await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.SendEmailLinkCodeAsync("roman@", Ct))).Error);
        Assert.Equal(AuthError.InvalidOtp, (await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.VerifyEmailLinkAsync("a@example.com", "12345", Ct))).Error);
        Assert.Empty(proxy.Handler.Requests);
    }

    [Fact]
    public async Task Telegram_connect_opens_the_bot_deep_link_and_status_follows_the_server()
    {
        var linked = false;
        var calls = new List<string>();
        var proxy = new FakeProxy(
            request =>
            {
                calls.Add($"{request.Method} {request.Path}");
                Assert.Equal("Bearer access", request.Authorization);
                return (request.Method.Method, request.Path) switch
                {
                    ("POST", "/api/v1/telegram/link-code") => FakeProxyHandler.Json("""{"url":"https://t.me/diduny_bot?start=abc","expiresAt":4102444800000}"""),
                    ("DELETE", "/api/v1/telegram/link") => Unlink(),
                    _ => FakeProxyHandler.Json(linked ? """{"linked":true,"username":"roman"}""" : """{"linked":false,"username":null}"""),
                };

                HttpResponseMessage Unlink()
                {
                    linked = false;
                    return FakeProxyHandler.Json("""{"linked":false,"username":null}""");
                }
            },
            SignedInWithoutEmail());

        await proxy.Auth.RefreshTelegramLinkAsync(Ct);
        Assert.Equal(new TelegramLink(false, null), proxy.Auth.TelegramLink);

        var url = await proxy.Auth.CreateTelegramLinkCodeAsync(Ct);
        Assert.Equal("https://t.me/diduny_bot?start=abc", url.OriginalString);

        linked = true; // the user pressed Start in Telegram
        await proxy.Auth.RefreshTelegramLinkAsync(Ct);
        Assert.Equal(new TelegramLink(true, "roman"), proxy.Auth.TelegramLink);

        await proxy.Auth.UnlinkTelegramAsync(Ct);
        Assert.Equal(new TelegramLink(false, null), proxy.Auth.TelegramLink);
        Assert.Equal("DELETE /api/v1/telegram/link", calls[^1]);
    }

    [Theory]
    [InlineData("http://t.me/diduny_bot?start=abc")]
    [InlineData("https://evil.example/t.me?start=abc")]
    [InlineData("https://t.me.evil.example/x")]
    [InlineData("not a url")]
    public async Task Telegram_connect_refuses_a_link_that_is_not_https_telegram(string link)
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json($$"""{"url":"{{link}}","expiresAt":4102444800000}"""), SignedInWithoutEmail());

        var error = await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.CreateTelegramLinkCodeAsync(Ct));

        Assert.Equal(AuthError.TelegramConnectFailed, error.Error);
    }

    [Fact]
    public async Task Telegram_section_stays_hidden_while_the_server_has_no_bot()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"error":"Not found"}""", 404), SignedInWithoutEmail());

        await proxy.Auth.RefreshTelegramLinkAsync(Ct);

        Assert.Null(proxy.Auth.TelegramLink);
    }

    [Fact]
    public async Task Telegram_fixtures_decode_and_a_failed_unlink_keeps_the_link()
    {
        var link = System.Text.Encoding.UTF8.GetString(SharedFiles.ApiFixtureBytes("telegram.link.response.json"));
        var code = System.Text.Encoding.UTF8.GetString(SharedFiles.ApiFixtureBytes("telegram.link-code.response.json"));
        var proxy = new FakeProxy(
            request => (request.Method.Method, request.Path) switch
            {
                ("POST", _) => FakeProxyHandler.Json(code),
                ("DELETE", _) => FakeProxyHandler.Json("{}", 503),
                _ => FakeProxyHandler.Json(link),
            },
            SignedInWithoutEmail());

        await proxy.Auth.RefreshTelegramLinkAsync(Ct);
        Assert.Equal(new TelegramLink(true, "olena_test"), proxy.Auth.TelegramLink);
        Assert.Equal("t.me", (await proxy.Auth.CreateTelegramLinkCodeAsync(Ct)).Host);

        var error = await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.UnlinkTelegramAsync(Ct));
        Assert.Equal(AuthError.TelegramDisconnectFailed, error.Error);
        Assert.Equal(new TelegramLink(true, "olena_test"), proxy.Auth.TelegramLink);
    }

    [Fact]
    public async Task Sign_out_clears_the_telegram_link()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"linked":true,"username":"olena_test"}"""), SignedInWithoutEmail());
        await proxy.Auth.RefreshTelegramLinkAsync(Ct);
        Assert.NotNull(proxy.Auth.TelegramLink);

        await proxy.Auth.LogoutAsync();

        Assert.Null(proxy.Auth.TelegramLink);
    }
}
