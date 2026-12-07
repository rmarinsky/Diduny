using Diduny.Win.Core.Library;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Typing.Pages;
using Diduny.Win.Hints;
using Diduny.Win.Main;
using Diduny.Win.Main.Pages;
using Diduny.Win.Main.Pages.Overview;
using Diduny.Win.Typing;

namespace Diduny.Win.Services;

/// <summary>
/// P8 S4 (spec 13 sections 9, 12, 13): the typing hint windows, the Mistyping page with its Typing test, the
/// Vocabulary Decisions tab and Replacements, and Overview. The engine (S2) takes <see cref="TypingHints"/> as its
/// <c>IHintPresenter</c>.
/// </summary>
public sealed partial class AppHost
{
    /// <summary>The hint windows for the typing engine (S2 wires them into the engine).</summary>
    internal TypingHintPresenter? TypingHints { get; private set; }

    /// <summary>The folder of the typing engine's files (spec 13 section 14: <c>Typing\</c>).</summary>
    private string TypingDirectory => Path.Combine(paths.Root, "Typing");

    private void UseTypingPages(MainWindowServices services, RecordingsLibrary library)
    {
        if (mainWindow is null)
        {
            return;
        }

        var typingSettings = new TypingPageSettings(settings);
        TypingHints = new TypingHintPresenter(dispatcher, strings, () => typingSettings.UndoHintEnabled);

        // The decision log is S2's TypingDecisionLog in Typing\ (the fixture stays for the DEV demo only).
        var decisions = new TypingDecisionFolder(TypingDirectory, TypingDecisionFolder.LoadEngineLog);
        var apps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? AppName(string id)
        {
            if (apps.Count == 0)
            {
                foreach (var app in TypingApps.WithWindows())
                {
                    apps[app.ImageName] = app.Name;
                }
            }

            return apps.TryGetValue(id, out var name) ? name : null;
        }

        // Engine status (S2/S3 host), the waiting vocabulary count and the evidence wipe (S5).
        var learning = vocabularyLearning;
        var mistyping = new MistypingPage(new TypingPageServices
        {
            Main = services,
            Typing = typingSettings,
            Decisions = decisions,
            Engine = typingEngine is { } engineStatus ? engineStatus : new NoTypingEngineStatus(),
            PendingVocabularyCount = () => learning?.PendingCount ?? 0,
            ClearTypedEvidence = learning is null ? null : learning.ClearTypedEvidence,
        });
        mistyping.OpenVocabularyRequested += () => ShowSection(MainSection.Vocabulary);
        mainWindow.SetPage(MainSection.Typing, mistyping);

        var vocabulary = new VocabularyPage(services, new VocabularyTyping(typingSettings, decisions, () => ShowSection(MainSection.Typing), AppName));
        mainWindow.SetPage(MainSection.Vocabulary, vocabulary);

        // S2's daily stats store (the engine writes it); the pending card is S5's VocabularyPendingCard.
        var stats = typingStats;
        var dailyStats = Path.Combine(TypingDirectory, Core.Typing.Papuga.TypingDailyStatsStore.FileName);
        var pending = learning is null ? null : new VocabularyPendingCard(learning, strings);
        mainWindow.SetPage(MainSection.Overview, new OverviewPage(services, new OverviewSources
        {
            Usage = () => library.UsageStatRows,
            TypingStats = () => stats is null ? TypingDayStat.LoadFile(dailyStats) : [.. stats.Rows.Select(TypingDayStat.From)],
            PendingSuggestions = () => pending?.Count ?? 0,
            WordsPerMinute = () => typingSettings.TypingSpeedWordsPerMinute,
            OpenRecordings = () => ShowSection(MainSection.Recordings),
            OpenVocabulary = () => ShowSection(MainSection.Vocabulary),
        }));

        // DEV and TEST builds: --ui-testing-typing-hints=x,y shows every hint at that point for parity captures.
        if (AppInfo.Channel.AllowsEndpointOverride())
        {
            TypingHintsPreview.ShowIfRequested(args, dispatcher, strings);
        }
    }
}
