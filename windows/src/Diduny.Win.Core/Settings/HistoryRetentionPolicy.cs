namespace Diduny.Win.Core.Settings;

/// <summary>
/// Port of: HistoryRetentionPolicy (Diduny/Core/Storage/SettingsStorage.swift). Spec 08 section 3.5: how long
/// recordings stay. <see cref="Never"/> means new recordings are not saved at all.
/// </summary>
public enum HistoryRetentionPolicy
{
    Never,
    Days7,
    Days30,
    Days90,
    Year1,
    Forever,
}

public static class HistoryRetentionPolicyExtensions
{
    /// <summary>The order of the Mac picker (<c>HistoryRetentionPolicy.allCases</c>).</summary>
    public static IReadOnlyList<HistoryRetentionPolicy> All { get; } =
    [
        HistoryRetentionPolicy.Never,
        HistoryRetentionPolicy.Days7,
        HistoryRetentionPolicy.Days30,
        HistoryRetentionPolicy.Days90,
        HistoryRetentionPolicy.Year1,
        HistoryRetentionPolicy.Forever,
    ];

    /// <summary>The settings.json value (Swift raw value).</summary>
    public static string SettingsName(this HistoryRetentionPolicy policy) => policy switch
    {
        HistoryRetentionPolicy.Never => "never",
        HistoryRetentionPolicy.Days7 => "days7",
        HistoryRetentionPolicy.Days30 => "days30",
        HistoryRetentionPolicy.Days90 => "days90",
        HistoryRetentionPolicy.Year1 => "year1",
        _ => "forever",
    };

    /// <summary>A missing or unknown value reads as the default, <see cref="HistoryRetentionPolicy.Forever"/>.</summary>
    public static HistoryRetentionPolicy ParseRetention(string? value) => value switch
    {
        "never" => HistoryRetentionPolicy.Never,
        "days7" => HistoryRetentionPolicy.Days7,
        "days30" => HistoryRetentionPolicy.Days30,
        "days90" => HistoryRetentionPolicy.Days90,
        "year1" => HistoryRetentionPolicy.Year1,
        _ => HistoryRetentionPolicy.Forever,
    };
}
