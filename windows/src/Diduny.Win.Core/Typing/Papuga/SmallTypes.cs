namespace Diduny.Win.Core.Typing.Papuga;

// Port of: AutoFixSkipReason (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixSkipReason.swift)
public enum AutoFixSkipReason
{
    BelowThreshold,
    TooShort,
    ContainsDigits,
    Blocklist,
    Allowlist,
    RecentlyRejected,
    NoTargetLayout,
    MissingMaps,
    IdenticalCandidate,
    AmbiguousTarget,
    OriginalIsRealWord,
    LikelySpellingTypo,
    EditingContext,
    TargetChanged,
    TargetUnverifiable,
    ReplacementNotCommitted,
    UnsafeEditor,
    MultipleCursorRisk,
    MixedLanguageIntentional,
}

public static class AutoFixSkipReasons
{
    /// <summary>The Swift raw value ("below_threshold", ...), as stored in the decision history.</summary>
    public static string RawValue(this AutoFixSkipReason reason) => reason switch
    {
        AutoFixSkipReason.BelowThreshold => "below_threshold",
        AutoFixSkipReason.TooShort => "too_short",
        AutoFixSkipReason.ContainsDigits => "contains_digits",
        AutoFixSkipReason.Blocklist => "blocklist",
        AutoFixSkipReason.Allowlist => "allowlist",
        AutoFixSkipReason.RecentlyRejected => "recently_rejected",
        AutoFixSkipReason.NoTargetLayout => "no_target_layout",
        AutoFixSkipReason.MissingMaps => "missing_maps",
        AutoFixSkipReason.IdenticalCandidate => "identical_candidate",
        AutoFixSkipReason.AmbiguousTarget => "ambiguous_target",
        AutoFixSkipReason.OriginalIsRealWord => "original_is_real_word",
        AutoFixSkipReason.LikelySpellingTypo => "likely_spelling_typo",
        AutoFixSkipReason.EditingContext => "editing_context",
        AutoFixSkipReason.TargetChanged => "target_changed",
        AutoFixSkipReason.TargetUnverifiable => "target_unverifiable",
        AutoFixSkipReason.ReplacementNotCommitted => "replacement_not_committed",
        AutoFixSkipReason.UnsafeEditor => "unsafe_editor",
        AutoFixSkipReason.MultipleCursorRisk => "multiple_cursor_risk",
        AutoFixSkipReason.MixedLanguageIntentional => "mixed_language_intentional",
        _ => throw new ArgumentOutOfRangeException(nameof(reason)),
    };

    public static AutoFixSkipReason? FromRawValue(string? raw) =>
        raw is null ? null : Enum.GetValues<AutoFixSkipReason>().Cast<AutoFixSkipReason?>().FirstOrDefault(r => r!.Value.RawValue() == raw);
}

// Port of: SwitchDirection (Packages/PapugaKit/Sources/PapugaKit/Core/SwitchDirection.swift)
public enum SwitchDirection
{
    Forward,
    Backward,
}

// Port of: AutoFixLayoutSwitchPolicy (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixLayoutSwitchPolicy.swift).
// The enum names are the Swift raw values.
public enum AutoFixLayoutSwitchPolicy
{
    AlwaysSwitchToReplacementLayout,
    KeepCurrentLayout,
    Adaptive,
}

// Port of: AutoFixReplacementDirection (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixLayoutSwitchPolicy.swift)
public sealed record AutoFixReplacementDirection(string FromLayoutId, string TargetLayoutId)
{
    public int Count { get; set; }
}

// Port of: ReplacementHistoryRetention (Packages/PapugaKit/Sources/PapugaKit/Core/ReplacementHistoryRetention.swift)
public enum ReplacementHistoryRetention
{
    OneWeek,
    OneMonth,
    ThreeMonths,
    Forever,
}

public static class ReplacementHistoryRetentions
{
    /// <summary>Swift raw value ("oneWeek", ...), as stored in <c>typing.historyRetention</c>.</summary>
    public static string RawValue(this ReplacementHistoryRetention retention) => SwiftRawValue.Of(retention);

    public static ReplacementHistoryRetention? FromRawValue(string? raw) => SwiftRawValue.Parse<ReplacementHistoryRetention>(raw);

    public static TimeSpan? TimeInterval(this ReplacementHistoryRetention retention) => retention switch
    {
        ReplacementHistoryRetention.OneWeek => TimeSpan.FromDays(7),
        ReplacementHistoryRetention.OneMonth => TimeSpan.FromDays(30),
        ReplacementHistoryRetention.ThreeMonths => TimeSpan.FromDays(90),
        _ => null,
    };
}

// Port of: AutoFixProposalOutcome (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixProposal.swift); the cases are the
// shared TypingProposalOutcome (Ports.cs).
public static class AutoFixProposalOutcomes
{
    public static bool ShouldAddToAllowlist(this TypingProposalOutcome outcome) => outcome == TypingProposalOutcome.NeverReplace;

    public static bool ShouldOfferRecovery(this TypingProposalOutcome outcome) =>
        outcome is TypingProposalOutcome.Dismissed or TypingProposalOutcome.TimedOut;
}

// Port of: AutoFixProposalPolicy (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixProposal.swift)
public static class AutoFixProposalPolicy
{
    public static bool ShouldSuggest(double scoreOriginal, double scoreCandidate, double threshold, double window)
    {
        var margin = scoreCandidate - scoreOriginal;
        if (!(margin > 0))
        {
            return false;
        }

        if (!(margin < threshold))
        {
            return false;
        }

        return threshold - margin <= window;
    }
}

// Port of: AutoFixAppPolicy, AutoFixAppPolicyResolver (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixAppPolicy.swift).
// Windows key = process image name (spec 13 section 9); S3's WindowsAppPolicy table feeds the overrides.
public enum AutoFixAppPolicy
{
    AutoMutate,
    SuggestOnly,
    ManualOnly,
    Disabled,
}

public static class AutoFixAppPolicyResolver
{
    public static AutoFixAppPolicy Policy(string? appId, IReadOnlyDictionary<string, string>? overrides = null)
    {
        if (string.IsNullOrEmpty(appId))
        {
            return AutoFixAppPolicy.SuggestOnly;
        }

        if (overrides is not null
            && overrides.TryGetValue(appId, out var raw)
            && SwiftRawValue.Parse<AutoFixAppPolicy>(raw) is { } policy)
        {
            return policy;
        }

        return DefaultPolicy(appId);
    }

    public static AutoFixAppPolicy DefaultPolicy(string appId) => AutoFixAppPolicy.AutoMutate;

    public static bool AllowsAutomaticMutation(this AutoFixAppPolicy policy) => policy == AutoFixAppPolicy.AutoMutate;

    public static bool AllowsProposal(this AutoFixAppPolicy policy) =>
        policy is AutoFixAppPolicy.AutoMutate or AutoFixAppPolicy.SuggestOnly;
}

/// <summary>Swift raw values of enums whose C# names are the Swift case names in PascalCase ("oneMonth" ↔ OneMonth).</summary>
internal static class SwiftRawValue
{
    public static string Of<T>(T value)
        where T : struct, Enum
    {
        var name = value.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    public static T? Parse<T>(string? raw)
        where T : struct, Enum
    {
        if (string.IsNullOrEmpty(raw) || !char.IsLower(raw[0]))
        {
            return null;
        }

        foreach (var value in Enum.GetValues<T>())
        {
            if (Of(value) == raw)
            {
                return value;
            }
        }

        return null;
    }
}
