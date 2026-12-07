using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Notes;
using Diduny.Win.Main.Controls;
using Diduny.Win.Native.Clipboard;
using Diduny.Win.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// P7 E. Port of: NoteActions, NoteBody, TimeLink, ActionItemRow, TemplateMenu (Diduny/Features/Notes/NotesViews.swift):
/// the parts the Notes page and the detail's notes block share.
/// </summary>
internal static class NotesViews
{
    /// <summary>"Copy" and "More" (Write again, Write again as, Save as Markdown…, Delete the notes).</summary>
    public static StackPanel Actions(NotesComposition notes, RecordingNote note, string title, XamlRoot? root)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var copy = new Button { Content = notes.Text("Notes_Copy"), Style = Style("ChipButtonStyle") };
        AutomationProperties.SetAutomationId(copy, "notes.copy");
        copy.Click += (_, _) =>
        {
            // Copy = the Markdown without the "#" title (Mac NoteActions).
            var ok = ClipboardWriter.SetText(notes.Markdown(note), excludeFromHistory: false);
            Log.Ui.Info($"notes copy ok={ok}");
        };
        panel.Children.Add(copy);

        var more = new MenuFlyout();
        var again = new MenuFlyoutItem { Text = notes.Text("Notes_WriteAgain") };
        again.Click += (_, _) => notes.Service.Write(note.RecordingId, note.Template);
        more.Items.Add(again);
        var againAs = new MenuFlyoutSubItem { Text = notes.Text("Notes_WriteAgainAs") };
        foreach (var template in Enum.GetValues<NotesTemplate>())
        {
            var item = new MenuFlyoutItem { Text = notes.TemplateLabel(template) };
            item.Click += (_, _) => notes.Service.Write(note.RecordingId, template);
            againAs.Items.Add(item);
        }

        more.Items.Add(againAs);
        var save = new MenuFlyoutItem { Text = notes.Text("Notes_SaveMarkdown") };
        save.Click += async (_, _) => await SaveMarkdownAsync(notes, note, title, root);
        more.Items.Add(save);
        more.Items.Add(new MenuFlyoutSeparator());
        var delete = new MenuFlyoutItem { Text = notes.Text("Notes_Delete") };
        // As the Mac: no confirm.
        delete.Click += (_, _) => notes.Store.Delete(note.RecordingId);
        more.Items.Add(delete);
        var moreButton = new Button { Content = notes.Text("Notes_More"), Style = Style("ChipButtonStyle"), Flyout = more };
        AutomationProperties.SetAutomationId(moreButton, "notes.more");
        panel.Children.Add(moreButton);
        return panel;
    }

    /// <summary>"Template ▾": writes the notes for one recording with another template.</summary>
    public static Button TemplateMenu(NotesComposition notes, Guid recordingId)
    {
        var menu = new MenuFlyout();
        foreach (var template in Enum.GetValues<NotesTemplate>())
        {
            var item = new MenuFlyoutItem { Text = notes.TemplateLabel(template) };
            item.Click += (_, _) => notes.Service.Write(recordingId, template);
            menu.Items.Add(item);
        }

        var button = new Button { Content = notes.Text("Notes_Template"), Style = Style("ChipButtonStyle"), Flyout = menu };
        AutomationProperties.SetAutomationId(button, "notes.template");
        return button;
    }

    /// <summary>
    /// The save dialog, default <c>&lt;title&gt;.md</c> ("/" and the other characters Windows does not allow → "-"),
    /// "# title" then the Mac sections, UTF-8.
    /// </summary>
    public static async Task SaveMarkdownAsync(NotesComposition notes, RecordingNote note, string title, XamlRoot? root)
    {
        if (root is null)
        {
            return;
        }

        var invalid = Path.GetInvalidFileNameChars();
        var name = new string([.. title.Select(c => c == '/' || invalid.Contains(c) ? '-' : c)]);
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(root.ContentIslandEnvironment.AppWindowId)
        {
            SuggestedFileName = name,
        };
        picker.FileTypeChoices.Add("Markdown", [".md"]);
        try
        {
            if (await picker.PickSaveFileAsync() is { } result)
            {
                await File.WriteAllTextAsync(result.Path, "# " + title + "\n\n" + notes.Markdown(note));
                Log.Ui.Info($"notes saved as markdown");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Log.Ui.Warning($"notes markdown save failed {Log.Error(ex)}");
        }
    }

    /// <summary>Port of: NoteBody: summary, the lists with their times, action items, additions, removed items, footer.</summary>
    public static StackPanel Body(NotesComposition notes, RecordingNote note, Recording recording)
    {
        var body = new StackPanel { Spacing = 16 };
        if (!string.IsNullOrEmpty(note.Summary))
        {
            body.Children.Add(Selectable(note.Summary));
        }

        AddList(body, notes, recording, notes.Text(NotesKinds.Key(NotesSection.Topics)), (note.Topics ?? []).Select(t => (t, string.Empty)));
        AddList(body, notes, recording, notes.Text("Notes_Points"), note.Points.Select(p => (p, string.Empty)));
        AddList(body, notes, recording, notes.Text(NotesKinds.Key(NotesSection.Decisions)), note.Decisions.Select(d => (d.Text, d.Time)));
        if (note.ActionItems.Count > 0)
        {
            var group = new StackPanel { Spacing = 4 };
            group.Children.Add(Heading(notes.Text(NotesKinds.Key(NotesSection.ActionItems))));
            foreach (var item in note.ActionItems)
            {
                group.Children.Add(ActionItemRow(notes, item, note.Id, recording, note.UnknownNames?.Contains(item.Owner) == true));
            }

            body.Children.Add(group);
        }

        AddList(body, notes, recording, notes.Text(NotesKinds.Key(NotesSection.OpenQuestions)), note.OpenQuestions.Select(q => (q, string.Empty)));
        foreach (var addition in note.Additions ?? [])
        {
            var group = new StackPanel { Spacing = 4 };
            group.Children.Add(Heading(notes.Format("Notes_AddedBy", addition.Author, notes.DateTimeText(addition.AddedAt))));
            group.Children.Add(Selectable(addition.Text));
            body.Children.Add(group);
        }

        if (note.RemovedItems is { Count: > 0 } removed)
        {
            var group = new StackPanel { Spacing = 4 };
            var list = new StackPanel { Spacing = 2, Visibility = Visibility.Collapsed };
            foreach (var text in removed)
            {
                list.Children.Add(new TextBlock { Text = text, Style = Style("MetaTextStyle"), TextWrapping = TextWrapping.Wrap, TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough });
            }

            var toggle = new HyperlinkButton { Content = notes.Format("Notes_ShowRemoved", removed.Count), Padding = new Thickness(0) };
            toggle.Click += (_, _) =>
            {
                var show = list.Visibility == Visibility.Collapsed;
                list.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                toggle.Content = show ? notes.Text("Notes_HideRemoved") : notes.Format("Notes_ShowRemoved", removed.Count);
            };
            group.Children.Add(toggle);
            group.Children.Add(list);
            body.Children.Add(group);
        }

        if (notes.Store.LastError is { } error)
        {
            body.Children.Add(ErrorText(notes.StoreErrorText(error)));
        }

        var footer = notes.Format("Notes_Footer", notes.TemplateLabel(note.Template), note.Writer, notes.DateTimeText(note.CreatedAt));
        if (note.UnknownNames is { Count: > 0 } names)
        {
            footer += " " + notes.Format("Notes_CheckNames", string.Join(", ", names));
        }

        body.Children.Add(Meta(footer + " " + notes.Text("Notes_ModelWarning")));
        return body;
    }

    /// <summary>Port of: ActionItemRow: checkbox (saved to notes.json), "owner: task, deadline", the time link.</summary>
    public static Grid ActionItemRow(NotesComposition notes, NoteActionItem item, Guid noteId, Recording? recording, bool unknownOwner = false)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var owner = string.IsNullOrEmpty(item.Owner) ? notes.Text("Notes_NoOwner") : item.Owner;
        var rest = string.IsNullOrEmpty(item.Deadline) ? item.Task : $"{item.Task}, {item.Deadline}";
        var label = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = Style("BodyTextStyle") };
        var ownerRun = new Microsoft.UI.Xaml.Documents.Run { Text = owner };
        if (unknownOwner)
        {
            ownerRun.TextDecorations = Windows.UI.Text.TextDecorations.Underline;
        }

        label.Inlines.Add(ownerRun);
        label.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = ": " + rest });
        if (item.Done)
        {
            label.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
            label.Loaded += (_, _) => label.Foreground = ThemeBrushes.Get(label, "SecondaryTextBrush");
        }

        var check = new CheckBox { Content = label, IsChecked = item.Done, MinWidth = 0 };
        AutomationProperties.SetName(check, owner + ": " + rest);
        if (unknownOwner)
        {
            ToolTipService.SetToolTip(check, notes.Text("Notes_UnknownOwner"));
        }

        check.Click += (_, _) => notes.Store.SetDone(check.IsChecked == true, item.Id, noteId);
        grid.Children.Add(check);
        if (recording is not null && TimeLink(notes, item.Time, recording) is { } link)
        {
            Grid.SetColumn(link, 1);
            grid.Children.Add(link);
        }

        return grid;
    }

    /// <summary>Port of: TimeLink: a transcript time; clicking it opens the recording and plays it from there.</summary>
    public static HyperlinkButton? TimeLink(NotesComposition notes, string time, Recording recording)
    {
        if (string.IsNullOrEmpty(time))
        {
            return null;
        }

        var link = new HyperlinkButton { Content = time, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetName(link, notes.Format("Notes_PlayFrom", time));
        ToolTipService.SetToolTip(link, notes.Format("Notes_PlayFrom", time));
        link.IsEnabled = File.Exists(notes.AudioPath(recording));
        link.Click += (_, _) =>
        {
            if (NotesTranscript.Seconds(time) is { } seconds)
            {
                notes.OpenRecording(recording.Id, seconds);
            }
        };
        return link;
    }

    public static TextBlock Heading(string text) => new() { Text = text, Style = Style("BodyTextStyle"), FontWeight = FontWeights.SemiBold };

    public static TextBlock Selectable(string text) => new() { Text = text, Style = Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };

    public static TextBlock ErrorText(string text)
    {
        var block = new TextBlock { Text = text, Style = Style("MetaTextStyle"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        block.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.IndianRed);
        return block;
    }

    /// <summary>A small spinner with a line of text (writing, checking).</summary>
    public static StackPanel Progress(string text)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.Add(new ProgressRing { IsActive = true, Width = 16, Height = 16 });
        var line = Meta(text);
        line.VerticalAlignment = VerticalAlignment.Center;
        panel.Children.Add(line);
        return panel;
    }

    private static void AddList(StackPanel body, NotesComposition notes, Recording recording, string title, IEnumerable<(string Text, string Time)> rows)
    {
        var list = rows.ToList();
        if (list.Count == 0)
        {
            return;
        }

        var group = new StackPanel { Spacing = 4 };
        group.Children.Add(Heading(title));
        foreach (var (text, time) in list)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var bullet = Meta("•", wrap: false);
            row.Children.Add(bullet);
            var line = Selectable(text);
            Grid.SetColumn(line, 1);
            row.Children.Add(line);
            if (TimeLink(notes, time, recording) is { } link)
            {
                Grid.SetColumn(link, 2);
                row.Children.Add(link);
            }

            group.Children.Add(row);
        }

        body.Children.Add(group);
    }
}
