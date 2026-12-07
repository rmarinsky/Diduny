namespace Diduny.Win.Core.Typing.Papuga;

// Port of: TypingSettings (Packages/PapugaKit/Sources/PapugaKit/Core/TypingSettings.swift)
/// <summary>
/// The Papuga settings the typing engine reads, as one value. Each property is named after its Papuga key and defaults
/// to Papuga's default. The host owns the storage (<c>SettingsStore.TypingSettings</c>); the engine reads a fresh value
/// on every key. Equal by value, lists element by element (Swift <c>Equatable</c>).
/// </summary>
public sealed record TypingSettings
{
    /// <summary>Swift <c>LanguageScorerAlgorithm.appleNL.rawValue</c>; Windows has one scorer (spec 13 section 0.2).</summary>
    public const string AppleNlAlgorithm = "appleNL";

    public string AutoFixAlgorithm { get; init; } = AppleNlAlgorithm;

    /// <summary>Must stay in sync with <see cref="AutoFixSensitivityPreset.Balanced"/>.</summary>
    public double AutoFixThreshold { get; init; } = 0.35;

    public double AutoFixCandidateSeparation { get; init; } = 0.15;

    public int AutoFixMinWordLength { get; init; } = 2;

    /// <summary>Windows: process image names (spec 13 section 9).</summary>
    public IReadOnlyList<string> AutoFixBlocklist { get; init; } = [];

    public IReadOnlyList<string> AutoFixAllowlist { get; init; } = [];

    public bool AutoFixToastEnabled { get; init; } = true;

    public bool AutoFixConservativeEditingGuard { get; init; } = true;

    public bool AutoFixSpellingTypoGuardEnabled { get; init; } = true;

    public int AutoFixSpellingTypoGuardMinWordLength { get; init; } = 4;

    public int AutoFixSpellingTypoGuardMaxEditDistance { get; init; } = 1;

    public bool AutoFixProposalEnabled { get; init; } = true;

    /// <summary>Must stay in sync with <see cref="AutoFixSensitivityPreset.Balanced"/>.</summary>
    public double AutoFixProposalWindow { get; init; } = 0.22;

    public IReadOnlyDictionary<string, string> AutoFixAppPolicyOverrides { get; init; } = new Dictionary<string, string>();

    /// <summary>Swift raw value of <see cref="AutoFixLayoutSwitchPolicy"/>.</summary>
    public string AutoFixLayoutSwitchPolicy { get; init; } = SwiftRawValue.Of(Papuga.AutoFixLayoutSwitchPolicy.AlwaysSwitchToReplacementLayout);

    public IReadOnlyList<CustomAutoReplaceRule> CustomAutoReplaceRules { get; init; } = [];

    /// <summary>Net WPM from the typing-speed test. 0 = not measured.</summary>
    public double MeasuredTypingWpm { get; init; }

    /// <summary>Smoothed inter-keystroke gap from <c>TypingCadenceTracker</c>. 0 = never measured.</summary>
    public double TypingCadenceAverageGap { get; init; }

    public IReadOnlyList<string> LayoutOrder { get; init; } = [];

    public IReadOnlyList<string> DisabledLayouts { get; init; } = [];

    public bool ReplacementHistoryEnabled { get; init; } = true;

    /// <summary>Swift raw value of <see cref="ReplacementHistoryRetention"/>.</summary>
    public string ReplacementHistoryRetention { get; init; } = Papuga.ReplacementHistoryRetention.OneMonth.RawValue();

    public static TypingSettings Careful { get; } = new TypingSettings().Applying(AutoFixSensitivityPreset.Careful);

    public static TypingSettings Balanced { get; } = new TypingSettings().Applying(AutoFixSensitivityPreset.Balanced);

    public static TypingSettings MoreHints { get; } = new TypingSettings().Applying(AutoFixSensitivityPreset.MoreHints);

    /// <summary>The parsed <see cref="AutoFixLayoutSwitchPolicy"/>; unknown values read as the default.</summary>
    public AutoFixLayoutSwitchPolicy LayoutSwitchPolicy =>
        SwiftRawValue.Parse<AutoFixLayoutSwitchPolicy>(AutoFixLayoutSwitchPolicy) ?? Papuga.AutoFixLayoutSwitchPolicy.AlwaysSwitchToReplacementLayout;

    /// <summary>The values Papuga's Settings picker writes for a preset; every other value is kept.</summary>
    public TypingSettings Applying(AutoFixSensitivityPreset preset) => this with
    {
        AutoFixMinWordLength = preset.MinWordLength(),
        AutoFixThreshold = preset.Threshold(),
        AutoFixProposalWindow = preset.ProposalWindow(),
        AutoFixSpellingTypoGuardMinWordLength = preset.TypoGuardMinWordLength(),
        AutoFixSpellingTypoGuardMaxEditDistance = preset.TypoGuardMaxEditDistance(),
    };

    public bool Equals(TypingSettings? other) =>
        other is not null
        && AutoFixAlgorithm == other.AutoFixAlgorithm
        && AutoFixThreshold.Equals(other.AutoFixThreshold)
        && AutoFixCandidateSeparation.Equals(other.AutoFixCandidateSeparation)
        && AutoFixMinWordLength == other.AutoFixMinWordLength
        && AutoFixBlocklist.SequenceEqual(other.AutoFixBlocklist)
        && AutoFixAllowlist.SequenceEqual(other.AutoFixAllowlist)
        && AutoFixToastEnabled == other.AutoFixToastEnabled
        && AutoFixConservativeEditingGuard == other.AutoFixConservativeEditingGuard
        && AutoFixSpellingTypoGuardEnabled == other.AutoFixSpellingTypoGuardEnabled
        && AutoFixSpellingTypoGuardMinWordLength == other.AutoFixSpellingTypoGuardMinWordLength
        && AutoFixSpellingTypoGuardMaxEditDistance == other.AutoFixSpellingTypoGuardMaxEditDistance
        && AutoFixProposalEnabled == other.AutoFixProposalEnabled
        && AutoFixProposalWindow.Equals(other.AutoFixProposalWindow)
        && AutoFixAppPolicyOverrides.Count == other.AutoFixAppPolicyOverrides.Count
        && AutoFixAppPolicyOverrides.All(p => other.AutoFixAppPolicyOverrides.TryGetValue(p.Key, out var v) && v == p.Value)
        && AutoFixLayoutSwitchPolicy == other.AutoFixLayoutSwitchPolicy
        && CustomAutoReplaceRules.SequenceEqual(other.CustomAutoReplaceRules)
        && MeasuredTypingWpm.Equals(other.MeasuredTypingWpm)
        && TypingCadenceAverageGap.Equals(other.TypingCadenceAverageGap)
        && LayoutOrder.SequenceEqual(other.LayoutOrder)
        && DisabledLayouts.SequenceEqual(other.DisabledLayouts)
        && ReplacementHistoryEnabled == other.ReplacementHistoryEnabled
        && ReplacementHistoryRetention == other.ReplacementHistoryRetention;

    public override int GetHashCode() => HashCode.Combine(AutoFixThreshold, AutoFixMinWordLength, AutoFixProposalWindow, AutoFixBlocklist.Count, AutoFixAllowlist.Count);
}

// Port of: AutoFixSensitivityPreset (Packages/PapugaKit/Sources/PapugaKit/Core/TypingSettings.swift). Mistyping
// "How often to fix" (spec 13 section 5.2). MoreHints has the highest threshold and the widest window on purpose.
public enum AutoFixSensitivityPreset
{
    Careful,
    Balanced,
    MoreHints,
}

public static class AutoFixSensitivityPresets
{
    public static string RawValue(this AutoFixSensitivityPreset preset) => SwiftRawValue.Of(preset);

    public static AutoFixSensitivityPreset? FromRawValue(string? raw) => SwiftRawValue.Parse<AutoFixSensitivityPreset>(raw);

    public static int MinWordLength(this AutoFixSensitivityPreset preset) => preset switch
    {
        AutoFixSensitivityPreset.Careful => 4,
        _ => 2,
    };

    public static double Threshold(this AutoFixSensitivityPreset preset) => preset switch
    {
        AutoFixSensitivityPreset.Careful => 0.45,
        AutoFixSensitivityPreset.Balanced => 0.35,
        _ => 0.50,
    };

    public static double ProposalWindow(this AutoFixSensitivityPreset preset) => preset switch
    {
        AutoFixSensitivityPreset.Careful => 0.14,
        AutoFixSensitivityPreset.Balanced => 0.22,
        _ => 0.35,
    };

    public static int TypoGuardMinWordLength(this AutoFixSensitivityPreset preset) =>
        preset == AutoFixSensitivityPreset.Careful ? 3 : 4;

    public static int TypoGuardMaxEditDistance(this AutoFixSensitivityPreset preset) => 1;

    public static AutoFixSensitivityPreset Nearest(int minWordLength, double threshold, double proposalWindow) =>
        Enum.GetValues<AutoFixSensitivityPreset>()
            .OrderBy(p => Distance(p, minWordLength, threshold, proposalWindow))
            .First();

    private static double Distance(AutoFixSensitivityPreset preset, int minWordLength, double threshold, double proposalWindow) =>
        (Math.Abs((double)(preset.MinWordLength() - minWordLength)) * 0.2)
        + Math.Abs(preset.Threshold() - threshold)
        + Math.Abs(preset.ProposalWindow() - proposalWindow);
}

// Port of: Constants (Packages/PapugaKit/Sources/PapugaKit/Engine/Constants.swift), the time-saved part.
public static class PapugaConstants
{
    /// <summary>Fixed cost of a manual fix independent of length.</summary>
    public const double ManualFixOverheadSeconds = 2.0;

    /// <summary>Fallback typing speed when the user has not run the typing-speed test.</summary>
    public const double DefaultTypingWordsPerMinute = 40;

    public const double MinTypingWordsPerMinute = 10;

    public const double MaxTypingWordsPerMinute = 160;

    public static double SanitizedTypingWordsPerMinute(double value) =>
        !double.IsFinite(value)
            ? DefaultTypingWordsPerMinute
            : Math.Round(Math.Clamp(value, MinTypingWordsPerMinute, MaxTypingWordsPerMinute), MidpointRounding.AwayFromZero);

    public static double EffectiveTypingWordsPerMinute(double measuredTypingWpm = 0) =>
        measuredTypingWpm > 0 ? SanitizedTypingWordsPerMinute(measuredTypingWpm) : DefaultTypingWordsPerMinute;

    private static double SecondsPerWord(double measuredTypingWpm) =>
        60.0 / Math.Max(EffectiveTypingWordsPerMinute(measuredTypingWpm), 1);

    /// <summary>Estimated seconds saved by one replacement of <paramref name="words"/> words.</summary>
    public static int SecondsSaved(int words, double measuredTypingWpm = 0) =>
        (int)Math.Round(ManualFixOverheadSeconds + (Math.Max(1, words) * SecondsPerWord(measuredTypingWpm)), MidpointRounding.AwayFromZero);

    /// <summary>Aggregate estimate across many replacements.</summary>
    public static int EstimatedSecondsSaved(int replacementCount, int totalWords, double measuredTypingWpm = 0)
    {
        if (replacementCount <= 0)
        {
            return 0;
        }

        var estimated = (replacementCount * ManualFixOverheadSeconds) + (totalWords * SecondsPerWord(measuredTypingWpm));
        return (int)Math.Round(estimated, MidpointRounding.AwayFromZero);
    }
}
