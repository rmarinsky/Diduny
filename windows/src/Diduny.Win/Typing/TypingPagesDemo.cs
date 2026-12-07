using Diduny.Win.Core.Library;
using Diduny.Win.Core.Typing.Pages;
using Diduny.Win.Main;
using Diduny.Win.Main.Pages;
using Diduny.Win.Main.Pages.Overview;
using Diduny.Win.Main.Pages.Recordings;
using TypingDecisionKind = Diduny.Win.Core.Typing.Papuga.TypingDecisionKind;
using TypingDecisionOrigin = Diduny.Win.Core.Typing.Papuga.TypingDecisionOrigin;

namespace Diduny.Win.Typing;

/// <summary>
/// The P8 pages in the <c>--main-demo</c> harness (dev only), on demo data in the throw-away demo folder: Overview,
/// Mistyping (<c>--section=typing</c>, <c>typing-test</c>) and the Vocabulary Decisions tab
/// (<c>--section=vocabulary-decisions</c>). Demo words only; no user data.
/// </summary>
internal static class TypingPagesDemo
{
    public static void Use(MainWindow window, MainWindowServices services, string folder, Action<MainSection> show)
    {
        var typing = new TypingPageSettings(services.Settings);
        typing.AddReplacement("teh", "the");
        var typingFolder = Path.Combine(folder, "Typing");
        Directory.CreateDirectory(typingFolder);
        var now = DateTimeOffset.Now;
        File.WriteAllText(Path.Combine(typingFolder, "decisions.fixture.json"), TypingDecisionFixture.Serialize(
        [
            new(Guid.NewGuid(), now.AddMinutes(-3), TypingDecisionKind.Replaced, TypingDecisionOrigin.Layout, "ghbdsn", "привіт", "notepad.exe", 0.97),
            new(Guid.NewGuid(), now.AddMinutes(-20), TypingDecisionKind.Hint, TypingDecisionOrigin.Layout, "ytn", "нет", "code.exe", 0.62),
            new(Guid.NewGuid(), now.AddHours(-2), TypingDecisionKind.Replaced, TypingDecisionOrigin.Spelling, "recieve", "receive", null, 0.88),
            new(Guid.NewGuid(), now.AddDays(-1), TypingDecisionKind.Undone, TypingDecisionOrigin.Layout, "lfyj", "дано", "notepad.exe", null),
            new(Guid.NewGuid(), now.AddDays(-2), TypingDecisionKind.Replaced, TypingDecisionOrigin.Rule, "teh", "the", null, null),
        ]));
        File.WriteAllText(Path.Combine(typingFolder, "typing_stats_daily.json"),
            $"[{{\"day\":\"{TypingDayStat.DayKey(now.LocalDateTime.Date)}\",\"fixCount\":7,\"wordCount\":40}},"
            + $"{{\"day\":\"{TypingDayStat.DayKey(now.LocalDateTime.Date.AddDays(-1))}\",\"fixCount\":4,\"wordCount\":25}}]");
        var decisions = new TypingDecisionFolder(typingFolder, TypingDecisionFixture.LoadFolder);

        var mistyping = new MistypingPage(new TypingPageServices { Main = services, Typing = typing, Decisions = decisions });
        mistyping.OpenVocabularyRequested += () => show(MainSection.Vocabulary);
        window.SetPage(MainSection.Typing, mistyping);
        Mistyping = mistyping;
        var vocabulary = new VocabularyPage(services, new VocabularyTyping(typing, decisions, () => show(MainSection.Typing), id => id switch
        {
            "notepad.exe" => "Notepad",
            "code.exe" => "Visual Studio Code",
            _ => null,
        }));
        window.SetPage(MainSection.Vocabulary, vocabulary);
        Vocabulary = vocabulary;
        var stats = Path.Combine(typingFolder, "typing_stats_daily.json");
        window.SetPage(MainSection.Overview, new OverviewPage(services, new OverviewSources
        {
            Usage = () => [.. services.Recordings.Items.Select(i => UsageStatRow.From(RecordingRowSource.Of(i)))],
            TypingStats = () => TypingDayStat.LoadFile(stats),
            WordsPerMinute = () => typing.TypingSpeedWordsPerMinute,
            PendingSuggestions = () => 2,
            OpenRecordings = () => show(MainSection.Recordings),
            OpenVocabulary = () => show(MainSection.Vocabulary),
        }));
    }

    /// <summary>The sub-page or tab a section argument names: <c>typing-test</c>, <c>vocabulary-decisions</c>.</summary>
    public static void Open(string? section)
    {
        if (section == "typing-test" && Mistyping is { } page)
        {
            page.ShowTest(true);
        }

        if (section == "vocabulary-decisions" && Vocabulary is { } vocabulary)
        {
            vocabulary.ShowDecisions();
        }
    }

    private static MistypingPage? Mistyping { get; set; }

    private static VocabularyPage? Vocabulary { get; set; }
}
