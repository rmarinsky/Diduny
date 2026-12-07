using Diduny.Win.Core.Clipboard;

namespace Diduny.Win.Core.Tests.Clipboard;

// Spec 12 sections 10.1 and 10.2: the page filter, search and day groups, and the tray list.
public sealed class ClipboardPageModelTests
{
    private static readonly ClipboardRowText Rows = new(key => key switch
    {
        "Clipboard_CopiedIn" => "Copied in {0}",
        "Clipboard_DictatedInto" => "Dictated into {0}",
        "Clipboard_ScreenshotSize" => "Screenshot, {0} × {1}",
        "Clipboard_ImageSize" => "Image, {0} × {1}",
        _ => key,
    });

    private static ClipboardEntry Entry(ClipboardEntryKind kind, DateTimeOffset date, string? text = null, string? app = null) => new()
    {
        Id = Guid.NewGuid(),
        Kind = kind,
        Date = date,
        Text = text,
        AppName = app,
        Signature = Guid.NewGuid().ToString(),
        PixelWidth = kind == ClipboardEntryKind.Image ? 10 : null,
        PixelHeight = kind == ClipboardEntryKind.Image ? 10 : null,
    };

    [Fact]
    public void Filter_search_and_day_groups()
    {
        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var entries = new[]
        {
            Entry(ClipboardEntryKind.Text, now.AddMinutes(-1), "ssh deploy", "Ghostty"),
            Entry(ClipboardEntryKind.Image, now.AddMinutes(-4), app: "Safari"),
            Entry(ClipboardEntryKind.Diduny, now.AddDays(-1), "Standup notes", "Telegram"),
            Entry(ClipboardEntryKind.Files, now.AddDays(-3)) with { FilePaths = ["C:\\a.pdf"] },
        };
        var all = ClipboardPageModel.Days(entries, ClipboardPageFilter.All, string.Empty, Rows, TimeZoneInfo.Utc);
        Assert.Equal(3, all.Count);
        Assert.Equal(2, all[0].Entries.Count);
        Assert.Equal("Clipboard_Today", ClipboardPageModel.DayTitleKey(all[0].Day, now, TimeZoneInfo.Utc));
        Assert.Equal("Clipboard_Yesterday", ClipboardPageModel.DayTitleKey(all[1].Day, now, TimeZoneInfo.Utc));
        Assert.Null(ClipboardPageModel.DayTitleKey(all[2].Day, now, TimeZoneInfo.Utc));

        var images = ClipboardPageModel.Days(entries, ClipboardPageFilter.Screenshots, string.Empty, Rows, TimeZoneInfo.Utc);
        Assert.All(images.SelectMany(d => d.Entries), e => Assert.Equal(ClipboardEntryKind.Image, e.Kind));
        Assert.DoesNotContain(
            ClipboardPageModel.Days(entries, ClipboardPageFilter.Text, string.Empty, Rows, TimeZoneInfo.Utc).SelectMany(d => d.Entries),
            e => e.Kind == ClipboardEntryKind.Files);

        // The app name finds every copy made in that app.
        var telegram = ClipboardPageModel.Days(entries, ClipboardPageFilter.All, "  TELEGRAM ", Rows, TimeZoneInfo.Utc);
        Assert.Equal("Standup notes", Assert.Single(Assert.Single(telegram).Entries).Text);
    }

    [Fact]
    public void Tray_list_shows_the_newest_rows_and_the_total()
    {
        var now = DateTimeOffset.UtcNow;
        var entries = Enumerable.Range(0, 12).Select(i => Entry(ClipboardEntryKind.Text, now.AddMinutes(-i), "t" + i)).ToList();
        var (off, rows, total) = ClipboardTrayList.Build(entries, ClipboardRetention.OneWeek, 10);
        Assert.False(off);
        Assert.Equal(10, rows.Count);
        Assert.Equal(12, total);
        Assert.True(ClipboardTrayList.Build(entries, ClipboardRetention.Never, 10).IsOff);
    }
}
