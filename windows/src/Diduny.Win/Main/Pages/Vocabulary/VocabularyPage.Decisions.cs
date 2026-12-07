using Diduny.Win.Core.Typing.Pages;
using Diduny.Win.Main.Controls;
using Diduny.Win.Main.Pages.Vocabulary;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Main.Pages;

/// <summary>What the Vocabulary page needs for its P8 parts: the Words / Decisions tabs, Typing settings, Replacements.</summary>
/// <param name="AppName">The display name of a decision's app id (image name); null shows the time only.</param>
public sealed record VocabularyTyping(TypingPageSettings Settings, ITypingDecisionSource Decisions, Action OpenTypingSettings, Func<string, string?> AppName);

// Port of: VocabularySettingsView (Diduny/Features/Settings/VocabularySettingsView.swift), the P8 parts: the
// "Words / Decisions" control and "Typing settings" in the page header, and the Replacements group (spec 13 section 12).
// Without a VocabularyTyping the page is the P7 page. The rules hold typed words: never logged.
public sealed partial class VocabularyPage
{
    private readonly VocabularyTyping? typing;
    private bool showsDecisions;
    private DecisionsView? decisionsView;
    private SegmentedControl? typingTabs;

    /// <summary>Opens the Decisions tab (the demo harness; the tab control follows).</summary>
    public void ShowDecisions()
    {
        if (typingTabs is not null)
        {
            typingTabs.SelectedIndex = 1;
        }

        showsDecisions = typing is not null;
        Rebuild(focusWords: false);
    }

    /// <summary>Puts the tabs and "Typing settings" right of the page title (Mac PageScaffold trailing).</summary>
    private void AddTypingHeader(StackPanel page)
    {
        if (typing is null || page.Children[0] is not TextBlock title)
        {
            return;
        }

        page.Children.RemoveAt(0);
        var heading = new Grid { ColumnSpacing = 8 };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.Children.Add(title);
        var trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var tabs = new SegmentedControl();
        tabs.SetItems(s["Vocab_Title"], [s["Vocab_TabWords"], s["Vocab_TabDecisions"]]);
        tabs.SelectedIndex = 0;
        tabs.SelectionChanged += index =>
        {
            showsDecisions = index == 1;
            Rebuild(focusWords: false);
        };
        AutomationProperties.SetAutomationId(tabs, "vocabulary.tab");
        typingTabs = tabs;
        trailing.Children.Add(tabs);
        var settingsButton = new Button { Content = s["Vocab_TypingSettings"], Style = Style("ChipButtonStyle") };
        AutomationProperties.SetAutomationId(settingsButton, "vocabulary.typingSettings");
        settingsButton.Click += (_, _) => typing.OpenTypingSettings();
        trailing.Children.Add(settingsButton);
        Grid.SetColumn(trailing, 1);
        heading.Children.Add(trailing);
        page.Children.Insert(0, heading);
    }

    /// <summary>The Decisions tab instead of the Words content; false when the Words tab shows.</summary>
    private bool BuildDecisionsTab()
    {
        if (typing is null || !showsDecisions)
        {
            return false;
        }

        decisionsView ??= new DecisionsView(s, new VocabularyDecisionsModel(typing.Decisions, typing.Settings), typing.Settings, typing.AppName);
        column.Children.Add(decisionsView);
        return true;
    }

    // MARK: Replacements

    private void BuildReplacements()
    {
        if (typing is null)
        {
            return;
        }

        column.Children.Add(Heading(s["Vocab_Replacements"]));
        var rules = typing.Settings.CustomReplaceRules;
        var list = new StackPanel();
        if (rules.Count == 0)
        {
            var empty = Meta(s["Vocab_NoReplacements"]);
            empty.Margin = new Thickness(12, 8, 12, 8);
            list.Children.Add(empty);
        }

        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (i > 0)
            {
                list.Children.Add(Line());
            }

            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(Body($"{rule.Source} → {rule.Target}"));
            text.Children.Add(Meta(s["Vocab_ReplacementCaption"], wrap: false));
            list.Children.Add(ItemRow(text, null, Trash(rule.Source, () => typing.Settings.RemoveReplacement(rule.Id))));
        }

        var card = Card(list);
        AutomationProperties.SetAutomationId(card, "vocabulary.replacements");
        column.Children.Add(card);
        column.Children.Add(Hint(s["Vocab_ReplacementsHint"]));
    }
}
