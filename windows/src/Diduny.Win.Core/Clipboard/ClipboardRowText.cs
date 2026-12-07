using System.Globalization;
using System.Text.RegularExpressions;

namespace Diduny.Win.Core.Clipboard;

// Port of: ClipboardPageModel.title/caption/fileSummary/searchText (Diduny/Features/Clipboard/ClipboardPageModel.swift)
// and ClipboardMenuRow (Diduny/Features/Clipboard/ClipboardMenuList.swift). Spec 10 section 16.3. Shared with P7.
/// <summary>
/// What a clipboard row says. The UI strings come from <paramref name="text"/> (resource key → text, with {0}/{1}
/// placeholders), so Core holds no UI text.
/// </summary>
public sealed partial class ClipboardRowText(Func<string, string> text)
{
    /// <summary>Longest first line of a list row, in characters; a longer one is cut with "…".</summary>
    public const int TitleLimit = 50;

    /// <summary>Swift <c>Character.isNewline</c>: LF, CR, NEL, LS, PS, VT, FF.</summary>
    private static readonly char[] LineBreaks = [(char)0x0A, (char)0x0D, (char)0x85, (char)0x2028, (char)0x2029, (char)0x0B, (char)0x0C];

    /// <summary>The row's one line on the page: the text with whitespace as single spaces, or the image's pixel size.</summary>
    public string Title(ClipboardEntry entry)
    {
        if (entry.Kind == ClipboardEntryKind.Image)
        {
            // As plain digits: a localized number would read "1,440".
            var width = (entry.PixelWidth ?? 0).ToString(CultureInfo.InvariantCulture);
            var height = (entry.PixelHeight ?? 0).ToString(CultureInfo.InvariantCulture);
            // Diduny cannot tell a screenshot from an image copied in an app.
            return Format(entry.AppName is null ? "Clipboard_ScreenshotSize" : "Clipboard_ImageSize", width, height);
        }

        if (entry.Kind == ClipboardEntryKind.Files)
        {
            return FileSummary(entry);
        }

        return CollapseWhitespace(Prefix(entry.Text ?? string.Empty, 400));
    }

    /// <summary>"a.pdf" for one file, "3 files: a.pdf, b.png, c.txt" for more.</summary>
    public string FileSummary(ClipboardEntry entry)
    {
        var names = entry.FileNames;
        return names.Count > 1
            ? Format("Clipboard_FilesSummary", names.Count.ToString(CultureInfo.InvariantCulture), string.Join(", ", names))
            : names.Count == 1 ? names[0] : string.Empty;
    }

    /// <summary>The source line under the title.</summary>
    public string Caption(ClipboardEntry entry) => (entry.Kind, entry.Origin, entry.AppName) switch
    {
        (ClipboardEntryKind.Diduny, ClipboardEntryOrigin.Translated, { } name) => Format("Clipboard_TranslatedInto", name),
        (ClipboardEntryKind.Diduny, ClipboardEntryOrigin.Translated, null) => text("Clipboard_Translated"),
        (ClipboardEntryKind.Diduny, _, { } name) => Format("Clipboard_DictatedInto", name),
        (ClipboardEntryKind.Diduny, _, null) => text("Clipboard_Dictated"),
        (_, _, { } name) => Format("Clipboard_CopiedIn", name),
        (ClipboardEntryKind.Image, _, null) => text("Clipboard_Screenshot"),
        _ => text("Clipboard_Copied"),
    };

    /// <summary>The full text (or the title) plus the source line, lowercased: an app name finds every copy made in that app.</summary>
    public string SearchText(ClipboardEntry entry) => ((entry.Text ?? Title(entry)) + " " + Caption(entry)).ToLowerInvariant();

    /// <summary>A list row's title: the first line that has text, whitespace collapsed, cut to <see cref="TitleLimit"/>.</summary>
    public string RowTitle(ClipboardEntry entry)
    {
        string line;
        if (entry.Kind is ClipboardEntryKind.Text or ClipboardEntryKind.Diduny)
        {
            var first = Prefix(entry.Text ?? string.Empty, 400)
                .Split(LineBreaks)
                .FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? string.Empty;
            line = CollapseWhitespace(first);
        }
        else
        {
            line = Title(entry);
        }

        var info = new StringInfo(line);
        return info.LengthInTextElements > TitleLimit ? info.SubstringByTextElements(0, TitleLimit - 1) + "…" : line;
    }

    /// <summary>False for a files entry whose files are all gone: the row is disabled.</summary>
    public static bool IsAvailable(ClipboardEntry entry, Func<string, bool> fileExists) =>
        entry.Kind != ClipboardEntryKind.Files || (entry.FilePaths ?? []).Any(fileExists);

    /// <summary>"caption · time", or "Moved or deleted" for a row that is not available.</summary>
    public string RowSubtitle(ClipboardEntry entry, bool isAvailable, DateTimeOffset now, TimeZoneInfo zone, CultureInfo culture) =>
        isAvailable ? Caption(entry) + " · " + Time(entry.Date, now, zone, culture) : text("Clipboard_MovedOrDeleted");

    /// <summary>The time today; on an earlier day the numeric day and month first, in the culture's order ("19.11 21:54").</summary>
    public static string Time(DateTimeOffset date, DateTimeOffset now, TimeZoneInfo zone, CultureInfo culture)
    {
        var local = TimeZoneInfo.ConvertTime(date, zone);
        var time = local.ToString(culture.DateTimeFormat.ShortTimePattern, culture);
        if (local.Date == TimeZoneInfo.ConvertTime(now, zone).Date)
        {
            return time;
        }

        return local.ToString(DayMonthPattern(culture), culture) + " " + time;
    }

    /// <summary>The short date pattern without its year ("dd.MM.yyyy" → "dd.MM", "M/d/yyyy" → "M/d").</summary>
    internal static string DayMonthPattern(CultureInfo culture) =>
        YearPart().Replace(culture.DateTimeFormat.ShortDatePattern, string.Empty).Trim();

    private string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, text(key), args);

    private static string Prefix(string value, int count)
    {
        if (value.Length <= count)
        {
            return value;
        }

        var info = new StringInfo(value);
        return info.LengthInTextElements <= count ? value : info.SubstringByTextElements(0, count);
    }

    private static string CollapseWhitespace(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [GeneratedRegex(@"^y+[^dMy]*|[^dMy]*y+$")]
    private static partial Regex YearPart();
}
