namespace Diduny.Win.Core.Realtime;

// Port of: RealtimeTranscriptionError (Diduny/Core/Models/Errors.swift) and AppUpgradeRequiredError
// (Diduny/Core/Utilities/HTTPLogger.swift) for the realtime path.
public enum RealtimeErrorKind
{
    ConnectionFailed,

    /// <summary>HTTP 402. <see cref="RealtimeTranscriptionException.UsedHours"/> and <c>LimitHours</c> are set.
    /// The app refreshes <c>GET /usage/me</c> (spec 07 section 3).</summary>
    UsageLimitExceeded,

    /// <summary>HTTP 426: show "Update Diduny to continue" and start one update check per launch.</summary>
    UpgradeRequired,

    /// <summary>A second 401 after one token refresh: sign in again.</summary>
    SessionExpired,
}

/// <summary>A realtime failure. <see cref="Exception.Message"/> can hold server text: never log it.</summary>
public sealed class RealtimeTranscriptionException : Exception
{
    /// <summary>Free cloud limit when usage numbers are missing (Mac <c>UsageService.freeCloudLimitHours</c>).</summary>
    public const double FreeCloudLimitHours = 2.0;

    public RealtimeTranscriptionException()
        : this(RealtimeErrorKind.ConnectionFailed, "Realtime connection failed")
    {
    }

    public RealtimeTranscriptionException(string message)
        : this(RealtimeErrorKind.ConnectionFailed, message)
    {
    }

    public RealtimeTranscriptionException(string message, Exception innerException)
        : this(RealtimeErrorKind.ConnectionFailed, message, innerException)
    {
    }

    public RealtimeTranscriptionException(RealtimeErrorKind kind, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
    }

    public RealtimeErrorKind Kind { get; }

    public double UsedHours { get; init; }

    public double LimitHours { get; init; } = FreeCloudLimitHours;

    /// <summary>No reconnect helps: the server keeps refusing.</summary>
    public bool IsTerminal => Kind is not RealtimeErrorKind.ConnectionFailed;

    public static RealtimeTranscriptionException ConnectionFailed(string reason, Exception? inner = null) =>
        new(RealtimeErrorKind.ConnectionFailed, reason, inner);

    public static RealtimeTranscriptionException UsageLimit(RealtimeUsage? usage) =>
        new(RealtimeErrorKind.UsageLimitExceeded, "Cloud usage limit reached")
        {
            UsedHours = usage?.UsedHours ?? 0,
            LimitHours = usage?.LimitHours ?? FreeCloudLimitHours,
        };

    internal RealtimeFailureReason FailureReason => Kind switch
    {
        RealtimeErrorKind.UsageLimitExceeded => RealtimeFailureReason.UsageLimit,
        RealtimeErrorKind.UpgradeRequired => RealtimeFailureReason.UpgradeRequired,
        RealtimeErrorKind.SessionExpired => RealtimeFailureReason.SessionExpired,
        _ => RealtimeFailureReason.ProxyError,
    };
}

/// <summary>The cached <c>GET /usage/me</c> numbers the client reads before it connects (spec 07 section 9.1).</summary>
public sealed record RealtimeUsage(double UsedHours, double? LimitHours, long? RemainingMs, bool HasUnlimitedAccess);
