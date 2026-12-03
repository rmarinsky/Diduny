using System.Text.Json;

namespace Diduny.Win.Core.Library;

// Port of: HistoryRetentionPolicy (Diduny/Core/Storage/SettingsStorage.swift)
/// <summary>How long recordings are kept (spec 08 section 3.5). <c>never</c> means new recordings are not saved.</summary>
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
    public static IReadOnlyList<HistoryRetentionPolicy> All { get; } = Enum.GetValues<HistoryRetentionPolicy>();

    public static bool SavesNewRecordings(this HistoryRetentionPolicy policy) => policy != HistoryRetentionPolicy.Never;

    public static string RawValue(this HistoryRetentionPolicy policy) => JsonNamingPolicy.CamelCase.ConvertName(policy.ToString());

    /// <summary>Unknown or missing values read as <c>forever</c>, as on the Mac.</summary>
    public static HistoryRetentionPolicy ParseRawValue(string? raw) =>
        Enum.GetValues<HistoryRetentionPolicy>().FirstOrDefault(p => p.RawValue() == raw, HistoryRetentionPolicy.Forever);

    /// <summary>
    /// Recordings created at or before the cutoff expire; null keeps them forever. Days and years are counted on the
    /// local calendar (Swift <c>Calendar.current</c>), so a DST change keeps the wall-clock time.
    /// </summary>
    public static DateTimeOffset? ExpirationCutoff(this HistoryRetentionPolicy policy, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        DateTimeOffset Shift(Func<DateTime, DateTime> change)
        {
            var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
            var shifted = DateTime.SpecifyKind(change(local), DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(shifted))
            {
                shifted = shifted.AddHours(1);
            }

            return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(shifted, zone), TimeSpan.Zero);
        }

        return policy switch
        {
            HistoryRetentionPolicy.Never => now,
            HistoryRetentionPolicy.Days7 => Shift(d => d.AddDays(-7)),
            HistoryRetentionPolicy.Days30 => Shift(d => d.AddDays(-30)),
            HistoryRetentionPolicy.Days90 => Shift(d => d.AddDays(-90)),
            HistoryRetentionPolicy.Year1 => Shift(d => d.AddYears(-1)),
            _ => null,
        };
    }
}
