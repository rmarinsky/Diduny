using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Presentation.Batches;
using Diduny.Win.Main.Pages.Recordings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Diduny.Win.Main.Pages.Batches;

/// <summary>
/// Port of: TranscriptionBatchInspectorView (Diduny/Features/Transcription/TranscriptionBatchesView.swift), spec 14
/// sections 8 and 11: header, DETAILS with Save Details, ATTACHED RECORDINGS with Stop Batch / Retry Failed Items /
/// Copy All / Add (Choose Files…, Paste YouTube URLs…, Add from Recordings…), the YouTube URL editor and the recordings
/// picker, member rows with their status view, work items without a row, and Delete Batch and %d Recordings.
/// </summary>
public sealed partial class BatchInspectorView : Grid
{
    private enum SourceEditor
    {
        None,
        YouTube,
        Recordings,
    }

    private readonly RecordingsPage page;
    private readonly BatchUiServices services;
    private readonly TextBlock name = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
    private readonly TextBlock caption = new() { FontSize = 11 };
    private readonly TextBox title;
    private readonly TextBox description;
    private readonly TextBlock detailsLine = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel attached = new() { Spacing = 10 };
    private readonly StackPanel toolbarHost = new();
    private readonly Border editorHost = new();
    private readonly StackPanel membersHost = new() { Spacing = 10 };
    private readonly StackPanel urlCounts = new() { Orientation = Orientation.Horizontal, Spacing = 10 };
    private readonly ComboBox urlSession = new() { FontSize = 12, MinWidth = 200 };
    private Button? addUrls;
    private SourceEditor shownEditor;
    private readonly Button delete;
    private readonly TextBox urlText;
    private readonly HashSet<Guid> picked = [];
    private SourceEditor editor;
    private bool editorRights;

    public BatchInspectorView(RecordingsPage page, BatchUiServices services, Guid batchId)
    {
        this.page = page;
        this.services = services;
        BatchId = batchId;
        var s = page.Strings;
        AutomationProperties.SetAutomationId(this, "recordings.batchInspector");
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // 1. Header: "Batch", the name, Close.
        var header = new Grid { Padding = new Thickness(16) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel { Spacing = 2 };
        caption.Text = s["Batch_Caption"];
        titles.Children.Add(caption);
        AutomationProperties.SetHeadingLevel(name, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        titles.Children.Add(name);
        header.Children.Add(titles);
        var close = BatchUi.Button(s["Batch_Close"], "recordings.batchInspector.close", page.CloseInspector);
        close.VerticalAlignment = VerticalAlignment.Center;
        SetColumn(close, 1);
        header.Children.Add(close);
        Children.Add(header);
        var line = BatchUi.Divider(this);
        SetRow(line, 1);
        Children.Add(line);

        var body = new StackPanel { Spacing = 20, Padding = new Thickness(16) };

        // 2. DETAILS.
        var details = new StackPanel { Spacing = 8 };
        details.Children.Add(BatchUi.Caption(this, s["Batch_Details"]));
        title = BatchUi.Field(s["Batch_Title"], "recordings.batchInspector.title");
        details.Children.Add(title);
        description = BatchUi.Field(s["Batch_Description"], "recordings.batchInspector.description", multiline: true, minLines: 2, maxLines: 5);
        details.Children.Add(description);
        var saveLine = new Grid { ColumnSpacing = 8 };
        saveLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        saveLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        saveLine.Children.Add(detailsLine);
        var save = BatchUi.Button(s["Batch_SaveDetails"], "recordings.batchInspector.save", () => _ = SaveDetailsAsync());
        SetColumn(save, 1);
        saveLine.Children.Add(save);
        details.Children.Add(saveLine);
        body.Children.Add(details);
        body.Children.Add(BatchUi.Divider(this));

        // 3-6. ATTACHED RECORDINGS: toolbar and members are rebuilt on every change; the open editor stays, so typing
        // keeps its focus.
        attached.Children.Add(toolbarHost);
        attached.Children.Add(editorHost);
        attached.Children.Add(membersHost);
        body.Children.Add(attached);
        body.Children.Add(BatchUi.Divider(this));

        // 7. Delete Batch and %d Recordings.
        delete = BatchUi.Button(string.Empty, "recordings.batchInspector.delete", () => _ = ConfirmDeleteAsync());
        delete.HorizontalAlignment = HorizontalAlignment.Left;
        body.Children.Add(delete);

        urlText = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            Height = 112,
            FontSize = 12,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
        };
        ScrollViewer.SetVerticalScrollBarVisibility(urlText, ScrollBarVisibility.Auto);
        AutomationProperties.SetName(urlText, s["Batch_UrlsToAdd"]);
        AutomationProperties.SetAutomationId(urlText, "recordings.batchInspector.urls");
        urlText.TextChanged += (_, _) => UpdateUrlEditor();
        urlSession.SelectionChanged += (_, _) => UpdateUrlEditor();

        var scroller = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        SetRow(scroller, 2);
        Children.Add(scroller);
        ActualThemeChanged += (_, _) => Render();

        if (Batch is { } batch)
        {
            title.Text = batch.Name;
            description.Text = batch.Description;
        }

        Render();
    }

    public Guid BatchId { get; }

    private TranscriptionBatch? Batch => services.Library.Batches.FirstOrDefault(b => b.Id == BatchId);

    /// <summary>Draws the batch again (service or library changed). The typed details stay.</summary>
    public void Render()
    {
        if (Batch is not { } batch)
        {
            return;
        }

        var s = page.Strings;
        var secondary = BatchUi.Brush(this, "SecondaryTextBrush");
        caption.Foreground = secondary;
        name.Text = batch.Name;
        name.Foreground = BatchUi.Brush(this, "TextBrush");
        var rows = page.AllRows;
        var members = batch.RecordingIds.Select(id => rows.FirstOrDefault(r => r.Id == id)).OfType<RecordingRowItem>().ToList();
        var status = s[BatchPresentation.StatusKey(BatchPresentation.Status(batch, Recordings(rows)))];
        detailsLine.Text = BatchUi.Format(s["Batch_DetailsLine"], status, BatchUi.Format(s["Batch_RecordingsCount"], members.Count), page.DateText(batch.CreatedAt));
        detailsLine.Foreground = secondary;
        delete.Content = BatchUi.Format(s["Batch_DeleteWithRecordings"], batch.RecordingIds.Count);
        delete.Foreground = BatchUi.Brush(this, "NoBrush");
        delete.IsEnabled = batch.IsProcessingClosed;

        toolbarHost.Children.Clear();
        toolbarHost.Children.Add(Toolbar(batch));
        if (editor != shownEditor)
        {
            shownEditor = editor;
            editorHost.Child = editor switch
            {
                SourceEditor.YouTube => YouTubeEditor(),
                SourceEditor.Recordings => RecordingsPicker(batch),
                _ => null,
            };
        }

        UpdateUrlEditor();
        membersHost.Children.Clear();
        var attachedRows = membersHost;

        var shown = BatchPresentation.InspectorItems(batch, services.Service);
        var unattached = shown.Where(i => i.RecordingId is null).ToList();
        if (members.Count == 0 && unattached.Count == 0)
        {
            attachedRows.Children.Add(new TextBlock
            {
                Text = s["Batch_NoAttached"],
                FontSize = 13,
                Foreground = secondary,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 24, 0, 24),
            });
        }

        foreach (var member in members)
        {
            attachedRows.Children.Add(MemberRow(member, shown.FirstOrDefault(i => i.RecordingId == member.Id), batch));
        }

        foreach (var item in unattached)
        {
            attachedRows.Children.Add(WorkItemRow(item, batch));
        }
    }

    private static List<Recording> Recordings(IEnumerable<RecordingRowItem> rows) => [.. rows.Select(RecordingRowSource.Of)];

    private StackPanel Toolbar(TranscriptionBatch batch)
    {
        var s = page.Strings;
        var service = services.Service;
        var bar = new Grid { ColumnSpacing = 6 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var heading = BatchUi.Caption(this, s["Batch_Attached"]);
        heading.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(heading);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (service.ActiveBatchId == batch.Id && service.IsProcessing)
        {
            var stop = BatchUi.IconButton(BatchUi.GlyphStop, s["Batch_Stop"], "recordings.batchInspector.stop", service.CancelAll, 26);
            ((FontIcon)stop.Content).Foreground = BatchUi.Brush(this, "NoBrush");
            tools.Children.Add(stop);
        }
        else if (BatchPresentation.HasRetryableItems(batch))
        {
            var retry = BatchUi.IconButton(BatchUi.GlyphRefresh, s["Batch_RetryFailed"], "recordings.batchInspector.retry", () => service.Resume(batch), 26);
            retry.IsEnabled = service.CanResume(batch);
            tools.Children.Add(retry);
        }

        var copyAll = BatchUi.IconText(BatchUi.GlyphCopy, s["Batch_CopyAll"], "recordings.batchInspector.copyAll", () => CopyAll(batch));
        ToolTipService.SetToolTip(copyAll, s["Batch_CopyAllTooltip"]);
        tools.Children.Add(copyAll);

        var menu = new MenuFlyout();
        var files = new MenuFlyoutItem { Text = s["Batch_ChooseFiles"], Icon = new FontIcon { Glyph = BatchUi.GlyphDocumentAdd } };
        files.Click += async (_, _) =>
        {
            var paths = await BatchFiles.PickAsync(this, s["Batch_PickerCommit"]);
            if (paths.Count > 0 && Batch is { } current)
            {
                Append(current, new BatchSources(paths, [], []));
            }
        };
        var youtube = new MenuFlyoutItem { Text = s["Batch_PasteUrls"], Icon = new FontIcon { Glyph = BatchUi.GlyphLink } };
        youtube.Click += (_, _) =>
        {
            editor = SourceEditor.YouTube;
            picked.Clear();
            Render();
            DispatcherQueue.TryEnqueue(() => urlText.Focus(FocusState.Programmatic));
        };
        var recordings = new MenuFlyoutItem { Text = s["Batch_AddFromRecordingsMenu"], Icon = new FontIcon { Glyph = BatchUi.GlyphWaveform } };
        recordings.Click += (_, _) =>
        {
            editor = SourceEditor.Recordings;
            picked.Clear();
            Render();
        };
        menu.Items.Add(files);
        menu.Items.Add(youtube);
        menu.Items.Add(recordings);
        var addContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        addContent.Children.Add(BatchUi.Icon(BatchUi.GlyphAdd, 12));
        addContent.Children.Add(new TextBlock { Text = s["Batch_Add"], FontSize = 12 });
        var add = new DropDownButton { Content = addContent, Flyout = menu, FontSize = 12, Padding = new Thickness(8, 3, 6, 4), MinHeight = 0 };
        AutomationProperties.SetName(add, s["Batch_Add"]);
        AutomationProperties.SetAutomationId(add, "recordings.batchInspector.add");
        tools.Children.Add(add);
        SetColumn(tools, 1);
        bar.Children.Add(tools);
        var panel = new StackPanel();
        panel.Children.Add(bar);
        return panel;
    }

    private Border MemberRow(RecordingRowItem member, BatchTranscriptionItem? item, TranscriptionBatch batch)
    {
        var s = page.Strings;
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(BatchUi.Icon(RecordingDetailView.TypeGlyph(member.Kind), 14, BatchUi.Brush(this, RecordingRowView.TypeBrushKey(member.Kind))));
        var text = new StackPanel { Spacing = 4 };
        var open = new Button
        {
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        var labels = new StackPanel { Spacing = 2 };
        var titleText = page.TitleFor(member);
        labels.Children.Add(BatchUi.Text(titleText, 13, BatchUi.Brush(this, "TextBrush"), maxLines: 1));
        labels.Children.Add(BatchUi.Text(page.TypeName(member.Kind), 11, BatchUi.Brush(this, "SecondaryTextBrush"), maxLines: 1));
        open.Content = labels;
        open.Click += (_, _) => page.OpenDetail(member.Id);
        text.Children.Add(open);
        if (item is not null)
        {
            text.Children.Add(new BatchItemStatusView(page, services, item, id => Retry(batch, id)));
        }

        SetColumn(text, 1);
        row.Children.Add(text);
        if (member.Source?.ResolvedTranscriptHistory is { Count: > 0 } history)
        {
            var latest = history[^1].DisplayText;
            var copy = BatchUi.Button(s["Batch_Copy"], "recordings.batchInspector.copy", () => page.Services.Clipboard.SetText(latest));
            copy.VerticalAlignment = VerticalAlignment.Center;
            SetColumn(copy, 2);
            row.Children.Add(copy);
        }

        var chevron = BatchUi.IconButton(BatchUi.GlyphChevronRight, BatchUi.Format(s["Batch_OpenRecording"], titleText), "recordings.batchInspector.open", () => page.OpenDetail(member.Id));
        chevron.VerticalAlignment = VerticalAlignment.Center;
        SetColumn(chevron, 3);
        row.Children.Add(chevron);
        return BatchUi.Box(this, row);
    }

    private Border WorkItemRow(BatchTranscriptionItem item, TranscriptionBatch batch)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(BatchUi.Icon(item.RemoteSource is null ? BatchUi.GlyphWaveform : BatchUi.GlyphVideo, 14, BatchUi.Brush(this, "SecondaryTextBrush")));
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(BatchUi.Text(BatchPresentation.DisplayName(item), 13, BatchUi.Brush(this, "TextBrush"), maxLines: 1));
        text.Children.Add(new BatchItemStatusView(page, services, item, id => Retry(batch, id)));
        SetColumn(text, 1);
        row.Children.Add(text);
        return BatchUi.Box(this, row);
    }

    // Port of: TranscriptionBatchInspectorView.retry
    private void Retry(TranscriptionBatch batch, Guid itemId)
    {
        if (services.Service.ActiveBatchId == batch.Id)
        {
            services.Service.Retry(new HashSet<Guid> { itemId });
        }
        else
        {
            services.Service.Resume(batch, new HashSet<Guid> { itemId });
        }
    }

    // Spec 14 section 8.3: the YouTube URL editor, built once while it is open.
    private Border YouTubeEditor()
    {
        var s = page.Strings;
        var media = services.RemoteMedia;
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(EditorHeader(s["Batch_AddUrlsTitle"], s["Batch_CloseUrlEditor"]));
        panel.Children.Add(BatchUi.Text(s["Batch_UrlsNote"], 11, BatchUi.Brush(this, "SecondaryTextBrush")));
        urlSession.Items.Clear();
        if (media.Sessions.Count == 0)
        {
            panel.Children.Add(BatchUi.Text(s["Batch_NoSessions"], 11, BatchUi.Brush(this, "WarnBrush")));
        }
        else
        {
            foreach (var option in media.Sessions)
            {
                urlSession.Items.Add(new ComboBoxItem { Content = option.DisplayName, Tag = option.Id });
            }

            urlSession.SelectedIndex = Math.Max(0, media.Sessions.ToList().FindIndex(o => o.Id == media.SelectedSessionId));
            AutomationProperties.SetName(urlSession, s["Batch_BrowserSessionName"]);
            panel.Children.Add(urlSession);
        }

        panel.Children.Add(urlText);
        if (!media.RightsAcknowledged)
        {
            var rights = new CheckBox { Content = s["Batch_Rights"], FontSize = 12, IsChecked = editorRights };
            rights.Checked += (_, _) =>
            {
                editorRights = true;
                UpdateUrlEditor();
            };
            rights.Unchecked += (_, _) =>
            {
                editorRights = false;
                UpdateUrlEditor();
            };
            panel.Children.Add(rights);
        }

        AutomationProperties.SetAutomationId(urlCounts, "recordings.batchInspector.urlCounts");
        panel.Children.Add(urlCounts);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        addUrls = BatchUi.Accent(string.Empty, "recordings.batchInspector.addUrls", AddUrls);
        buttons.Children.Add(addUrls);
        buttons.Children.Add(BatchUi.Button(s["Batch_Paste"], "recordings.batchInspector.paste", () => _ = PasteAsync()));
        panel.Children.Add(buttons);
        return BatchUi.Box(this, panel);
    }

    private UrlValidation Validation()
    {
        var batch = Batch;
        var members = batch?.RecordingIds.Select(id => page.Row(id)?.Source).OfType<Recording>() ?? [];
        var existing = (batch?.WorkItems ?? []).Where(i => i.RemoteSource is not null).Select(i => i.RemoteSource!.MediaId)
            .Concat(members.Select(m => m.RemoteSource).Where(r => r?.Provider == YouTubeRemoteMediaSource.Provider).Select(r => r!.MediaId))
            .ToHashSet(StringComparer.Ordinal);
        return services.RemoteMedia.ValidateBatch(urlText.Text, existing);
    }

    private bool CanAuthorizeYouTube => (services.RemoteMedia.RightsAcknowledged || editorRights) && urlSession.SelectedItem is ComboBoxItem;

    /// <summary>Live counts "%d valid", "Duplicates: %d", "%d invalid" and the Add URLs (%d) button.</summary>
    private void UpdateUrlEditor()
    {
        if (editor != SourceEditor.YouTube || addUrls is null)
        {
            return;
        }

        var s = page.Strings;
        var validation = Validation();
        urlCounts.Children.Clear();
        urlCounts.Children.Add(BatchUi.Text(BatchUi.Format(s["Batch_UrlsValid"], validation.Sources.Count), 11, BatchUi.Brush(this, "OkBrush")));
        if (validation.DuplicateCount > 0)
        {
            urlCounts.Children.Add(BatchUi.Text(BatchUi.Format(s["Batch_UrlsDuplicates"], validation.DuplicateCount), 11, BatchUi.Brush(this, "SecondaryTextBrush")));
        }

        if (validation.InvalidValues.Count > 0)
        {
            urlCounts.Children.Add(BatchUi.Text(BatchUi.Format(s["Batch_UrlsInvalid"], validation.InvalidValues.Count), 11, BatchUi.Brush(this, "NoBrush")));
        }

        addUrls.Content = BatchUi.Format(s["Batch_AddUrls"], validation.Sources.Count);
        addUrls.IsEnabled = validation.Sources.Count > 0 && CanAuthorizeYouTube;
    }

    // Port of: TranscriptionBatchInspectorView.addYouTubeURLs
    private void AddUrls()
    {
        var validation = Validation();
        if (Batch is not { } batch || validation.Sources.Count == 0 || !CanAuthorizeYouTube)
        {
            return;
        }

        var media = services.RemoteMedia;
        media.SelectedSessionId = (urlSession.SelectedItem as ComboBoxItem)?.Tag as string;
        media.RightsAcknowledged = true;
        if (!Append(batch, new BatchSources([], validation.Sources, [])))
        {
            return;
        }

        // Invalid lines stay in the box; with none the editor closes.
        urlText.Text = string.Join("\n", validation.InvalidValues);
        if (validation.InvalidValues.Count == 0)
        {
            editor = SourceEditor.None;
        }

        Render();
    }

    private async Task PasteAsync()
    {
        try
        {
            var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
            {
                urlText.Text = await content.GetTextAsync();
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            Log.Ui.Warning($"batch url paste failed {Log.Error(ex)}");
        }
    }

    // Spec 14 section 8.3: the recordings picker, built once while it is open.
    private Border RecordingsPicker(TranscriptionBatch batch)
    {
        var s = page.Strings;
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(EditorHeader(s["Batch_AddFromRecordingsTitle"], s["Batch_ClosePicker"]));
        var list = new StackPanel { Spacing = 6 };
        var available = page.AllRows.Where(r => !batch.RecordingIds.Contains(r.Id)).ToList();
        Button? add = null;
        void Update()
        {
            add!.Content = BatchUi.Format(s["Batch_AddRecordings"], picked.Count);
            add.IsEnabled = picked.Count > 0;
        }

        foreach (var row in available)
        {
            var box = new CheckBox { Content = page.TitleFor(row), FontSize = 12, IsChecked = picked.Contains(row.Id) };
            box.Checked += (_, _) =>
            {
                picked.Add(row.Id);
                Update();
            };
            box.Unchecked += (_, _) =>
            {
                picked.Remove(row.Id);
                Update();
            };
            list.Children.Add(box);
        }

        panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 180 });
        add = BatchUi.Accent(string.Empty, "recordings.batchInspector.addRecordings", () =>
        {
            var ids = available.Where(r => picked.Contains(r.Id)).Select(r => r.Id).ToList();
            if (ids.Count > 0 && Batch is { } current && Append(current, new BatchSources([], [], ids)))
            {
                picked.Clear();
                editor = SourceEditor.None;
                Render();
            }
        });
        add.HorizontalAlignment = HorizontalAlignment.Right;
        Update();
        panel.Children.Add(add);
        return BatchUi.Box(this, panel);
    }

    private Grid EditorHeader(string text, string closeName)
    {
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(BatchUi.Text(text, 13, BatchUi.Brush(this, "TextBrush"), semibold: true));
        var close = BatchUi.IconButton(BatchUi.GlyphClose, closeName, "recordings.batchInspector.closeEditor", () =>
        {
            editor = SourceEditor.None;
            picked.Clear();
            Render();
        }, 22);
        SetColumn(close, 1);
        header.Children.Add(close);
        return header;
    }

    // Port of: TranscriptionBatchInspectorView.append
    private bool Append(TranscriptionBatch batch, BatchSources sources)
    {
        if (services.Service.Append(batch, sources))
        {
            return true;
        }

        _ = DetailUiMessage(services.Service.BatchError ?? page.Strings["Batch_AnotherActiveUpdate"]);
        return false;
    }

    private void CopyAll(TranscriptionBatch batch)
    {
        var rows = page.AllRows;
        var titles = rows.ToDictionary(r => r.Id);
        var markdown = BatchPresentation.Markdown(
            batch,
            Recordings(rows),
            r => titles.TryGetValue(r.Id, out var row) ? page.TitleFor(row) : r.SpecificTitle ?? page.TypeName(r.Type),
            r => page.TypeName(r.Type),
            StatusName);
        if (page.Services.Clipboard.SetText(markdown))
        {
            Log.Ui.Info($"batch copied rows={batch.RecordingIds.Count} chars={markdown.Length}");
        }
    }

    private string StatusName(ProcessingStatus status) => page.Strings[status switch
    {
        ProcessingStatus.NeedsRecovery => "Day_StatusNeedsRecovery",
        ProcessingStatus.Processing => "Day_StatusTranscribing",
        ProcessingStatus.Failed => "Day_StatusFailed",
        ProcessingStatus.Recording => "Day_StatusRecording",
        ProcessingStatus.Transcribed or ProcessingStatus.Translated => "Day_StatusReady",
        _ => "Day_StatusNotTranscribed",
    }];

    private async Task SaveDetailsAsync()
    {
        try
        {
            services.Library.UpdateDetails(BatchId, title.Text, description.Text);
            if (Batch is { } batch)
            {
                title.Text = batch.Name;
            }
        }
        catch (Exception ex)
        {
            Log.Ui.Warning($"batch details save failed {Log.Error(ex)}");
            await DetailUiMessage(ex.Message);
        }
    }

    private Task DetailUiMessage(string message) => Detail.DetailUi.MessageAsync(this, message, page.Strings["Dialog_OK"]);

    private async Task ConfirmDeleteAsync()
    {
        if (Batch is not { } batch || XamlRoot is null)
        {
            return;
        }

        var s = page.Strings;
        var count = batch.RecordingIds.Count;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = s["Batch_DeleteTitle"],
            Content = new TextBlock { Text = BatchUi.Format(s["Batch_DeleteBody"], count), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = BatchUi.Format(s["Batch_DeleteWithRecordings"], count), // primary, destructive, left (DECISIONS 11)
            CloseButtonText = s["Dialog_Cancel"],
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        if (await services.Library.DeleteBatchAsync(batch.Id))
        {
            Log.Ui.Info($"batch deleted rows={count}");
            page.CloseInspector();
        }
        else
        {
            await DetailUiMessage(s["Batch_DeleteFailed"]);
        }
    }
}
