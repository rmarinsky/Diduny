using System.Globalization;
using Diduny.Win.Core.Typing.Pages;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Diduny.Win.Main.Pages.SettingsLayout;
using TypingDecisionKind = Diduny.Win.Core.Typing.Papuga.TypingDecisionKind;
using TypingDecisionOrigin = Diduny.Win.Core.Typing.Papuga.TypingDecisionOrigin;
using TypingHistoryRetention = Diduny.Win.Core.Typing.Papuga.ReplacementHistoryRetention;

namespace Diduny.Win.Main.Pages.Vocabulary;

// Port of: VocabularyDecisionsView (Diduny/Features/Settings/Vocabulary/VocabularyDecisionsView.swift). Spec 13 sections
// 9 and 12. The numbers and filters are VocabularyDecisionsModel (Core); this view only draws them. The rows show the
// words the user typed on screen only; nothing here is logged.
/// <summary>Vocabulary > Decisions: the typing engine's log, newest first, with the four summary cards.</summary>
public sealed partial class DecisionsView : UserControl
{
    private readonly Localizer s;
    private readonly VocabularyDecisionsModel model;
    private readonly TypingPageSettings settings;
    private readonly Func<string, string?> appName;
    private readonly Func<DateTimeOffset> now;
    private readonly Grid summaryGrid = new() { ColumnSpacing = 8, Margin = new Thickness(0, 12, 0, 0) };
    private readonly StackPanel list = new();
    private readonly Button clear;
    private readonly Button clearConfirm;
    private readonly Button keep;

    /// <param name="appName">The display name of an app id (image name); null shows the time only.</param>
    public DecisionsView(Localizer strings, VocabularyDecisionsModel model, TypingPageSettings settings, Func<string, string?> appName, Func<DateTimeOffset>? now = null)
    {
        s = strings;
        this.model = model;
        this.settings = settings;
        this.appName = appName;
        this.now = now ?? (() => DateTimeOffset.Now);
        AutomationProperties.SetAutomationId(this, "vocabulary.decisions");

        var column = new StackPanel();
        column.Children.Add(Controls());
        for (var i = 0; i < 4; i++)
        {
            summaryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        AutomationProperties.SetAutomationId(summaryGrid, "vocabulary.decisions.summary");
        column.Children.Add(summaryGrid);
        var listCard = Card(list);
        listCard.Margin = new Thickness(0, 12, 0, 0);
        AutomationProperties.SetAutomationId(listCard, "vocabulary.decisions.list");
        column.Children.Add(listCard);
        var note = Meta(s["Vocab_DecisionsNote"]);
        note.Margin = new Thickness(0, 4, 0, 0);
        column.Children.Add(note);

        var heading = GroupHeading(s["Vocab_DecisionsLog"]);
        heading.Margin = new Thickness(0, 22, 0, 8);
        column.Children.Add(heading);
        var logRows = new StackPanel { Padding = new Thickness(12, 0, 12, 0) };
        logRows.Children.Add(RetentionRow());
        clear = DangerButton(s["Vocab_Clear"], "vocabulary.decisions.clear");
        clearConfirm = DangerButton(s["Vocab_ClearEverything"], "vocabulary.decisions.clear.confirm");
        keep = new Button { Content = s["Vocab_Keep"], Style = Style("ChipButtonStyle"), Visibility = Visibility.Collapsed };
        clearConfirm.Visibility = Visibility.Collapsed;
        // The question is in the row itself, as for "Clear the clipboard history".
        clear.Click += (_, _) =>
        {
            Ask(true);
            keep.Focus(FocusState.Programmatic);
        };
        clearConfirm.Click += (_, _) =>
        {
            model.Clear();
            Ask(false);
            Refresh();
        };
        keep.Click += (_, _) => Ask(false);
        var clearRow = new SettingsRow { Title = s["Vocab_ClearDecisions"], ShowsHairline = false };
        clearRow.Controls.Add(clear);
        clearRow.Controls.Add(clearConfirm);
        clearRow.Controls.Add(keep);
        logRows.Children.Add(clearRow);
        column.Children.Add(Card(logRows));
        Content = column;

        Loaded += (_, _) =>
        {
            model.Reload();
            Refresh();
        };
    }

    private void Ask(bool asking)
    {
        clear.Visibility = asking ? Visibility.Collapsed : Visibility.Visible;
        clearConfirm.Visibility = asking ? Visibility.Visible : Visibility.Collapsed;
        keep.Visibility = asking ? Visibility.Visible : Visibility.Collapsed;
    }

    private Grid Controls()
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var period = new SegmentedControl();
        period.SetItems(s["Vocab_Period"], [s["Vocab_Today"], s["Vocab_Week"], s["Vocab_Month"], s["Vocab_AllTime"]]);
        period.SelectedIndex = (int)model.SelectedPeriod;
        period.SelectionChanged += index =>
        {
            model.SelectedPeriod = (VocabularyDecisionsModel.Period)index;
            Refresh();
        };
        AutomationProperties.SetAutomationId(period, "vocabulary.decisions.period");
        grid.Children.Add(period);

        var search = new TextBox { PlaceholderText = s["Vocab_Search"], VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(search, s["Vocab_Search"]);
        AutomationProperties.SetAutomationId(search, "vocabulary.decisions.search");
        search.TextChanged += (_, _) =>
        {
            model.Search = search.Text;
            Refresh();
        };
        Grid.SetColumn(search, 1);
        grid.Children.Add(search);

        var kind = new SegmentedControl();
        kind.SetItems(s["Vocab_Show"], [s["Vocab_KindAll"], s["Vocab_KindHints"], s["Vocab_KindReplacements"], s["Vocab_KindUndone"]]);
        kind.SelectedIndex = (int)model.SelectedKind;
        kind.SelectionChanged += index =>
        {
            model.SelectedKind = (VocabularyDecisionsModel.KindFilter)index;
            Refresh();
        };
        AutomationProperties.SetAutomationId(kind, "vocabulary.decisions.kind");
        Grid.SetColumn(kind, 2);
        grid.Children.Add(kind);
        return grid;
    }

    private SettingsRow RetentionRow()
    {
        var row = new SettingsRow { Title = s["Vocab_KeepLogFor"] };
        var menu = new MenuFlyout();
        var field = PickerField(null, RetentionTitle(settings.HistoryRetention), menu, s["Vocab_KeepLogFor"]);
        AutomationProperties.SetAutomationId(field, "vocabulary.decisions.retention");
        void Fill()
        {
            menu.Items.Clear();
            foreach (var retention in Enum.GetValues<TypingHistoryRetention>())
            {
                menu.Items.Add(MenuItem(RetentionTitle(retention), retention == settings.HistoryRetention, () =>
                {
                    settings.HistoryRetention = retention;
                    if (field.Content is Grid { Children: [_, TextBlock value, ..] })
                    {
                        value.Text = RetentionTitle(retention);
                    }

                    Fill();
                }));
            }
        }

        Fill();
        row.Controls.Add(field);
        return row;
    }

    private string RetentionTitle(TypingHistoryRetention retention) => s[retention switch
    {
        TypingHistoryRetention.OneWeek => "Vocab_OneWeek",
        TypingHistoryRetention.OneMonth => "Vocab_OneMonth",
        TypingHistoryRetention.ThreeMonths => "Vocab_ThreeMonths",
        _ => "Vocab_Forever",
    }];

    private void Refresh()
    {
        var culture = CultureInfo.CurrentCulture;
        var counts = model.Counts;
        summaryGrid.Children.Clear();
        (string Key, string Value)[] cards =
        [
            ("Vocab_Signals", counts.Signals.ToString(culture)),
            ("Vocab_Replaced", model.ReplacedPercent.ToString(culture) + "%"),
            ("Vocab_Hints", model.HintsPercent.ToString(culture) + "%"),
            ("Vocab_UndoneByYou", counts.Undone.ToString(culture)),
        ];
        for (var i = 0; i < cards.Length; i++)
        {
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(Meta(s[cards[i].Key], wrap: false));
            text.Children.Add(new TextBlock { Text = cards[i].Value, Style = Style("BodyTextStyle"), FontSize = 15, FontWeight = FontWeights.SemiBold });
            var card = Card(text);
            card.Padding = new Thickness(12);
            Grid.SetColumn(card, i);
            summaryGrid.Children.Add(card);
        }

        list.Children.Clear();
        var rows = model.Visible.Take(VocabularyDecisionsModel.MaxRows).ToList();
        if (rows.Count == 0)
        {
            var empty = Meta(s["Vocab_NoDecisions"]);
            empty.Margin = new Thickness(12, 8, 12, 8);
            AutomationProperties.SetAutomationId(empty, "vocabulary.decisions.empty");
            list.Children.Add(empty);
        }

        for (var i = 0; i < rows.Count; i++)
        {
            if (i > 0)
            {
                list.Children.Add(Line());
            }

            list.Children.Add(Row(rows[i]));
        }

        clear.IsEnabled = model.Decisions.Count > 0;
    }

    private Grid Row(TypingDecisionItem decision)
    {
        var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(12, 8, 12, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = $"{decision.Original} → {decision.Converted}", Style = Style("BodyTextStyle"), TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(Meta(Detail(decision), wrap: false));
        grid.Children.Add(text);

        var trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var chipText = new TextBlock { Text = s[Label(decision)], FontSize = Res<double>("CaptionFontSize"), FontWeight = FontWeights.SemiBold };
        var chip = new Border { Child = chipText, Padding = new Thickness(8, 2, 8, 2), CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Center };
        void Paint()
        {
            chip.Background = ThemeBrushes.Get(chip, "ChipBrush");
            chipText.Foreground = ThemeBrushes.Get(chip, "SecondaryTextBrush");
        }

        chip.Loaded += (_, _) => Paint();
        chip.ActualThemeChanged += (_, _) => Paint();
        trailing.Children.Add(chip);
        if (decision.Confidence is { } confidence)
        {
            var percent = Meta(((int)Math.Round(confidence * 100, MidpointRounding.AwayFromZero)).ToString(CultureInfo.CurrentCulture) + "%", wrap: false);
            percent.MinWidth = 34;
            percent.TextAlignment = TextAlignment.Right;
            percent.VerticalAlignment = VerticalAlignment.Center;
            trailing.Children.Add(percent);
        }

        if (model.CanMakeRule(decision))
        {
            var rule = new Button { Content = s["Vocab_MakeRule"], Style = Style("ChipButtonStyle") };
            AutomationProperties.SetAutomationId(rule, "vocabulary.decisions.makeRule");
            rule.Click += (_, _) =>
            {
                model.MakeRule(decision);
                Refresh();
            };
            trailing.Children.Add(rule);
        }

        if (model.CanNeverFix(decision))
        {
            var never = new Button { Content = s["Vocab_NeverFix"], Style = Style("ChipButtonStyle") };
            AutomationProperties.SetAutomationId(never, "vocabulary.decisions.neverFix");
            never.Click += (_, _) =>
            {
                model.NeverFix(decision);
                Refresh();
            };
            trailing.Children.Add(never);
        }

        Grid.SetColumn(trailing, 1);
        grid.Children.Add(trailing);
        return grid;
    }

    /// <summary>"Notes, 14:32": the app when known, then the time (with the date after today).</summary>
    private string Detail(TypingDecisionItem decision)
    {
        var local = decision.Timestamp.ToLocalTime();
        var culture = CultureInfo.CurrentCulture;
        var when = local.Date == now().ToLocalTime().Date
            ? local.ToString("t", culture)
            : local.ToString("d MMM yyyy", culture) + ", " + local.ToString("t", culture);
        return decision.AppId is { } id && appName(id) is { } app ? $"{app}, {when}" : when;
    }

    public static string Label(TypingDecisionItem decision) => (decision.Kind, decision.Origin) switch
    {
        (TypingDecisionKind.Undone, _) => "Vocab_LabelUndone",
        (TypingDecisionKind.Hint, _) => "Vocab_LabelHint",
        (_, TypingDecisionOrigin.Rule) => "Vocab_LabelRule",
        (_, TypingDecisionOrigin.Spelling) => "Vocab_LabelSpelling",
        _ => "Vocab_LabelLayout",
    };

    private static Button DangerButton(string text, string automationId)
    {
        var label = new TextBlock { Text = text };
        var button = new Button { Content = label, Style = Style("ChipButtonStyle") };
        AutomationProperties.SetName(button, text);
        AutomationProperties.SetAutomationId(button, automationId);
        button.Loaded += (_, _) => label.Foreground = ThemeBrushes.Get(button, "NoBrush");
        button.ActualThemeChanged += (_, _) => label.Foreground = ThemeBrushes.Get(button, "NoBrush");
        return button;
    }

    internal static Border Card(UIElement child)
    {
        var card = new Border { Child = child, CornerRadius = Res<CornerRadius>("CardRadius"), BorderThickness = new Thickness(1) };
        void Restyle()
        {
            card.Background = ThemeBrushes.Get(card, "CardBrush");
            card.BorderBrush = ThemeBrushes.Get(card, "CardBorderBrush");
        }

        card.Loaded += (_, _) => Restyle();
        card.ActualThemeChanged += (_, _) => Restyle();
        return card;
    }
}
