using System.Text.Json.Nodes;
using Diduny.Win.Core.Time;
using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

internal sealed class FixedWallClock(DateTimeOffset now) : IWallClock
{
    public DateTimeOffset UtcNow { get; set; } = now;
}

/// <summary>A temp <c>Typing\</c> folder, deleted after the test.</summary>
public abstract class TempTypingFolder : IDisposable
{
    protected TempTypingFolder()
    {
        Directory = Path.Combine(Path.GetTempPath(), "diduny-papuga-" + Guid.NewGuid().ToString("N"), "Typing");
    }

    protected string Directory { get; }

    public void Dispose()
    {
        var root = Path.GetDirectoryName(Directory)!;
        if (System.IO.Directory.Exists(root))
        {
            System.IO.Directory.Delete(root, recursive: true);
        }

        GC.SuppressFinalize(this);
    }
}

/// <summary>Windows: the history line keeps the Mac Codable shape (spec 13 section 15) and the store keeps its caps.</summary>
public sealed class ReplacementHistoryStoreTests : TempTypingFolder
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Entry_truncates_to_80_graphemes_with_ellipsis()
    {
        var entry = new ReplacementHistoryEntry(ReplacementHistoryKind.AutoFixApplied, new string('a', 81), "привіт", Now);
        Assert.Equal(new string('a', 79) + "…", entry.Original);
        Assert.True(entry.OriginalTruncated);
        Assert.False(entry.ConvertedTruncated);
        Assert.Equal(new string('b', 80), new ReplacementHistoryEntry(ReplacementHistoryKind.AutoFixApplied, new string('b', 80), "x", Now).Original);
    }

    [Fact]
    public void Entry_json_has_the_mac_keys_and_round_trips()
    {
        var entry = new ReplacementHistoryEntry(ReplacementHistoryKind.ManualSwitch, "ghbdsn", "привіт", Now, "00000409", "00020422", "notepad.exe", null);
        var json = JsonNode.Parse(entry.ToJsonLine())!.AsObject();
        Assert.Equal("2026-12-07T10:00:00Z", json["timestamp"]!.GetValue<string>());
        Assert.Equal("manualSwitch", json["kind"]!.GetValue<string>());
        Assert.Equal("notepad.exe", json["bundleID"]!.GetValue<string>());
        Assert.Equal("00000409", json["sourceLayoutID"]!.GetValue<string>());
        Assert.False(json.ContainsKey("verificationSucceeded"));
        Assert.Contains("привіт", entry.ToJsonLine(), StringComparison.Ordinal);
        Assert.Equal(entry, ReplacementHistoryEntry.FromJsonLine(entry.ToJsonLine()));
        Assert.Null(ReplacementHistoryEntry.FromJsonLine("{not json"));
    }

    [Fact]
    public void Store_records_newest_first_and_reloads_from_the_file()
    {
        var store = new ReplacementHistoryStore(Directory, new FixedWallClock(Now));
        store.Record(new ReplacementHistoryEntry(ReplacementHistoryKind.AutoFixApplied, "a1", "b1", Now.AddMinutes(-1)));
        store.Record(new ReplacementHistoryEntry(ReplacementHistoryKind.AutoFixApplied, "a2", "b2", Now));
        Assert.Equal(["a2", "a1"], store.Entries.Select(e => e.Original));
        Assert.True(File.Exists(Path.Combine(Directory, ReplacementHistoryStore.FileName)));

        var reloaded = new ReplacementHistoryStore(Directory, new FixedWallClock(Now));
        reloaded.Bootstrap();
        Assert.Equal(["a2", "a1"], reloaded.Entries.Select(e => e.Original));
        Assert.Single(reloaded.EntriesWhere(since: Now.AddSeconds(-30)));

        reloaded.Clear(e => e.Original == "a1");
        Assert.Equal(["a2"], new ReplacementHistoryStore(Directory, new FixedWallClock(Now)).LoadEntriesSync().Select(e => e.Original));
        reloaded.ClearAll();
        Assert.False(File.Exists(reloaded.FilePath));
    }

    [Fact]
    public void Disabled_store_records_nothing()
    {
        var store = new ReplacementHistoryStore(Directory, new FixedWallClock(Now), isEnabled: false);
        store.Record(new ReplacementHistoryEntry(ReplacementHistoryKind.AutoFixApplied, "a", "b", Now));
        Assert.Empty(store.Entries);
        Assert.False(File.Exists(store.FilePath));
    }

    [Fact]
    public void Prune_drops_entries_older_than_retention_and_trims_an_oversized_file()
    {
        var clock = new FixedWallClock(Now);
        var store = new ReplacementHistoryStore(Directory, clock, retention: ReplacementHistoryRetention.OneWeek);
        store.Record(new ReplacementHistoryEntry(ReplacementHistoryKind.AutoFixApplied, "old", "x", Now.AddDays(-8)));
        store.Record(new ReplacementHistoryEntry(ReplacementHistoryKind.AutoFixApplied, "new", "x", Now.AddDays(-1)));
        store.PruneByRetention();
        Assert.Equal(["new"], store.Entries.Select(e => e.Original));
        Assert.Equal(["new"], store.LoadEntriesSync().Select(e => e.Original));

        store.Retention = ReplacementHistoryRetention.Forever;
        for (var i = 0; i < 9; i++)
        {
            store.Record(new ReplacementHistoryEntry(ReplacementHistoryKind.AutoFixApplied, "w" + i, "x", Now.AddSeconds(i)));
        }

        var lineBytes = new FileInfo(store.FilePath).Length / 10;
        store.FileSizeCap = lineBytes * 8;
        store.PruneByRetention();
        var kept = store.LoadEntriesSync();
        Assert.True(kept.Count is > 0 and <= 4);
        Assert.Equal("w8", kept[0].Original);
    }

    [Fact]
    public void Store_feeds_the_personal_model()
    {
        var model = new PersonalLayoutModel(id => FakeLayouts.ById.GetValueOrDefault(id));
        var store = new ReplacementHistoryStore(Directory, new FixedWallClock(Now), model);
        for (var day = 0; day < 3; day++)
        {
            store.Record(new ReplacementHistoryEntry(ReplacementHistoryKind.ManualSwitch, "lfdfq ", "давай ", Now.AddDays(-day), "en", "uk", verificationSucceeded: true));
        }

        Assert.True(model.Boost("lfdfq", "давай", "en", "uk") > 0);
    }
}

// Port of: TimeSavedConstantsTests (Packages/PapugaKit/Tests/PapugaKitTests/TimeSavedConstantsTests.swift), 3 tests.
public sealed class TimeSavedConstantsTests
{
    [Fact]
    public void Sanitizes_typing_speed_for_estimate()
    {
        Assert.Equal(40, PapugaConstants.SanitizedTypingWordsPerMinute(double.PositiveInfinity));
        Assert.Equal(10, PapugaConstants.SanitizedTypingWordsPerMinute(4));
        Assert.Equal(160, PapugaConstants.SanitizedTypingWordsPerMinute(200));
        Assert.Equal(42, PapugaConstants.SanitizedTypingWordsPerMinute(42.4));
    }

    [Fact]
    public void Seconds_saved_uses_measured_typing_speed()
    {
        Assert.Equal(5, PapugaConstants.SecondsSaved(3, 60));
        Assert.Equal(3, PapugaConstants.SecondsSaved(0, 60));
    }

    [Fact]
    public void Aggregate_estimate_matches_overhead_plus_typing_time()
    {
        Assert.Equal(14, PapugaConstants.EstimatedSecondsSaved(2, 5, 30));
        Assert.Equal(0, PapugaConstants.EstimatedSecondsSaved(0, 5, 30));
    }
}

// Port of: OverviewTypingAndUpdateTests, the typing parts (DidunyTests/OverviewTypingAndUpdateTests.swift), 5 tests;
// plus PapugaStatsAggregator (no Swift test).
public sealed class TypingDailyStatsTests : TempTypingFolder
{
    private static readonly DateTimeOffset Day = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Fact]
    public void Seconds_use_papuga_formula_with_current_speed()
    {
        TypingDayStat[] rows = [new("2026-11-12", 3, 4), new("2026-11-13", 1, 2)];
        Assert.Equal(17, TypingDayStat.SecondsSaved(rows, 40));
        Assert.Equal(14, TypingDayStat.SecondsSaved(rows, 60));
    }

    [Fact]
    public void Word_count_is_at_least_one()
    {
        Assert.Equal(1, TypingDayStat.WordCountOf("привіт"));
        Assert.Equal(2, TypingDayStat.WordCountOf("hello  world"));
        Assert.Equal(1, TypingDayStat.WordCountOf(string.Empty));
    }

    [Fact]
    public void Store_keeps_counts_only_and_undo_never_goes_below_zero()
    {
        var store = new TypingDailyStatsStore(Directory, new FixedWallClock(Day));
        store.RecordFix("secret words");
        store.RecordFix("x");
        store.ReverseFix("secret words");
        store.ReverseFix("secret words");
        Assert.Equal([new TypingDayStat(TypingDayStat.DayKey(Day), 0, 0)], store.Rows);

        store.RecordFix("secret words");
        var file = File.ReadAllText(Path.Combine(Directory, TypingDailyStatsStore.FileName));
        Assert.DoesNotContain("secret", file, StringComparison.Ordinal);
        Assert.Equal(store.Rows, new TypingDailyStatsStore(Directory).Rows);
    }

    [Fact]
    public void Undo_with_no_fix_today_adds_nothing()
    {
        var store = new TypingDailyStatsStore(Directory);
        store.ReverseFix("a");
        Assert.Empty(store.Rows);
    }

    [Fact]
    public void Rows_count_for_a_period_by_local_midnight()
    {
        var store = new TypingDailyStatsStore(Directory, new FixedWallClock(Day));
        store.RecordFix("a");
        var local = Day.ToLocalTime();
        var midnight = new DateTimeOffset(local.Date, local.Offset);
        Assert.Single(store.RowsBetween(midnight));
        Assert.Empty(store.RowsBetween(midnight.AddSeconds(1)));
        Assert.Empty(store.RowsBetween(DateTimeOffset.MinValue, midnight));
    }

    [Fact]
    public void Aggregator_nets_out_undone_fixes()
    {
        var at = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        ReplacementHistoryEntry[] entries =
        [
            new(ReplacementHistoryKind.AutoFixApplied, "ghbdsn cdsnt", "привіт світе", at),
            new(ReplacementHistoryKind.AutoFixApplied, "ghbdsn", "привіт", at),
            new(ReplacementHistoryKind.AutoFixUndone, "ghbdsn", "привіт", at),
        ];
        var stat = Assert.Single(PapugaStatsAggregator.DailyStats(entries, 60));
        Assert.Equal(1, stat.ReplacementCount);
        Assert.Equal(2, stat.WordsCount);
        Assert.Equal(PapugaConstants.SecondsSaved(2, 60), stat.SecondsSaved);
    }
}

// Port of: ManualReplacementSnapshotTests (Packages/PapugaKit/Tests/PapugaKitTests/ManualReplacementSnapshotTests.swift), 3 tests.
public sealed class ManualReplacementSnapshotTests
{
    [Fact]
    public void Accepts_only_exact_insertion_with_preserved_surrounding_text_and_caret()
    {
        Assert.True(ManualReplacementSnapshot.Confirms("hi abc tail", 3, 3, "abc", "привіт", "hi привіт tail", 9));
        Assert.False(ManualReplacementSnapshot.Confirms("hi abc tail", 3, 3, "abc", "привіт", "hi abc tail", 6));
        Assert.False(ManualReplacementSnapshot.Confirms("hi abc tail", 3, 3, "abc", "привіт", "hi привіт", 9));
        Assert.False(ManualReplacementSnapshot.Confirms("hi abc tail", 3, 3, "abc", "привіт", "hi привіт tail", 3));
    }

    [Fact]
    public void Partial_identifier_and_contraction_cannot_teach_a_whole_word()
    {
        foreach (var suffix in new[] { "1", "_name", "’s", "-name" })
        {
            Assert.False(ManualReplacementSnapshot.Confirms("abc" + suffix, 0, 3, "abc", "привіт", "привіт" + suffix, 6));
        }
    }

    [Fact]
    public void Rejects_partial_words_and_invalid_ranges()
    {
        Assert.False(ManualReplacementSnapshot.Confirms("abcdef", 0, 3, "abc", "привіт", "привітdef", 6));
        Assert.False(ManualReplacementSnapshot.Confirms("abc", 0, 40, "abc", "привіт", "привіт", 6));
    }
}
