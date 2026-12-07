using System.Globalization;
using Diduny.Win.Core.Clipboard;
using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Settings;
using Diduny.Win.Main;
using Diduny.Win.Main.Pages;
using Diduny.Win.Native.Clipboard;
using Diduny.Win.Native.Shell;

namespace Diduny.Win.Services;

/// <summary>
/// P7 E (spec 12 sections 10 and 11): the Clipboard and Notes pages, the tray "Notes" item and "Clipboard" submenu.
/// Port of: StatusMenuBuilder clipboard and notes items (Diduny/Features/MenuBar/MenuBarContentView.swift:144-149, 373-398).
/// </summary>
public sealed partial class AppHost
{
    private ClipboardPage? clipboardPage;

    private bool IsCapturingForNotes =>
        meeting?.IsActive == true || DictationState == DictationState.Recording || TranslationState == DictationState.Recording;

    private void UseNotesAndClipboardPages(DictationComposition composition)
    {
        if (mainWindow is null)
        {
            return;
        }

        if (clipboardHistory is { } history)
        {
            var (store, service) = ClipboardPageSource(history);
            clipboardPage = new ClipboardPage(store, service, settings, strings);
            clipboardPage.OpenSettingsRequested += () => ShowSection(MainSection.General);
            mainWindow.SetPage(MainSection.Clipboard, clipboardPage);
        }

        notes = new NotesComposition(dispatcher, paths, AppInfo.Channel, settings, strings, composition.Library, () => IsCapturingForNotes, ShowToast);
        notes.OpenRecordingRequested += (id, seconds) =>
        {
            ShowSection(MainSection.Recordings);
            mainWindow?.RecordingsPage?.OpenDetail(id);
            if (seconds is { } from && notes?.Find(id) is { } recording)
            {
                mainWindow?.RecordingsPage?.PlayFrom(RecordingRowMapper.ToRow(recording, hasPlayableAudio: true), from);
            }
        };
        notes.OpenRecordingsRequested += () => ShowSection(MainSection.Recordings);
        var notesPage = new NotesPage(notes);
        // The Meetings page Notes tab hosts the settings (spec 12 sections 3.6, 11.4); Notes › Settings opens it.
        var meetingsPage = mainWindow.MeetingsPage;
        meetingsPage?.UseNotes(notes);
        notes.OpenSettingsRequested += () =>
        {
            if (meetingsPage is not null)
            {
                meetingsPage.ShowNotesTab();
                ShowSection(MainSection.Meetings);
            }
            else
            {
                notesPage.ShowSettings(true);
                ShowSection(MainSection.Notes);
            }
        };
        mainWindow.SetPage(MainSection.Notes, notesPage);
    }

    /// <summary>The live store, or (DEV and TEST builds) <c>--ui-testing-clipboard=sample|empty</c>: a fixed history in a temporary folder.</summary>
    private (ClipboardHistoryStore Store, ClipboardHistoryService Service) ClipboardPageSource(ClipboardHistoryComposition history)
    {
        var sample = AppInfo.Channel.AllowsEndpointOverride()
            ? args.FirstOrDefault(a => a.StartsWith("--ui-testing-clipboard=", StringComparison.Ordinal))?["--ui-testing-clipboard=".Length..]
            : null;
        if (sample is null)
        {
            return (history.Store, history.Service);
        }

        var store = ClipboardSample.MakeStore(empty: sample == "empty");
        return (store, new ClipboardHistoryService(store, new WindowsClipboardSource(), settings, WindowsClipboardSource.ForegroundApp));
    }

    private void ShowClipboardPage()
    {
        clipboardPage?.Reset();
        ShowSection(MainSection.Clipboard);
    }

    /// <summary>"Notes", then "Clipboard" with its submenu (Q25: the newest rows, then "Show All N Items").</summary>
    private List<TrayMenuItem> TrayNotesAndClipboardItems()
    {
        // Dynamic text: "&" would be an access key in a Win32 menu.
        static string Plain(string text) => text.Replace("&", "&&", StringComparison.Ordinal);

        var items = new List<TrayMenuItem>();
        if (notes is not null)
        {
            items.Add(new(CmdNotes, strings["Tray_Notes"]));
        }

        trayClipboardRows.Clear();
        if (clipboardHistory is not { } history)
        {
            return items;
        }

        var (isOff, rows, total) = ClipboardTrayList.Build(history.Store.Entries, settings.ClipboardRetention, settings.ClipboardMenuVisibleRows);
        var children = new List<TrayMenuItem>();
        if (isOff)
        {
            children.Add(new(0, strings["Clipboard_Off"], Enabled: false));
        }
        else if (rows.Count == 0)
        {
            children.Add(new(0, strings["Clipboard_NothingCopied"], Enabled: false));
        }
        else
        {
            var text = new ClipboardRowText(key => strings[key]);
            var culture = CultureInfo.GetCultureInfo(strings.Language);
            var now = DateTimeOffset.Now;
            foreach (var entry in rows.Take((int)(CmdWorkBase - CmdClipboardBase)))
            {
                var available = ClipboardRowText.IsAvailable(entry, File.Exists);
                var line = Plain(text.RowTitle(entry)) + "\t" + Plain(text.RowSubtitle(entry, available, now, TimeZoneInfo.Local, culture));
                children.Add(new(CmdClipboardBase + (uint)trayClipboardRows.Count, line, available));
                trayClipboardRows.Add(entry);
            }

            children.Add(TrayMenuItem.Separator);
            children.Add(new(CmdClipboardShowAll, strings.Format("Clipboard_ShowAll", total)));
        }

        items.Add(new(0, strings["Tray_Clipboard"]) { Children = children });
        return items;
    }

    /// <summary>Back on the clipboard without a new entry (capture suspended); the menu closes, no paste.</summary>
    private void CopyTrayClipboardRow(ClipboardEntry entry)
    {
        var copied = clipboardHistory?.Service.CopyToClipboard(entry) == true;
        Log.Clipboard.Info($"tray copy kind={entry.Kind} ok={copied}");
    }
}

/// <summary>Port of: ClipboardUITestSample (Diduny/Features/Clipboard/ClipboardUITestSample.swift), DEV and TEST builds.</summary>
internal static class ClipboardSample
{
    // A 1 × 1 PNG: the page shows the thumbnail box (no thumbnail is stored for the sample).
    private static readonly byte[] Pixel = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8/5+hHgAHggJ/PchI7wAAAABJRU5ErkJggg==");

    public static ClipboardHistoryStore MakeStore(bool empty)
    {
        var store = new ClipboardHistoryStore(Path.Combine(Path.GetTempPath(), "DidunyClipboardSample-" + Guid.NewGuid().ToString("N")));
        if (empty)
        {
            return store;
        }

        var now = DateTimeOffset.Now;
        DateTimeOffset At(double minutesAgo) => now.AddMinutes(-minutesAgo);
        static ClipboardSourceApp App(string name) => new(name, "sample." + name);

        store.AddCopiedText("bun run test --filter short-links", App("Windows Terminal"), At(60 * 26));
        store.AddDidunyText("Thanks, I will send the proposal by Friday.", ClipboardEntryOrigin.Translated, App("Slack"), At(60 * 25));
        store.AddImage(Picture(820, 460, 1), ClipboardSourceApp.Unknown, At(60 * 24.5));
        store.AddCopiedText("https://example.com/pull/26", App("Edge"), At(47));
        store.AddDidunyText(
            "Standup notes for the release: the short link fix is merged, the event page goes out on Thursday.",
            ClipboardEntryOrigin.Dictated,
            App("Telegram"),
            At(11));
        store.AddImage(Picture(1440, 900, 2), App("Edge"), At(4));
        store.AddCopiedText("ssh deploy@example.com", App("Windows Terminal"), At(1));
        return store;
    }

    // The signature is a hash of the bytes: a trailing byte keeps the two sample images apart.
    private static ClipboardImage Picture(int width, int height, byte tag) => new([.. Pixel, tag], null, width, height);
}
