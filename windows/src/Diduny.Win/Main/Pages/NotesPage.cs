using Diduny.Win.Core.Library;
using Diduny.Win.Core.Notes;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// P7 E. Port of: NotesView, NotesEmptyState, BackfillBar (Diduny/Features/Notes/NotesViews.swift), spec 12 section 11.4.
/// Title "Notes" with Settings, the running job, the backfill bar, "Notes | Action items", "Search notes"; the 280 epx
/// list (waiting or failed backfill rows first, then newest recording first) and the selected note.
/// <para>Settings: until the Meetings page has its Notes tab (Stream A), "Settings" shows <see cref="NotesSettingsPage"/>
/// here with a back button. At integration it opens Meetings › Notes, which hosts <c>new NotesSettingsPage(notes, embedded: true)</c>.</para>
/// <para>The work strip shows the notes job only: the transcription board (ProcessingBoard) is not passed to this page.</para>
/// </summary>
public sealed partial class NotesPage : UserControl
{
    private readonly NotesComposition notes;
    private readonly DispatcherQueue dispatcher;
    private readonly ScrollViewer root;
    private readonly StackPanel column;
    private readonly StackPanel body = new() { Spacing = 12 };
    private readonly TextBox search;
    private readonly SegmentedControl tabs = new();
    private readonly Grid toolbar = new() { ColumnSpacing = 12 };
    private bool actionItemsTab;
    private Guid? selection;
    private bool showingSettings;
    private bool reloadQueued;

    public NotesPage(NotesComposition notes)
    {
        this.notes = notes;
        dispatcher = DispatcherQueue.GetForCurrentThread();
        AutomationProperties.SetName(this, notes.Text("Section_Notes"));
        (root, column) = Page(notes.Text("Section_Notes"), notes.Text("Notes_PageSubtitle"), "section.notes");
        var title = column.Children[0];
        var subtitle = column.Children[1];
        column.Children.Clear();
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel();
        titles.Children.Add(title);
        titles.Children.Add(subtitle);
        header.Children.Add(titles);
        var settings = new Button { Content = notes.Text("Notes_Settings"), Style = Style("ChipButtonStyle"), VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetAutomationId(settings, "notes.settings");
        settings.Click += (_, _) => notes.OpenSettings();
        Grid.SetColumn(settings, 1);
        header.Children.Add(settings);
        column.Children.Add(header);
        column.MaxWidth = double.PositiveInfinity;

        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        tabs.SetItems(notes.Text("Notes_Show"), [notes.Text("Section_Notes"), notes.Text(NotesKinds.Key(NotesSection.ActionItems))]);
        tabs.SelectedIndex = 0;
        tabs.SelectionChanged += index =>
        {
            actionItemsTab = index == 1;
            Rebuild();
        };
        AutomationProperties.SetAutomationId(tabs, "notes.tabs");
        toolbar.Children.Add(tabs);
        search = new TextBox { PlaceholderText = notes.Text("Notes_SearchPlaceholder") };
        AutomationProperties.SetName(search, notes.Text("Notes_Search"));
        AutomationProperties.SetAutomationId(search, "notes.search");
        search.TextChanged += (_, _) => Rebuild();
        Grid.SetColumn(search, 2);
        toolbar.Children.Add(search);
        column.Children.Add(body);

        notes.Service.Changed += QueueReload;
        notes.Store.Changed += QueueReload;
        notes.Settings.Changed += key =>
        {
            if (key.StartsWith("notes.", StringComparison.Ordinal))
            {
                QueueReload();
            }
        };
        Content = root;
        Rebuild();
    }

    /// <summary>Shows the notes settings (true) or the notes (false).</summary>
    public void ShowSettings(bool show)
    {
        showingSettings = show;
        if (!show)
        {
            Content = root;
            Rebuild();
            return;
        }

        var page = new NotesSettingsPage(notes);
        page.BackRequested += () => ShowSettings(false);
        Content = page;
    }

    private void QueueReload() => dispatcher.TryEnqueue(() =>
    {
        if (reloadQueued)
        {
            return;
        }

        reloadQueued = true;
        dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            reloadQueued = false;
            if (!showingSettings)
            {
                Rebuild();
            }
        });
    });

    private string Query => search.Text.Trim().ToLowerInvariant();

    /// <summary>Notes with their recording, filtered by the search, newest recording first.</summary>
    private List<(RecordingNote Note, Recording Recording)> Rows()
    {
        var recordings = notes.Recordings.ToDictionary(r => r.Id);
        var query = Query;
        return notes.Store.Notes
            .Where(n => recordings.ContainsKey(n.RecordingId))
            .Select(n => (Note: n, Recording: recordings[n.RecordingId]))
            .Where(r => query.Length == 0 || r.Note.SearchableText.Contains(query, StringComparison.Ordinal) || notes.Title(r.Recording).ToLowerInvariant().Contains(query, StringComparison.Ordinal))
            .OrderByDescending(r => r.Recording.CreatedAt)
            .ToList();
    }

    /// <summary>Port of: NotesView.pendingRows: the batch's recordings without notes yet, with what happens to each.</summary>
    private List<(Recording Recording, string Status, bool IsWriting)> PendingRows()
    {
        if (notes.Service.Backfill is not { } batch)
        {
            return [];
        }

        var recordings = notes.Recordings.ToDictionary(r => r.Id);
        var pending = notes.Service.PendingBackfillIds
            .Where(recordings.ContainsKey)
            .Select(id => (recordings[id], Status(notes.Service.StateFor(id), id), notes.Service.StateFor(id) is NotesJobState.Writing or NotesJobState.Checking));
        var failed = batch.Failed
            .Where(f => recordings.ContainsKey(f.Key))
            .Select(f => (recordings[f.Key], notes.Format("Notes_Failed", notes.ErrorText(f.Value)), false));
        var query = Query;
        return pending.Concat(failed)
            .Where(r => notes.Store.NoteFor(r.Item1.Id) is null)
            .Where(r => query.Length == 0 || notes.Title(r.Item1).ToLowerInvariant().Contains(query, StringComparison.Ordinal))
            .ToList();
    }

    private string Status(NotesJobState? state, Guid id) => state switch
    {
        NotesJobState.Writing { Of: > 1 } w => notes.Format("Notes_WritingPartShort", w.Part, w.Of),
        NotesJobState.Writing => notes.Text("Notes_WritingShort"),
        NotesJobState.Checking => notes.Text("Notes_CheckingShort"),
        NotesJobState.Failed f => notes.Format("Notes_Failed", notes.ErrorText(f.Failure)),
        NotesJobState.Waiting { Reason: { } } w => notes.WaitText(id, w.Reason),
        _ => notes.Text("Notes_Waiting"),
    };

    private void Rebuild()
    {
        body.Children.Clear();
        AddWorkStrip();
        if (notes.Store.Notes.Count == 0 && notes.Service.Backfill is null)
        {
            body.Children.Add(EmptyState());
            return;
        }

        if (notes.Service.Backfill is { } batch)
        {
            body.Children.Add(BackfillBar(batch));
        }

        body.Children.Add(toolbar);
        body.Children.Add(actionItemsTab ? ActionItemsList() : NotesList());
    }

    /// <summary>The job running now, "Open recording".</summary>
    private void AddWorkStrip()
    {
        if (notes.Service.RunningId is not { } id || notes.Find(id) is not { } recording)
        {
            return;
        }

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(NotesViews.Progress(Status(notes.Service.StateFor(id), id) + ": " + notes.Title(recording)));
        var open = new HyperlinkButton { Content = notes.Text("Notes_OpenRecording"), Padding = new Thickness(0) };
        open.Click += (_, _) => notes.OpenRecording(id);
        row.Children.Add(open);
        body.Children.Add(row);
    }

    private Grid NotesList()
    {
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var list = new StackPanel { Spacing = 2 };
        var pending = PendingRows();
        var rows = Rows();
        foreach (var row in pending)
        {
            list.Children.Add(ListRow(row.Recording.Id, notes.Title(row.Recording), notes.DateTimeText(row.Recording.CreatedAt), row.Status, row.IsWriting, $"notes.pending.{row.Recording.Id}"));
        }

        foreach (var row in rows)
        {
            list.Children.Add(ListRow(row.Note.Id, notes.Title(row.Recording), notes.DateTimeText(row.Recording.CreatedAt), row.Note.Summary, false, "notes.row"));
        }

        grid.Children.Add(list);

        var detail = new StackPanel { Spacing = 12 };
        if (pending.FirstOrDefault(p => p.Recording.Id == selection) is { Recording: not null } chosen)
        {
            detail.Children.Add(DetailHeader(chosen.Recording, null));
            detail.Children.Add(Meta(chosen.Status));
        }
        else if ((rows.FirstOrDefault(r => r.Note.Id == selection) is { Note: not null } match ? match : rows.FirstOrDefault()) is { Note: not null } row)
        {
            detail.Children.Add(DetailHeader(row.Recording, row.Note));
            detail.Children.Add(NotesViews.Body(notes, row.Note, row.Recording));
        }

        Grid.SetColumn(detail, 1);
        grid.Children.Add(detail);
        return grid;
    }

    private Button ListRow(Guid id, string title, string date, string line, bool writing, string automationId)
    {
        var panel = new StackPanel { Spacing = 2 };
        var heading = Body(title, strong: true);
        heading.TextWrapping = TextWrapping.NoWrap;
        panel.Children.Add(heading);
        panel.Children.Add(Meta(date, wrap: false));
        var text = Meta(line);
        text.MaxLines = 2;
        if (writing)
        {
            text.Loaded += (_, _) => text.Foreground = ThemeBrushes.Get(text, "TextBrush");
        }

        panel.Children.Add(text);
        var button = new Button
        {
            Content = panel,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 6, 10, 6),
            BorderThickness = new Thickness(0),
        };
        button.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        if (selection == id)
        {
            button.Loaded += (_, _) => button.Background = ThemeBrushes.Get(button, "TintBrush");
        }

        AutomationProperties.SetName(button, title);
        AutomationProperties.SetAutomationId(button, automationId);
        button.Click += (_, _) =>
        {
            selection = id;
            Rebuild();
        };
        return button;
    }

    private Grid DetailHeader(Recording recording, RecordingNote? note)
    {
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { Text = notes.Title(recording), Style = Style("GroupHeadingTextStyle"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(title);
        var open = new Button { Content = notes.Text("Notes_OpenRecording"), Style = Style("ChipButtonStyle"), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(open, "notes.openRecording");
        open.Click += (_, _) => notes.OpenRecording(recording.Id);
        Grid.SetColumn(open, 1);
        header.Children.Add(open);
        if (note is not null)
        {
            var actions = NotesViews.Actions(notes, note, notes.Title(recording), XamlRoot);
            Grid.SetColumn(actions, 2);
            header.Children.Add(actions);
        }

        return header;
    }

    /// <summary>All action items, open first, with the recording title.</summary>
    private StackPanel ActionItemsList()
    {
        var list = new StackPanel { Spacing = 8 };
        var items = Rows()
            .SelectMany(r => r.Note.ActionItems.Select(item => (Item: item, Row: r)))
            .OrderBy(e => e.Item.Done)
            .ToList();
        foreach (var (item, row) in items)
        {
            var entry = new StackPanel { Spacing = 2 };
            entry.Children.Add(NotesViews.ActionItemRow(notes, item, row.Note.Id, row.Recording));
            var caption = Meta(notes.Title(row.Recording), wrap: false);
            caption.Margin = new Thickness(28, 0, 0, 0);
            entry.Children.Add(caption);
            list.Children.Add(entry);
        }

        return list;
    }

    /// <summary>Port of: NotesEmptyState: says what is missing and offers the one next step.</summary>
    private StackPanel EmptyState()
    {
        var panel = new StackPanel { Spacing = 8, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 24, 0, 0) };
        panel.Children.Add(new TextBlock { Text = notes.Text("Notes_Empty"), Style = Style("GroupHeadingTextStyle") });
        var writer = notes.Settings.NotesWriter;
        var waiting = notes.Service.RecordingsWithoutNotes(meetingsOnly: false, since: null);
        var meetings = waiting.Count(r => r.Type.IsMeetingLike());
        if (writer == NotesWriterKind.Off)
        {
            panel.Children.Add(Meta(notes.Text("Notes_EmptyIntro")));
            var choose = new Button { Content = notes.Text("Notes_ChooseWriter"), Style = Style("BrandAccentButtonStyle"), Margin = new Thickness(0, 4, 0, 0) };
            AutomationProperties.SetAutomationId(choose, "notes.empty.chooseWriter");
            choose.Click += (_, _) => notes.OpenSettings();
            panel.Children.Add(choose);
        }
        else if (waiting.Count > 0)
        {
            panel.Children.Add(Meta(notes.Format("Notes_EmptyWaiting", meetings, waiting.Count - meetings, notes.WriterLabel(writer))));
            var batch = meetings > 0 ? waiting.Where(r => r.Type.IsMeetingLike()).ToList() : waiting.ToList();
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
            var write = new Button
            {
                Content = meetings > 0 ? notes.Format("Notes_WriteForMeetings", meetings) : notes.Format("Notes_WriteForVoice", waiting.Count),
                Style = Style("BrandAccentButtonStyle"),
            };
            AutomationProperties.SetAutomationId(write, "notes.empty.writeEarlier");
            write.Click += async (_, _) =>
            {
                if (await ConfirmBackfillAsync(batch.Count, notes.WhereText(writer) + "\n\n" + notes.Text("Notes_PauseAnyTime")))
                {
                    notes.Service.StartBackfill(batch.Select(r => r.Id).ToList());
                }
            };
            row.Children.Add(write);
            var open = new Button { Content = notes.Text("Notes_OpenARecording"), Style = Style("ChipButtonStyle") };
            open.Click += (_, _) => notes.OpenRecordings();
            row.Children.Add(open);
            panel.Children.Add(row);
        }
        else
        {
            panel.Children.Add(Meta(notes.Format("Notes_EmptyAfter", notes.WriterLabel(writer))));
        }

        return panel;
    }

    /// <summary>"Write notes for N earlier recordings?" with Start and Cancel.</summary>
    internal async Task<bool> ConfirmBackfillAsync(int count, string message)
    {
        if (XamlRoot is null)
        {
            return false;
        }

        var dialog = new ContentDialog
        {
            Title = notes.Format("Notes_ConfirmEarlier", count),
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = notes.Text("Notes_Start"),
            CloseButtonText = notes.Text("Notes_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>Port of: BackfillBar: how far the batch is, and Pause / Continue / Stop / Done.</summary>
    private Grid BackfillBar(NotesBackfill batch)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var line = Body(BackfillLine(notes, batch));
        line.TextWrapping = TextWrapping.Wrap;
        if (batch.PauseReason is not null)
        {
            line.Loaded += (_, _) => line.Foreground = ThemeBrushes.Get(line, "SecondaryTextBrush");
        }

        grid.Children.Add(line);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var button in BackfillButtons(notes, batch))
        {
            buttons.Children.Add(button);
        }

        Grid.SetColumn(buttons, 1);
        grid.Children.Add(buttons);
        AutomationProperties.SetAutomationId(grid, "notes.backfill");
        return grid;
    }

    internal static string BackfillPauseText(NotesComposition notes, NotesBackfill batch) => batch.PauseReason switch
    {
        BackfillPause.Failures => notes.Format("Notes_PauseFailures", batch.PauseFailure is { } f ? notes.ErrorText(f) : string.Empty),
        BackfillPause.WriterChanged => notes.Text("Notes_PauseWriterChanged"),
        _ => string.Empty,
    };

    private static string BackfillLine(NotesComposition notes, NotesBackfill batch) =>
        batch.PauseReason is not null ? BackfillPauseText(notes, batch)
        : batch.IsFinished ? notes.Format("Notes_WrittenOf", batch.Written, batch.Total)
        : batch.Paused ? notes.Format("Notes_PausedWritten", batch.Written, batch.Total)
        : notes.Format("Notes_WritingWritten", batch.Written, batch.Total);

    internal static IEnumerable<Button> BackfillButtons(NotesComposition notes, NotesBackfill batch, bool withRetry = false)
    {
        Button Make(string key, Action action)
        {
            var button = new Button { Content = notes.Text(key), Style = Style("ChipButtonStyle") };
            button.Click += (_, _) => action();
            return button;
        }

        if (batch.IsFinished)
        {
            if (withRetry && batch.Failed.Count > 0)
            {
                yield return Make("Notes_RetryFailed", notes.Service.RetryFailedBackfill);
            }

            yield return Make("Notes_Done", notes.Service.ClearFinishedBackfill);
        }
        else
        {
            yield return batch.Paused ? Make("Notes_Continue", notes.Service.ResumeBackfill) : Make("Notes_Pause", notes.Service.PauseBackfill);
            yield return Make("Notes_Stop", notes.Service.StopBackfill);
        }
    }
}
