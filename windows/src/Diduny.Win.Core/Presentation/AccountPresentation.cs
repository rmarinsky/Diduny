using System.Net.Sockets;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Session;

namespace Diduny.Win.Core.Presentation;

/// <summary>Result of an email sign-in call (spec 07 sections 3 and 4.1).</summary>
public enum AccountCallResult
{
    Ok,

    /// <summary>The address is not valid (checked before the call too).</summary>
    InvalidEmail,

    /// <summary>verify-otp answered 401: wrong or expired code.</summary>
    WrongCode,

    /// <summary>429: too many attempts.</summary>
    TooManyAttempts,

    /// <summary>Any other failure: network, 5xx, other 4xx.</summary>
    Failed,
}

/// <summary>GET /api/v1/usage/me (spec 07 section 9.1). Unlimited = isUnlimited or isWhitelisted.</summary>
public sealed record CloudUsage(double UsedHours, double? LimitHours, bool Unlimited)
{
    /// <summary>Spec 07 section 9.1: the free limit fallback.</summary>
    public const double FreeLimitHours = 2;

    public double EffectiveLimitHours => LimitHours ?? FreeLimitHours;

    public static CloudUsage From(UsageResponse response) =>
        new(response.UsedHours, response.LimitHours, response.HasUnlimitedAccess);
}

/// <summary>Maps the <see cref="AuthService"/> sign-in failures to what the Account page shows (spec 07 sections 3, 4.1).</summary>
public static class AccountCallMapping
{
    /// <summary>The result for a failed send-otp (<paramref name="verifying"/> false) or verify-otp (true) call.</summary>
    public static AccountCallResult FromException(Exception error, bool verifying) => error switch
    {
        AuthException { Error: AuthError.InvalidEmail } => AccountCallResult.InvalidEmail,
        AuthException { Error: AuthError.InvalidOtp } => AccountCallResult.WrongCode,
        AuthException { Error: AuthError.NotAuthenticated } when verifying => AccountCallResult.WrongCode,
        AuthException { Error: AuthError.ServerError, StatusCode: 429 } => AccountCallResult.TooManyAttempts,
        _ => AccountCallResult.Failed,
    };

    /// <summary>The failures a sign-in call is expected to throw (the rest are bugs and propagate).</summary>
    public static bool IsExpected(Exception error) =>
        error is AuthException or HttpRequestException or SocketException or IOException or TimeoutException
            or AppUpgradeRequiredException or OperationCanceledException or System.Text.Json.JsonException;
}
