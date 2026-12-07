using Diduny.Win.Core.Library;
using Diduny.Win.Core.Library.Versions;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace Diduny.Win.Main.Pages.Detail;

// Port of: RecordingResultView (Diduny/Features/RecordingsLibrary/RecordingResultView.swift), spec 12 sections 9.2, 9.4.
/// <summary>
/// The result block: "Transcribe again · Translate | Copy · Save…", language tabs (Original + one per translation),
/// the caption with "Previous versions (N)", the list of earlier versions, the earlier-version banner, the stale-range
/// note and the text of the version on screen. Copy and Save take the version on screen. One instance per detail pane;
/// <see cref="Reset"/> when another recording opens.
/// </summary>
internal sealed class ResultView
{
    private static readonly TimeSpan CopiedHold = TimeSpan.FromMilliseconds(1200);

    private readonly RecordingsPage page;
    private readonly IRecordingTools tools;
    private readonly Action rerender;
    private readonly Action transcribeAgain;
    private readonly DispatcherQueueTimer copiedTimer;
    private string? tab;
    private Guid? viewedVersionId;
    private bool showsPrevious;
    private string? translatingTo;
    private bool copied;

    public ResultView(RecordingsPage page, IRecordingTools tools, Action rerender, Action transcribeAgain)
    {
        this.page = page;
        this.tools = tools;
        this.rerender = rerender;
        this.transcribeAgain = transcribeAgain;
        copiedTimer = page.DispatcherQueue.CreateTimer();
        copiedTimer.Interval = CopiedHold;
        copiedTimer.IsRepeating = false;
        copiedTimer.Tick += (_, _) =>
        {
            copied = false;
            rerender();
        };
    }

    private Localizer S => page.Strings;

    public void Reset()
    {
        tab = null;
        viewedVersionId = null;
        showsPrevious = false;
        copied = false;
    }

    /// <summary>The version on screen (Copy, Save… and "Save transcript as TXT…" take it).</summary>
    public TranscriptVersion? Shown(Recording recording) => new RecordingVersions(recording).Shown(tab, viewedVersionId);

    public FrameworkElement Build(Recording recording, RecordingRowItem item)
    {
        var versions = new RecordingVersions(recording);
        var current = versions.Current;
        var translation = tab is null ? null : versions.Translations.FirstOrDefault(v => v.TargetLanguageCode == tab);
        if (translation is null)
        {
            tab = null;
        }

        var shown = versions.Shown(tab, viewedVersionId);
        var block = new StackPanel { Spacing = 8 };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(DetailUi.Chip(S["Detail_TranscribeAgain"], "recordings.result.again", transcribeAgain));
        row.Children.Add(TranslateMenu(recording, versions));
        var textActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        textActions.Children.Add(DetailUi.Chip(copied ? S["Row_Copied"] : S["Detail_Copy"], "recordings.result.copy", () => Copy(recording, shown)));
        textActions.Children.Add(DetailUi.Chip(S["Transcribe_Save"], "recordings.result.save", () =>
        {
            if (shown is not null)
            {
                _ = DetailUi.SaveTextAsync(page, page.TitleFor(item), shown.DisplayText);
            }
        }));
        if (translatingTo is not null)
        {
            textActions.Children.Add(new ProgressRing { Width = 16, Height = 16, IsActive = true, Foreground = Brush("AccentBrush") });
        }

        // OPEN-QUESTION: the Mac puts the four buttons in one line when they fit (ViewThatFits); Windows always uses
        // its two-line form, so the Ukrainian labels never cut in the 400 epx inspector.
        block.Children.Add(row);
        block.Children.Add(textActions);

        if (versions.Translations.Count > 0)
        {
            block.Children.Add(Tabs(versions));
        }

        if (shown is null)
        {
            return block;
        }

        var caption = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        caption.Children.Add(DetailUi.Text(Caption(shown, current), 12, Brush("SecondaryTextBrush")));
        if (translation is null && versions.PreviousCount > 0)
        {
            var previous = new HyperlinkButton
            {
                Content = showsPrevious ? S["Versions_HidePrevious"] : DetailUi.Format(S["Versions_Previous"], versions.PreviousCount),
                FontSize = 12,
                Padding = new Thickness(0),
                Foreground = Brush("AccentTextBrush"),
            };
            AutomationProperties.SetAutomationId(previous, "recordings.result.previous");
            previous.Click += (_, _) =>
            {
                showsPrevious = !showsPrevious;
                rerender();
            };
            caption.Children.Add(previous);
        }

        block.Children.Add(caption);
        if (showsPrevious && translation is null)
        {
            block.Children.Add(PreviousList(versions, shown));
        }

        if (translation is null && shown.Id != current?.Id)
        {
            var banner = new Grid { ColumnSpacing = 8 };
            banner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            banner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            banner.Children.Add(DetailUi.Text(S["Versions_EarlierBanner"], 13, Brush("TextBrush")));
            var back = new HyperlinkButton { Content = S["Versions_BackToCurrent"], FontSize = 13, Padding = new Thickness(0), Foreground = Brush("AccentTextBrush") };
            back.Click += (_, _) =>
            {
                viewedVersionId = null;
                rerender();
            };
            Grid.SetColumn(back, 1);
            banner.Children.Add(back);
            block.Children.Add(DetailUi.Box(page, banner, "TintBrush"));
        }

        if (Core.Library.Trim.RecordingTrimRules.IsStale(shown, recording))
        {
            block.Children.Add(DetailUi.Text(S["Trim_StaleVersion"], 12, Brush("SecondaryTextBrush")));
        }

        block.Children.Add(Transcript(shown));
        return block;
    }

    // MARK: - Pieces

    private FrameworkElement Tabs(RecordingVersions versions)
    {
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        AutomationProperties.SetName(tabs, S["Versions_TranscriptLanguage"]);
        tabs.Children.Add(Tab(S["Versions_Original"], null, "recordings.result.tab.original"));
        foreach (var version in versions.Translations)
        {
            var code = version.TargetLanguageCode ?? string.Empty;
            tabs.Children.Add(Tab(LanguageName(code), code, "recordings.result.tab." + code));
        }

        return tabs;
    }

    private ToggleButton Tab(string title, string? code, string id)
    {
        var button = new ToggleButton { Content = title, IsChecked = tab == code, FontSize = 12, Padding = new Thickness(10, 3, 10, 4), MinHeight = 0 };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) =>
        {
            tab = code;
            rerender();
        };
        return button;
    }

    private Border PreviousList(RecordingVersions versions, TranscriptVersion shown)
    {
        var list = new StackPanel { Spacing = 0 };
        for (var i = 0; i < versions.Originals.Count; i++)
        {
            var version = versions.Originals[i];
            var index = i;
            var line = new Grid { ColumnSpacing = 8 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = DetailUi.Text(VersionName(version) + (index == 0 ? S["Versions_CurrentSuffix"] : string.Empty), 13, Brush("TextBrush"), semibold: version.Id == shown.Id);
            line.Children.Add(name);
            var when = DetailUi.Text(page.DateText(version.CreatedAt), 12, Brush("SecondaryTextBrush"));
            Grid.SetColumn(when, 1);
            line.Children.Add(when);
            var button = new Button
            {
                Content = line,
                Background = version.Id == shown.Id ? Brush("ChipBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8, 5, 8, 5),
                CornerRadius = new CornerRadius(5),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            button.Click += (_, _) =>
            {
                viewedVersionId = index == 0 ? null : version.Id;
                rerender();
            };
            list.Children.Add(button);
        }

        var box = DetailUi.Box(page, list);
        box.Padding = new Thickness(4);
        return box;
    }

    private DropDownButton TranslateMenu(Recording recording, RecordingVersions versions)
    {
        var button = new DropDownButton
        {
            Content = S["Versions_Translate"],
            IsEnabled = versions.Current is not null && translatingTo is null,
            Padding = new Thickness(10, 4, 8, 5),
        };
        AutomationProperties.SetAutomationId(button, "recordings.result.translate");
        ToolTipService.SetToolTip(button, S["Versions_TextGoesToDiduny"]);
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        menu.Items.Add(new MenuFlyoutItem { Text = S["Versions_TextGoesToDiduny"], IsEnabled = false });
        var favorites = tools.FavoriteLanguages;
        foreach (var code in favorites)
        {
            menu.Items.Add(LanguageItem(recording, versions, code));
        }

        var all = new MenuFlyoutSubItem { Text = S["Versions_AllLanguages"] };
        foreach (var code in SupportedLanguage.CloudLanguageCodes.Where(c => !favorites.Contains(c)))
        {
            all.Items.Add(LanguageItem(recording, versions, code));
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(all);
        button.Flyout = menu;
        return button;
    }

    private MenuFlyoutItem LanguageItem(Recording recording, RecordingVersions versions, string code)
    {
        var item = new MenuFlyoutItem { Text = LanguageName(code) + (versions.HasTranslation(code) ? S["Versions_DoneRedo"] : string.Empty) };
        item.Click += (_, _) => _ = TranslateAsync(recording.Id, versions.Current, code);
        return item;
    }

    /// <summary>Translates the current transcript's text; no audio is uploaded again.</summary>
    private async Task TranslateAsync(Guid id, TranscriptVersion? version, string code)
    {
        if (version is null)
        {
            return;
        }

        translatingTo = code;
        rerender();
        var ok = await tools.TranslateAsync(id, version, code);
        translatingTo = null;
        if (ok)
        {
            tab = code;
        }

        rerender();
        if (!ok)
        {
            await DetailUi.MessageAsync(page, S["Versions_TranslateFailed"], S["Dialog_OK"]);
        }
    }

    private void Copy(Recording recording, TranscriptVersion? shown)
    {
        if (shown is null || !page.Services.Clipboard.SetText(RecordingCopyText.Prepare(shown.DisplayText, recording.Type)))
        {
            return;
        }

        copied = true;
        copiedTimer.Stop();
        copiedTimer.Start();
        rerender();
    }

    /// <summary>The version's text, selectable: "[mm:ss] Speaker N: text" paragraphs for segments, else the plain text.</summary>
    private RichTextBlock Transcript(TranscriptVersion version)
    {
        var text = new RichTextBlock
        {
            FontSize = 14,
            LineHeight = 20,
            Foreground = Brush("TextBrush"),
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.Wrap,
        };
        AutomationProperties.SetAutomationId(text, "recordings.result.text");
        var lines = RecordingDetailRules.Lines(version.Segments);
        if (lines.Count == 0)
        {
            var paragraph = new Paragraph();
            paragraph.Inlines.Add(new Run { Text = version.Text });
            text.Blocks.Add(paragraph);
            return text;
        }

        foreach (var line in lines)
        {
            var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 8) };
            paragraph.Inlines.Add(new Run { Text = "[" + line.Timestamp + "] ", Foreground = Brush("SecondaryTextBrush"), FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 });
            var speaker = line.SpeakerNumber is { } n ? DetailUi.Format(S["Detail_Speaker"], n) : line.SpeakerName;
            if (speaker is not null)
            {
                paragraph.Inlines.Add(new Run { Text = speaker + ": ", FontWeight = FontWeights.SemiBold });
            }

            paragraph.Inlines.Add(new Run { Text = line.Text });
            text.Blocks.Add(paragraph);
        }

        return text;
    }

    // MARK: - Text

    private string Caption(TranscriptVersion version, TranscriptVersion? current)
    {
        var when = page.DateText(version.CreatedAt);
        if (version.Kind == TranscriptVersion.VersionKind.Translation && current is not null)
        {
            return DetailUi.Format(S["Versions_TranslatedFrom"], VersionName(current), when);
        }

        return VersionName(version) + ". " + when;
    }

    private string VersionName(TranscriptVersion version) => version.Kind switch
    {
        TranscriptVersion.VersionKind.Cloud => S["Versions_Cloud"],
        TranscriptVersion.VersionKind.Local => version.ModelIdentifier is { } model ? DetailUi.Format(S["Versions_LocalModel"], model) : S["Versions_Local"],
        _ => LanguageName(version.TargetLanguageCode ?? string.Empty),
    };

    private string LanguageName(string code) => ShortcutText.Language(S, code);

    private Brush Brush(string key) => DetailUi.Brush(page, key);
}
