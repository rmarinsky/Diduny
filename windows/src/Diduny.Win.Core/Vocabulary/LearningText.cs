using System.Globalization;

namespace Diduny.Win.Core.Vocabulary;

// Port of: VocabularyText.shortDate (Diduny/Features/Settings/VocabularyText.swift). The string lines of VocabularyText
// (sourceLine, reasonLine) are resources (Vocab_* keys); the app builds them.
public static class LearningText
{
    /// <summary>Day and short month; the year only when it is not this year.</summary>
    public static string ShortDate(DateTimeOffset date, DateTimeOffset now, CultureInfo culture, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var local = TimeZoneInfo.ConvertTime(date, zone);
        var today = TimeZoneInfo.ConvertTime(now, zone);
        var dayMonth = culture.DateTimeFormat.MonthDayPattern.Replace("MMMM", "MMM", StringComparison.Ordinal);
        return local.Year == today.Year
            ? local.ToString(dayMonth, culture)
            : local.ToString(dayMonth + " yyyy", culture);
    }
}
