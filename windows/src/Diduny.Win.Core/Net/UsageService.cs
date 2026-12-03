using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Session;

namespace Diduny.Win.Core.Net;

// Port of: UsageResponse (Diduny/Core/Services/UsageService.swift). Spec 07 section 9.1.
public sealed record UsageResponse
{
    public required bool IsWhitelisted { get; init; }

    public bool? IsUnlimited { get; init; }

    public required double UsedHours { get; init; }

    public double? LimitHours { get; init; }

    public double? RemainingHours { get; init; }

    public required long UsedMs { get; init; }

    public long? LimitMs { get; init; }

    public long? RemainingMs { get; init; }

    public bool HasUnlimitedAccess => IsUnlimited == true || IsWhitelisted;
}

// Port of: UsageLimitErrorResponse (Diduny/Core/Services/UsageService.swift). The 402 body of POST /transcriptions.
public sealed record UsageLimitErrorResponse
{
    public required string Error { get; init; }

    public required double UsedHours { get; init; }

    public required double LimitHours { get; init; }
}

// Port of: UsageService (Diduny/Core/Services/UsageService.swift): the GET /usage/me fetch and the static rules.
// TODO: the per-account cache, refreshIfStale and the joined in-flight refresh arrive with the Account page (P4).
public sealed class UsageService(AuthService auth, ProxyTransport transport)
{
    public const double FreeCloudLimitHours = 2;

    /// <summary>Screens refetch usage at most this often; explicit refreshes ignore it.</summary>
    public static readonly TimeSpan Freshness = TimeSpan.FromSeconds(60);

    public static bool CanUseCloudTranscription(bool hasStoredSession, UsageResponse? usage) =>
        hasStoredSession && usage is not null && (usage.HasUnlimitedAccess || (usage.RemainingMs ?? 0) > 0);

    public static bool CanOfferCloudTranscription(bool hasStoredSession, UsageResponse? usage) =>
        hasStoredSession && (usage is null || CanUseCloudTranscription(true, usage));

    /// <summary>GET /api/v1/usage/me; null on any failure.</summary>
    public async Task<UsageResponse?> FetchAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await auth.PerformWithAuthAsync(
                () => new HttpRequestMessage(HttpMethod.Get, transport.Url("/api/v1/usage/me")),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccess)
            {
                Log.Network.Warning($"[Usage] Failed to fetch usage: HTTP {Log.Public(response.StatusCode)}");
                return null;
            }

            return ProxyJson.Decode<UsageResponse>(response.Body);
        }
        catch (Exception ex) when (ex is AuthException or HttpRequestException or TimeoutException or AppUpgradeRequiredException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            Log.Network.Warning($"[Usage] Failed to fetch usage: {Log.Error(ex)}");
            return null;
        }
    }
}

// Port of: RemoteConfig (Diduny/Core/Models/RemoteConfig.swift). GET /api/v1/config (spec 07 section 5).
// TODO: the fetch and the one-hour cache of RemoteConfigService arrive with the maintenance banner.
public sealed record RemoteConfig
{
    public int? Version { get; init; }

    public RemoteConfigMessages? Messages { get; init; }
}

public sealed record RemoteConfigMessages
{
    public string? MaintenanceMessage { get; init; }
}
