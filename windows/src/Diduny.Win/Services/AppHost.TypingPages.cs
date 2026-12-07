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

        // INTEGRATION (S2): the decision log is TypingDecisionLog in Typing\; the fixture reader stands in until the
        // engine's loader maps its rows to TypingDecisionItem. Clear deletes the three history files either way.
        var decisions = new TypingDecisionFolder(TypingDirectory, TypingDecisionFixture.LoadFolder);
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

        // INTEGRATION (S2/S5): engine status, the waiting vocabulary count and the evidence wipe come from the engine.
        var mistyping = new MistypingPage(new TypingPageServices
        {
            Main = services,
            Typing = typingSettings,
            Decisions = decisions,
        });
        mistyping.OpenVocabularyRequested += () => ShowSection(MainSection.Vocabulary);
        mainWindow.SetPage(MainSection.Typing, mistyping);

        var vocabulary = new VocabularyPage(services, new VocabularyTyping(typingSettings, decisions, () => ShowSection(MainSection.Typing), AppName));
        mainWindow.SetPage(MainSection.Vocabulary, vocabulary);

        var dailyStats = Path.Combine(TypingDirectory, "typing_stats_daily.json");
        mainWindow.SetPage(MainSection.Overview, new OverviewPage(services, new OverviewSources
        {
            Usage = () => library.UsageStatRows,
            TypingStats = () => TypingDayStat.LoadFile(dailyStats),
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
