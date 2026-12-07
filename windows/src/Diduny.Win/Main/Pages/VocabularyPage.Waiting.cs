using System.Globalization;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Vocabulary;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Diduny.Win.Main.Pages.SettingsLayout;

namespace Diduny.Win.Main.Pages;

// P8 S5 (spec 13 section 11.2). Port of: VocabularySettingsView "Waiting for you" and pendingRow
// (Diduny/Features/Settings/VocabularySettingsView.swift), VocabularyText.sourceLine / reasonLine
// (Diduny/Features/Settings/VocabularyText.swift). The words are personal: never logged.
public sealed partial class VocabularyPage
{
    private VocabularyStore? Learning => services.VocabularyLearning;

    /// <summary>"Waiting for you": the learned words and replacements, newest first. Returns whether it was shown.</summary>
    private bool BuildWaiting()
    {
        if (Learning is not { } store || store.Pending is not { Count: > 0 } pending)
        {
            return false;
        }

        column.Children.Add(Heading(s["Vocab_Waiting"], first: true));
        var list = new StackPanel();
        AutomationProperties.SetAutomationId(list, "vocabulary.waiting");
        var termCount = Settings.SpeechVocabularyTerms.Count;
        for (var index = 0; index < pending.Count; index++)
        {
            if (index > 0)
            {
                list.Children.Add(Line());
            }

            list.Children.Add(PendingRow(store, pending[index], termCount));
        }

        column.Children.Add(Card(list));
        column.Children.Add(Hint(s["Vocab_WaitingHint"]));
        return true;
    }

    private Grid PendingRow(VocabularyStore store, VocabularyPendingItem item, int termCount)
    {
        var title = item.Kind is VocabularyPendingKind.Replacement rule
            ? Body(s.Format("Vocab_ReplaceAsYouType", rule.From, rule.To))
            : Body(item.Title);
        title.TextWrapping = TextWrapping.Wrap;
        var reason = Meta(ReasonLine(item));
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(title);
        text.Children.Add(reason);

        var add = new Button { Content = s["Vocab_Add"], VerticalAlignment = VerticalAlignment.Center };
        add.IsEnabled = !(item.IsWord && termCount >= SpeechUserContext.TermsLimit);
        AutomationProperties.SetName(add, s.Format("Vocab_AddItem", item.Title));
        add.Click += (_, _) =>
        {
            store.Accept(item);
            Rebuild(focusWords: false);
        };
        var ignore = new Button { Content = s["Vocab_Ignore"], VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(ignore, s.Format("Vocab_IgnoreItem", item.Title));
        ignore.Click += (_, _) =>
        {
            store.Ignore(item);
            Rebuild(focusWords: false);
        };

        var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(12, 8, 12, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(add, 1);
        Grid.SetColumn(ignore, 2);
        grid.Children.Add(text);
        grid.Children.Add(add);
        grid.Children.Add(ignore);
        return grid;
    }

    /// <summary>The line under a word of the list: where it came from. Null for a word typed into the Add field.</summary>
    private string? SourceLine(string term)
    {
        if (Learning?.Meta(term) is not { } meta)
        {
            return null;
        }

        if (meta.Source != VocabularyWordSource.AddedAutomatically || meta.Evidence is not { } evidence)
        {
            return s["Vocab_FromTyping"];
        }

        var date = LearningText.ShortDate(meta.AddedAt, DateTimeOffset.Now, CultureInfo.CurrentUICulture);
        return evidence.Signal == VocabularySignal.Undo
            ? s.Format("Vocab_AddedAutoUndo", date, evidence.Count)
            : s.Format("Vocab_AddedAutoTyped", date, evidence.Count, evidence.Days);
    }

    private string ReasonLine(VocabularyPendingItem item) => item.Evidence.Signal switch
    {
        VocabularySignal.Undo => s.Format("Vocab_ReasonUndo", item.Evidence.Count),
        VocabularySignal.Typed => s.Format("Vocab_ReasonTyped", item.Evidence.Count, item.Evidence.Days),
        _ => s.Format("Vocab_ReasonSwitch", item.Evidence.Count),
    };

    /// <summary>The store learns on other threads: rebuild on the UI thread while the page is loaded.</summary>
    private void FollowLearning()
    {
        if (Learning is not { } store)
        {
            return;
        }

        var subscribed = false;
        // Revision follows the word list; a waiting replacement changes only the pending count (as on the Mac).
        var shown = (store.Revision, store.PendingCount);
        void Refresh()
        {
            var now = (store.Revision, store.PendingCount);
            if (now != shown)
            {
                shown = now;
                Rebuild(focusWords: false);
            }
        }

        void OnChanged() => DispatcherQueue?.TryEnqueue(Refresh);
        Loaded += (_, _) =>
        {
            if (!subscribed)
            {
                subscribed = true;
                store.Changed += OnChanged;
            }

            Refresh();
        };
        Unloaded += (_, _) =>
        {
            subscribed = false;
            store.Changed -= OnChanged;
        };
    }
}
