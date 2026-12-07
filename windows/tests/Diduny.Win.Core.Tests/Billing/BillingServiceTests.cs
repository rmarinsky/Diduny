using System.Globalization;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Billing;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Billing;

// Port of: BillingServiceTests (DidunyTests/BillingServiceTests.swift), the BillingService part, plus contract tests
// against shared/api/billing.*.json (spec 07 section 9.2). The BillingOfferNavigation tests map to
// BillingState.PurchaseSelection; the usage tests stay in UsageServiceTests.
public sealed class BillingServiceTests
{
    private const string FreeState = """{"plan":"free","status":"free","cancelAtPeriodEnd":false,"plans":[]}""";

    private static BillingSelection Pro(BillingInterval interval = BillingInterval.Monthly, BillingPaymentMode mode = BillingPaymentMode.Recurring) =>
        new(BillingProduct.Pro, interval, mode);

    private static (FakeProxy Proxy, BillingService Service) Make(Func<SeenRequest, HttpResponseMessage> handler, string language = "EN")
    {
        var proxy = new FakeProxy(handler, FakeProxy.SignedIn());
        return (proxy, new BillingService(proxy.Auth, proxy.Transport, () => language, proxy.Clock));
    }

    private static JsonObject Body(SeenRequest request) => JsonNode.Parse(request.BodyText)!.AsObject();

    [Fact]
    public void Billing_me_fixture_decodes()
    {
        var state = ProxyJson.Decode<BillingState>(SharedFiles.ApiFixtureBytes("billing.me.response.json"));

        Assert.NotNull(state);
        Assert.Equal("free", state.Plan);
        Assert.False(state.IsPaid);
        Assert.Null(state.BillingInterval);
        Assert.Equal(2, state.Plans.Count);
        Assert.Equal(BillingInterval.Yearly, state.Plans[1].BillingInterval);
        Assert.Equal(50m, state.Plans[1].Amount);
        Assert.Equal(BillingProduct.Pro, state.Plans[0].Product);
        Assert.Equal(BillingPaymentMode.Recurring, state.Plans[0].PaymentMode);
        Assert.True(state.CheckoutAvailable);
        Assert.False(state.Community?.Eligible);
        Assert.True(state.HasTwoMonthsFree);
        Assert.Equal("$5.00", state.Plans[0].FormattedPrice(CultureInfo.GetCultureInfo("en-US")));
    }

    [Fact]
    public async Task Checkout_body_matches_the_fixture_and_the_fixture_payment_url_is_accepted()
    {
        var response = File.ReadAllText(SharedFiles.Path("api", "billing.checkout.response.json"));
        var handler = new FakeProxyHandler(_ => FakeProxyHandler.Json(response));
        var transport = new ProxyTransport(ProxyTransport.CreateHttpClient(FakeProxy.Identity, handler), () => new Uri("https://diduny-ears-proxy.fly.dev"));
        var auth = new Session.AuthService(transport, FakeProxy.SignedIn(), new FixedTimeProvider(DateTimeOffset.FromUnixTimeSeconds(1_000)));
        var service = new BillingService(auth, transport, () => "EN");

        var url = await service.CheckoutAsync(Pro());

        Assert.Equal("https://diduny-ears-proxy.fly.dev/billing/checkout/ord_test_0001", url?.ToString());
        var request = Assert.Single(handler.Requests);
        Assert.Equal("/api/v1/billing/checkout", request.Path);
        Assert.Equal(HttpMethod.Post, request.Method);
        SharedFiles.AssertJsonEqual(SharedFiles.ApiFixture("billing.checkout.request.json"), Body(request));
    }

    [Fact]
    public async Task A_checkout_for_an_account_without_email_asks_for_one_instead_of_failing()
    {
        var error = File.ReadAllText(SharedFiles.Path("api", "billing.error.response.json"));
        var (_, service) = Make(_ => FakeProxyHandler.Json(error, 409));

        Assert.Null(await service.CheckoutAsync(Pro()));
        Assert.True(service.NeedsEmail);
        Assert.Null(service.Failure);
        Assert.False(service.IsLoading);
    }

    [Fact]
    public void Annual_comparison_still_purchases_Support_monthly()
    {
        var state = ProxyJson.Decode<BillingState>(System.Text.Encoding.UTF8.GetBytes(FreeState))!;
        var selected = state.PurchaseSelection(new BillingSelection(BillingProduct.Support, BillingInterval.Yearly, BillingPaymentMode.OneTime));

        Assert.Equal(new BillingSelection(BillingProduct.Support, BillingInterval.Monthly, BillingPaymentMode.Recurring), selected);
    }

    [Fact]
    public async Task Changing_a_pending_plan_first_abandons_its_unpaid_checkout_on_the_server()
    {
        var (proxy, service) = Make(_ => FakeProxyHandler.Json(FreeState));

        Assert.True(await service.AbandonCheckoutAsync());
        var request = Assert.Single(proxy.Handler.Requests);
        Assert.Equal("/api/v1/billing/abandon", request.Path);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Null(service.State?.PendingOrderReference);
    }

    [Fact]
    public async Task Support_checkout_sends_its_product_and_never_a_client_price()
    {
        var (proxy, service) = Make(_ => FakeProxyHandler.Json("""{"paymentUrl":"https://api.test/billing/checkout/support"}"""));

        Assert.NotNull(await service.CheckoutAsync(new BillingSelection(BillingProduct.Support, BillingInterval.Monthly, BillingPaymentMode.Recurring)));
        var body = Body(Assert.Single(proxy.Handler.Requests));
        Assert.Equal("support", (string?)body["product"]);
        Assert.Equal("EN", (string?)body["language"]);
        Assert.Equal("monthly", (string?)body["billingInterval"]);
        Assert.False(body.ContainsKey("amount"));
    }

    [Fact]
    public async Task One_time_annual_checkout_explicitly_opts_out_of_renewal_in_Ukrainian()
    {
        var (proxy, service) = Make(_ => FakeProxyHandler.Json("""{"paymentUrl":"https://api.test/billing/checkout/once"}"""), "UA");

        Assert.NotNull(await service.CheckoutAsync(Pro(BillingInterval.Yearly, BillingPaymentMode.OneTime)));
        var body = Body(Assert.Single(proxy.Handler.Requests));
        Assert.Equal("yearly", (string?)body["billingInterval"]);
        Assert.Equal("one_time", (string?)body["paymentMode"]);
        Assert.Equal("UA", (string?)body["language"]);
    }

    [Theory]
    [InlineData("https://untrusted.example/billing/checkout/x")]
    [InlineData("https://api.test/payment")]
    [InlineData("https://user@api.test/billing/checkout/x")]
    [InlineData("http://api.test/billing/checkout/x")]
    [InlineData("https://api.test:8443/billing/checkout/x")]
    public async Task Checkout_rejects_an_unexpected_payment_url(string paymentUrl)
    {
        var (_, service) = Make(_ => FakeProxyHandler.Json($$"""{"paymentUrl":"{{paymentUrl}}"}"""));

        Assert.Null(await service.CheckoutAsync(Pro(BillingInterval.Yearly)));
        Assert.Equal(BillingFailure.InvalidPaymentUrl, service.Failure);
        Assert.False(service.IsLoading);
    }

    [Fact]
    public void Http_payment_urls_are_accepted_only_on_localhost()
    {
        var url = BillingService.ValidatedPaymentUrl("http://localhost:3000/billing/checkout/x", new Uri("http://localhost:3000"));
        Assert.Equal("/billing/checkout/x", url.AbsolutePath);
    }

    [Fact]
    public void Annual_catalog_with_ten_months_for_twelve_has_two_months_free()
    {
        const string Json = """
            {"plan":"free","status":"expired","cancelAtPeriodEnd":false,"checkoutAvailable":false,"plans":[{"billingInterval":"monthly","amount":150,"currency":"UAH","productName":"Pro"},{"billingInterval":"yearly","amount":1500,"currency":"UAH","productName":"Pro yearly"}]}
            """;
        Assert.True(ProxyJson.Decode<BillingState>(System.Text.Encoding.UTF8.GetBytes(Json))!.HasTwoMonthsFree);
        Assert.False(ProxyJson.Decode<BillingState>(System.Text.Encoding.UTF8.GetBytes(Json.Replace("1500", "1700", StringComparison.Ordinal)))!.HasTwoMonthsFree);
    }

    [Fact]
    public async Task Server_checkout_availability_controls_the_offer()
    {
        var (_, service) = Make(_ => FakeProxyHandler.Json("""{"plan":"free","status":"expired","cancelAtPeriodEnd":false,"checkoutAvailable":false,"plans":[]}"""));

        await service.RefreshAsync();

        Assert.NotNull(service.State);
        Assert.False(service.CheckoutAvailable);
    }

    [Fact]
    public async Task Changing_account_resets_loading_without_accepting_the_old_account_response()
    {
        var release = new TaskCompletionSource<HttpResponseMessage>();
        var proxy = new FakeProxy(new FakeProxyHandler((_, _) => release.Task), FakeProxy.SignedIn());
        var service = new BillingService(proxy.Auth, proxy.Transport, () => "EN", proxy.Clock);

        var refresh = service.RefreshAsync();
        service.Reset();
        Assert.False(service.IsLoading);
        release.SetResult(FakeProxyHandler.Json("""{"plan":"pro","status":"active","cancelAtPeriodEnd":false,"plans":[]}"""));
        await refresh;

        Assert.Null(service.State);
    }

    [Fact]
    public async Task Resuming_an_expired_subscription_accepts_a_fresh_payment_response()
    {
        var (proxy, service) = Make(_ => FakeProxyHandler.Json("""{"paymentUrl":"https://api.test/billing/checkout/renew"}"""));

        var url = await service.SetRenewalAsync(true);

        Assert.Equal("https://api.test/billing/checkout/renew", url?.ToString());
        Assert.Null(service.Failure);
        var request = Assert.Single(proxy.Handler.Requests);
        Assert.Equal("/api/v1/billing/resume", request.Path);
        Assert.Equal("EN", (string?)Body(request)["language"]);
    }

    [Fact]
    public async Task Cancel_renewal_stores_the_new_state()
    {
        var (proxy, service) = Make(_ => FakeProxyHandler.Json("""{"plan":"pro","status":"active","cancelAtPeriodEnd":true,"plans":[]}"""));

        Assert.Null(await service.SetRenewalAsync(false));

        Assert.Equal("/api/v1/billing/cancel", Assert.Single(proxy.Handler.Requests).Path);
        Assert.True(service.State?.CancelAtPeriodEnd);
    }

    [Fact]
    public async Task Unavailable_checkout_disables_another_payment_attempt_until_a_reset()
    {
        var (_, service) = Make(_ => FakeProxyHandler.Json("""{"error":"Billing is not enabled"}""", 503));

        Assert.Null(await service.CheckoutAsync(Pro(BillingInterval.Yearly)));
        Assert.False(service.CheckoutAvailable);
        Assert.Equal(BillingFailure.Unavailable, service.Failure);

        service.Reset();
        Assert.True(service.CheckoutAvailable);
    }

    [Fact]
    public async Task Network_failure_is_reported_without_server_text()
    {
        var (_, service) = Make(_ => throw new HttpRequestException("offline"));

        await service.RefreshAsync();

        Assert.Equal(BillingFailure.Network, service.Failure);
        Assert.Null(service.State);
    }

    [Fact]
    public void Subscription_policies_open_the_public_terms_page()
    {
        Assert.Equal("https://rmarinsky.com.ua/en/legal/#diduny-offer", BillingService.PublicPolicyUrl(false).ToString());
        Assert.Equal("https://rmarinsky.com.ua/legal/#diduny-offer", BillingService.PublicPolicyUrl(true).ToString());
    }

    [Fact]
    public async Task Revisiting_within_a_minute_reuses_the_plan_and_sync_posts()
    {
        var (proxy, service) = Make(_ => FakeProxyHandler.Json(FreeState));

        await service.RefreshIfStaleAsync();
        proxy.Clock.Now += TimeSpan.FromSeconds(59);
        await service.RefreshIfStaleAsync();
        Assert.Equal(["/api/v1/billing/me"], proxy.Handler.Paths);

        proxy.Clock.Now += TimeSpan.FromSeconds(2);
        await service.RefreshIfStaleAsync();
        Assert.Equal(2, proxy.Handler.Requests.Count);

        await service.RefreshAsync(sync: true);
        Assert.Equal("/api/v1/billing/sync", proxy.Handler.Paths[^1]);
        Assert.Equal(HttpMethod.Post, proxy.Handler.Requests.Last().Method);
    }

    [Fact]
    public void Display_date_reads_iso_dates()
    {
        Assert.Equal("5 Mar 2027", BillingState.DisplayDate("2027-03-05T12:00:00.000Z", CultureInfo.GetCultureInfo("en-US")));
        Assert.Null(BillingState.DisplayDate(null, CultureInfo.InvariantCulture));
    }
}
