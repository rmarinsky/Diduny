using System.Text.Json;

namespace Diduny.Win.Core.Engines.ElevenLabs;

// Port of: ElevenLabsError (Diduny/Core/Providers/ElevenLabs/ElevenLabsErrors.swift)
public enum ElevenLabsErrorKind
{
    InvalidKey,
    MissingPermission,

    /// <summary>The subscription call answered <c>missing_permissions</c>: valid key without User (read).</summary>
    UserReadNotGranted,
    PlanOrModelNotAvailable,
    TermsNotAccepted,
    QuotaExceeded,
    RateLimited,
    Network,

    /// <summary>Free-tier abuse flag: the provider message is shown verbatim (no user data).</summary>
    UnusualActivity,
    InvalidResponse,

    /// <summary>Realtime server error message type; no user data.</summary>
    SessionEnded,
    Unknown,
}

/// <summary>ElevenLabs failures. Carries no key and no transcript text.</summary>
public sealed class ElevenLabsException(ElevenLabsErrorKind kind, string? detail = null, int status = 0) : Exception(kind.ToString())
{
    public ElevenLabsErrorKind Kind { get; } = kind;

    /// <summary>UnusualActivity: the provider message; SessionEnded: the code; Unknown: the request id.</summary>
    public string? Detail { get; } = detail;

    public int Status { get; } = status;

    /// <summary>Maps an HTTP error response: the modern <c>detail{type,code,status,message,request_id}</c>, the legacy
    /// <c>detail{status,message}</c> and the 422 <c>detail[{…}]</c> shapes.</summary>
    public static ElevenLabsException FromHttp(int status, ReadOnlySpan<byte> body)
    {
        var (code, message, requestId) = ParseDetail(body);
        if (message.Contains("unusual activity", StringComparison.OrdinalIgnoreCase))
        {
            return new(ElevenLabsErrorKind.UnusualActivity, message, status);
        }

        if (code.Contains("terms", StringComparison.Ordinal) || message.Contains("terms", StringComparison.OrdinalIgnoreCase))
        {
            return new(ElevenLabsErrorKind.TermsNotAccepted, null, status);
        }

        if (code is "quota_exceeded" or "insufficient_credits")
        {
            return new(ElevenLabsErrorKind.QuotaExceeded, null, status);
        }

        // A restricted key answers 401 missing_permissions: the key is valid, a permission is off.
        if (code == "missing_permissions")
        {
            return new(ElevenLabsErrorKind.MissingPermission, null, status);
        }

        return status switch
        {
            401 => new(ElevenLabsErrorKind.InvalidKey, null, status),
            402 => new(ElevenLabsErrorKind.QuotaExceeded, null, status),
            403 => new(code is "feature_not_available" or "subscription_required" or "model_access_denied"
                ? ElevenLabsErrorKind.PlanOrModelNotAvailable
                : ElevenLabsErrorKind.MissingPermission, null, status),
            429 => new(ElevenLabsErrorKind.RateLimited, null, status),
            _ => new(ElevenLabsErrorKind.Unknown, requestId, status),
        };
    }

    /// <summary>True only for the explicit <c>missing_permissions</c> code; a bare 403 is not it.</summary>
    public static bool IsMissingPermissionsCode(ReadOnlySpan<byte> body) => ParseDetail(body).Code == "missing_permissions";

    /// <summary>The engine failure of the shared contract (spec 10 §17.3).</summary>
    public EngineFailure Failure => Kind switch
    {
        ElevenLabsErrorKind.InvalidKey or ElevenLabsErrorKind.MissingPermission => EngineFailure.NeedsKey,
        ElevenLabsErrorKind.QuotaExceeded => EngineFailure.NoQuota,
        ElevenLabsErrorKind.Network => EngineFailure.NoInternet,
        _ => EngineFailure.Other,
    };

    private static (string Code, string Message, string? RequestId) ParseDetail(ReadOnlySpan<byte> body)
    {
        try
        {
            var reader = new Utf8JsonReader(body);
            using var doc = JsonDocument.ParseValue(ref reader);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("detail", out var detail)
                || detail.ValueKind != JsonValueKind.Object)
            {
                return (string.Empty, string.Empty, null);
            }

            static string? Str(JsonElement e, string name) =>
                e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

            return (Str(detail, "code") ?? Str(detail, "status") ?? string.Empty, Str(detail, "message") ?? string.Empty, Str(detail, "request_id"));
        }
        catch (JsonException)
        {
            return (string.Empty, string.Empty, null);
        }
    }
}
