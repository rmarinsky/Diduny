using Diduny.Win.Core.Library;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Typing.Pages;
using TypingDecisionKind = Diduny.Win.Core.Typing.Papuga.TypingDecisionKind;
using TypingDecisionOrigin = Diduny.Win.Core.Typing.Papuga.TypingDecisionOrigin;
using TypingHistoryRetention = Diduny.Win.Core.Typing.Papuga.ReplacementHistoryRetention;
using TypingSensitivity = Diduny.Win.Core.Typing.Papuga.AutoFixSensitivityPreset;

namespace Diduny.Win.Core.Tests.Typing.Pages;

/// <summary>Spec 13 section 14: every key of the Mistyping page round-trips with its default.</summary>
public sealed class TypingPageSettingsTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "diduny-typing-pages-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private SettingsStore Store() => SettingsStore.Load(Path.Combine(root, "settings.json"));

    /// <summary>P8 integration: the keys the page records are the shortcut the engine matches (Mac typingUndoShortcut).</summary>
    [Fact]
    public void Recorded_undo_keys_become_the_engine_shortcut()
    {
        var store = Store();
        Assert.Null(store.TypingUndoShortcut);

        var page = new TypingPageSettings(store) { UndoShortcutKeys = "ctrl+alt+sc2C/5A" };
        Assert.Equal(new Core.Typing.Papuga.AutoFixUndoShortcut(0x2C, Core.Typing.Papuga.TypingModifiers.Ctrl | Core.Typing.Papuga.TypingModifiers.Alt), store.TypingUndoShortcut);

        page.UndoHotkeyEnabled = false;
        Assert.Null(store.TypingUndoShortcut);
    }

    /// <summary>P8 integration: a rule the page adds is the engine's rule (S2's stored format).</summary>
    [Fact]
    public void Page_rules_are_the_engine_rules()
    {
        var store = Store();
        new TypingPageSettings(store).AddReplacement("ghbdsn", "привіт");
        var rule = Assert.Single(store.TypingSettings.CustomAutoReplaceRules);
        Assert.Equal(("ghbdsn", "привіт"), (rule.Source, rule.Target));
    }

    [Fact]
    public void Defaults_match_the_spec()
    {
        var s = new TypingPageSettings(Store());
        Assert.True(s.Enabled);
        Assert.Equal(TypingSensitivity.Balanced, s.Sensitivity);
        Assert.True(s.SwitchLayoutAfterFix);
        Assert.True(s.UndoHintEnabled);
        Assert.Empty(s.DisabledApps);
        Assert.True(s.ConvertEnabled);
        Assert.Equal(2, s.ConvertPressCount);
        Assert.True(s.UndoHotkeyEnabled);
        Assert.Null(s.UndoShortcutKeys);
        Assert.True(s.LearnVocabulary);
        Assert.Equal(40, s.TypingSpeedWordsPerMinute);
        Assert.Equal(TypingHistoryRetention.OneMonth, s.HistoryRetention);
        Assert.Empty(s.NeverFixWords);
        Assert.Empty(s.CustomReplaceRules);
    }

    [Fact]
    public void Every_key_round_trips_through_the_file()
    {
        var s = new TypingPageSettings(Store())
        {
            Enabled = false,
            Sensitivity = TypingSensitivity.MoreHints,
            SwitchLayoutAfterFix = false,
            UndoHintEnabled = false,
            DisabledApps = ["code.exe", "telegram.exe"],
            ConvertEnabled = false,
            ConvertPressCount = 3,
            UndoHotkeyEnabled = false,
            UndoShortcutKeys = "ctrl+alt+z",
            LearnVocabulary = false,
            TypingSpeedWordsPerMinute = 62.6,
            HistoryRetention = TypingHistoryRetention.ThreeMonths,
        };
        s.AddNeverFixWord("  API ");
        s.AddNeverFixWord("api");
        s.AddReplacement("nfrj;", "також");
        s.AddReplacement("ghbdsn", "привіт");
        s.AddReplacement("NFRJ;", "інше");

        var again = new TypingPageSettings(Store());
        Assert.False(again.Enabled);
        Assert.Equal(TypingSensitivity.MoreHints, again.Sensitivity);
        Assert.False(again.SwitchLayoutAfterFix);
        Assert.False(again.UndoHintEnabled);
        Assert.Equal(["code.exe", "telegram.exe"], again.DisabledApps);
        Assert.False(again.ConvertEnabled);
        Assert.Equal(3, again.ConvertPressCount);
        Assert.False(again.UndoHotkeyEnabled);
        Assert.Equal("ctrl+alt+z", again.UndoShortcutKeys);
        Assert.False(again.LearnVocabulary);
        Assert.Equal(63, again.TypingSpeedWordsPerMinute);
        Assert.Equal(TypingHistoryRetention.ThreeMonths, again.HistoryRetention);
        Assert.Equal(["API"], again.NeverFixWords);
        Assert.Equal(["ghbdsn", "nfrj;"], again.CustomReplaceRules.Select(r => r.Source));

        again.RemoveReplacement(again.CustomReplaceRules[0].Id);
        Assert.Equal(["nfrj;"], new TypingPageSettings(Store()).CustomReplaceRules.Select(r => r.Source));
    }

    [Theory]
    [InlineData(TypingSensitivity.Careful, "careful")]
    [InlineData(TypingSensitivity.Balanced, "balanced")]
    [InlineData(TypingSensitivity.MoreHints, "moreHints")]
    public void Sensitivity_uses_the_mac_raw_values(TypingSensitivity value, string raw)
    {
        var store = Store();
        _ = new TypingPageSettings(store) { Sensitivity = value };
        Assert.Equal(raw, store.GetString(TypingPageSettings.SensitivityKey));
    }
}

/// <summary>Vocabulary > Decisions (VocabularyDecisionsModel), on a fixture log.</summary>
public sealed class VocabularyDecisionsModelTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 15, 0, 0, TimeSpan.FromHours(2));
    private readonly string root = Path.Combine(Path.GetTempPath(), "diduny-decisions-" + Guid.NewGuid().ToString("N"));

    public VocabularyDecisionsModelTests() => Directory.CreateDirectory(root);

    public void Dispose() => Directory.Delete(root, recursive: true);

    private static TypingDecisionItem Item(double hoursAgo, TypingDecisionKind kind, TypingDecisionOrigin? origin, string original, string converted, double? confidence = null) =>
        new(Guid.NewGuid(), Now.AddHours(-hoursAgo), kind, origin, original, converted, "notepad.exe", confidence);

    private static readonly TypingDecisionItem[] Fixture =
    [
        Item(1, TypingDecisionKind.Replaced, TypingDecisionOrigin.Layout, "ghbdsn", "привіт", 0.93),
        Item(2, TypingDecisionKind.Hint, TypingDecisionOrigin.Layout, "cdsnt", "світе", 0.61),
        Item(3, TypingDecisionKind.Replaced, TypingDecisionOrigin.Rule, "nfrj;", "також"),
        Item(4, TypingDecisionKind.Undone, null, "rfr", "как"),
        Item(30, TypingDecisionKind.Replaced, TypingDecisionOrigin.Spelling, "teh", "the", 0.8),
        Item(24 * 10, TypingDecisionKind.Hint, TypingDecisionOrigin.Layout, "lfyj", "дано"),
        Item(24 * 40, TypingDecisionKind.Replaced, TypingDecisionOrigin.Layout, "ckjdj", "слово"),
    ];

    private (VocabularyDecisionsModel Model, TypingPageSettings Lists, TypingDecisionFolder Folder) Make()
    {
        File.WriteAllText(Path.Combine(root, "decisions.fixture.json"), TypingDecisionFixture.Serialize(Fixture));
        foreach (var name in TypingDecisionFolder.FileNames)
        {
            File.WriteAllText(Path.Combine(root, name), "{}");
        }

        var lists = new TypingPageSettings(SettingsStore.Load(Path.Combine(root, "settings.json")));
        var folder = new TypingDecisionFolder(root, TypingDecisionFixture.LoadFolder);
        var model = new VocabularyDecisionsModel(folder, lists, () => Now);
        model.Reload();
        return (model, lists, folder);
    }

    [Fact]
    public void Cards_count_the_period_by_hand()
    {
        var (model, _, _) = Make();
        Assert.Equal(VocabularyDecisionsModel.Period.Month, model.SelectedPeriod);
        // Month: 6 rows (the 40-day one is out). Replaced 3, hints 2, undone 1.
        Assert.Equal(new TypingDecisionCounts(6, 3, 2, 1), model.Counts);
        Assert.Equal(50, model.ReplacedPercent);
        Assert.Equal(33, model.HintsPercent);

        model.SelectedPeriod = VocabularyDecisionsModel.Period.Today;
        Assert.Equal(new TypingDecisionCounts(4, 2, 1, 1), model.Counts);
        model.SelectedPeriod = VocabularyDecisionsModel.Period.Week;
        Assert.Equal(5, model.Counts.Signals);
        model.SelectedPeriod = VocabularyDecisionsModel.Period.AllTime;
        Assert.Equal(7, model.Counts.Signals);
    }

    [Fact]
    public void Rows_are_newest_first_and_filter_by_kind_and_search()
    {
        var (model, _, _) = Make();
        Assert.Equal("ghbdsn", model.Visible[0].Original);
        model.SelectedKind = VocabularyDecisionsModel.KindFilter.Hints;
        Assert.Equal(["cdsnt", "lfyj"], model.Visible.Select(d => d.Original));
        model.SelectedKind = VocabularyDecisionsModel.KindFilter.All;
        model.Search = " ПРИ ";
        Assert.Equal(["ghbdsn"], model.Visible.Select(d => d.Original));
    }

    [Fact]
    public void Make_a_rule_and_never_fix_follow_the_mac_rules()
    {
        var (model, lists, _) = Make();
        var layout = model.Decisions.First(d => d.Original == "ghbdsn");
        var rule = model.Decisions.First(d => d.Origin == TypingDecisionOrigin.Rule);
        var undone = model.Decisions.First(d => d.Kind == TypingDecisionKind.Undone);
        Assert.False(model.CanMakeRule(rule));
        Assert.False(model.CanMakeRule(undone));
        Assert.True(model.CanMakeRule(layout));

        model.MakeRule(layout);
        Assert.False(model.CanMakeRule(layout));
        Assert.Equal("ghbdsn", lists.CustomReplaceRules[0].Source);
        Assert.Equal("привіт", lists.CustomReplaceRules[0].Target);

        Assert.True(model.CanNeverFix(layout));
        model.NeverFix(layout);
        Assert.False(model.CanNeverFix(layout));
        Assert.Equal(["ghbdsn"], lists.NeverFixWords);
    }

    [Fact]
    public void Clear_deletes_the_three_history_files()
    {
        var (model, _, folder) = Make();
        model.Clear();
        Assert.All(TypingDecisionFolder.FileNames, name => Assert.False(File.Exists(Path.Combine(folder.Directory, name))));
    }
}

/// <summary>Overview (spec 13 section 12.3) and check 19: the numbers match the rows of the period.</summary>
public sealed class OverviewSnapshotTests
{
    private static readonly DateTime Now = new(2026, 12, 17, 15, 0, 0, DateTimeKind.Local);

    private static UsageStatRow Row(DateTime local, RecordingType type, double seconds, int words, bool readable = true) => new()
    {
        Id = Guid.NewGuid(),
        CreatedAt = new DateTimeOffset(local),
        Type = type,
        DurationSeconds = seconds,
        WordCount = words,
        IsYouTube = false,
        HasReadableTranscript = readable,
    };

    private static readonly UsageStatRow[] Usage =
    [
        Row(Now.AddHours(-1), RecordingType.Voice, 30, 100),
        Row(Now.AddDays(-1), RecordingType.Voice, 60, 200),
        Row(Now.AddDays(-2), RecordingType.FileTranscription, 600, 1500),
        Row(Now.AddDays(-10), RecordingType.Voice, 10, 40),
        Row(new DateTime(2026, 11, 20, 10, 0, 0, DateTimeKind.Local), RecordingType.Voice, 20, 80),
    ];

    private static readonly TypingDayStat[] Fixes =
    [
        new("2026-12-17", 3, 4),
        new("2026-12-02", 2, 2),
        new("2026-11-25", 5, 5),
    ];

    [Fact]
    public void Month_counts_equal_the_rows_and_the_fix_file()
    {
        var snapshot = OverviewSnapshot.Build(OverviewPeriod.Month, Usage, Fixes, 40, Now);
        Assert.Equal(4, snapshot.RecordingCount);
        Assert.Equal(1840, snapshot.WordsTranscribed);
        Assert.Equal(5, snapshot.LayoutFixCount);
        // fixes 5 × 2 s + words 6 × 60 / 40.
        Assert.Equal(19, snapshot.LayoutFixSeconds, 6);
        Assert.Equal(OverviewHeroLine.WithLayoutFixes, snapshot.HeroLine);
        Assert.Equal(31, snapshot.Series.Count);
        Assert.True(snapshot.Series[16].IsToday);
        Assert.True(snapshot.Series[17].IsFuture);
        Assert.Equal(3, snapshot.Streak);
    }

    [Fact]
    public void Time_saved_adds_dictation_media_and_layout_fixes()
    {
        var snapshot = OverviewSnapshot.Build(OverviewPeriod.Week, Usage, Fixes, 40, Now);
        // Typing: 300 words / 40 × 60 = 450 s − 90 s = 360 s. Media: 600 s. Fixes: 3 × 2 + 4 × 1.5 = 12 s.
        Assert.Equal(972, snapshot.TotalTimeSavedSeconds, 6);
        Assert.Equal(7, snapshot.Series.Count);
        Assert.Equal(11, snapshot.DaysToMilestone);
    }

    [Fact]
    public void Trend_compares_with_the_previous_period_and_hides_without_one()
    {
        var month = OverviewSnapshot.Build(OverviewPeriod.Month, Usage, Fixes, 40, Now);
        Assert.NotNull(month.TrendPercent);
        var empty = OverviewSnapshot.Build(OverviewPeriod.Week, [], [], 40, Now);
        Assert.Null(empty.TrendPercent);
        Assert.Equal(OverviewHeroLine.Baseline, empty.HeroLine);
        Assert.Equal(0, empty.AvgMinutes);
    }

    [Fact]
    public void Year_has_twelve_monthly_bars()
    {
        var snapshot = OverviewSnapshot.Build(OverviewPeriod.Year, Usage, Fixes, 40, Now);
        Assert.Equal(12, snapshot.Series.Count);
        Assert.True(snapshot.Series[^1].IsToday);
        Assert.Equal(new DateTime(2026, 1, 1), snapshot.Series[0].Start);
    }

    [Theory]
    [InlineData(1500, 25, null)]
    [InlineData(5400, 90, 1.5)]
    public void Compact_duration(double seconds, int minutes, double? hours) =>
        Assert.Equal((minutes, hours), OverviewSnapshot.CompactDuration(seconds));
}
