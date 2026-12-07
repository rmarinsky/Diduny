using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Typing.Pages;

// Port of: TypingDayStat (Diduny/Core/Typing/TypingDailyStats.swift), read side. S2 owns the store that writes
// typing_stats_daily.json (spec 13 section 12.1); Overview only reads it.
/// <summary>Layout fixes of one local day. Counts only, never text.</summary>
public sealed record TypingDayStat(
    [property: JsonPropertyName("day")] string Day,
    [property: JsonPropertyName("fixCount")] int FixCount,
    [property: JsonPropertyName("wordCount")] int WordCount)
{
    /// <summary>Papuga's aggregate formula, from S2's stats (<see cref="Papuga.TypingDayStat.SecondsSaved"/>).</summary>
    public static double SecondsSaved(IEnumerable<TypingDayStat> rows, double wordsPerMinute)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return Papuga.TypingDayStat.SecondsSaved(rows.Select(r => r.ToEngineRow()), wordsPerMinute);
    }

    /// <summary>S2's row of the same day (the engine's <see cref="Papuga.TypingDailyStatsStore"/> type).</summary>
    public Papuga.TypingDayStat ToEngineRow() => new(Day, FixCount, WordCount);

    /// <summary>The page row of an engine row.</summary>
    public static TypingDayStat From(Papuga.TypingDayStat row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new(row.Day, row.FixCount, row.WordCount);
    }

    public static string DayKey(DateTime localDay) => localDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Local midnight of <see cref="Day"/>; null when the key is not a date.</summary>
    public DateTime? Date() =>
        DateTime.TryParseExact(Day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>Rows whose local midnight is in <paramref name="from"/> ..&lt; <paramref name="to"/>.</summary>
    public static IReadOnlyList<TypingDayStat> Between(IEnumerable<TypingDayStat> rows, DateTime from, DateTime? to = null) =>
        [.. rows.Where(r => r.Date() is { } d && d >= from && (to is null || d < to))];

    /// <summary>Reads <c>typing_stats_daily.json</c>; empty when it is missing or unreadable.</summary>
    public static IReadOnlyList<TypingDayStat> LoadFile(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<List<TypingDayStat>>(File.ReadAllText(path)) ?? [] : [];
        }
        catch (JsonException)
        {
            return [];
        }
        catch (IOException)
        {
            return [];
        }
    }
}

// Port of: OverviewView.TimePeriod (Diduny/Features/Overview/OverviewView.swift)
public enum OverviewPeriod
{
    Week,
    Month,
    Year,
}

/// <summary>The hero line under the hours.</summary>
public enum OverviewHeroLine
{
    /// <summary>"Based on %@ WPM typing baseline" (nothing saved yet).</summary>
    Baseline,

    /// <summary>"Dictation and %@ of layout fixes. Based on %@ WPM typing baseline".</summary>
    WithLayoutFixes,

    /// <summary>"%@ typing · %@ media".</summary>
    TypingAndMedia,
}

/// <summary>One chart bar: a day, or a month on Year.</summary>
public sealed record OverviewBar(DateTime Start, double Minutes, bool IsToday, bool IsFuture);

// Port of: OverviewView.Snapshot, rebuildSnapshot, computeChartSeries, computeStreak, trendPercent, heroDescription
// (Diduny/Features/Overview/OverviewView.swift). Times are local (DateTimeOffset.LocalDateTime).
/// <summary>Everything Overview shows for one period, computed once per data or period change.</summary>
public sealed class OverviewSnapshot
{
    private OverviewSnapshot(
        OverviewPeriod period,
        RecordingStatistics statistics,
        double wordsPerMinute,
        double previousTimeSavedSeconds,
        double layoutFixSeconds,
        int layoutFixCount,
        IReadOnlyList<OverviewBar> series,
        int streak)
    {
        Period = period;
        Statistics = statistics;
        WordsPerMinute = wordsPerMinute;
        PreviousTimeSavedSeconds = previousTimeSavedSeconds;
        LayoutFixSeconds = layoutFixSeconds;
        LayoutFixCount = layoutFixCount;
        Series = series;
        Streak = streak;
        var nonEmpty = series.Where(b => !b.IsFuture && b.Minutes > 0).ToList();
        AvgMinutes = nonEmpty.Count == 0 ? 0 : nonEmpty.Average(b => b.Minutes);
        MaxMinutes = series.Count == 0 ? 1 : series.Max(b => b.Minutes);
    }

    public OverviewPeriod Period { get; }

    public RecordingStatistics Statistics { get; }

    public double WordsPerMinute { get; }

    public double PreviousTimeSavedSeconds { get; }

    public double LayoutFixSeconds { get; }

    public int LayoutFixCount { get; }

    public IReadOnlyList<OverviewBar> Series { get; }

    public double AvgMinutes { get; }

    public double MaxMinutes { get; }

    public int Streak { get; }

    public int RecordingCount => Statistics.RecordingCount;

    public int WordsTranscribed => Statistics.TranscribedWordCount;

    public double TypingTimeSavedSeconds => Statistics.TypingTimeSavedSeconds(WordsPerMinute);

    public double MediaTimeSavedSeconds => Statistics.MediaTimeSavedSeconds;

    public double TotalTimeSavedSeconds => Statistics.TotalTimeSavedSeconds(WordsPerMinute) + LayoutFixSeconds;

    public double TotalHours => TotalTimeSavedSeconds / 3600;

    /// <summary>Whole percent against the previous period; null when it saved nothing.</summary>
    public int? TrendPercent => PreviousTimeSavedSeconds > 0
        ? (int)Math.Round((TotalTimeSavedSeconds - PreviousTimeSavedSeconds) / PreviousTimeSavedSeconds * 100, MidpointRounding.AwayFromZero)
        : null;

    public OverviewHeroLine HeroLine =>
        TotalTimeSavedSeconds <= 0 ? OverviewHeroLine.Baseline
        : LayoutFixSeconds > 0 ? OverviewHeroLine.WithLayoutFixes
        : OverviewHeroLine.TypingAndMedia;

    /// <summary>Days left to the 14-day milestone.</summary>
    public int DaysToMilestone => Math.Max(0, 14 - Streak);

    public static DateTime PeriodStart(OverviewPeriod period, DateTime now) => period switch
    {
        OverviewPeriod.Month => new DateTime(now.Year, now.Month, 1),
        OverviewPeriod.Week => now.AddDays(-7),
        _ => now.AddDays(-365),
    };

    public static DateTime PreviousPeriodStart(OverviewPeriod period, DateTime now) => period switch
    {
        OverviewPeriod.Month => PeriodStart(period, now).AddMonths(-1),
        OverviewPeriod.Week => now.AddDays(-14),
        _ => now.AddDays(-730),
    };

    public static OverviewSnapshot Build(
        OverviewPeriod period,
        IReadOnlyList<UsageStatRow> usage,
        IReadOnlyList<TypingDayStat> typing,
        double wordsPerMinute,
        DateTime now)
    {
        ArgumentNullException.ThrowIfNull(usage);
        ArgumentNullException.ThrowIfNull(typing);
        var periodStart = PeriodStart(period, now);
        var previousStart = PreviousPeriodStart(period, now);
        var periodRows = usage.Where(r => r.CreatedAt.LocalDateTime >= periodStart).ToList();
        var previousRows = usage.Where(r => r.CreatedAt.LocalDateTime >= previousStart && r.CreatedAt.LocalDateTime < periodStart).ToList();
        var fixRows = TypingDayStat.Between(typing, periodStart);
        var previousFixRows = TypingDayStat.Between(typing, previousStart, periodStart);

        return new OverviewSnapshot(
            period,
            new RecordingStatistics(periodRows),
            wordsPerMinute,
            new RecordingStatistics(previousRows).TotalTimeSavedSeconds(wordsPerMinute) + TypingDayStat.SecondsSaved(previousFixRows, wordsPerMinute),
            TypingDayStat.SecondsSaved(fixRows, wordsPerMinute),
            fixRows.Sum(r => r.FixCount),
            BuildSeries(period, periodRows, typing, periodStart, wordsPerMinute, now),
            StreakOf(usage, now));
    }

    private static List<OverviewBar> BuildSeries(
        OverviewPeriod period, List<UsageStatRow> periodRows, IReadOnlyList<TypingDayStat> typing, DateTime periodStart, double wpm, DateTime now)
    {
        var today = now.Date;
        double Minutes(IEnumerable<UsageStatRow> rows, IEnumerable<TypingDayStat> fixes) =>
            (new RecordingStatistics(rows).TotalTimeSavedSeconds(wpm) + TypingDayStat.SecondsSaved(fixes, wpm)) / 60;

        if (period == OverviewPeriod.Year)
        {
            var currentMonth = new DateTime(today.Year, today.Month, 1);
            var fixesInPeriod = TypingDayStat.Between(typing, periodStart);
            return
            [
                .. Enumerable.Range(0, 12).Reverse().Select(back =>
                {
                    var month = currentMonth.AddMonths(-back);
                    bool InMonth(DateTime d) => d.Year == month.Year && d.Month == month.Month;
                    return new OverviewBar(
                        month,
                        Minutes(periodRows.Where(r => InMonth(r.CreatedAt.LocalDateTime)), fixesInPeriod.Where(f => f.Date() is { } d && InMonth(d))),
                        month == currentMonth,
                        false);
                }),
            ];
        }

        var days = period == OverviewPeriod.Month
            ? Enumerable.Range(0, DateTime.DaysInMonth(periodStart.Year, periodStart.Month)).Select(i => periodStart.AddDays(i))
            : Enumerable.Range(0, 7).Select(i => today.AddDays(-(7 - 1 - i)));
        return
        [
            .. days.Select(day => new OverviewBar(
                day,
                Minutes(periodRows.Where(r => r.CreatedAt.LocalDateTime.Date == day), typing.Where(f => f.Day == TypingDayStat.DayKey(day))),
                day == today,
                day > today)),
        ];
    }

    /// <summary>Port of: computeStreak: consecutive days with a recording, ending today.</summary>
    public static int StreakOf(IEnumerable<UsageStatRow> usage, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(usage);
        var days = usage.Select(r => r.CreatedAt.LocalDateTime.Date).ToHashSet();
        var count = 0;
        var day = now.Date;
        while (days.Contains(day))
        {
            count++;
            day = day.AddDays(-1);
        }

        return count;
    }

    /// <summary>Port of: formatDurationCompact: "≈ N min", or "≈ N.N hrs" from 60 minutes. Returns (minutes, hours).</summary>
    public static (int Minutes, double? Hours) CompactDuration(double seconds)
    {
        var totalMinutes = (int)Math.Round(seconds / 60, MidpointRounding.AwayFromZero);
        return totalMinutes >= 60 ? (totalMinutes, totalMinutes / 60.0) : (totalMinutes, null);
    }
}
