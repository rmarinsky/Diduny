using System.Text.Json.Nodes;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Net;

// Port of: NotificationPrefsServiceTests (DidunyTests/NotificationPrefsServiceTests.swift): readAndToggle, failure.
// Added: the shared/api fixtures (spec 11 section 10.5), no client defaults, the switch going back after a failed change
// (spec 11 section 10.4) and the reset.
public sealed class NotificationPrefsServiceTests
{
    private static readonly string All = """{"quotaLow":true,"quotaExhausted":true,"billingFailed":true,"subscriptionEnding":true,"news":false}""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static NotificationPrefsService Service(FakeProxy proxy) => new(proxy.Auth);

    [Fact]
    public async Task Reads_the_preferences_and_turns_one_kind_on_with_a_put_of_only_that_kind()
    {
        var proxy = new FakeProxy(
            request =>
            {
                Assert.Equal("/api/v1/notifications/prefs", request.Path);
                if (request.Method == HttpMethod.Put)
                {
                    Assert.Equal("""{"news":true}""", request.BodyText);
                    return FakeProxyHandler.Json(All.Replace("\"news\":false", "\"news\":true", StringComparison.Ordinal));
                }

                return FakeProxyHandler.Json(All);
            },
            FakeProxy.SignedIn(4102444800000));
        var service = Service(proxy);

        await service.RefreshAsync(Ct);
        Assert.False(service.Prefs![NotificationKind.News]);
        Assert.True(service.Prefs[NotificationKind.QuotaLow]);

        await service.SetAsync(NotificationKind.News, true, Ct);
        Assert.True(service.Prefs[NotificationKind.News]);
        Assert.False(service.Failed);
        Assert.Equal("Bearer access", proxy.Handler.Requests.Last().Authorization);
    }

    [Fact]
    public async Task A_failed_save_says_so()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"error":"down"}""", 503), FakeProxy.SignedIn(4102444800000));
        var service = Service(proxy);

        await service.SetAsync(NotificationKind.News, true, Ct);

        Assert.True(service.Failed);
    }

    [Fact]
    public async Task Fixtures_decode_and_the_put_body_equals_the_request_fixture()
    {
        var body = System.Text.Encoding.UTF8.GetString(SharedFiles.ApiFixtureBytes("notifications.prefs.response.json"));
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json(body), FakeProxy.SignedIn(4102444800000));
        var service = Service(proxy);

        await service.RefreshAsync(Ct);
        await service.SetAsync(NotificationKind.News, false, Ct);

        Assert.Equal(NotificationPrefsService.AllKinds.Count, service.Prefs!.Count);
        Assert.False(service.IsOn(NotificationKind.News));
        Assert.True(service.IsOn(NotificationKind.SubscriptionEnding));
        var put = proxy.Handler.Requests.Last();
        Assert.Equal(HttpMethod.Put, put.Method);
        SharedFiles.AssertJsonEqual(SharedFiles.ApiFixture("notifications.prefs.request.json"), JsonNode.Parse(put.Body));
        SharedFiles.AssertJsonEqual(SharedFiles.ApiFixture("notifications.prefs.request.json"), NotificationPrefsService.Body(NotificationKind.News, false));
    }

    [Fact]
    public async Task A_missing_kind_shows_off_and_nothing_is_on_before_the_first_read()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json("""{"quotaLow":true}"""), FakeProxy.SignedIn(4102444800000));
        var service = Service(proxy);
        Assert.Null(service.Prefs);
        Assert.False(service.IsOn(NotificationKind.QuotaLow));

        await service.RefreshAsync(Ct);

        Assert.True(service.IsOn(NotificationKind.QuotaLow));
        Assert.False(service.IsOn(NotificationKind.News));
        Assert.False(service.Prefs!.ContainsKey(NotificationKind.News));
    }

    [Fact]
    public async Task A_failed_change_puts_the_switch_back_and_reset_forgets_everything()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json(All), FakeProxy.SignedIn(4102444800000));
        var service = Service(proxy);
        await service.RefreshAsync(Ct);
        proxy.Handler.Handler = (_, _) => Task.FromResult(FakeProxyHandler.Json("{}", 500));

        await service.SetAsync(NotificationKind.QuotaLow, false, Ct);

        Assert.True(service.Failed);
        Assert.True(service.IsOn(NotificationKind.QuotaLow));

        service.Reset();
        Assert.Null(service.Prefs);
        Assert.False(service.Failed);
    }
}
