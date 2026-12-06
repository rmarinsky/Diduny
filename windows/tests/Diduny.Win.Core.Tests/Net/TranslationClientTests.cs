using System.Text.Json.Nodes;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Net;

// Port of: testTextTranslationPostsTheTextInTheBodyNotTheURL (DidunyTests/ByokTranslationStepTests.swift), plus the
// contract tests against shared/api/translations.*.json (spec 07 section 7) and the error rules of spec 02 section 3.5.
public sealed class TranslationClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string ResponseFixture => File.ReadAllText(SharedFiles.Path("api", "translations.response.json"));

    [Fact]
    public void Request_body_matches_the_fixture()
    {
        SharedFiles.AssertJsonEqual(
            SharedFiles.ApiFixture("translations.request.json"),
            TranslationClient.MakeRequestBody("Добрий день, як справи?", "auto", "en"));
    }

    [Fact]
    public void Response_fixture_joins_the_sentences()
    {
        Assert.Equal("Good afternoon, how are you?", TranslationClient.ParseTranslation(SharedFiles.ApiFixtureBytes("translations.response.json")));
    }

    [Fact]
    public void Source_language_is_normalized_and_unknown_reads_as_auto()
    {
        Assert.Equal("uk", (string?)TranslationClient.MakeRequestBody("x", "uk-UA", "en")["sl"]);
        Assert.Equal("auto", (string?)TranslationClient.MakeRequestBody("x", "klingon", "en")["sl"]);
    }

    [Fact]
    public async Task Posts_the_text_in_the_body_not_the_url()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"sentences":[{"trans":"Hello, world"}],"src":"uk"}"""), FakeProxy.SignedIn());
        var client = new TranslationClient(proxy.Auth, proxy.Transport);

        var text = await client.TranslateAsync("Привіт, світе", "auto", "en", cancellationToken: Ct);

        Assert.Equal("Hello, world", text);
        var request = Assert.Single(proxy.Handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/api/v1/translations", request.Path);
        Assert.Equal("Bearer access", request.Authorization);
        Assert.StartsWith("application/json", request.ContentType, StringComparison.Ordinal);
        SharedFiles.AssertJsonEqual(new JsonObject { ["q"] = "Привіт, світе", ["tl"] = "en", ["sl"] = "auto" }, JsonNode.Parse(request.BodyText));
    }

    [Fact]
    public async Task Fixture_response_is_joined_and_trimmed()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json(ResponseFixture), FakeProxy.SignedIn());
        var text = await new TranslationClient(proxy.Auth, proxy.Transport).TranslateAsync("x", "auto", "en", cancellationToken: Ct);
        Assert.Equal("Good afternoon, how are you?", text);
    }

    [Fact]
    public async Task Status_402_is_a_quota_error()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Status(402), FakeProxy.SignedIn());
        var error = await Assert.ThrowsAsync<TranslationException>(() =>
            new TranslationClient(proxy.Auth, proxy.Transport).TranslateAsync("x", "auto", "en", cancellationToken: Ct));
        Assert.Equal(TranslationError.QuotaExceeded, error.Error);
    }

    [Fact]
    public async Task Other_status_is_a_failure_with_the_body()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"error":"boom"}""", 500), FakeProxy.SignedIn());
        var error = await Assert.ThrowsAsync<TranslationException>(() =>
            new TranslationClient(proxy.Auth, proxy.Transport).TranslateAsync("x", "auto", "en", cancellationToken: Ct));
        Assert.Equal(TranslationError.RequestFailed, error.Error);
        Assert.Equal(500, error.StatusCode);
        Assert.Equal("""{"error":"boom"}""", error.ServerMessage);
    }

    [Fact]
    public async Task Empty_translation_is_an_empty_result_error()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"sentences":[{"trans":"  "},{}],"src":"uk"}"""), FakeProxy.SignedIn());
        var error = await Assert.ThrowsAsync<TranslationException>(() =>
            new TranslationClient(proxy.Auth, proxy.Transport).TranslateAsync("x", "auto", "en", cancellationToken: Ct));
        Assert.Equal(TranslationError.EmptyResult, error.Error);
    }

    [Fact]
    public async Task A_401_refreshes_and_retries_once()
    {
        var calls = 0;
        var proxy = new FakeProxy(
            r => r.Path switch
            {
                "/api/v1/auth/refresh" => FakeProxyHandler.Json("""{"accessToken":"new","accessTokenExpiresAt":9000000,"refreshToken":"r2"}"""),
                _ => Interlocked.Increment(ref calls) == 1 ? FakeProxyHandler.Status(401) : FakeProxyHandler.Json(ResponseFixture),
            },
            FakeProxy.SignedIn());

        var text = await new TranslationClient(proxy.Auth, proxy.Transport).TranslateAsync("x", "auto", "en", cancellationToken: Ct);

        Assert.Equal("Good afternoon, how are you?", text);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task The_timeout_covers_the_call()
    {
        var proxy = new FakeProxy(
            new FakeProxyHandler(async (_, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return FakeProxyHandler.Json(ResponseFixture);
            }),
            FakeProxy.SignedIn());

        await Assert.ThrowsAsync<TimeoutException>(() =>
            new TranslationClient(proxy.Auth, proxy.Transport).TranslateAsync("x", "auto", "en", TimeSpan.FromMilliseconds(100), Ct));
    }

    [Fact]
    public void Timeouts_are_20_s_for_the_window_and_8_s_in_place()
    {
        Assert.Equal(TimeSpan.FromSeconds(20), TranslationClient.WindowTimeout);
        Assert.Equal(TimeSpan.FromSeconds(8), TranslationClient.InPlaceTimeout);
    }
}
