using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Presentation.Batches;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Diduny.Win.Main.Pages.Batches;

/// <summary>
/// Port of: NewTranscriptionBatchPanel (Diduny/Features/Transcription/TranscriptionBatchesView.swift) plus the ENGINE
/// section of Mac PR #128, spec 14 section 3, in the Recordings detail column. Top to bottom: title and close, name,
/// description, Add Files… / Add from Recordings, ENGINE, BROWSER SESSION, YOUTUBE URLS, SELECTED SOURCES (with the
/// RECORDINGS picker), the error line, Create and Transcribe (primary, left, DECISIONS 11) and Cancel. A file drop on
/// the composer adds the files (Q99).
/// </summary>
public sealed partial class BatchComposerView : Grid
{
    private readonly RecordingsPage page;
    private readonly BatchUiServices services;
    private readonly TextBox name;
    private readonly TextBox description;
    private readonly TextBox urls;
    private readonly ComboBox session = new() { FontSize = 12, MinWidth = 220 };
    private readonly CheckBox rights = new() { FontSize = 12 };
    private readonly TextBlock noSessions = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel engineSection = new() { Spacing = 6 };
    private readonly StackPanel sources = new();
    private readonly TextBlock error = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly Button create;
    private readonly List<string> files = [];
    private readonly HashSet<Guid> recordingIds = [];
    private bool showPicker;
    private EngineChoice? enginePick;

    public BatchComposerView(RecordingsPage page, BatchUiServices services)
    {
        this.page = page;
        this.services = services;
        var s = page.Strings;
        AutomationProperties.SetAutomationId(this, "recordings.batchComposer");

        var root = new StackPanel { Spacing = 16, Padding = new Thickness(20) };

        // 1. Title + close.
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { Text = s["Batch_ComposerTitle"], FontSize = 20, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        header.Children.Add(title);
        var close = BatchUi.IconButton(BatchUi.GlyphClose, s["Batch_CloseComposer"], "recordings.batchComposer.close", page.CloseInspector, 28);
        SetColumn(close, 1);
        header.Children.Add(close);
        root.Children.Add(header);

        // 2-3. Name and description.
        name = BatchUi.Field(s["Batch_NameOptional"], "recordings.batchComposer.name");
        root.Children.Add(name);
        description = BatchUi.Field(s["Batch_DescriptionOptional"], "recordings.batchComposer.description", multiline: true, minLines: 2, maxLines: 4);
        root.Children.Add(description);

        // 4. Add Files… / Add from Recordings.
        var adds = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        adds.Children.Add(BatchUi.IconText(BatchUi.GlyphAdd, s["Batch_AddFiles"], "recordings.batchComposer.addFiles", async () =>
            AddFiles(await BatchFiles.PickAsync(this, s["Batch_PickerCommit"]))));
        adds.Children.Add(BatchUi.IconText(BatchUi.GlyphWaveform, s["Batch_AddFromRecordings"], "recordings.batchComposer.addRecordings", () =>
        {
            showPicker = !showPicker;
            Render();
        }));
        root.Children.Add(adds);

        // 5. ENGINE (Mac PR #128).
        root.Children.Add(engineSection);

        // 6. BROWSER SESSION.
        var browser = new StackPanel { Spacing = 6 };
        browser.Children.Add(BatchUi.Caption(this, s["Batch_BrowserSession"]));
        AutomationProperties.SetName(session, s["Batch_BrowserSessionName"]);
        AutomationProperties.SetAutomationId(session, "recordings.batchComposer.session");
        session.SelectionChanged += (_, _) => Render();
        noSessions.Text = s["Batch_NoSessions"];
        browser.Children.Add(noSessions);
        browser.Children.Add(session);
        browser.Children.Add(BatchUi.Text(s["Batch_SessionNote"], 11, BatchUi.Brush(this, "SecondaryTextBrush")));
        rights.Content = s["Batch_Rights"];
        AutomationProperties.SetAutomationId(rights, "recordings.batchComposer.rights");
        rights.Checked += (_, _) => Render();
        rights.Unchecked += (_, _) => Render();
        browser.Children.Add(rights);
        root.Children.Add(browser);

        // 7. YOUTUBE URLS: monospaced, 64 epx.
        var urlBlock = new StackPanel { Spacing = 6 };
        urlBlock.Children.Add(BatchUi.Caption(this, s["Batch_YouTubeUrls"]));
        urls = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            Height = 64,
            FontSize = 12,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
        };
        ScrollViewer.SetVerticalScrollBarVisibility(urls, ScrollBarVisibility.Auto);
        AutomationProperties.SetName(urls, s["Batch_YouTubeUrlsName"]);
        AutomationProperties.SetAutomationId(urls, "recordings.batchComposer.urls");
        urls.TextChanged += (_, _) => Render();
        urlBlock.Children.Add(urls);
        if (services.RemoteMedia.RuntimeDownloadSize is { } size)
        {
            urlBlock.Children.Add(BatchUi.Text(BatchUi.Format(s["Remote_RuntimeFirstUse"], size), 11, BatchUi.Brush(this, "SecondaryTextBrush")));
        }

        root.Children.Add(urlBlock);

        // 8. SELECTED SOURCES: min 160, max 260.
        var sourcesCard = new StackPanel();
        var sourcesCaption = BatchUi.Caption(this, s["Batch_SelectedSources"]);
        sourcesCaption.Margin = new Thickness(10);
        sourcesCard.Children.Add(sourcesCaption);
        sourcesCard.Children.Add(new ScrollViewer { Content = sources, MinHeight = 160, MaxHeight = 260 });
        var card = new Border
        {
            Child = sourcesCard,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = BatchUi.Brush(this, "CardFillBrush"),
            BorderBrush = BatchUi.Brush(this, "CardBorderBrush"),
        };
        AutomationProperties.SetAutomationId(card, "recordings.batchComposer.sources");
        root.Children.Add(card);

        // 9. Error line. 10. Buttons: primary on the left (DECISIONS 11).
        AutomationProperties.SetAutomationId(error, "recordings.batchComposer.error");
        root.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        create = BatchUi.Accent(s["Batch_CreateAndTranscribe"], "recordings.batchComposer.create", Create);
        buttons.Children.Add(create);
        buttons.Children.Add(BatchUi.Button(s["Dialog_Cancel"], "recordings.batchComposer.cancel", page.CloseInspector));
        root.Children.Add(buttons);

        Children.Add(new ScrollViewer { Content = root, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        BatchFiles.AttachDrop(this, AddFiles);

        FillSessions();
        services.Engines.Changed += OnEnginesChanged;
        Unloaded += (_, _) => services.Engines.Changed -= OnEnginesChanged;
        ActualThemeChanged += (_, _) =>
        {
            card.Background = BatchUi.Brush(this, "CardFillBrush");
            card.BorderBrush = BatchUi.Brush(this, "CardBorderBrush");
            Render();
        };
        Render();
    }

    /// <summary>Adds picked or dropped files; a path already listed is skipped.</summary>
    public void AddFiles(IReadOnlyList<string> paths)
    {
        foreach (var path in paths)
        {
            if (!files.Contains(path, StringComparer.OrdinalIgnoreCase) && !Directory.Exists(path))
            {
                files.Add(path);
            }
        }

        Render();
    }

    /// <summary>Puts the caret in the name field (the composer just opened).</summary>
    public void FocusName() => name.Focus(FocusState.Programmatic);

    private void OnEnginesChanged() => DispatcherQueue.TryEnqueue(Render);

    private void FillSessions()
    {
        session.Items.Clear();
        foreach (var option in services.RemoteMedia.Sessions)
        {
            session.Items.Add(new ComboBoxItem { Content = option.DisplayName, Tag = option.Id });
        }

        var index = services.RemoteMedia.Sessions.ToList().FindIndex(o => o.Id == services.RemoteMedia.SelectedSessionId);
        session.SelectedIndex = services.RemoteMedia.Sessions.Count == 0 ? -1 : Math.Max(0, index);
    }

    private string? SelectedSession => (session.SelectedItem as ComboBoxItem)?.Tag as string;

    private EngineChoice? SelectedEngine => BatchEngineOptions.Selected(services.Engines.Options, enginePick, services.Engines.FilesDefault);

    private void Render()
    {
        rights.Visibility = services.RemoteMedia.RightsAcknowledged ? Visibility.Collapsed : Visibility.Visible;
        session.Visibility = services.RemoteMedia.Sessions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        RenderEngine();
        RenderSources();
        create.IsEnabled = BatchPresentation.CanCreate(
            files.Count, urls.Text, recordingIds.Count,
            services.RemoteMedia.RightsAcknowledged || rights.IsChecked == true,
            SelectedSession is not null,
            SelectedEngine is not null);
        noSessions.Visibility = services.RemoteMedia.Sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        noSessions.Foreground = BatchUi.Brush(this, "WarnBrush");
        error.Foreground = BatchUi.Brush(this, "NoBrush");
    }

    // Spec 14 section 3.3: picker of the local engines, or the no-model box with the download.
    private void RenderEngine()
    {
        var s = page.Strings;
        var engines = services.Engines;
        var secondary = BatchUi.Brush(this, "SecondaryTextBrush");
        engineSection.Children.Clear();
        engineSection.Children.Add(BatchUi.Caption(this, s["Batch_Engine"]));
        var options = engines.Options;
        if (options.Count > 0)
        {
            var picker = new ComboBox { FontSize = 12, MinWidth = 220 };
            AutomationProperties.SetName(picker, s["Batch_EngineName"]);
            AutomationProperties.SetAutomationId(picker, "recordings.batchComposer.engine");
            var selected = SelectedEngine;
            foreach (var option in options)
            {
                picker.Items.Add(new ComboBoxItem { Content = option.Name, Tag = option.Choice });
            }

            picker.SelectedIndex = Math.Max(0, options.ToList().FindIndex(o => o.Choice == selected));
            picker.SelectionChanged += (_, _) =>
            {
                // The pick is for this batch only; it never writes settings.
                if (picker.SelectedItem is ComboBoxItem { Tag: EngineChoice choice } && choice != enginePick)
                {
                    enginePick = choice;
                    DispatcherQueue.TryEnqueue(Render);
                }
            };
            engineSection.Children.Add(picker);
            if (services.OpenLocalModels is { } openModels)
            {
                engineSection.Children.Add(BatchUi.Link(this, s["Batch_DownloadMoreModels"], "recordings.batchComposer.moreModels", openModels));
            }

            engineSection.Children.Add(BatchUi.Text(s["Batch_EngineCaption"], 11, secondary));
            return;
        }

        var box = new StackPanel { Spacing = 8 };
        box.Children.Add(BatchUi.Text(s["Batch_NoModel"], 12, BatchUi.Brush(this, "TextBrush")));
        var offer = engines.Offer;
        if (engines.OfferProgress is double progress)
        {
            box.Children.Add(new ProgressBar { Maximum = 1, Value = progress, Foreground = BatchUi.Brush(this, "AccentBrush") });
            box.Children.Add(BatchUi.Text(BatchUi.Format(s["Batch_ModelDownloading"], offer.Name), 11, secondary));
        }
        else
        {
            var download = BatchUi.Accent(BatchUi.Format(s["Batch_DownloadModel"], offer.Name, offer.Size), "recordings.batchComposer.downloadModel", () =>
            {
                engines.DownloadOffer();
                Render();
            });
            download.HorizontalAlignment = HorizontalAlignment.Left;
            box.Children.Add(download);
        }

        if (services.OpenLocalModels is { } open)
        {
            box.Children.Add(BatchUi.Link(this, s["Batch_OtherModels"], "recordings.batchComposer.otherModels", open));
        }

        var boxed = BatchUi.Box(this, box);
        AutomationProperties.SetAutomationId(boxed, "recordings.batchComposer.noModel");
        engineSection.Children.Add(boxed);
    }

    private void RenderSources()
    {
        var s = page.Strings;
        sources.Children.Clear();
        var lines = BatchPresentation.UrlLines(urls.Text);
        if (files.Count == 0 && lines.Count == 0 && recordingIds.Count == 0 && !showPicker)
        {
            sources.Children.Add(new TextBlock
            {
                Text = s["Batch_SourcesEmpty"],
                FontSize = 12,
                Foreground = BatchUi.Brush(this, "SecondaryTextBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(10, 36, 10, 36),
            });
        }

        foreach (var file in files.ToList())
        {
            sources.Children.Add(SourceRow(Path.GetFileName(file), BatchUi.GlyphDocument, () => files.Remove(file)));
        }

        foreach (var line in lines)
        {
            sources.Children.Add(SourceRow(line, BatchUi.GlyphVideo, () =>
                urls.Text = string.Join("\n", BatchPresentation.UrlLines(urls.Text).Where(l => l != line))));
        }

        foreach (var row in page.AllRows.Where(r => recordingIds.Contains(r.Id)))
        {
            sources.Children.Add(SourceRow(page.TitleFor(row), RecordingDetailView.TypeGlyph(row.Kind), () => recordingIds.Remove(row.Id)));
        }

        if (!showPicker)
        {
            return;
        }

        // 8a. RECORDINGS: a checkbox per library row not yet picked.
        sources.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 6, 0, 6), Background = BatchUi.Brush(this, "SeparatorBrush") });
        var caption = BatchUi.Caption(this, s["Batch_RecordingsCaption"]);
        caption.Margin = new Thickness(10, 0, 10, 6);
        sources.Children.Add(caption);
        foreach (var row in page.AllRows.Where(r => !recordingIds.Contains(r.Id)))
        {
            var box = new CheckBox { Content = page.TitleFor(row), FontSize = 12, Margin = new Thickness(10, 0, 10, 0) };
            box.Checked += (_, _) =>
            {
                recordingIds.Add(row.Id);
                DispatcherQueue.TryEnqueue(Render);
            };
            sources.Children.Add(box);
        }
    }

    private Grid SourceRow(string title, string glyph, Action remove)
    {
        var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(10, 7, 10, 7) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(BatchUi.Icon(glyph, 12, BatchUi.Brush(this, "SecondaryTextBrush")));
        var text = BatchUi.Text(title, 12, BatchUi.Brush(this, "TextBrush"), maxLines: 1);
        SetColumn(text, 1);
        row.Children.Add(text);
        var button = BatchUi.IconButton(BatchUi.GlyphRemove, BatchUi.Format(page.Strings["Batch_RemoveSource"], title), "recordings.batchComposer.remove", () =>
        {
            remove();
            Render();
        }, 20);
        SetColumn(button, 2);
        row.Children.Add(button);
        return row;
    }

    // Port of: NewTranscriptionBatchPanel.createBatch (spec 14 section 3.2).
    private void Create()
    {
        var s = page.Strings;
        var media = services.RemoteMedia;
        IReadOnlyList<YouTubeRemoteMediaSource> remote;
        try
        {
            remote = media.NormalizeBatch(urls.Text);
        }
        catch (FormatException ex)
        {
            ShowError(ex.Message);
            return;
        }

        if (remote.Count > 0)
        {
            media.SelectedSessionId = SelectedSession;
            media.RightsAcknowledged = true;
        }

        var existing = page.AllRows.Where(r => recordingIds.Contains(r.Id)).Select(r => r.Id).ToList(); // library order
        var service = services.Service;
        var engine = files.Count + remote.Count > 0 ? SelectedEngine : null;
        if (!service.BeginBatch(new BatchSources([.. files], remote, existing), name.Text, description.Text, engine))
        {
            ShowError(service.BatchError ?? s["Batch_AnotherActiveCreate"]);
            return;
        }

        Log.Ui.Info($"batch created files={files.Count} urls={remote.Count} rows={existing.Count}");
        if (service.LastCreatedBatchId is not Guid id)
        {
            ShowError(s["Batch_CreatedNotOpened"]);
            return;
        }

        page.ShowBatch(id);
    }

    private void ShowError(string message)
    {
        error.Text = message;
        error.Visibility = Visibility.Visible;
        error.Foreground = BatchUi.Brush(this, "NoBrush");
    }
}
