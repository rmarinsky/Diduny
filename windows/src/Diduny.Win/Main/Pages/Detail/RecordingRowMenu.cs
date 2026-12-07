using Diduny.Win.Core.Library.Versions;
using Diduny.Win.Core.Presentation;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Diduny.Win.Main.Pages.Detail;

// Port of: RecordingsLibraryView row context menu (Diduny/Features/RecordingsLibrary/RecordingsLibraryView.swift),
// spec 12 section 9.4. Mac order: recovery items when needed, separator; "Transcribe" / "Transcribe Again…";
// separator; "Copy Text" (only with a transcript); separator; "Delete…".
/// <summary>
/// The row context menu items of stream D. Stream C's <c>RecordingsPage.AddRowMenuItems</c> (right click, Shift+F10
/// and the Menu key on a row) calls <see cref="AddRowMenuItems"/>.
/// </summary>
internal static class RecordingRowMenu
{
    public static void AddRowMenuItems(RecordingsPage page, MenuFlyout menu, RecordingRowItem item)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(menu);
        ArgumentNullException.ThrowIfNull(item);
        var s = page.Strings;
        if (item.Status == RecordingRowStatus.NeedsRecovery)
        {
            menu.Items.Add(Item(s["Row_ProcessRecovery"], "recordings.row.menu.processRecovery", () => _ = page.ProcessAsync(item)));
            menu.Items.Add(Item(s["Row_SaveAudioOnly"], "recordings.row.menu.saveAudio", () => _ = page.SaveAudioOnlyAsync(item)));
            menu.Items.Add(Item(s["Row_Discard"], "recordings.row.menu.discard", () => _ = page.ConfirmDiscardAsync(item)));
            menu.Items.Add(new MenuFlyoutSeparator());
        }

        var canTranscribe = item.Status is not (RecordingRowStatus.Recording or RecordingRowStatus.NeedsRecovery or RecordingRowStatus.Processing)
            && item.HasPlayableAudio;
        var hasText = !string.IsNullOrEmpty(item.TranscriptText);
        var transcribe = Item(hasText ? s["Transcribe_AgainMenu"] : s["Row_Transcribe"], "recordings.row.menu.transcribe", () =>
        {
            RecordingDetailView.RequestChooser(item.Id);
            page.OpenDetail(item.Id);
        });
        transcribe.IsEnabled = canTranscribe;
        menu.Items.Add(transcribe);
        if (hasText)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(Item(s["Transcribe_CopyText"], "recordings.row.menu.copy", () => CopyText(page, item)));
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        var delete = Item(s["Transcribe_DeleteMenu"], "recordings.row.menu.delete", () => _ = page.ConfirmDeleteAsync([item]));
        delete.IsEnabled = RecordingRowRules.CanDelete(item);
        menu.Items.Add(delete);
    }

    /// <summary>Copy Text: the current transcript; dictation text cleaned, meeting text raw.</summary>
    private static void CopyText(RecordingsPage page, RecordingRowItem item)
    {
        if (page.Services.RecordingTools?.Find(item.Id) is { } recording && new RecordingVersions(recording).Current is { } current)
        {
            page.Services.Clipboard.SetText(RecordingCopyText.Prepare(current.DisplayText, recording.Type));
        }
        else
        {
            page.Copy(item);
        }
    }

    private static MenuFlyoutItem Item(string text, string id, Action action)
    {
        var item = new MenuFlyoutItem { Text = text };
        AutomationProperties.SetAutomationId(item, id);
        item.Click += (_, _) => action();
        return item;
    }
}
