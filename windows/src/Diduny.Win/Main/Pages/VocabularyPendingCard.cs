using Diduny.Win.Core.Vocabulary;
using Diduny.Win.Services;

namespace Diduny.Win.Main.Pages;

// P8 S5. Port of: OverviewView.pendingCard (Diduny/Features/Overview/OverviewView.swift), the data only.
// Hookup for S4 (Overview page): when services.VocabularyLearning is not null, build the card from
// new VocabularyPendingCard(services.VocabularyLearning, services.Strings); show it only while IsVisible, below the
// chart card; the button opens MainSection.Vocabulary; rebuild on Changed (raised off the UI thread).
/// <summary>"N suggestions wait for your decision", with its caption and the "Open Vocabulary" button label.</summary>
public sealed class VocabularyPendingCard(VocabularyStore store, Localizer strings)
{
    /// <summary>The automation id of the card (Mac <c>overview.pendingSuggestions</c>).</summary>
    public const string AutomationId = "overview.pendingSuggestions";

    /// <summary>The store changed; may fire on any thread.</summary>
    public event Action? Changed
    {
        add => store.Changed += value;
        remove => store.Changed -= value;
    }

    public int Count => store.PendingCount;

    /// <summary>The card shows only while something waits.</summary>
    public bool IsVisible => Count > 0;

    public string Title => Count == 1 ? strings["Vocab_PendingOne"] : strings.Format("Vocab_PendingMany", Count);

    public string Caption => strings["Vocab_PendingCaption"];

    public string OpenLabel => strings["Vocab_OpenVocabulary"];
}
