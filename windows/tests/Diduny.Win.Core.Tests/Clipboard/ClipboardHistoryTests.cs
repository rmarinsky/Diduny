using System.Globalization;
using Diduny.Win.Core.Clipboard;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Tests.TestSupport;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Tests.Clipboard;

/// <summary>A clipboard in memory; every put or write is a new sequence number.</summary>
internal sealed class FakeClipboard : IClipboardSource
{
    public uint SequenceNumber { get; private set; }

    public ClipboardMarkers CurrentMarkers { get; private set; } = ClipboardMarkers.None;

    public string? CurrentText { get; private set; }

    public ClipboardImage? CurrentImage { get; private set; }

    public byte[]? WrittenPng { get; private set; }

    public IReadOnlyList<string> CurrentFiles { get; private set; } = [];

    /// <summary>Runs inside the next read of the text: a change made while the watcher reads.</summary>
    public Action? DuringRead { get; set; }

    /// <summary>A copy made in another app.</summary>
    public void Put(string? text = null, ClipboardImage? image = null, IReadOnlyList<string>? files = null, ClipboardMarkers? markers = null)
    {
        CurrentText = text;
        CurrentImage = image;
        CurrentFiles = files ?? [];
        CurrentMarkers = markers ?? ClipboardMarkers.None;
        WrittenPng = null;
        SequenceNumber++;
    }

    public ClipboardMarkers Markers() => CurrentMarkers;

    public IReadOnlyList<string> FilePaths() => CurrentFiles;

    public string? Text()
    {
        var action = DuringRead;
        DuringRead = null;
        action?.Invoke();
        return CurrentText;
    }

    public ClipboardImage? Image() => CurrentImage;

    public bool WriteText(string text)
    {
        Put(text: text);
        return true;
    }

    public bool WritePng(byte[] png)
    {
        Put();
        WrittenPng = png;
        return true;
    }

    public bool WriteFiles(IReadOnlyList<string> paths)
    {
        Put(files: paths);
        return true;
    }
}

internal sealed class TestWallClock(DateTimeOffset now) : IWallClock
{
    public DateTimeOffset UtcNow { get; set; } = now;
}

/// <summary>English UI text for the row captions (the Mac strings).</summary>
internal static class ClipboardTestStrings
{
    private static readonly Dictionary<string, string> En = new()
    {
        ["Clipboard_DictatedInto"] = "Dictated into {0}",
        ["Clipboard_Dictated"] = "Dictated",
        ["Clipboard_TranslatedInto"] = "Translated into {0}",
        ["Clipboard_Translated"] = "Translated",
        ["Clipboard_CopiedIn"] = "Copied in {0}",
        ["Clipboard_Copied"] = "Copied",
        ["Clipboard_Screenshot"] = "Screenshot",
        ["Clipboard_ScreenshotSize"] = "Screenshot, {0} × {1}",
        ["Clipboard_ImageSize"] = "Image, {0} × {1}",
        ["Clipboard_FilesSummary"] = "{0} files: {1}",
        ["Clipboard_MovedOrDeleted"] = "Moved or deleted",
    };

    public static readonly ClipboardRowText Rows = new(key => En[key]);
}

// Port of: ClipboardHistoryTests (DidunyTests/ClipboardHistoryTests.swift), 47 cases.
// Dropped (Mac or P7 only): tiffBecomesPNG and notAnImage (Windows decodes and encodes images in the platform layer:
// ClipboardImageCodecTests), dayGrouping and filters (the Clipboard page is P7), menuListSize (view size).
// Changed: the nspasteboard.org marker types are the Windows exclusion formats; bundle ids are process names.
// Added: the Mac index fixture decodes, the row time in Ukrainian, a change during the read is not recorded.
public sealed class ClipboardHistoryTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "diduny-clipboard-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClipboard clipboard = new();
    private readonly TestWallClock clock = new(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
    private readonly SettingsStore settings;
    private readonly ClipboardHistoryStore store;
    private readonly ClipboardHistoryService service;
    private ClipboardSourceApp frontmost = new("Ghostty", "ghostty.exe");

    public ClipboardHistoryTests()
    {
        settings = SettingsStore.Load(Path.Combine(root, "settings.json"));
        store = new ClipboardHistoryStore(Directory);
        service = MakeService(store);
    }

    private string Directory => Path.Combine(root, "Clipboard");

    private string ImagesPath => Path.Combine(Directory, "Images");

    private DateTimeOffset Now
    {
        get => clock.UtcNow;
        set => clock.UtcNow = value;
    }

    public void Dispose()
    {
        if (System.IO.Directory.Exists(root))
        {
            System.IO.Directory.Delete(root, recursive: true);
        }
    }

    private ClipboardHistoryService MakeService(ClipboardHistoryStore s, bool isActive = true) =>
        new(s, clipboard, settings, () => frontmost, clock, isActive);

    private static ClipboardImage Png(int width = 40, int height = 20, byte shade = 128) =>
        new([0x89, 0x50, 0x4E, 0x47, shade, (byte)width, (byte)height], [0xFF, 0xD8, shade], width, height);

    private List<string> Files() =>
        System.IO.Directory.Exists(ImagesPath) ? System.IO.Directory.GetFiles(ImagesPath).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToList() : [];

    private static List<string> Lines(IEnumerable<ClipboardEntry> entries) => entries.Select(e => e.ToJsonLine()).ToList();

    private void CopyText(string text)
    {
        clipboard.Put(text: text);
        service.Poll();
    }

    private List<string?> Texts => store.Entries.Select(e => e.Text).ToList();

    // MARK: - Store

    [Fact]
    public void A_text_and_an_image_survive_a_reload_and_the_image_is_a_file_not_part_of_the_index()
    {
        store.AddCopiedText("ssh deploy@example.com", frontmost, Now);
        var image = store.AddImage(Png(600, 300), ClipboardSourceApp.Unknown, Now.AddSeconds(1));
        store.AddDidunyText("Standup notes", ClipboardEntryOrigin.Dictated, frontmost, Now.AddSeconds(2));

        Assert.NotNull(image);
        Assert.Equal(600, image.PixelWidth);
        Assert.Equal(300, image.PixelHeight);
        Assert.Equal(new[] { image.ImageFile!, image.ThumbnailFile! }.Order(StringComparer.Ordinal), Files());
        Assert.NotNull(store.ImageData(image));
        Assert.True(File.Exists(store.ThumbnailPath(image)));

        var index = File.ReadAllText(Path.Combine(Directory, "index.jsonl"));
        Assert.Equal(3, index.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.True(index.Length < 2000);

        var reloaded = new ClipboardHistoryStore(Directory);
        Assert.Equal(Lines(store.Entries), Lines(reloaded.Entries));
        Assert.Equal([ClipboardEntryKind.Diduny, ClipboardEntryKind.Image, ClipboardEntryKind.Text], reloaded.Entries.Select(e => e.Kind));
        Assert.Equal("ssh deploy@example.com", reloaded.Entries[^1].Text);
        Assert.Equal("Ghostty", reloaded.Entries[^1].AppName);
        Assert.Equal("ghostty.exe", reloaded.Entries[^1].BundleId);
        Assert.Equal(ClipboardEntryOrigin.Dictated, reloaded.Entries[0].Origin);
    }

    [Fact]
    public void Deleting_an_entry_deletes_its_files_and_its_index_line()
    {
        var image = store.AddImage(Png(), frontmost, Now)!;
        store.AddCopiedText("kept", frontmost, Now);
        Assert.Equal(2, Files().Count);

        store.Delete(image.Id);

        Assert.Empty(Files());
        Assert.Equal(["kept"], new ClipboardHistoryStore(Directory).Entries.Select(e => e.Text));
    }

    [Fact]
    public void Clear_deletes_every_entry_and_the_folder()
    {
        store.AddCopiedText("one", frontmost, Now);
        store.AddImage(Png(), frontmost, Now);

        store.Clear();

        Assert.Empty(store.Entries);
        Assert.False(System.IO.Directory.Exists(Directory));
        Assert.Empty(new ClipboardHistoryStore(Directory).Entries);
    }

    [Fact]
    public void A_text_longer_than_the_cap_is_cut_to_the_cap()
    {
        var entry = store.AddCopiedText(new string('a', ClipboardHistoryStore.TextCharacterCap + 10), frontmost, Now);
        Assert.Equal(ClipboardHistoryStore.TextCharacterCap, entry?.Text?.Length);
    }

    [Fact]
    public void A_line_of_the_index_that_does_not_decode_is_skipped()
    {
        store.AddCopiedText("one", frontmost, Now);
        File.AppendAllText(Path.Combine(Directory, "index.jsonl"), "{broken\n");
        store.AddCopiedText("two", frontmost, Now);
        Assert.Equal(["two", "one"], new ClipboardHistoryStore(Directory).Entries.Select(e => e.Text));
    }

    [Fact]
    public void An_index_written_by_the_Mac_decodes_and_writes_back_in_the_same_shape()
    {
        var fixture = SharedFiles.Path("fixtures", "clipboard_index.example.jsonl");
        System.IO.Directory.CreateDirectory(Directory);
        File.Copy(fixture, Path.Combine(Directory, "index.jsonl"));

        var loaded = new ClipboardHistoryStore(Directory).Entries;

        Assert.Equal([ClipboardEntryKind.Text, ClipboardEntryKind.Diduny, ClipboardEntryKind.Image, ClipboardEntryKind.Files], loaded.Select(e => e.Kind));
        Assert.Equal(Guid.Parse("0B6C9A0E-3F1D-4B8E-9C55-2D7E1A3B4C5D"), loaded[0].Id);
        Assert.Equal(new DateTimeOffset(2027, 1, 15, 7, 59, 0, TimeSpan.Zero), loaded[0].Date);
        Assert.Equal("Standup notes\nfor the release", loaded[1].Text);
        Assert.Equal(ClipboardEntryOrigin.Dictated, loaded[1].Origin);
        Assert.Equal(82, loaded[2].PixelWidth);
        Assert.Equal(1834, loaded[2].ImageBytes);
        Assert.Equal(["/tmp/report.pdf", "/tmp/chart.png"], loaded[3].FilePaths!);
        Assert.Equal(["report.pdf", "chart.png"], loaded[3].FileNames);

        // Windows writes the Mac shape: sorted keys, uppercase id, seconds-only date, no null keys.
        var line = loaded[0].ToJsonLine();
        Assert.Equal(
            """{"appName":"Ghostty","bundleID":"com.mitchellh.ghostty","date":"2027-01-15T07:59:00Z","id":"0B6C9A0E-3F1D-4B8E-9C55-2D7E1A3B4C5D","kind":"text","signature":"5f0c1b8c0f4f8d2a0c7a3e2d1b9f8e7d6c5b4a3928170615141312111009080706","text":"ssh deploy@example.com"}""",
            line);
    }

    // MARK: - Pruning

    [Theory]
    [InlineData(ClipboardRetention.Never)]
    [InlineData(ClipboardRetention.OneHour)]
    [InlineData(ClipboardRetention.OneDay)]
    [InlineData(ClipboardRetention.TwoDays)]
    [InlineData(ClipboardRetention.OneWeek)]
    [InlineData(ClipboardRetention.OneMonth)]
    [InlineData(ClipboardRetention.Forever)]
    public void Each_retention_removes_what_is_older_and_keeps_the_rest(ClipboardRetention retention)
    {
        // Ages in seconds, oldest first: 40 days, 10 days, 3 days, 36 h, 2 h, 30 min.
        double[] ages = [40 * 86400, 10 * 86400, 3 * 86400, 36 * 3600, 2 * 3600, 1800];
        foreach (var age in ages)
        {
            store.AddCopiedText($"age {age}", frontmost, Now.AddSeconds(-age));
        }

        Assert.NotNull(store.AddImage(Png(), frontmost, Now.AddSeconds((-41 * 86400) + 1)));

        store.Prune(retention, Now);

        var expectedTexts = ages.Count(age => retention.Interval() is not { } interval || age <= interval.TotalSeconds);
        Assert.Equal(expectedTexts, store.Entries.Count(e => e.Kind == ClipboardEntryKind.Text));
        var keepsAll = retention is ClipboardRetention.Forever or ClipboardRetention.Never;
        Assert.Equal(keepsAll, store.Entries.Any(e => e.Kind == ClipboardEntryKind.Image));
        Assert.Equal(!keepsAll, Files().Count == 0);
        Assert.Equal(Lines(store.Entries), Lines(new ClipboardHistoryStore(Directory).Entries));
    }

    [Fact]
    public void Over_the_size_cap_the_oldest_images_go_first_and_texts_stay()
    {
        var size = Png(shade: 1).Png.Length;
        var capped = new ClipboardHistoryStore(Directory, imageBytesCap: (size * 2) + (size / 2));
        capped.AddCopiedText("old text", frontmost, Now);
        var first = capped.AddImage(Png(shade: 1), frontmost, Now.AddSeconds(1))!;
        var second = capped.AddImage(Png(shade: 2), frontmost, Now.AddSeconds(2))!;
        var third = capped.AddImage(Png(shade: 3), frontmost, Now.AddSeconds(3))!;

        capped.Prune(ClipboardRetention.Forever, Now.AddSeconds(4));

        Assert.Equal([third.Id, second.Id, capped.Entries[^1].Id], capped.Entries.Select(e => e.Id));
        Assert.Equal("old text", capped.Entries[^1].Text);
        Assert.DoesNotContain(first.ImageFile!, Files());
        Assert.Equal(4, Files().Count);
    }

    [Fact]
    public void The_service_prunes_after_a_capture_and_when_asked()
    {
        settings.ClipboardRetention = ClipboardRetention.OneHour;
        CopyText("first");
        Now = Now.AddSeconds(3601);
        CopyText("second");
        Assert.Equal(["second"], Texts);

        Now = Now.AddSeconds(3601);
        service.Prune();
        Assert.Empty(store.Entries);
    }

    [Fact]
    public void A_poll_with_no_change_prunes_once_a_minute()
    {
        settings.ClipboardRetention = ClipboardRetention.OneHour;
        CopyText("first");
        Now = Now.AddSeconds(3601);
        service.Poll();
        Assert.Empty(store.Entries);
    }

    // MARK: - Capture rules

    [Fact]
    public void A_copy_is_recorded_with_the_foreground_app_one_entry_per_copy()
    {
        CopyText("one");
        frontmost = new ClipboardSourceApp("Google Chrome", "chrome.exe");
        CopyText("two");
        service.Poll();

        Assert.Equal(["two", "one"], Texts);
        Assert.Equal(["Google Chrome", "Ghostty"], store.Entries.Select(e => e.AppName));
        Assert.Equal(["chrome.exe", "ghostty.exe"], store.Entries.Select(e => e.BundleId));
        Assert.All(store.Entries, e => Assert.Equal(ClipboardEntryKind.Text, e.Kind));
    }

    [Fact]
    public void What_is_on_the_clipboard_at_the_start_is_not_recorded()
    {
        clipboard.Put(text: "before launch");
        var started = MakeService(store);
        started.Poll();
        Assert.Empty(store.Entries);
    }

    [Fact]
    public void The_same_copy_twice_in_a_row_is_one_entry_and_after_another_copy_it_is_recorded_again()
    {
        CopyText("same");
        CopyText("same");
        Assert.Single(store.Entries);

        CopyText("other");
        CopyText("same");
        Assert.Equal(["same", "other", "same"], Texts);

        clipboard.Put(image: Png());
        service.Poll();
        clipboard.Put(image: Png());
        service.Poll();
        Assert.Single(store.Entries, e => e.Kind == ClipboardEntryKind.Image);
        Assert.Equal(2, Files().Count);
    }

    public static TheoryData<ClipboardMarkers> MarkerCases =>
    [
        new ClipboardMarkers(ExcludeFromMonitor: true, HistoryDisallowed: false, ViewerIgnore: false),
        new ClipboardMarkers(ExcludeFromMonitor: false, HistoryDisallowed: true, ViewerIgnore: false),
        new ClipboardMarkers(ExcludeFromMonitor: false, HistoryDisallowed: false, ViewerIgnore: true),
    ];

    [Theory]
    [MemberData(nameof(MarkerCases))]
    public void Marked_copies_are_skipped(ClipboardMarkers markers)
    {
        clipboard.Put(text: "hunter2", markers: markers);
        service.Poll();
        Assert.Empty(store.Entries);
        // The setting is about apps; the marks are skipped whatever it says.
        settings.ClipboardSkipPasswordManagers = false;
        clipboard.Put(text: "hunter3", markers: markers);
        service.Poll();
        Assert.Empty(store.Entries);
    }

    [Fact]
    public void The_marks_are_the_three_Windows_exclusion_formats()
    {
        Assert.False(ClipboardCapturePolicy.IsMarked(ClipboardMarkers.None));
        Assert.True(ClipboardCapturePolicy.IsMarked(new(true, true, true)));
        Assert.True(ClipboardCapturePolicy.IsPasswordManager("keepass.exe"));
        Assert.True(ClipboardCapturePolicy.IsPasswordManager("1Password.exe"));
        Assert.False(ClipboardCapturePolicy.IsPasswordManager("notepad.exe"));
        Assert.False(ClipboardCapturePolicy.IsPasswordManager(null));
        Assert.Equal(11, ClipboardCapturePolicy.PasswordManagerProcesses.Count);
    }

    [Fact]
    public void Nothing_copied_while_a_password_manager_is_in_front_is_kept_unless_the_setting_is_off()
    {
        frontmost = new ClipboardSourceApp("1Password", "1password.exe");
        CopyText("hunter2");
        Assert.Empty(store.Entries);

        frontmost = new ClipboardSourceApp("Bitwarden", "Bitwarden.exe");
        CopyText("hunter3");
        Assert.Empty(store.Entries);

        settings.ClipboardSkipPasswordManagers = false;
        CopyText("hunter4");
        Assert.Equal(["hunter4"], Texts);
    }

    [Fact]
    public void An_image_is_recorded_unless_Keep_screenshots_is_off()
    {
        clipboard.Put(image: Png(64, 32));
        service.Poll();
        Assert.Equal(ClipboardEntryKind.Image, store.Entries[0].Kind);
        Assert.Equal(64, store.Entries[0].PixelWidth);

        settings.ClipboardKeepScreenshots = false;
        clipboard.Put(image: Png(shade: 9));
        service.Poll();
        Assert.Single(store.Entries);
    }

    [Fact]
    public void Blank_text_and_empty_copies_add_nothing()
    {
        clipboard.Put(text: "  \n");
        service.Poll();
        clipboard.Put();
        service.Poll();
        Assert.Empty(store.Entries);
    }

    [Fact]
    public void A_file_copy_is_one_files_entry_with_paths_only_whatever_text_it_carries()
    {
        string[] paths = [@"C:\tmp\report.pdf", @"C:\tmp\chart.png"];
        clipboard.Put(text: "report.pdf", files: paths);
        service.Poll();
        var entry = Assert.Single(store.Entries);
        Assert.Equal(ClipboardEntryKind.Files, entry.Kind);
        Assert.Equal(paths, entry.FilePaths!);
        Assert.Equal(["report.pdf", "chart.png"], entry.FileNames);
        Assert.Null(entry.Text);
        Assert.Equal("Ghostty", entry.AppName);

        // The same files again in a row are one entry; it survives a reload.
        clipboard.Put(files: paths);
        service.Poll();
        Assert.Single(store.Entries);
        Assert.Equal(Lines(store.Entries), Lines(new ClipboardHistoryStore(Directory).Entries));
    }

    [Fact]
    public void A_file_copy_from_a_password_manager_adds_nothing()
    {
        clipboard.Put(files: []);
        service.Poll();
        frontmost = new ClipboardSourceApp("1Password", "1Password.exe");
        clipboard.Put(files: [@"C:\tmp\a.txt"]);
        service.Poll();
        Assert.Empty(store.Entries);
    }

    [Fact]
    public void Restoring_files_puts_them_back_adds_no_entry_and_skips_files_that_are_gone()
    {
        System.IO.Directory.CreateDirectory(Directory);
        var kept = Path.Combine(Directory, "kept.txt");
        File.WriteAllText(kept, "x");
        var gone = Path.Combine(Directory, "gone.txt");
        clipboard.Put(files: [kept, gone]);
        service.Poll();
        var entry = store.Entries[0];

        CopyText("something else");
        var before = Lines(store.Entries);
        Assert.True(service.CopyToClipboard(entry));
        service.Poll();
        Assert.Equal([kept], clipboard.CurrentFiles);
        Assert.Equal(before, Lines(store.Entries));

        File.Delete(kept);
        Assert.False(service.CopyToClipboard(entry));
    }

    [Fact]
    public void A_service_that_was_not_started_records_nothing()
    {
        var idle = MakeService(store, isActive: false);
        clipboard.Put(text: "one");
        idle.Poll();
        idle.RecordDelivery("dictated", ClipboardEntryOrigin.Dictated, pasted: true);
        Assert.Empty(store.Entries);
    }

    [Fact]
    public void With_Never_nothing_new_is_recorded_what_is_kept_stays_and_another_value_resumes_capture()
    {
        CopyText("kept before");
        store.AddCopiedText("very old", frontmost, Now.AddDays(-400));

        settings.ClipboardRetention = ClipboardRetention.Never;
        service.RetentionChanged();
        Now = Now.AddDays(90);
        CopyText("while off");
        clipboard.Put(image: Png());
        service.Poll();
        service.WithoutCapture(() => clipboard.WriteText("dictated while off"));
        service.RecordDelivery("dictated while off", ClipboardEntryOrigin.Dictated, pasted: true);
        service.Prune();
        service.Poll();
        Assert.Equal(["very old", "kept before"], Texts);
        Assert.Equal(2, new ClipboardHistoryStore(Directory).Entries.Count);

        // Back on: what is on the clipboard at that moment is not recorded.
        clipboard.Put(text: "copied just before");
        settings.ClipboardRetention = ClipboardRetention.Forever;
        service.RetentionChanged();
        service.Poll();
        Assert.Equal(2, store.Entries.Count);
        CopyText("after");
        service.RecordDelivery("dictated after", ClipboardEntryOrigin.Dictated, pasted: true);
        Assert.Equal(["dictated after", "after", "very old", "kept before"], Texts);
    }

    [Fact]
    public void A_change_while_the_copy_is_read_is_not_recorded_as_that_copy()
    {
        clipboard.Put(text: "user copy");
        clipboard.DuringRead = () =>
        {
            service.Suspend();
            clipboard.WriteText("Diduny write");
        };
        service.Poll();
        service.Resume();
        service.Poll();
        Assert.Empty(store.Entries);
    }

    // MARK: - Entries from Diduny

    [Fact]
    public void A_delivery_is_exactly_one_Diduny_entry_and_the_watcher_adds_none()
    {
        frontmost = new ClipboardSourceApp("Telegram", "telegram.exe");
        service.WithoutCapture(() => clipboard.WriteText("Standup notes"));
        service.Poll();
        service.RecordDelivery("Standup notes", ClipboardEntryOrigin.Dictated, pasted: true);
        service.Poll();

        var entry = Assert.Single(store.Entries);
        Assert.Equal(ClipboardEntryKind.Diduny, entry.Kind);
        Assert.Equal(ClipboardEntryOrigin.Dictated, entry.Origin);
        Assert.Equal("Dictated into Telegram", ClipboardTestStrings.Rows.Caption(entry));

        // The same text copied by hand later is its own row.
        CopyText("Standup notes");
        Assert.Equal([ClipboardEntryKind.Text, ClipboardEntryKind.Diduny], store.Entries.Select(e => e.Kind));
    }

    [Fact]
    public void A_dictation_write_with_the_exclusion_formats_adds_no_copied_entry()
    {
        clipboard.Put(text: "dictated", markers: new ClipboardMarkers(true, true, false));
        service.Poll();
        service.RecordDelivery("dictated", ClipboardEntryOrigin.Dictated, pasted: true);
        Assert.Equal([ClipboardEntryKind.Diduny], store.Entries.Select(e => e.Kind));
    }

    [Fact]
    public void A_poll_during_the_suspension_records_nothing_and_nested_suspensions_are_counted()
    {
        service.Suspend();
        service.Suspend();
        clipboard.WriteText("selection");
        service.Poll();
        service.Resume();
        clipboard.WriteText("translation");
        service.Poll();
        clipboard.WriteText("restored clipboard");
        service.Resume();
        service.Poll();
        Assert.Empty(store.Entries);

        CopyText("a real copy");
        Assert.Equal(["a real copy"], Texts);
    }

    [Fact]
    public void A_translation_reads_Translated_into_the_app_and_a_copy_with_no_paste_names_no_app()
    {
        frontmost = new ClipboardSourceApp("Slack", "slack.exe");
        service.RecordDelivery("Thanks", ClipboardEntryOrigin.Translated, pasted: true);
        service.RecordDelivery("Thanks", ClipboardEntryOrigin.Translated, pasted: false);
        service.RecordDelivery("Hello", ClipboardEntryOrigin.Dictated, pasted: false);

        Assert.Equal(["Dictated", "Translated", "Translated into Slack"], store.Entries.Select(ClipboardTestStrings.Rows.Caption));
        Assert.Equal([null, null, "Slack"], store.Entries.Select(e => e.AppName));
    }

    [Fact]
    public void With_Keep_what_Diduny_pastes_off_a_delivery_adds_no_row_of_any_kind()
    {
        settings.ClipboardKeepDidunyPastes = false;
        service.WithoutCapture(() => clipboard.WriteText("Standup notes"));
        service.RecordDelivery("Standup notes", ClipboardEntryOrigin.Dictated, pasted: true);
        service.Poll();
        Assert.Empty(store.Entries);
    }

    // MARK: - Row text (ClipboardPageModel)

    private void SeedPage()
    {
        store.AddCopiedText("bun run test", new("Ghostty", "g"), Now.AddDays(-4));
        store.AddDidunyText("Thanks, see you Friday", ClipboardEntryOrigin.Translated, new("Slack", "s"), Now.AddDays(-1));
        store.AddImage(Png(82, 46), ClipboardSourceApp.Unknown, Now.AddSeconds(-86400 + 60));
        store.AddCopiedText("https://example.com/pull/26", new("Safari", "sf"), Now.AddHours(-1));
        store.AddDidunyText("Standup notes\nfor the release", ClipboardEntryOrigin.Dictated, new("Telegram", "t"), Now.AddMinutes(-10));
        store.AddCopiedText("ssh deploy@example.com", new("Ghostty", "g"), Now.AddMinutes(-1));
    }

    [Fact]
    public void Titles_and_captions_of_each_kind()
    {
        SeedPage();
        var rows = ClipboardTestStrings.Rows;
        Assert.Equal(
            ["ssh deploy@example.com", "Standup notes for the release", "https://example.com/pull/26", "Screenshot, 82 × 46", "Thanks, see you Friday", "bun run test"],
            store.Entries.Select(rows.Title));
        Assert.Equal(
            ["Copied in Ghostty", "Dictated into Telegram", "Copied in Safari", "Screenshot", "Translated into Slack", "Copied in Ghostty"],
            store.Entries.Select(rows.Caption));
        var copiedImage = new ClipboardEntry
        {
            Id = Guid.NewGuid(),
            Date = Now,
            Kind = ClipboardEntryKind.Image,
            AppName = "Safari",
            PixelWidth = 1440,
            PixelHeight = 900,
            Signature = string.Empty,
        };
        Assert.Equal("Image, 1440 × 900", rows.Title(copiedImage));
        Assert.Equal("Copied in Safari", rows.Caption(copiedImage));
    }

    [Fact]
    public void Search_covers_the_full_text_and_the_app_name()
    {
        store.AddCopiedText(new string('x', 5000) + " needle at the end", frontmost, Now);
        SeedPage();
        var palette = new HistoryPaletteModel(service, settings, ClipboardTestStrings.Rows);

        palette.Query = "  GHOSTTY ";
        Assert.Equal(3, palette.Entries.Count);

        palette.Query = "needle at";
        Assert.Single(palette.Entries);

        palette.Query = "telegram";
        Assert.Equal([ClipboardEntryKind.Diduny], palette.Entries.Select(e => e.Kind));

        palette.Query = "screenshot";
        Assert.Equal([ClipboardEntryKind.Image], palette.Entries.Select(e => e.Kind));

        palette.Query = "nothing like this";
        Assert.Empty(palette.Entries);
    }

    [Fact]
    public void Copy_puts_the_full_entry_back_and_adds_no_entry()
    {
        SeedPage();
        var before = Lines(store.Entries);
        var text = store.Entries.First(e => e.Kind == ClipboardEntryKind.Diduny);
        var image = store.Entries.First(e => e.Kind == ClipboardEntryKind.Image);

        Assert.True(service.CopyToClipboard(text));
        service.Poll();
        Assert.Equal(text.Text, clipboard.CurrentText);
        Assert.Equal(before, Lines(store.Entries));

        Assert.True(service.CopyToClipboard(image));
        service.Poll();
        Assert.Equal(store.ImageData(image), clipboard.WrittenPng);
        Assert.Equal(before, Lines(store.Entries));
        Assert.Equal(before, Lines(new ClipboardHistoryStore(Directory).Entries));
    }

    [Fact]
    public void Delete_removes_one_row_and_clear_empties_the_history()
    {
        SeedPage();
        store.Delete(store.Entries[0].Id);
        Assert.Equal(5, store.Entries.Count);

        store.Clear();
        Assert.Empty(store.Entries);
        Assert.Empty(Files());
    }

    [Fact]
    public void A_shorter_Keep_the_clipboard_for_removes_older_rows_at_once()
    {
        SeedPage();
        Assert.Equal(ClipboardRetention.OneWeek, settings.ClipboardRetention);

        settings.ClipboardRetention = ClipboardRetention.OneDay;
        service.RetentionChanged();
        Assert.Equal(5, store.Entries.Count);

        settings.ClipboardRetention = ClipboardRetention.OneHour;
        service.RetentionChanged();
        Assert.Equal(3, store.Entries.Count);
    }

    // MARK: - Settings

    [Fact]
    public void The_list_shows_ten_rows_unless_the_setting_says_otherwise()
    {
        Assert.Equal(10, settings.ClipboardMenuVisibleRows);
        settings.ClipboardMenuVisibleRows = 15;
        Assert.Equal(15, settings.ClipboardMenuVisibleRows);
    }

    [Fact]
    public void Defaults_are_one_week_and_the_three_switches_on()
    {
        Assert.Equal(ClipboardRetention.OneWeek, settings.ClipboardRetention);
        Assert.True(settings.ClipboardKeepScreenshots);
        Assert.True(settings.ClipboardKeepDidunyPastes);
        Assert.True(settings.ClipboardSkipPasswordManagers);
        Assert.Equal(["never", "oneHour", "oneDay", "twoDays", "oneWeek", "oneMonth", "forever"], ClipboardRetentionExtensions.All.Select(r => r.RawValue()));
        Assert.Equal(TimeSpan.FromDays(30), ClipboardRetention.OneMonth.Interval());
    }

    [Fact]
    public void Every_key_starts_with_clipboard_and_the_setters_write_nothing_else()
    {
        var before = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(root, "settings.json")))!.AsObject().Select(p => p.Key).ToHashSet();
        settings.ClipboardRetention = ClipboardRetention.Forever;
        settings.ClipboardKeepScreenshots = false;
        settings.ClipboardKeepDidunyPastes = false;
        settings.ClipboardSkipPasswordManagers = false;
        settings.ClipboardMenuVisibleRows = 5;

        var written = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(root, "settings.json")))!.AsObject()
            .Select(p => p.Key).Where(k => !before.Contains(k)).ToHashSet();
        Assert.Equal(
            new HashSet<string> { "clipboard.retention", "clipboard.keepScreenshots", "clipboard.keepDidunyPastes", "clipboard.skipPasswordManagers", "clipboard.menuVisibleRows" },
            written);
        Assert.Equal(ClipboardRetention.Forever, settings.ClipboardRetention);
        Assert.False(settings.ClipboardKeepScreenshots);
        Assert.False(settings.ClipboardKeepDidunyPastes);
        Assert.False(settings.ClipboardSkipPasswordManagers);
        Assert.Equal(5, settings.ClipboardMenuVisibleRows);
    }

    // MARK: - List rows (ClipboardMenuRow)

    private ClipboardEntry Entry(ClipboardEntryKind kind, string? text = null, string[]? paths = null, string? app = "Ghostty", DateTimeOffset? date = null) =>
        new() { Id = Guid.NewGuid(), Date = date ?? Now, Kind = kind, AppName = app, Text = text, FilePaths = paths, Signature = string.Empty };

    [Fact]
    public void A_row_is_the_first_line_whitespace_collapsed_cut_at_50_characters()
    {
        var rows = ClipboardTestStrings.Rows;
        Assert.Equal("hello big", rows.RowTitle(Entry(ClipboardEntryKind.Text, "  \n\n  hello \t  big\n world\nsecond line")));
        Assert.Equal("short", rows.RowTitle(Entry(ClipboardEntryKind.Text, "short")));

        var exact = new string('a', 50);
        Assert.Equal(exact, rows.RowTitle(Entry(ClipboardEntryKind.Text, exact)));
        var cut = rows.RowTitle(Entry(ClipboardEntryKind.Text, exact + "b"));
        Assert.Equal(new string('a', 49) + "…", cut);
        Assert.Equal(50, cut.Length);
    }

    [Fact]
    public void A_row_names_an_image_by_its_size_and_files_by_their_names()
    {
        var rows = ClipboardTestStrings.Rows;
        var image = Entry(ClipboardEntryKind.Image) with { PixelWidth = 1440, PixelHeight = 900 };
        Assert.Equal("Image, 1440 × 900", rows.RowTitle(image));
        Assert.Equal("Screenshot, 1440 × 900", rows.RowTitle(image with { AppName = null }));

        Assert.Equal("report.pdf", rows.RowTitle(Entry(ClipboardEntryKind.Files, paths: [@"C:\a\report.pdf"])));
        Assert.Equal("3 files: a.pdf, b.png, c.txt", rows.RowTitle(Entry(ClipboardEntryKind.Files, paths: [@"C:\a\a.pdf", @"C:\b\b.png", @"C:\c\c.txt"])));
        var many = Enumerable.Range(1, 12).Select(i => $@"C:\x\document-{i}.pdf").ToArray();
        var title = rows.RowTitle(Entry(ClipboardEntryKind.Files, paths: many));
        Assert.Equal(50, title.Length);
        Assert.StartsWith("12 files: document-1.pdf", title, StringComparison.Ordinal);
        Assert.EndsWith("…", title, StringComparison.Ordinal);
    }

    [Fact]
    public void The_second_line_is_the_source_and_the_time_and_an_earlier_day_adds_the_date()
    {
        var rows = ClipboardTestStrings.Rows;
        var utc = TimeZoneInfo.Utc;
        var en = CultureInfo.GetCultureInfo("en-US");
        var today = rows.RowSubtitle(Entry(ClipboardEntryKind.Text, "x"), true, Now, utc, en);
        Assert.Equal("Copied in Ghostty · " + Now.UtcDateTime.ToString("h:mm tt", en), today);

        var old = rows.RowSubtitle(Entry(ClipboardEntryKind.Text, "x", date: Now.AddDays(-3)), true, Now, utc, en);
        Assert.StartsWith("Copied in Ghostty · ", old, StringComparison.Ordinal);
        Assert.DoesNotContain(Now.AddDays(-3).UtcDateTime.ToString("MMM", en), old, StringComparison.Ordinal);

        var kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var evening = new DateTimeOffset(2026, 11, 19, 21, 54, 0, kyiv.GetUtcOffset(new DateTime(2026, 11, 19)));
        var nextDay = evening.AddHours(11);
        Assert.Equal("19.11 21:54", ClipboardRowText.Time(evening, nextDay, kyiv, CultureInfo.GetCultureInfo("uk-UA")));

        var dictated = Entry(ClipboardEntryKind.Diduny, "x", app: null);
        Assert.StartsWith("Dictated · ", rows.RowSubtitle(dictated, true, Now, utc, en), StringComparison.Ordinal);
    }

    [Fact]
    public void A_files_row_is_disabled_and_says_so_only_when_none_of_its_files_exist()
    {
        var rows = ClipboardTestStrings.Rows;
        var files = Entry(ClipboardEntryKind.Files, paths: [@"C:\a\here.txt", @"C:\a\gone.txt"]);
        Assert.True(ClipboardRowText.IsAvailable(files, p => p == @"C:\a\here.txt"));
        Assert.False(ClipboardRowText.IsAvailable(files, _ => false));
        Assert.Equal("Moved or deleted", rows.RowSubtitle(files, false, Now, TimeZoneInfo.Utc, CultureInfo.InvariantCulture));
        Assert.True(ClipboardRowText.IsAvailable(Entry(ClipboardEntryKind.Text, "x"), _ => false));
    }

    // MARK: - Clipboard history window (HistoryPaletteModel)

    /// <summary>Three copies, the newest first: "gamma" (Notepad), "beta" (Ghostty), "alpha" (Ghostty).</summary>
    private HistoryPaletteModel MakePalette()
    {
        CopyText("alpha");
        Now = Now.AddSeconds(1);
        CopyText("beta");
        Now = Now.AddSeconds(1);
        frontmost = new ClipboardSourceApp("Notepad", "notepad.exe");
        CopyText("gamma");
        return new HistoryPaletteModel(service, settings, ClipboardTestStrings.Rows);
    }

    [Fact]
    public void The_window_lists_the_history_newest_first_and_the_search_reads_the_text_and_the_app()
    {
        var palette = MakePalette();
        Assert.Equal(["gamma", "beta", "alpha"], palette.Entries.Select(e => e.Text));

        palette.Query = "  ALP ";
        Assert.Equal(["alpha"], palette.Entries.Select(e => e.Text));
        palette.Query = "ghostty";
        Assert.Equal(["beta", "alpha"], palette.Entries.Select(e => e.Text));
        palette.Query = "nothing like this";
        Assert.Empty(palette.Entries);
        Assert.Null(palette.Selected);
    }

    [Fact]
    public void Down_and_Up_move_the_selection_and_stop_at_both_ends_and_a_new_search_selects_the_first_row()
    {
        var palette = MakePalette();
        Assert.Equal("gamma", palette.Selected?.Text);
        palette.MoveSelection(-1);
        Assert.Equal("gamma", palette.Selected?.Text);
        palette.MoveSelection(1);
        Assert.Equal("beta", palette.Selected?.Text);
        palette.MoveSelection(1);
        palette.MoveSelection(1);
        Assert.Equal("alpha", palette.Selected?.Text);
        palette.MoveSelection(-1);
        Assert.Equal("beta", palette.Selected?.Text);

        palette.Query = "a";
        Assert.Equal("gamma", palette.Selected?.Text);
    }

    [Fact]
    public void Enter_puts_the_selected_entry_on_the_clipboard_adds_no_entry_and_asks_for_the_paste_once()
    {
        var palette = MakePalette();
        var picks = 0;
        palette.Picked = () => picks++;
        palette.MoveSelection(1);

        palette.PickSelected();
        service.Poll();

        Assert.Equal("beta", clipboard.CurrentText);
        Assert.Equal(1, picks);
        Assert.Equal(["gamma", "beta", "alpha"], Texts);
    }

    [Fact]
    public void Enter_with_no_row_or_on_files_that_are_all_gone_does_nothing()
    {
        var palette = MakePalette();
        var picks = 0;
        palette.Picked = () => picks++;

        palette.Query = "nothing like this";
        palette.PickSelected();
        Assert.Equal(0, picks);
        Assert.Equal("gamma", clipboard.CurrentText);

        palette.Query = string.Empty;
        var gone = store.AddFiles([@"C:\nonexistent\gone.txt"], frontmost, Now.AddSeconds(1))!;
        palette.Pick(gone);
        Assert.Equal(0, picks);
        Assert.Equal("gamma", clipboard.CurrentText);
    }

    [Fact]
    public void History_off_the_window_says_so_and_still_lists_what_is_kept_and_the_row_count_follows_the_setting()
    {
        var palette = MakePalette();
        Assert.False(palette.IsOff);
        Assert.Equal(10, palette.VisibleRows);

        settings.ClipboardRetention = ClipboardRetention.Never;
        settings.ClipboardMenuVisibleRows = 5;
        Assert.True(palette.IsOff);
        Assert.Equal(5, palette.VisibleRows);
        Assert.Equal(3, palette.Entries.Count);
    }
}
