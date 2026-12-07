namespace Diduny.Win.Core.Clipboard;

// Port of: ClipboardPageModel.Filter (Diduny/Features/Clipboard/ClipboardPageModel.swift). Spec 12 section 10.1.
public enum ClipboardPageFilter
{
    All,
    Text,
    Screenshots,
    FromDiduny,
}

/// <summary>One day group of the Clipboard page; newest entry first.</summary>
/// <param name="Day">The start of the day in the page's time zone.</param>
public sealed record ClipboardDay(DateTime Day, IReadOnlyList<ClipboardEntry> Entries);

// Port of: ClipboardPageModel.days / Filter.matches / copiedDuration (Diduny/Features/Clipboard/ClipboardPageModel.swift)
public static class ClipboardPageModel
{
    /// <summary>How long "Copy" reads "Copied".</summary>
    public static readonly TimeSpan CopiedDuration = TimeSpan.FromMilliseconds(1200);

    /// <summary>Files show only under All.</summary>
    public static bool Matches(this ClipboardPageFilter filter, ClipboardEntry entry) => filter switch
    {
        ClipboardPageFilter.Text => entry.Kind == ClipboardEntryKind.Text,
        ClipboardPageFilter.Screenshots => entry.Kind == ClipboardEntryKind.Image,
        ClipboardPageFilter.FromDiduny => entry.Kind == ClipboardEntryKind.Diduny,
        _ => true,
    };

    /// <summary>The entries that pass the filter and the search, grouped by day, newest day first.</summary>
    public static IReadOnlyList<ClipboardDay> Days(IEnumerable<ClipboardEntry> entries, ClipboardPageFilter filter, string query, ClipboardRowText rows, TimeZoneInfo zone)
    {
        var needle = query.Trim().ToLowerInvariant();
        return entries
            .Where(e => filter.Matches(e) && (needle.Length == 0 || rows.SearchText(e).Contains(needle, StringComparison.Ordinal)))
            .GroupBy(e => TimeZoneInfo.ConvertTime(e.Date, zone).Date)
            .OrderByDescending(g => g.Key)
            .Select(g => new ClipboardDay(g.Key, g.OrderByDescending(e => e.Date).ToList()))
            .ToList();
    }

    /// <summary>"Today", "Yesterday", or null for an earlier day (the page shows a short date).</summary>
    public static string? DayTitleKey(DateTime day, DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        return day == today ? "Clipboard_Today" : day == today.AddDays(-1) ? "Clipboard_Yesterday" : null;
    }
}

// Port of: StatusMenuBuilder clipboard item (Diduny/Features/MenuBar/MenuBarContentView.swift:373-398). Spec 12
// section 10.2. Windows rule (Q25): a Win32 menu does not scroll a hosted list, so it shows the newest
// clipboard.menuVisibleRows entries and "Show All N Items".
public static class ClipboardTrayList
{
    public static readonly IReadOnlyList<int> VisibleRowChoices = [5, 10, 15, 20];

    /// <summary>Off: "Clipboard history is off"; empty: "Nothing copied yet"; else the rows and the total.</summary>
    public static (bool IsOff, IReadOnlyList<ClipboardEntry> Rows, int Total) Build(IReadOnlyList<ClipboardEntry> entries, ClipboardRetention retention, int visibleRows) =>
        retention == ClipboardRetention.Never
            ? (true, [], 0)
            : (false, entries.Take(Math.Max(1, visibleRows)).ToList(), entries.Count);
}
