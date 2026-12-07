using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Typing.Papuga;

// Port of: PapugaDailyStats (Packages/PapugaKit/Sources/PapugaKit/Engine/PapugaDailyStats.swift)
/// <summary>Per-day replacement totals, keyed by the local calendar day (<c>yyyy-MM-dd</c>).</summary>
public sealed record PapugaDailyStats(string Day, int ReplacementCount, int WordsCount, int SecondsSaved)
{
    public static string DayString(DateTimeOffset date) =>
        date.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

// Port of: PapugaStatsAggregator (Packages/PapugaKit/Sources/PapugaKit/Engine/PapugaDailyStats.swift)
public static class PapugaStatsAggregator
{
    /// <summary>Aggregates history entries into per-day totals, netting out undone auto-fixes.</summary>
    public static IReadOnlyList<PapugaDailyStats> DailyStats(IEnumerable<ReplacementHistoryEntry> entries, double measuredTypingWpm = 0)
    {
        var byDay = new Dictionary<string, (int Count, int Words, int Seconds)>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var sign = entry.Kind == ReplacementHistoryKind.AutoFixUndone ? -1 : 1;

            // Swift split(separator: " "): space-separated, empty parts dropped.
            var words = Math.Max(1, entry.Converted.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
            var seconds = PapugaConstants.SecondsSaved(words, measuredTypingWpm);
            var day = PapugaDailyStats.DayString(entry.Timestamp);
            var stat = byDay.GetValueOrDefault(day);
            byDay[day] = (stat.Count + sign, stat.Words + (sign * words), stat.Seconds + (sign * seconds));
        }

        return
        [
            .. byDay
                .Where(p => p.Value.Count > 0)
                .Select(p => new PapugaDailyStats(p.Key, Math.Max(0, p.Value.Count), Math.Max(0, p.Value.Words), Math.Max(0, p.Value.Seconds)))
                .OrderBy(s => s.Day, StringComparer.Ordinal),
        ];
    }
}

// Port of: TypingDayStat (Diduny/Core/Typing/TypingDailyStats.swift)
/// <summary>Layout fixes per day for Overview: counts only, never the fixed text (spec 13 section 12.1).</summary>
public sealed record TypingDayStat(string Day, int FixCount, int WordCount)
{
    /// <summary>Papuga's aggregate formula: 2 s to notice and fix, plus typing the fixed words again.</summary>
    public static double SecondsSaved(IEnumerable<TypingDayStat> rows, double wordsPerMinute)
    {
        var list = rows.ToList();
        var fixes = list.Sum(r => r.FixCount);
        var words = list.Sum(r => r.WordCount);
        return (fixes * 2.0) + (words * 60 / Math.Max(wordsPerMinute, 1));
    }

    /// <summary>Whitespace-separated parts, at least 1.</summary>
    public static int WordCountOf(string text) =>
        Math.Max(1, text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length);

    public static string DayKey(DateTimeOffset date) =>
        date.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Local midnight of <see cref="Day"/>.</summary>
    public DateTimeOffset? Date()
    {
        var parts = Day.Split('-');
        if (parts.Length != 3
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var year)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var month)
            || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var day))
        {
            return null;
        }

        try
        {
            var local = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Local);
            return new DateTimeOffset(local);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}

// Port of: TypingDailyStatsStore (Diduny/Core/Typing/TypingDailyStats.swift)
/// <summary>
/// <c>typing_stats_daily.json</c> in <paramref name="directory"/> (Windows: the <c>Typing\</c> folder, spec 13
/// section 15): <c>[{day, fixCount, wordCount}]</c>. Seconds are computed when read, with the current typing speed.
/// Thread-safe: the typing worker records, the Overview page reads.
/// </summary>
public sealed class TypingDailyStatsStore
{
    public const string FileName = "typing_stats_daily.json";

    private readonly object gate = new();
    private readonly string path;
    private readonly IWallClock clock;
    private List<TypingDayStat> rows = [];

    public TypingDailyStatsStore(string directory, IWallClock? clock = null)
    {
        path = Path.Combine(directory, FileName);
        this.clock = clock ?? SystemWallClock.Instance;
        try
        {
            if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonArray array)
            {
                rows = [.. array.OfType<JsonObject>().Select(Decode).OfType<TypingDayStat>()];
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            rows = [];
        }
    }

    public event Action? Changed;

    public IReadOnlyList<TypingDayStat> Rows
    {
        get
        {
            lock (gate)
            {
                return [.. rows];
            }
        }
    }

    public void RecordFix(string text) => Bump(1, TypingDayStat.WordCountOf(text));

    /// <summary>An undone fix takes back what it added, never below 0.</summary>
    public void ReverseFix(string text) => Bump(-1, -TypingDayStat.WordCountOf(text));

    /// <summary>Rows whose local midnight is in <paramref name="from"/> ..&lt; <paramref name="to"/>.</summary>
    public IReadOnlyList<TypingDayStat> RowsBetween(DateTimeOffset from, DateTimeOffset? to = null) =>
        [.. Rows.Where(r => r.Date() is { } date && date >= from && (to is null || date < to))];

    private void Bump(int fixes, int words)
    {
        lock (gate)
        {
            var key = TypingDayStat.DayKey(clock.UtcNow);
            var index = rows.FindIndex(r => r.Day == key);
            if (index >= 0)
            {
                var row = rows[index];
                rows[index] = row with { FixCount = Math.Max(0, row.FixCount + fixes), WordCount = Math.Max(0, row.WordCount + words) };
            }
            else if (fixes > 0)
            {
                rows.Add(new TypingDayStat(key, fixes, Math.Max(0, words)));
            }
            else
            {
                return;
            }

            Save();
        }

        Changed?.Invoke();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var array = new JsonArray([.. rows.Select(r => (JsonNode)new JsonObject { ["day"] = r.Day, ["fixCount"] = r.FixCount, ["wordCount"] = r.WordCount })]);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, array.ToJsonString());
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Mac: try? write. Stats are best effort.
        }
    }

    private static TypingDayStat? Decode(JsonObject item) =>
        item["day"] is JsonValue day && day.TryGetValue<string>(out var text)
        && item["fixCount"] is JsonValue fix && fix.TryGetValue<int>(out var fixCount)
        && item["wordCount"] is JsonValue word && word.TryGetValue<int>(out var wordCount)
            ? new TypingDayStat(text, fixCount, wordCount)
            : null;
}

// Port of: ManualReplacementSnapshot.confirms(before:range:original:replacement:after:caret:)
// (Packages/PapugaKit/Sources/PapugaKit/Engine/ManualReplacementSnapshot.swift). Only the pure check: the AX capture
// (focused element, selected range, secure input) belongs to S3's FocusedField. Ranges and caret are UTF-16 offsets,
// as NSRange on the Mac.
public static class ManualReplacementSnapshot
{
    public static bool Confirms(string before, int rangeLocation, int rangeLength, string original, string replacement, string after, int caret)
    {
        if (rangeLocation < 0 || rangeLength <= 0 || rangeLocation > before.Length || rangeLength > before.Length - rangeLocation)
        {
            return false;
        }

        // Range(range, in: before) fails when an end splits a surrogate pair.
        var end = rangeLocation + rangeLength;
        if ((rangeLocation > 0 && char.IsLowSurrogate(before[rangeLocation])) || (end < before.Length && char.IsLowSurrogate(before[end])))
        {
            return false;
        }

        if (before.Substring(rangeLocation, rangeLength) != original || original == replacement || caret != rangeLocation + replacement.Length)
        {
            return false;
        }

        if (rangeLocation > 0 && IsWordContinuation(Graphemes.Last(before[..rangeLocation])!)
            && Graphemes.First(original) is { } first && IsWordContinuation(first))
        {
            return false;
        }

        if (end < before.Length && IsWordContinuation(Graphemes.First(before[end..])!)
            && Graphemes.Last(original) is { } last && IsWordContinuation(last))
        {
            return false;
        }

        return string.Concat(before.AsSpan(0, rangeLocation), replacement, before.AsSpan(end)) == after;
    }

    private static bool IsWordContinuation(string character) =>
        Graphemes.IsLetter(character) || Graphemes.IsNumber(character) || character is "_" or "-" or "'" or "’" or "ʼ";
}
