using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings.Translation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace Diduny.Win.EdgePanel;

// Port of: the Translate meeting parts of the command home (EdgeCommandHome.swift: the tile) and the live panel
// (TranslateMeetingPanelView / TranslateMeetingPanelModel: Between, Engine, caption, "Show original text", the turns,
// the calm box) and LiveMeetingInputs.pickMeetingTranslationEngine (the Engine field switches while it records).
// Spec 11 sections 4.1 and 4.3.
public sealed partial class EdgePanelController
{
    private TranslateMeetingSession? translateMeeting;
    private IReadOnlyList<TranslationLanguagePair> translateMeetingPairs = [];
    private IReadOnlyList<TranslateMeetingTurn> translateMeetingTurns = [];
    private bool translateMeetingShowOriginal;

    /// <summary>The Translate meeting tile, the tray and the shortcut: idle → start, recording → stop.</summary>
    public event Action? TranslateMeetingToggleRequested;

    /// <summary>A pair picked in Between while a live Translate meeting records.</summary>
    public event Action<TranslationLanguagePair>? TranslateMeetingPairChosen;

    /// <summary>"Show original text" / "Hide original text" was clicked; the host keeps the choice.</summary>
    public event Action<bool>? TranslateMeetingShowOriginalChanged;

    /// <summary>An engine picked in the Engine field while a Translate meeting records (engine id).</summary>
    public event Action<string>? TranslateMeetingEngineChosen;

    /// <summary>The engines the Engine field offers, with whether each can run now. Default: none (a static field).</summary>
    public Func<IReadOnlyList<TranslateMeetingEngineOption>> TranslateMeetingEngines { get; set; } = () => [];

    private bool IsTranslateMeeting => translateMeeting is not null && meetingMode is not null;

    /// <summary>The tile caption: "Live · EN ↔ UK" or "After Stop → UK". Call at start and when the setting changes.</summary>
    public void SetTranslateMeetingTile(string engineId, TranslationLanguagePair pair)
    {
        view.TranslateMeetingCaption.Text = TrText(TranslateMeetingCaptions.TileCaption(engineId, pair));
        AutomationProperties.SetName(view.TranslateMeetingTile, $"{strings[MeetingTranslationKeys.Tile]}, {view.TranslateMeetingCaption.Text}");
    }

    /// <summary>The live panel shows this Translate meeting; null = a plain meeting, dictation or nothing.</summary>
    public void SetTranslateMeeting(TranslateMeetingSession? session, IReadOnlyList<TranslationLanguagePair> offeredPairs, bool showOriginal)
    {
        translateMeeting = session;
        translateMeetingPairs = offeredPairs ?? [];
        translateMeetingShowOriginal = showOriginal;
        if (session is null)
        {
            translateMeetingTurns = [];
        }

        Log.Ui.Info($"edge panel translate meeting session={session is not null} live={session?.IsLive ?? false}");
        RenderLiveMode();
    }

    /// <summary>The turns so far (earlier pairs, markers, then the current ones). Shown in the panel only, never logged.</summary>
    public void UpdateTranslateMeetingTurns(IReadOnlyList<TranslateMeetingTurn> turns)
    {
        turns ??= [];
        if (!turns.SequenceEqual(translateMeetingTurns))
        {
            liveCopied = false;
        }

        translateMeetingTurns = turns;
        RenderTranslateMeetingTurns();
        RenderCopy();
    }

    private TranslateMeetingPanelModel? TranslateMeetingModel() => translateMeeting is { } session
        ? new TranslateMeetingPanelModel(session.Pair, translateMeetingPairs, new TranslateMeetingEngineOption(session.EngineId), TranslateMeetingEngines())
        : null;

    private void FillTranslateMeetingText()
    {
        view.TranslateMeetingTitle.Text = strings[MeetingTranslationKeys.Tile];
        view.TranslateMeetingBetweenLabel.Text = strings[MeetingTranslationKeys.Between];
        view.TranslateMeetingEngineLabel.Text = strings["Panel_Engine"];
        view.TranslateMeetingCalmTitle.Text = strings[MeetingTranslationKeys.CalmTitle];
        Name(view.TranslateMeetingBetweenField, MeetingTranslationKeys.Between);
        Name(view.TranslateMeetingEngineField, "Panel_Engine");
        AutomationProperties.SetName(view.TranslateMeetingTile, strings[MeetingTranslationKeys.Tile]);
    }

    private void WireTranslateMeeting()
    {
        motion.AttachPress(view.TranslateMeetingTile);
        view.TranslateMeetingTile.Click += (_, _) =>
        {
            Log.Ui.Info($"edge panel tile translate meeting");
            TranslateMeetingToggleRequested?.Invoke();
        };
        view.TranslateMeetingBetweenField.Click += (_, _) =>
        {
            if (TranslateMeetingModel() is { IsLive: true } model && phase == LivePhase.Recording)
            {
                BetweenMenu(model).ShowAt(view.TranslateMeetingBetweenField);
            }
        };
        view.TranslateMeetingEngineField.Click += (_, _) =>
        {
            if (TranslateMeetingModel() is { } model && phase == LivePhase.Recording && model.Engines.Count > 1)
            {
                EngineMenu(model).ShowAt(view.TranslateMeetingEngineField);
            }
        };
        view.TranslateMeetingOriginalLink.Click += (_, _) =>
        {
            translateMeetingShowOriginal = !translateMeetingShowOriginal;
            Log.Ui.Info($"edge panel translate meeting original={translateMeetingShowOriginal}");
            TranslateMeetingShowOriginalChanged?.Invoke(translateMeetingShowOriginal);
            RenderTranslateMeetingLink();

            // 150 ms fade, as the Mac withAnimation(.easeInOut(duration: 0.15)).
            view.TranslateMeetingTranscriptText.Opacity = 0;
            RenderTranslateMeetingTurns();
            motion.FadeTo(view.TranslateMeetingTranscriptText, 1, 150);
        };
    }

    /// <summary>Title, fields, caption and the blocks of the Translate meeting; the plain meeting blocks hide.</summary>
    private void RenderTranslateMeetingMode()
    {
        var active = IsTranslateMeeting;
        view.TranslateMeetingContent.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (!active || TranslateMeetingModel() is not { } model)
        {
            view.LiveCaption.Visibility = Visibility.Visible;
            view.TranscriptBox.Visibility = Visibility.Visible;
            return;
        }

        view.MeetingSegments.Visibility = Visibility.Collapsed;
        view.MeetingEngineField.Visibility = Visibility.Collapsed;
        view.TranscriptBox.Visibility = Visibility.Collapsed;
        view.LiveCaption.Visibility = Visibility.Collapsed;
        view.LiveTitle.Text = strings[MeetingTranslationKeys.Title];
        view.LiveIconGlyph.Glyph = GlobeGlyph;
        AutomationProperties.SetAutomationId(view.Live, "livePanel.translateMeeting");

        var pairLabel = model.Pair.ShortLabel;
        view.TranslateMeetingBetweenValue.Text = pairLabel;
        AutomationProperties.SetName(view.TranslateMeetingBetweenField, $"{strings[MeetingTranslationKeys.Between]}, {pairLabel}");
        var canPick = model.IsLive && model.OfferedPairs.Count > 0;
        view.TranslateMeetingBetweenField.IsHitTestVisible = canPick;
        view.TranslateMeetingBetweenField.IsTabStop = canPick;
        view.TranslateMeetingBetweenField.Background = (Brush)ThemeResources.Get(view, canPick ? "TintBrush" : "BoxBrush");
        view.TranslateMeetingBetweenValue.Foreground = (Brush)ThemeResources.Get(view, canPick ? "AccentTextBrush" : "TextBrush");
        view.TranslateMeetingBetweenChevron.Visibility = canPick ? Visibility.Visible : Visibility.Collapsed;
        view.TranslateMeetingEngineValue.Text = EngineName(model.Engine.EngineId);
        AutomationProperties.SetName(view.TranslateMeetingEngineField, $"{strings["Panel_Engine"]}, {view.TranslateMeetingEngineValue.Text}");

        // Mac: a static field with one engine; a menu while it records.
        var canSwitch = phase == LivePhase.Recording && model.Engines.Count > 1;
        view.TranslateMeetingEngineField.IsHitTestVisible = canSwitch;
        view.TranslateMeetingEngineField.IsTabStop = canSwitch;
        view.TranslateMeetingEngineField.Background = (Brush)ThemeResources.Get(view, canSwitch ? "TintBrush" : "BoxBrush");
        view.TranslateMeetingEngineValue.Foreground = (Brush)ThemeResources.Get(view, canSwitch ? "AccentTextBrush" : "TextBrush");
        view.TranslateMeetingEngineChevron.Visibility = canSwitch ? Visibility.Visible : Visibility.Collapsed;
        view.TranslateMeetingCaptionText.Text = TrText(model.Caption);
        view.TranslateMeetingCalmDetail.Text = model.CalmDetail is { } detail ? TrText(detail) : string.Empty;
        RenderTranslateMeetingLink();
        RenderTranslateMeetingTurns();
    }

    private void RenderTranslateMeetingLink()
    {
        var model = TranslateMeetingModel();
        view.TranslateMeetingOriginalLink.Visibility = model is { ShowsOriginalLink: true } ? Visibility.Visible : Visibility.Collapsed;
        view.TranslateMeetingOriginalLink.Content = strings[translateMeetingShowOriginal ? MeetingTranslationKeys.HideOriginal : MeetingTranslationKeys.ShowOriginal];
    }

    /// <summary>Label "Speaker 1 · UK → EN" (accent), the translation, the original in grey when shown; a marker line
    /// for a pair change. The calm box without live text.</summary>
    private void RenderTranslateMeetingTurns()
    {
        if (!IsTranslateMeeting || translateMeeting is not { } session)
        {
            return;
        }

        var calm = !session.IsLive;
        view.TranslateMeetingCalm.Visibility = calm ? Visibility.Visible : Visibility.Collapsed;
        view.TranslateMeetingScroll.Visibility = calm ? Visibility.Collapsed : Visibility.Visible;
        var blocks = view.TranslateMeetingTranscriptText.Blocks;
        blocks.Clear();
        if (calm)
        {
            return;
        }

        var secondary = (Brush)ThemeResources.Get(view, "SecondaryTextBrush");
        if (translateMeetingTurns.Count == 0)
        {
            var listening = new Paragraph();
            listening.Inlines.Add(new Run { Text = strings["Live_Listening"], Foreground = secondary });
            blocks.Add(listening);
            return;
        }

        var speakerFormat = strings["Live_Speaker"];
        foreach (var turn in translateMeetingTurns)
        {
            var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 4) };
            if (turn.Marker is { } marker)
            {
                paragraph.Inlines.Add(new Run { Text = TrText(marker), Foreground = secondary, FontSize = (double)Application.Current.Resources["CaptionFontSize"] });
                blocks.Add(paragraph);
                continue;
            }

            if (turn.Label(speakerFormat) is { } label)
            {
                paragraph.Inlines.Add(new Run
                {
                    Text = label,
                    FontSize = (double)Application.Current.Resources["CaptionFontSize"],
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = (Brush)ThemeResources.Get(view, "AccentTextBrush"),
                });
                paragraph.Inlines.Add(new LineBreak());
            }

            var hasTranslation = !string.IsNullOrWhiteSpace(turn.Translation);
            paragraph.Inlines.Add(new Run { Text = hasTranslation ? turn.Translation : turn.Original, Foreground = hasTranslation ? null : secondary });
            if (translateMeetingShowOriginal && hasTranslation && !string.IsNullOrWhiteSpace(turn.Original))
            {
                paragraph.Inlines.Add(new LineBreak());
                paragraph.Inlines.Add(new Run { Text = turn.Original, Foreground = secondary });
            }

            blocks.Add(paragraph);
        }

        view.TranslateMeetingScroll.UpdateLayout();
        view.TranslateMeetingScroll.ChangeView(null, view.TranslateMeetingScroll.ScrollableHeight, null, disableAnimation: true);
    }

    /// <summary>The Recording status without live text ("Recording · no live text"); null otherwise.</summary>
    private string? TranslateMeetingStatus() =>
        IsTranslateMeeting && TranslateMeetingModel() is { NotLiveStatus: { } status } ? TrText(status) : null;

    private bool TranslateMeetingHasText => translateMeetingTurns.Any(t => t.Marker is null);

    /// <summary>Copy in the live panel: the translated turns with their labels.</summary>
    private string TranslateMeetingCopyText() =>
        TranslateMeetingTranscript.Text(translateMeetingTurns.Where(t => t.Marker is null), strings["Live_Speaker"]).Trim();

    // Port of: TranslateMeetingPanelModel.betweenMenu: the pairs from Your languages, then "Other languages...".
    private MenuFlyout BetweenMenu(TranslateMeetingPanelModel model)
    {
        var menu = PanelMenu();
        var menuModel = model.BetweenMenu;
        foreach (var group in menuModel.Groups)
        {
            if (menu.Items.Count > 0)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
            }

            if (group.HeaderKey is { } header)
            {
                menu.Items.Add(Header(strings[header]));
            }

            foreach (var row in group.Rows)
            {
                var title = row.Pair is { } pair ? $"{LanguageName(pair.LanguageA)} ↔ {LanguageName(pair.LanguageB)}" : strings[row.TitleKey!];
                var subline = row.Subline is { } s ? TrText(s) : null;
                var id = row.Id;
                menu.Items.Add(Row(title, subline, id == menuModel.SelectedId, row.IsEnabled, () => PickBetween(model, id)));
            }
        }

        return menu;
    }

    // Port of: TranslateMeetingPanelModel.engineMenu: "Cloud" then "On this PC"; a row that cannot run is disabled with
    // the reason.
    private MenuFlyout EngineMenu(TranslateMeetingPanelModel model)
    {
        var menu = PanelMenu();
        var menuModel = model.EngineMenu;
        foreach (var group in menuModel.Groups.Where(g => g.Rows.Count > 0))
        {
            if (menu.Items.Count > 0)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
            }

            if (group.HeaderKey is { } header)
            {
                menu.Items.Add(Header(strings[header]));
            }

            foreach (var row in group.Rows)
            {
                if (row.EngineId is not { } engineId)
                {
                    continue;
                }

                var subline = row.Subline is { } s ? TrText(s) : null;
                menu.Items.Add(Row(EngineName(engineId), subline, row.Id == menuModel.SelectedId, row.IsEnabled, () =>
                {
                    Log.Ui.Info($"edge panel translate meeting engine={Log.Public(engineId)}");
                    TranslateMeetingEngineChosen?.Invoke(engineId);
                }));
            }
        }

        return menu;
    }

    private void PickBetween(TranslateMeetingPanelModel model, string rowId)

    {
        if (rowId == TranslateMeetingPanelModel.OtherLanguagesRowId)
        {
            // OPEN-QUESTION: the Mac opens Settings › Languages; the panel has no Languages page link yet, so it opens Settings.
            Log.Ui.Info($"edge panel translate meeting other languages");
            OpenMainWindowRequested?.Invoke(EdgePanelPage.Settings);
            return;
        }

        if (model.PairForRowId(rowId) is { } pair)
        {
            Log.Ui.Info($"edge panel translate meeting pair={Log.Public(pair.Id)}");
            TranslateMeetingPairChosen?.Invoke(pair);
        }
    }

    private string TrText(MeetingTrText text)
    {
        if (text.Args.Count == 0)
        {
            return strings[text.Key];
        }

        object[] args = [.. text.Args.Select(a => a switch
        {
            MeetingTrLanguage language => LanguageName(language.Code),
            MeetingTrEngine engine => EngineName(engine.EngineId),
            long bytes => Core.Engines.Whisper.LocalModelSize.Text(bytes),
            _ => a,
        })];
        return strings.Format(text.Key, args);
    }
}
