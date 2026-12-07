using Diduny.Win.Core.Net;
using Diduny.Win.Core.Settings;
using Diduny.Win.Main.Controls;
using Diduny.Win.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// Port of: VocabularySettingsView (Diduny/Features/Settings/VocabularySettingsView.swift), the Words tab content only
/// (spec 10 section 6.1): Words and names, What you usually talk about, Translation glossary. P8 adds the Words /
/// Decisions control, Typing settings and Replacements (VocabularyPage.Decisions.cs); P8 S5 adds Waiting for you
/// (VocabularyPage.Waiting.cs). Every change is written at once. The words are personal: never logged.
/// </summary>
public sealed partial class VocabularyPage : UserControl
{
    private const double TrashSize = 28;

    private readonly MainWindowServices services;
    private readonly Localizer s;
    private readonly StackPanel column;
    private bool focusWordsOnBuild;

    /// <param name="typing">P8: the Decisions tab, Typing settings and Replacements; null keeps the P7 page.</param>
    public VocabularyPage(MainWindowServices services, VocabularyTyping? typing = null)
    {
        this.services = services;
        this.typing = typing;
        s = services.Strings;
        var (root, page) = Page(s["Vocab_Title"], s["Vocab_Subtitle"], "section.vocabulary");
        AddTypingHeader(page); // P8 S4
        column = new StackPanel();
        page.Children.Add(column);
        Content = root;
        AutomationProperties.SetName(this, s["Vocab_Title"]);
        Build();
        FollowLearning(); // P8 S5
    }

    private SettingsStore Settings => services.Settings;

    private void Build()
    {
        column.Children.Clear();
        if (BuildDecisionsTab()) // P8 S4
        {
            return;
        }

        BuildWords(first: !BuildWaiting()); // P8 S5
        BuildDomain();
        BuildGlossary();
        BuildReplacements(); // P8 S4
        Calendar.CalendarReminderGroups.AddVocabulary(column, services.CalendarReminders, Settings, s, () => Heading(s["Reminder_VocabGroup"]), Hint); // P7 B
    }

    // MARK: Words and names

    private void BuildWords(bool first)
    {
        column.Children.Add(Heading(s["Vocab_WordsAndNames"], first));
        var terms = Settings.SpeechVocabularyTerms;
        var list = new StackPanel();

        var input = new TextBox { PlaceholderText = s["Vocab_AddWord"] };
        AutomationProperties.SetName(input, s["Vocab_AddWord"]);
        AutomationProperties.SetAutomationId(input, "vocabulary.newTerm");
        var add = new Button { Content = s["Vocab_Add"], IsEnabled = false, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(add, "vocabulary.addTerm");
        void Refresh() => add.IsEnabled = input.Text.Trim().Length > 0 && terms.Count < SpeechUserContext.TermsLimit;
        void Add()
        {
            var term = input.Text.Trim();
            if (term.Length == 0 || terms.Count >= SpeechUserContext.TermsLimit)
            {
                return;
            }

            if (!terms.Any(t => string.Equals(t, term, StringComparison.CurrentCultureIgnoreCase)))
            {
                Settings.SpeechVocabularyTerms = [.. terms, term];
            }

            Rebuild(focusWords: true);
        }

        input.TextChanged += (_, _) => Refresh();
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                Add();
            }
        };
        add.Click += (_, _) => Add();
        list.Children.Add(InputRow(add, input));

        foreach (var term in terms)
        {
            list.Children.Add(Line());
            list.Children.Add(ItemRow(WordText(term), null, Trash(term, () =>
            {
                Settings.SpeechVocabularyTerms = [.. Settings.SpeechVocabularyTerms.Where(t => t != term)];
                Learning?.WordDeleted(term); // P8 S5
            })));
        }

        column.Children.Add(Card(list));
        column.Children.Add(Hint(s.Format("Vocab_WordsHint", terms.Count)));
        Refresh();
        if (focusWordsOnBuild)
        {
            focusWordsOnBuild = false;
            input.Loaded += (_, _) => input.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>The word, and under it where it came from when it was learned (P8 S5).</summary>
    private FrameworkElement WordText(string term)
    {
        if (SourceLine(term) is not { } source)
        {
            return Body(term);
        }

        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(Body(term));
        text.Children.Add(Meta(source));
        return text;
    }

    // MARK: What you usually talk about

    private void BuildDomain()
    {
        column.Children.Add(Heading(s["Vocab_Domain"]));
        var lineHeight = Res<double>("ContentFontSize") * 1.5;
        var domain = new TextBox
        {
            Text = Settings.SpeechDomain,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = (lineHeight * 3) + 12,
            MaxHeight = (lineHeight * 6) + 12,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(domain, Microsoft.UI.Xaml.Controls.ScrollBarVisibility.Auto);
        AutomationProperties.SetName(domain, s["Vocab_Domain"]);
        AutomationProperties.SetAutomationId(domain, "vocabulary.domain");
        domain.TextChanged += (_, _) => Settings.SpeechDomain = domain.Text;
        column.Children.Add(domain);
        column.Children.Add(Hint(s["Vocab_DomainHint"]));
    }

    // MARK: Translation glossary

    private void BuildGlossary()
    {
        column.Children.Add(Heading(s["Vocab_Glossary"]));
        var glossary = Settings.SpeechTranslationTerms;
        var list = new StackPanel();
        var header = ItemRow(Meta(s["Vocab_Original"]), Meta(s["Vocab_Translation"]), new Border { Width = TrashSize });
        list.Children.Add(header);
        for (var index = 0; index < glossary.Count; index++)
        {
            var at = index;
            var pair = glossary[index];
            list.Children.Add(Line());
            list.Children.Add(ItemRow(Body(pair.Source), Body(pair.Target), Trash(pair.Source, () =>
            {
                var updated = Settings.SpeechTranslationTerms.ToList();
                if (at < updated.Count)
                {
                    updated.RemoveAt(at);
                }

                Settings.SpeechTranslationTerms = updated;
            })));
        }

        var source = new TextBox { PlaceholderText = s["Vocab_Original"] };
        var target = new TextBox { PlaceholderText = s["Vocab_Translation"] };
        AutomationProperties.SetName(source, s["Vocab_Original"]);
        AutomationProperties.SetName(target, s["Vocab_Translation"]);
        var add = new Button { Content = s["Vocab_Add"], IsEnabled = false, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(add, "vocabulary.addPair");
        void Refresh() => add.IsEnabled = source.Text.Trim().Length > 0 && target.Text.Trim().Length > 0
            && glossary.Count < SpeechUserContext.TranslationTermsLimit;
        void Add()
        {
            var from = source.Text.Trim();
            var to = target.Text.Trim();
            if (from.Length == 0 || to.Length == 0)
            {
                return;
            }

            // One translation per original: a new pair for the same original replaces the old one, as it is sent.
            var pair = new SpeechTranslationTerm(from, to);
            var updated = glossary.ToList();
            var existing = updated.FindIndex(p => string.Equals(p.Source, from, StringComparison.CurrentCultureIgnoreCase));
            if (existing >= 0)
            {
                updated[existing] = pair;
            }
            else if (updated.Count < SpeechUserContext.TranslationTermsLimit)
            {
                updated.Add(pair);
            }
            else
            {
                return;
            }

            Settings.SpeechTranslationTerms = updated;
            Rebuild(focusWords: false);
        }

        foreach (var box in new[] { source, target })
        {
            box.TextChanged += (_, _) => Refresh();
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Enter)
                {
                    e.Handled = true;
                    Add();
                }
            };
        }

        add.Click += (_, _) => Add();
        var inputs = new Grid { ColumnSpacing = 8 };
        inputs.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputs.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(target, 1);
        inputs.Children.Add(source);
        inputs.Children.Add(target);
        list.Children.Add(Line());
        list.Children.Add(InputRow(add, inputs));
        column.Children.Add(Card(list));
        column.Children.Add(Hint(s["Vocab_GlossaryHint"]));
        Refresh();
    }

    // MARK: Building blocks

    private void Rebuild(bool focusWords)
    {
        focusWordsOnBuild = focusWords;
        Build();
    }

    private Button Trash(string name, Action delete)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = "", FontSize = 13, FontFamily = Res<Microsoft.UI.Xaml.Media.FontFamily>("SymbolThemeFontFamily") },
            Width = TrashSize,
            Height = TrashSize,
            Padding = new Thickness(0),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(button, s.Format("Vocab_Delete", name));
        button.Click += (_, _) =>
        {
            delete();
            Rebuild(focusWords: false);
        };
        return button;
    }

    /// <summary>The input line of a card: the field(s), then Add, padding 12 (DS.Space.md).</summary>
    private static Grid InputRow(Button add, FrameworkElement input)
    {
        var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(add, 1);
        grid.Children.Add(input);
        grid.Children.Add(add);
        return grid;
    }

    /// <summary>A list row: one or two text columns and the trailing column, padding 12 × 8.</summary>
    private static Grid ItemRow(FrameworkElement first, FrameworkElement? second, FrameworkElement trailing)
    {
        var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(12, 8, 12, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = second is null ? new GridLength(0) : new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TrashSize) });
        first.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(first);
        if (second is not null)
        {
            second.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(second, 1);
            grid.Children.Add(second);
        }

        Grid.SetColumn(trailing, 2);
        grid.Children.Add(trailing);
        return grid;
    }

    private static Border Card(UIElement child)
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

    private static TextBlock Heading(string text, bool first = false)
    {
        var heading = GroupHeading(text, first);
        heading.Margin = new Thickness(0, first ? 0 : 22, 0, 8);
        return heading;
    }

    private static TextBlock Hint(string text)
    {
        var hint = Meta(text);
        hint.Margin = new Thickness(0, 4, 0, 0);
        return hint;
    }
}
