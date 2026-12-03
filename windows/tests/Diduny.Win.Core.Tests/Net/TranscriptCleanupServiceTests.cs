using System.Text.Json.Nodes;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Net;

// Port of: TranscriptCleanupServiceTests (DidunyTests/TranscriptCleanupServiceTests.swift)
// Skipped: chatMessageFormatting and the preparedText tests (ClipboardService), autoPasteDelayBudget (ClipboardService),
// isReachableDefaultsToTrue (no NWPathMonitor on Windows), the JobTranscriptionResult and BatchUploadDiagnostics tests
// (async jobs, not ported yet).
// Added: the fixtures and the fallback rules of spec 07 section 6.2 with a fake proxy.
public sealed class TranscriptCleanupServiceTests
{
    private const string Raw = "Ну е-е я думаю що ем це працює";

    private static readonly string[] Fillers = ["е-е", "ем"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Translation_semicolons_become_commas() =>
        Assert.Equal(
            "I looked at it, it doesn't work, really.",
            TranscriptCleanupService.ReplaceSemicolonsWithCommas("I looked at it; it doesn't work ; really."));

    [Fact]
    public async Task Empty_and_whitespace_input_is_returned_as_is_without_a_request()
    {
        var (service, proxy) = Make(_ => throw new InvalidOperationException("unexpected request"));

        Assert.Equal(string.Empty, await service.CleanAsync(string.Empty, [], cancellationToken: Ct));
        Assert.Equal("   \n\t  ", await service.CleanAsync("   \n\t  ", [], cancellationToken: Ct));
        Assert.Empty(proxy.Handler.Requests);
    }

    [Fact]
    public async Task Without_a_session_the_raw_text_comes_back_without_a_request()
    {
        var (service, proxy) = Make(_ => throw new InvalidOperationException("unexpected request"), new MemorySecretStore());

        Assert.Equal(Raw, await service.CleanAsync(Raw, Fillers, cancellationToken: Ct));
        Assert.Empty(proxy.Handler.Requests);
    }

    [Fact]
    public async Task Byok_text_skips_server_cleanup_even_with_a_session()
    {
        var (service, proxy) = Make(_ => throw new InvalidOperationException("unexpected request"));

        Assert.Equal(Raw, await service.CleanAsync(Raw, Fillers, TimeSpan.FromMilliseconds(10), serverCleanup: false, Ct));
        Assert.Empty(proxy.Handler.Requests);
    }

    [Fact]
    public async Task Request_equals_the_fixture_and_the_response_fixture_is_used()
    {
        var (service, proxy) = Make(_ => FakeProxyHandler.Json(File.ReadAllText(SharedFiles.Path("api", "transcriptions.clean.response.json"))));

        var cleaned = await service.CleanAsync(Raw, Fillers, cancellationToken: Ct);

        Assert.Equal("Ну, я думаю, що це працює.", cleaned);
        var request = Assert.Single(proxy.Handler.Requests);
        Assert.Equal("/api/v1/transcriptions/clean", request.Path);
        Assert.Equal("Bearer access", request.Authorization);
        SharedFiles.AssertJsonEqual(SharedFiles.ApiFixture("transcriptions.clean.request.json"), JsonNode.Parse(request.Body));
        SharedFiles.AssertJsonEqual(SharedFiles.ApiFixture("transcriptions.clean.request.json"), TranscriptCleanupService.MakeRequestBody(Raw, Fillers));
        Assert.False(TranscriptCleanupService.MakeRequestBody(Raw, []).ContainsKey("fillerWords"));
    }

    [Fact]
    public void Response_fixture_decodes() =>
        Assert.Equal("Ну, я думаю, що це працює.", TranscriptCleanupService.ParseText(SharedFiles.ApiFixtureBytes("transcriptions.clean.response.json")));

    [Theory]
    [InlineData(500)]
    [InlineData(404)]
    [InlineData(402)]
    public async Task A_non_2xx_falls_back_to_the_raw_text(int status)
    {
        var (service, proxy) = Make(_ => FakeProxyHandler.Status(status));

        Assert.Equal(Raw, await service.CleanAsync(Raw, Fillers, cancellationToken: Ct));
        Assert.Single(proxy.Handler.Requests);
    }

    [Fact]
    public async Task A_401_falls_back_without_a_refresh_or_a_retry()
    {
        var (service, proxy) = Make(_ => FakeProxyHandler.Status(401));

        Assert.Equal(Raw, await service.CleanAsync(Raw, Fillers, cancellationToken: Ct));

        Assert.Equal(["/api/v1/transcriptions/clean"], proxy.Handler.Paths);
        Assert.True(proxy.Auth.IsLoggedIn);
    }

    [Fact]
    public async Task A_bad_shape_falls_back_to_the_raw_text()
    {
        var (service, _) = Make(_ => FakeProxyHandler.Json("""{"applied":true}"""));

        Assert.Equal(Raw, await service.CleanAsync(Raw, Fillers, cancellationToken: Ct));
    }

    [Fact]
    public async Task A_timeout_falls_back_to_the_raw_text()
    {
        var handler = new FakeProxyHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return FakeProxyHandler.Json("""{"text":"late"}""");
        });
        var proxy = new FakeProxy(handler, FakeProxy.SignedIn());
        var service = new TranscriptCleanupService(proxy.Auth, proxy.Transport);

        Assert.Equal(Raw, await service.CleanAsync(Raw, Fillers, TimeSpan.FromMilliseconds(50), cancellationToken: Ct));
        Assert.Equal(TimeSpan.FromSeconds(3), TranscriptCleanupService.DefaultTimeout);
    }

    [Fact]
    public async Task A_network_error_falls_back_to_the_raw_text()
    {
        var (service, _) = Make(_ => throw new HttpRequestException("offline"));

        Assert.Equal(Raw, await service.CleanAsync(Raw, Fillers, cancellationToken: Ct));
    }

    private static (TranscriptCleanupService Service, FakeProxy Proxy) Make(
        Func<SeenRequest, HttpResponseMessage> handler,
        MemorySecretStore? store = null)
    {
        var proxy = new FakeProxy(handler, store ?? FakeProxy.SignedIn());
        return (new TranscriptCleanupService(proxy.Auth, proxy.Transport), proxy);
    }
}
