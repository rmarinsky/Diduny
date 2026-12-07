using System.Globalization;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using VirtualKey = Windows.System.VirtualKey;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// Port of: RecordingDetailView + RecordingResultView + AudioPlaybackControlView, the v1 subset (spec 05 section 3.8).
/// Header (type icon, title, More, Close), player with seek, divider, then one block: in progress, recovery,
/// processing, failed, no transcript, or the transcript (segments, source line, Copy, Transcribe again) and chapters.
/// The page owns the actions; this view draws one <see cref="RecordingRowItem"/>.
/// </summary>
// OPEN-QUESTION: decided from the docs for v1 —
// - Title is read-only (spec 05 section 3.8 [unverified]); no notes, calendar, Translate, Save…, versions (later phases).
// - Delete uses the list's confirm dialog (Recycle Bin, Q12), not the Mac "Delete “title”?" alert.
// - Speaker labels "Speaker N" and stored "Chapter N" show localized ("Спікер N", "Розділ N"); Copy and Save keep the
//   stored text, as the Mac copies it.
// - The Mac has no chapter list in the detail; the Windows pane lists chapters under the transcript, a click plays from there.
// - A translation's source line reads "Translated into <language>" (Mac: only the language name).
public sealed partial class RecordingDetailView : Grid
{
    // Segoe Fluent Icons. OPEN-QUESTION: spec 05 section 3.2 proposes Fluent System Icons; the system icon font has
    // the nearest glyphs: Mic, Globe, People, ClosedCaption, Document.
    private const string GlyphPlay = "";
    private const string GlyphPause = "";
    private const string GlyphClose = "";
    private const string GlyphWarning = "";

    private readonly RecordingsPage page;
    private readonly FontIcon typeIcon = new() { FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock title = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock meta = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly DropDownButton more = new() { FontSize = 12, Padding = new Thickness(8, 3, 6, 4), MinHeight = 0, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button close = new() { Width = 28, Height = 28 };
    private readonly Button play = new() { Width = 28, Height = 28 };
    private readonly FontIcon playGlyph = new() { FontSize = 12 };
    private readonly Slider slider = new() { Minimum = 0, StepFrequency = 0.1, IsThumbToolTipEnabled = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock time = new() { FontSize = 11, MinWidth = 70, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
    private readonly Border divider = new() { Height = 1 };
    private readonly StackPanel content = new() { Spacing = 12, Padding = new Thickness(16) };
    private readonly DispatcherQueueTimer ticker;
    private readonly Detail.DetailOrganize organize; // P7 C
    private RecordingRowItem? item;
    private bool settingSlider;
    private bool recovering;

    // P7 D: trim editor, versions, transcribe chooser (spec 12 section 9).
    private static Guid? pendingChooser;
    private readonly Button trim = new() { FontSize = 12, Padding = new Thickness(10, 3, 10, 4), MinHeight = 0, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border trimHost = new() { Padding = new Thickness(16, 0, 16, 0) };
    private readonly Core.Library.Trim.RecordingTrimNavigation navigation = new();
    private Detail.ResultView? result;
    private Detail.TranscribeChooserView? chooser;
    private Detail.TrimEditorView? trimEditor;
    private bool chooserOpen;

    public RecordingDetailView(RecordingsPage page)
    {
        this.page = page;
        AutomationProperties.SetAutomationId(this, "recordings.inspector");
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Header: padding 16/16/10/16.
        var header = new StackPanel { Spacing = 2, Padding = new Thickness(16, 16, 16, 10) };
        var titleLine = new Grid { ColumnSpacing = 8 };
        titleLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        typeIcon.FontFamily = IconFont;
        titleLine.Children.Add(typeIcon);
        SetColumn(title, 1);
        titleLine.Children.Add(title);
        AutomationProperties.SetAutomationId(title, "recordings.detail.title");
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        AutomationProperties.SetAutomationId(more, "recordings.detail.more");
        SetColumn(more, 2);
        titleLine.Children.Add(more);
        close.Style = (Style)Application.Current.Resources["CircleIconButtonStyle"];
        close.Content = new FontIcon { Glyph = GlyphClose, FontSize = 10, FontFamily = IconFont };
        close.Click += (_, _) => _ = CloseGuardedAsync(); // P7 D
        AutomationProperties.SetAutomationId(close, "Close recording detail");
        SetColumn(close, 3);
        titleLine.Children.Add(close);
        header.Children.Add(titleLine);
        header.Children.Add(meta);
        Children.Add(header);

        // Player: play 28, slider, "m:ss / m:ss" (min width 70).
        var player = new Grid { ColumnSpacing = 8, Padding = new Thickness(16, 0, 16, 10) };
        player.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        player.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        player.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        play.Style = (Style)Application.Current.Resources["CircleIconButtonStyle"];
        play.CornerRadius = new CornerRadius(14);
        playGlyph.FontFamily = IconFont;
        play.Content = playGlyph;
        play.Click += (_, _) => page.TogglePlayback(item!);
        player.Children.Add(play);
        AutomationProperties.SetAutomationId(slider, "recordings.playback.slider");
        slider.ValueChanged += OnSliderChanged;
        SetColumn(slider, 1);
        player.Children.Add(slider);
        SetColumn(time, 2);
        player.Children.Add(time);
        AddTrimButton(player); // P7 D
        SetRow(player, 1);
        Children.Add(player);

        SetRow(divider, 2);
        Children.Add(divider);

        // P7 D: the trim editor sits above the result in its own host, so a redraw of the result keeps its focus.
        var scrolled = new StackPanel();
        trimHost.Margin = new Thickness(0, 16, 0, 0);
        scrolled.Children.Add(trimHost);
        scrolled.Children.Add(content);
        var scroller = new ScrollViewer { Content = scrolled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        SetRow(scroller, 3);
        Children.Add(scroller);

        ticker = page.DispatcherQueue.CreateTimer();
        ticker.Interval = TimeSpan.FromMilliseconds(250);
        ticker.Tick += (_, _) => UpdatePosition();
        Loaded += (_, _) => ticker.Start();
        Unloaded += (_, _) => ticker.Stop();
        organize = new Detail.DetailOrganize(page, header, titleLine, title, scroller, content); // P7 C: editable title, description, project and people
        ActualThemeChanged += (_, _) => Render();
        KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                _ = CloseGuardedAsync(); // P7 D
            }
        };
    }

    public Guid? ItemId => item?.Id;

    private Localizer S => page.Strings;

    private static FontFamily IconFont => (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"];

    public void Show(RecordingRowItem row)
    {
        // P7 D: another recording while the trim editor is open asks first ("Save changes?").
        if (item is { } shown && shown.Id != row.Id && navigation.IsEditing && !DropTrimOfMissingRecording())
        {
            _ = SwitchGuardedAsync(shown.Id, row);
            return;
        }

        if (item?.Id != row.Id || item.Status != row.Status)
        {
            recovering = false;
        }

        if (item?.Id != row.Id) // P7 D
        {
            result?.Reset();
            chooserOpen = false;
        }

        item = row;
        if (pendingChooser == row.Id) // P7 D: row menu "Transcribe Again…"
        {
            pendingChooser = null;
            chooserOpen = true;
        }

        Render();
    }

    /// <summary>Draws the bound item again (new data, playback or copy state).</summary>
    public void Render()
    {
        if (item is null)
        {
            return;
        }

        var secondary = Brush("SecondaryTextBrush");
        divider.Background = Brush("SeparatorBrush");

        typeIcon.Glyph = TypeGlyph(item.Kind);
        typeIcon.Foreground = Brush(RecordingRowView.TypeBrushKey(item.Kind));
        AutomationProperties.SetName(typeIcon, page.TypeName(item.Kind));
        title.Text = page.TitleFor(item);
        title.Foreground = Brush("TextBrush");
        ToolTipService.SetToolTip(title, title.Text);
        meta.Text = MetaLine();
        meta.Foreground = secondary;

        more.Content = S["Detail_More"];
        AutomationProperties.SetName(more, S["Detail_More"]);
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        var save = new MenuFlyoutItem { Text = S["Detail_SaveTxt"], IsEnabled = !string.IsNullOrEmpty(item.TranscriptText) };
        save.Click += async (_, _) => await SaveShownAsync(); // P7 D: the version on screen
        var delete = new MenuFlyoutItem { Text = S["Detail_Delete"], IsEnabled = RecordingRowRules.CanDelete(item), Foreground = Brush("NoBrush") };
        AutomationProperties.SetAutomationId(delete, "recordings.detail.delete");
        delete.Click += async (_, _) => await page.ConfirmDeleteAsync([item]);
        menu.Items.Add(save);
        Detail.CalendarLineView.AddDetachMenuItem(menu, item.Id, S); // P7 B: "Detach from event" (spec 12 section 9.5)
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(delete);
        more.Flyout = menu;
        organize.Show(item, menu); // P7 C
        SetName(close, S["Detail_Close"]);

        var canPlay = RecordingDetailRules.CanPlay(item);
        var playing = page.Player.IsPlayingRecording(item.Id);
        playGlyph.Glyph = playing ? GlyphPause : GlyphPlay;
        playGlyph.Foreground = canPlay ? Brush("AccentBrush") : secondary;
        play.IsEnabled = canPlay;
        slider.IsEnabled = canPlay;
        SetName(play, !canPlay ? S["Row_AudioNotReady"] : playing ? S["Row_Pause"] : S["Row_Play"]);
        AutomationProperties.SetName(slider, S["Detail_PlaybackPosition"]);
        time.Foreground = secondary;
        UpdatePosition();
        RenderTrim(canPlay); // P7 D

        content.Children.Clear();
        AddYouTubeSource(); // P9: the YouTube source box near the top (spec 14 section 9)
        if (RenderVersionsAndChooser()) // P7 D
        {
            AddSourceCaptions(); // P9
            AddChapters();
            return;
        }

        switch (RecordingDetailRules.Body(item))
        {
            case RecordingDetailBody.InProgress:
                content.Children.Add(Text(S["Detail_InProgress"], 13, secondary));
                break;
            case RecordingDetailBody.Recovery:
                AddRecovery();
                break;
            case RecordingDetailBody.Processing:
                AddProcessing();
                break;
            case RecordingDetailBody.Failed:
                var error = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                error.Children.Add(new FontIcon { Glyph = GlyphWarning, FontSize = 13, FontFamily = IconFont, Foreground = Brush("NoBrush"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) });
                error.Children.Add(Text(string.IsNullOrEmpty(item.ErrorMessage) ? S["Preview_Failed"] : item.ErrorMessage, 13, Brush("NoBrush")));
                content.Children.Add(error);
                content.Children.Add(AccentButton(S["Detail_TryAgain"], "recordings.detail.tryAgain", () => page.ProcessAsync(item)));
                break;
            case RecordingDetailBody.NoTranscript:
                content.Children.Add(AccentButton(S["Detail_MakeTranscript"], "recordings.detail.transcribe", () => page.ProcessAsync(item)));
                break;
            default:
                AddTranscript();
                break;
        }

        AddSourceCaptions(); // P9: caption boxes after the transcript (spec 14 section 9)
        if (Detail.NotesSection.For(item.Id) is { } notesBlock)
        {
            content.Children.Add(notesBlock); // P7 E: the notes block after the result (spec 12 section 9.5)
        }

        AddChapters();
        Detail.CalendarLineView.AddTo(content, item.Id, S); // P7 B: the calendar line (spec 12 section 6.3)
    }

    // MARK: - Blocks

    private void AddRecovery()
    {
        var failed = !string.IsNullOrEmpty(item!.StatusDetail);
        var duration = RecordingDetailRules.DurationText(item);
        content.Children.Add(Text(failed ? S["Detail_RecoveryFailedTitle"] : S["Detail_RecoveryTitle"], 14, Brush("TextBrush"), semibold: true));
        content.Children.Add(Text(failed ? S["Detail_RecoveryFailedBody"] : Format(S["Detail_RecoveryBody"], duration), 14, Brush("TextBrush")));
        if (failed)
        {
            content.Children.Add(Text(item.StatusDetail!, 12, Brush("NoBrush")));
        }

        var steps = new StackPanel { Spacing = 4 };
        steps.Children.Add(Step("1", S["Detail_RecoveryStep1"], current: true));
        steps.Children.Add(Step("2", S["Detail_RecoveryStep2"], current: false));
        content.Children.Add(steps);

        if (recovering)
        {
            var busy = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            busy.Children.Add(new ProgressRing { Width = 16, Height = 16, IsActive = true, Foreground = Brush("AccentBrush") });
            busy.Children.Add(Text(S["Detail_Recovering"], 13, Brush("TextBrush")));
            content.Children.Add(busy);
            return;
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(AccentButton(failed ? S["Detail_TryAgain"] : S["Detail_RecoverAudio"], "recordings.detail.recover",
            () => Recover(() => page.SaveAudioOnlyAsync(item))));
        var discard = ChipButton(S["Detail_Discard"], "recordings.detail.discard", () => page.ConfirmDiscardAsync(item));
        discard.Foreground = Brush("NoBrush");
        buttons.Children.Add(discard);
        content.Children.Add(buttons);

        var link = new HyperlinkButton { Content = S["Detail_RecoverAndTranscribe"], FontSize = 12, Padding = new Thickness(0), Foreground = Brush("AccentTextBrush") };
        link.Click += async (_, _) => await Recover(() => page.ProcessAsync(item));
        content.Children.Add(link);
    }

    private async Task Recover(Func<Task> action)
    {
        recovering = true;
        Render();
        try
        {
            await action();
        }
        finally
        {
            recovering = false;
            Render();
        }
    }

    private void AddProcessing()
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        line.Children.Add(new ProgressRing { Width = 16, Height = 16, IsActive = true, Foreground = Brush("AccentBrush") });
        line.Children.Add(Text(item!.Queued ? S["Preview_Queued"] : S["Preview_Transcribing"], 14, Brush("TextBrush"), semibold: true));
        var block = new StackPanel { Spacing = 6 };
        block.Children.Add(line);
        if (item.Progress is double progress)
        {
            block.Children.Add(new ProgressBar { Maximum = 1, Value = progress, Foreground = Brush("AccentBrush") });
        }

        var hasText = !string.IsNullOrEmpty(item.TranscriptText);
        block.Children.Add(Text(hasText ? S["Detail_LeaveScreen"] : Format(S["Detail_ProcessingNoText"], RecordingDetailRules.DurationText(item)), 12, Brush("SecondaryTextBrush")));
        content.Children.Add(block);
        if (hasText)
        {
            // While a new run works, the text the recording already has stays readable.
            var caption = Text(S["Detail_CurrentUntilNew"], 12, Brush("SecondaryTextBrush"), semibold: true);
            caption.Margin = new Thickness(0, 4, 0, 0);
            content.Children.Add(caption);
            content.Children.Add(Transcript(Brush("SecondaryTextBrush")));
        }
    }

    private void AddTranscript()
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        buttons.Children.Add(ChipButton(S["Detail_TranscribeAgain"], "recordings.result.again", () => page.ProcessAsync(item!)));
        var copied = page.IsCopied(item!.Id);
        buttons.Children.Add(ChipButton(copied ? S["Row_Copied"] : S["Detail_Copy"], "recordings.result.copy", () =>
        {
            page.Copy(item);
            return Task.CompletedTask;
        }));
        content.Children.Add(buttons);

        var source = item.TranscriptSource switch
        {
            TranscriptSourceKind.Local => S["Detail_SourceLocal"],
            TranscriptSourceKind.Translation => Format(S["Detail_SourceTranslation"],
                item.TranslationTarget is { } code ? ShortcutText.Language(S, code) : string.Empty),
            _ => S["Detail_SourceCloud"],
        };
        var when = item.ProcessedAt is DateTimeOffset at ? ". " + page.DateText(at) : string.Empty;
        content.Children.Add(Text(source + when, 12, Brush("SecondaryTextBrush")));
        content.Children.Add(Transcript(Brush("TextBrush")));
    }

    /// <summary>The transcript, selectable: "[mm:ss] Speaker N: text" paragraphs for segments, else the plain text.</summary>
    private RichTextBlock Transcript(Brush foreground)
    {
        var text = new RichTextBlock
        {
            FontSize = 14,
            LineHeight = 20,
            Foreground = foreground,
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.Wrap,
        };
        AutomationProperties.SetAutomationId(text, "recordings.result.text");
        var lines = RecordingDetailRules.Lines(item!.Segments);
        if (lines.Count == 0)
        {
            var paragraph = new Paragraph();
            paragraph.Inlines.Add(new Run { Text = item.TranscriptText ?? string.Empty });
            text.Blocks.Add(paragraph);
            return text;
        }

        foreach (var line in lines)
        {
            var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 8) };
            paragraph.Inlines.Add(new Run { Text = "[" + line.Timestamp + "] ", Foreground = Brush("SecondaryTextBrush"), FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 });
            var speaker = line.SpeakerNumber is { } n ? Format(S["Detail_Speaker"], n) : line.SpeakerName;
            speaker = organize.SpeakerName(line.SpeakerNumber is { } number ? "Speaker " + number : line.SpeakerName ?? string.Empty) ?? speaker; // P7 C
            if (speaker is not null)
            {
                paragraph.Inlines.Add(new Run { Text = speaker + ": ", FontWeight = FontWeights.SemiBold });
            }

            paragraph.Inlines.Add(new Run { Text = line.Text });
            text.Blocks.Add(paragraph);
        }

        return text;
    }

    /// <summary>Meeting chapters; a click plays from the chapter's time.</summary>
    private void AddChapters()
    {
        var chapters = RecordingDetailRules.Chapters(item!.Chapters);
        if (chapters.Count == 0)
        {
            return;
        }

        var block = new StackPanel { Spacing = 2 };
        var heading = Text(S["Detail_Chapters"], 13, Brush("TextBrush"), semibold: true);
        heading.Margin = new Thickness(0, 4, 0, 4);
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level3);
        block.Children.Add(heading);
        var canPlay = RecordingDetailRules.CanPlay(item);
        foreach (var chapter in chapters)
        {
            var label = chapter.Number is int n ? Format(S["Detail_Chapter"], n) : chapter.Label;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            row.Children.Add(new TextBlock { Text = chapter.Timestamp, FontSize = 12, Foreground = Brush("AccentTextBrush"), FontFamily = new FontFamily("Cascadia Mono, Consolas"), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = label, FontSize = 13, Foreground = Brush("TextBrush"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            var button = new Button
            {
                Content = row,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(6, 4, 6, 4),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                IsEnabled = canPlay,
            };
            AutomationProperties.SetName(button, label + ", " + chapter.Timestamp);
            var seconds = chapter.Seconds;
            button.Click += (_, _) => page.PlayFrom(item, seconds);
            block.Children.Add(button);
        }

        content.Children.Add(block);
    }

    // MARK: - Player

    private void UpdatePosition()
    {
        if (item is null)
        {
            return;
        }

        var loaded = page.Player.CurrentId == item.Id;
        var duration = RecordingDetailRules.EffectiveDuration(loaded ? page.Player.Duration : 0, item.DurationSeconds);
        var position = loaded ? Math.Min(page.Player.Position, duration) : 0;
        settingSlider = true;
        slider.Maximum = duration;
        slider.Value = position;
        settingSlider = false;
        time.Text = RecordingDetailRules.PositionText(position, duration);
    }

    private void OnSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (settingSlider || item is null)
        {
            return;
        }

        if (page.Player.CurrentId == item.Id)
        {
            page.Player.Seek(e.NewValue);
        }
        else
        {
            page.PlayFrom(item, e.NewValue);
        }

        time.Text = RecordingDetailRules.PositionText(e.NewValue, slider.Maximum);
    }

    // MARK: - Text

    /// <summary>Port of: RecordingDetailView meta line: "&lt;date&gt; – &lt;end&gt;. m:ss" plus ". Recovered…".</summary>
    private string MetaLine()
    {
        var start = page.DateText(item!.CreatedAt);
        var date = item.Status == RecordingRowStatus.Recording
            ? start + " – …"
            : item.EndedAt is DateTimeOffset end ? start + " – " + page.TimeText(end) : start;
        return date + ". " + RecordingDetailRules.DurationText(item) + (item.Recovered ? S["Detail_Recovered"] : string.Empty);
    }

    internal static string TypeGlyph(RecordingRowKind kind) => kind switch
    {
        RecordingRowKind.Translation => "",
        RecordingRowKind.Meeting => "",
        RecordingRowKind.MeetingTranslation => "",
        RecordingRowKind.FileTranscription => "",
        _ => "",
    };

    private static string Format(string format, object value) => string.Format(CultureInfo.CurrentCulture, format, value);

    // MARK: - Pieces

    private StackPanel Step(string number, string text, bool current)
    {
        var step = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var badge = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Background = current ? Brush("AccentFillBrush") : null,
            BorderBrush = Brush(current ? "AccentFillBrush" : "SecondaryTextBrush"),
            BorderThickness = new Thickness(1.2),
            Child = new TextBlock
            {
                Text = number,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brush(current ? "OnAccentBrush" : "SecondaryTextBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        step.Children.Add(badge);
        step.Children.Add(Text(text, 13, Brush(current ? "TextBrush" : "SecondaryTextBrush"), semibold: current));
        return step;
    }

    private static TextBlock Text(string text, double size, Brush foreground, bool semibold = false) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = foreground,
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = false,
        FontWeight = semibold ? FontWeights.SemiBold : FontWeights.Normal,
    };

    private static Button AccentButton(string text, string id, Func<Task> action) => Action("BrandAccentButtonStyle", text, id, action);

    private static Button ChipButton(string text, string id, Func<Task> action) => Action("ChipButtonStyle", text, id, action);

    private static Button Action(string style, string text, string id, Func<Task> action)
    {
        var button = new Button { Style = (Style)Application.Current.Resources[style], Content = text };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += async (_, _) => await action();
        return button;
    }

    private static void SetName(Button button, string name)
    {
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
    }

    private Brush Brush(string key) => ThemeBrushes.Get(this, key);
}
