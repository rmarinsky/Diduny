using Diduny.Win.Core.Net;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Net;

// Contract tests for GET /usage/me and GET /config (spec 07 sections 5 and 9.1).
// Skipped from BillingServiceTests (DidunyTests/BillingServiceTests.swift): usageInFlightAndStaleness and
// usageAccountSwitch (the per-account cache and the joined refresh are not ported yet), and the billing tests.
public sealed class UsageServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Usage_fixture_decodes()
    {
        var usage = ProxyJson.Decode<UsageResponse>(SharedFiles.ApiFixtureBytes("usage.me.response.json"));

        Assert.NotNull(usage);
        Assert.False(usage.IsWhitelisted);
        Assert.False(usage.IsUnlimited);
        Assert.Equal(0.5, usage.UsedHours);
        Assert.Equal(2.0, usage.LimitHours);
        Assert.Equal(1.5, usage.RemainingHours);
        Assert.Equal(1_800_000, usage.UsedMs);
        Assert.Equal(7_200_000, usage.LimitMs);
        Assert.Equal(5_400_000, usage.RemainingMs);
        Assert.False(usage.HasUnlimitedAccess);
    }

    [Fact]
    public void Unlimited_is_the_flag_or_the_whitelist_and_nullable_fields_may_be_null()
    {
        var whitelisted = ProxyJson.Decode<UsageResponse>("""
            {"isWhitelisted":true,"isUnlimited":null,"usedHours":1,"limitHours":null,"remainingHours":null,"usedMs":1,"limitMs":null,"remainingMs":null}
            """u8.ToArray());
        Assert.True(whitelisted?.HasUnlimitedAccess);
        Assert.True(UsageService.CanUseCloudTranscription(true, whitelisted));

        var unlimited = ProxyJson.Decode<UsageResponse>("""{"isWhitelisted":false,"isUnlimited":true,"usedHours":1,"usedMs":1}"""u8.ToArray());
        Assert.True(unlimited?.HasUnlimitedAccess);
    }

    [Fact]
    public void Cloud_is_usable_only_with_a_session_and_time_left()
    {
        var used = new UsageResponse { IsWhitelisted = false, UsedHours = 2, UsedMs = 7_200_000, RemainingMs = 0 };
        var left = used with { RemainingMs = 1 };

        Assert.False(UsageService.CanUseCloudTranscription(true, used));
        Assert.True(UsageService.CanUseCloudTranscription(true, left));
        Assert.False(UsageService.CanUseCloudTranscription(false, left));
        Assert.False(UsageService.CanUseCloudTranscription(true, null));
        Assert.True(UsageService.CanOfferCloudTranscription(true, null));
        Assert.False(UsageService.CanOfferCloudTranscription(true, used));
        Assert.Equal(2, UsageService.FreeCloudLimitHours);
    }

    [Fact]
    public async Task Fetch_reads_usage_me_with_the_bearer_token_and_returns_null_on_failure()
    {
        var proxy = new FakeProxy(_ => FakeProxyHandler.Json(File.ReadAllText(SharedFiles.Path("api", "usage.me.response.json"))), FakeProxy.SignedIn());
        var service = new UsageService(proxy.Auth, proxy.Transport);

        var usage = await service.FetchAsync(Ct);

        Assert.Equal(1_800_000, usage?.UsedMs);
        var request = Assert.Single(proxy.Handler.Requests);
        Assert.Equal("/api/v1/usage/me", request.Path);
        Assert.Equal("Bearer access", request.Authorization);

        proxy.Handler.Handler = (_, _) => Task.FromResult(FakeProxyHandler.Status(500));
        Assert.Null(await service.FetchAsync(Ct));
    }

    [Fact]
    public void Config_fixture_decodes()
    {
        var config = ProxyJson.Decode<RemoteConfig>(SharedFiles.ApiFixtureBytes("config.response.json"));

        Assert.Equal(1, config?.Version);
        Assert.NotNull(config?.Messages);
        Assert.Null(config.Messages.MaintenanceMessage);
    }
}
