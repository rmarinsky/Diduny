using System.Text.Json.Nodes;
using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

/// <summary>A temp folder per test, deleted afterwards.</summary>
public abstract class DecisionStoreFolder : IDisposable
{
    protected DecisionStoreFolder()
    {
        Directory.CreateDirectory(Folder);
    }

    protected string Folder { get; } = Path.Combine(Path.GetTempPath(), "diduny-papuga-" + Guid.NewGuid().ToString("N"), "Typing");

    protected static Diduny.Win.Core.Time.IWallClock Clock { get; } = new FixedWallClock(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000));

    public void Dispose()
    {
        var root = Path.GetDirectoryName(Folder)!;
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    internal static AutoFixDecisionObservation MakeObservation(
        AutoFixDecisionOutcome outcome,
        double? originalScore,
        double? effectiveCandidateScore,
        double threshold,
        Guid? id = null,
        DateTimeOffset? timestamp = null,
        double proposalWindow = 0.12,
        IReadOnlyList<AutoFixScoredCandidate>? candidates = null,
        string? reason = null,
        AutoFixDecisionSignalKind? signalKind = null,
        bool aggregateOnly = false,
        string? selectedCandidate = "привіт",
        string source = "ghbdtn",
        AutoFixDecisionCandidateOrigin? candidateOrigin = null,
        double? confidence = null,
        string bundleId = "com.apple.TextEdit") =>
        new()
        {
            Id = id ?? Guid.NewGuid(),
            Timestamp = timestamp ?? DateTimeOffset.FromUnixTimeSeconds(1_700_000_000),
            Source = source,
            SelectedCandidate = selectedCandidate,
            Candidates = candidates ?? [],
            OriginalScore = originalScore,
            RawCandidateScore = effectiveCandidateScore,
            EffectiveCandidateScore = effectiveCandidateScore,
            Confidence = confidence,
            Threshold = threshold,
            ProposalWindow = proposalWindow,
            CandidateSeparation = 0.15,
            MinimumWordLength = 2,
            Outcome = outcome,
            Reason = reason ?? (outcome == AutoFixDecisionOutcome.Skipped ? AutoFixSkipReason.BelowThreshold.RawValue() : null),
            Scope = AutoFixDecisionScope.Word,
            SourceLayoutId = "en",
            TargetLayoutId = "uk",
            SourceLanguage = "en",
            TargetLanguage = "uk",
            BundleId = bundleId,
            SignalKind = signalKind,
            CandidateOrigin = candidateOrigin,
            AggregateOnly = aggregateOnly,
        };
}

// Port of: AutoFixDecisionObservationTests (Packages/PapugaKit/Tests/PapugaKitTests/AutoFixDecisionObservationTests.swift), 15 tests.
public sealed class AutoFixDecisionObservationTests : DecisionStoreFolder
{
    private const AutoFixDecisionOutcome Replaced = AutoFixDecisionOutcome.Replaced;
    private const AutoFixDecisionOutcome Proposed = AutoFixDecisionOutcome.Proposed;
    private const AutoFixDecisionOutcome Skipped = AutoFixDecisionOutcome.Skipped;

    [Fact]
    public void Reviewable_signals_keep_actions_and_balanced_near_misses_only()
    {
        var replacement = MakeObservation(Replaced, 0.10, 0.70, 0.35, signalKind: AutoFixDecisionSignalKind.Replacement);
        var nearMiss = MakeObservation(Skipped, 0.20, 0.34, 0.35, proposalWindow: 0.22, signalKind: AutoFixDecisionSignalKind.NearThreshold);
        var farBelow = MakeObservation(Skipped, 1.0, 0, 0.35, proposalWindow: 0.22);

        Assert.True(replacement.IsReviewableSignal);
        Assert.True(nearMiss.IsReviewableSignal);
        Assert.True(nearMiss.IsInsideProposalWindow);
        Assert.False(farBelow.IsReviewableSignal);
        Assert.False(farBelow.IsInsideProposalWindow);
    }

    [Fact]
    public void History_table_shows_only_proposals_and_completed_replacements_with_a_real_candidate()
    {
        Assert.True(MakeObservation(Replaced, 0.10, 0.70, 0.35).IsDisplayableHistorySignal);
        Assert.True(MakeObservation(Proposed, 0.10, 0.30, 0.35).IsDisplayableHistorySignal);
        Assert.False(MakeObservation(Skipped, 0.10, 0.30, 0.35, signalKind: AutoFixDecisionSignalKind.NearThreshold).IsDisplayableHistorySignal);
        Assert.False(MakeObservation(Proposed, 0.10, 0.30, 0.35, selectedCandidate: null).IsDisplayableHistorySignal);
        Assert.False(MakeObservation(Proposed, 0.10, 0.30, 0.35, selectedCandidate: "ghbdtn").IsDisplayableHistorySignal);
    }

    [Fact]
    public void Near_threshold_requires_positive_margin_inside_configured_window()
    {
        Assert.True(MakeObservation(Skipped, 0.20, 0.34, 0.35, proposalWindow: 0.22).IsInsideProposalWindow);
        Assert.False(MakeObservation(Skipped, 0.20, 0.32, 0.35, proposalWindow: 0.12).IsInsideProposalWindow);
        Assert.False(MakeObservation(Skipped, 0.80, 0.70, 0.35, proposalWindow: 0.50).IsInsideProposalWindow);
    }

    [Fact]
    public void Valid_source_language_word_never_becomes_a_reviewable_near_threshold_signal()
    {
        var validEnglishWord = MakeObservation(Skipped, 0.20, 0.34, 0.35, proposalWindow: 0.22, reason: AutoFixSkipReason.OriginalIsRealWord.RawValue());
        Assert.True(validEnglishWord.IsInsideProposalWindow);
        Assert.Null(validEnglishWord.ResolvedSignalKind);
        Assert.False(validEnglishWord.IsReviewableSignal);
    }

    [Fact]
    public void Balanced_proposal_window_includes_exact_boundary_and_rejects_outside_it()
    {
        Assert.True(MakeObservation(Skipped, 0, 0.13, 0.35, proposalWindow: 0.22).IsInsideProposalWindow);
        Assert.False(MakeObservation(Skipped, 0, 0.129, 0.35, proposalWindow: 0.22).IsInsideProposalWindow);
    }

    [Fact]
    public void Incident_tokens_stay_aggregate_only_even_when_their_margin_is_near_threshold()
    {
        var token = MakeObservation(Skipped, 0.20, 0.34, 0.35, proposalWindow: 0.22, aggregateOnly: true);
        Assert.True(token.IsInsideProposalWindow);
        Assert.False(token.IsReviewableSignal);
    }

    [Fact]
    public void Margin_and_threshold_gap_describe_the_actual_decision()
    {
        var observation = MakeObservation(Skipped, 0.22, 0.48, 0.30);
        Assert.Equal(0.26, observation.Margin ?? double.NaN, 4);
        Assert.Equal(-0.04, observation.ThresholdGap ?? double.NaN, 4);
        Assert.False(observation.ClearedReplacementThreshold);
    }

    [Fact]
    public void Spelling_signal_resolves_confidence_without_layout_margin()
    {
        var observation = MakeObservation(Proposed, null, null, 0.35, selectedCandidate: "everything", source: "everithing", candidateOrigin: AutoFixDecisionCandidateOrigin.Spelling);
        Assert.Null(observation.Margin);
        Assert.Equal(0.90, observation.ResolvedConfidence ?? double.NaN, 4);

        var decoded = AutoFixDecisionObservation.FromJson(JsonNode.Parse(observation.ToJson().ToJsonString()));
        Assert.Equal(0.90, decoded?.ResolvedConfidence ?? double.NaN, 4);
    }

    [Fact]
    public void Summary_separates_replaced_proposed_and_skipped_calculations()
    {
        AutoFixDecisionObservation[] entries =
        [
            MakeObservation(Replaced, 0.10, 0.70, 0.30),
            MakeObservation(Proposed, 0.20, 0.45, 0.30),
            MakeObservation(Skipped, 0.30, 0.42, 0.30),
            MakeObservation(Skipped, null, null, 0.30),
        ];

        var summary = new AutoFixDecisionSummary(entries);
        Assert.Equal(4, summary.Total);
        Assert.Equal(3, summary.Calculated);
        Assert.Equal(1, summary.Replaced);
        Assert.Equal(1, summary.Proposed);
        Assert.Equal(2, summary.Skipped);
        Assert.Equal(2, summary.BelowThreshold);
        Assert.Equal(-0.115, summary.AverageBelowThresholdGap ?? double.NaN, 4);
    }

    private AutoFixDecisionHistoryStore TestStore(int aggregateMemoryCap = 3000, long aggregateFileSizeCap = 5L * 1024 * 1024) =>
        new(
            Path.Combine(Folder, "decision-history.jsonl"),
            Path.Combine(Folder, "decision-aggregates.json"),
            Clock,
            aggregateMemoryCap,
            aggregateFileSizeCap)
        {
            IsEnabled = true,
            Retention = ReplacementHistoryRetention.Forever,
        };

    [Fact]
    public void Range_clear_rewrites_all_persisted_rows()
    {
        var store = TestStore();
        var first = MakeObservation(Skipped, 0.2, 0.3, 0.3, timestamp: DateTimeOffset.FromUnixTimeSeconds(1), signalKind: AutoFixDecisionSignalKind.NearThreshold);
        var second = MakeObservation(Skipped, 0.2, 0.3, 0.3, timestamp: DateTimeOffset.FromUnixTimeSeconds(2), signalKind: AutoFixDecisionSignalKind.NearThreshold);
        var third = MakeObservation(Skipped, 0.2, 0.3, 0.3, timestamp: DateTimeOffset.FromUnixTimeSeconds(3), signalKind: AutoFixDecisionSignalKind.NearThreshold);
        var aggregateOnly = MakeObservation(Skipped, 1, 0, 0.3, timestamp: DateTimeOffset.FromUnixTimeSeconds(4), aggregateOnly: true);

        store.Record(first);
        store.Record(second);
        store.Record(third);
        store.Record(aggregateOnly);
        Assert.Equal([third.Id, second.Id, first.Id], store.Entries.Select(e => e.Id));
        Assert.Equal(1, store.Aggregates.Sum(a => a.Count));

        store.Clear(e => e.Id == third.Id, _ => true);

        Assert.Equal([second.Id, first.Id], store.LoadEntriesSync().Select(e => e.Id));
        Assert.Empty(store.Aggregates);
    }

    [Fact]
    public void Store_persists_every_candidate_score()
    {
        var store = TestStore();
        var entry = MakeObservation(
            Proposed,
            0.18,
            0.44,
            0.30,
            candidates: [new AutoFixScoredCandidate("привіт", "uk", "uk", 0.44), new AutoFixScoredCandidate("привет", "ru", "ru", 0.41)]);

        store.Record(entry);

        var loaded = store.LoadEntriesSync();
        Assert.Equal([entry], loaded);
        Assert.Equal([0.44, 0.41], loaded[0].Candidates.Select(c => c.Score));
    }

    [Fact]
    public void Store_persists_signals_and_aggregates_obvious_checks_without_text()
    {
        var store = TestStore();
        var signal = MakeObservation(Proposed, 0.1, 0.3, 0.35, signalKind: AutoFixDecisionSignalKind.Proposal);
        var obvious = MakeObservation(Skipped, 1, 0, 0.35, reason: AutoFixSkipReason.OriginalIsRealWord.RawValue());

        store.Record(signal);
        store.Record(obvious);

        Assert.Equal([signal], store.Entries);
        Assert.Equal([signal], store.LoadEntriesSync());
        Assert.Equal(1, store.Aggregates.Sum(a => a.Count));

        var aggregateJson = File.ReadAllText(Path.Combine(Folder, "decision-aggregates.json"));
        Assert.DoesNotContain(obvious.Source, aggregateJson, StringComparison.Ordinal);
        Assert.DoesNotContain(obvious.SelectedCandidate!, aggregateJson, StringComparison.Ordinal);
        Assert.DoesNotContain(obvious.BundleId!, aggregateJson, StringComparison.Ordinal);
    }

    [Fact]
    public void Store_records_nothing_for_blocked_context()
    {
        var store = TestStore();
        store.Retention = ReplacementHistoryRetention.OneMonth;
        store.Record(MakeObservation(Skipped, null, null, 0.35, reason: AutoFixSkipReason.Blocklist.RawValue()));

        Assert.Empty(store.Entries);
        Assert.Empty(store.Aggregates);
        Assert.False(File.Exists(store.FilePath));
        Assert.False(File.Exists(store.AggregateFilePath));
    }

    [Fact]
    public void Bootstrap_preserves_aggregate_recorded_while_disk_snapshot_is_loading()
    {
        // Windows: bootstrap is synchronous, so "while loading" is "right after"; the count must still add up.
        var seedStore = TestStore();
        seedStore.Record(MakeObservation(Skipped, 1, 0, 0.35, aggregateOnly: true));

        var reloadedStore = TestStore();
        reloadedStore.Bootstrap();
        reloadedStore.Record(MakeObservation(Skipped, 1, 0, 0.35, timestamp: DateTimeOffset.FromUnixTimeSeconds(1_700_000_001), aggregateOnly: true));

        Assert.Equal(2, reloadedStore.Aggregates.Sum(a => a.Count));
    }

    [Fact]
    public void Bootstrap_bounds_anonymous_aggregate_count_and_file_size_when_retention_is_forever()
    {
        var aggregateFile = Path.Combine(Folder, "decision-aggregates.json");
        var aggregates = Enumerable.Range(0, 12)
            .Select(index => AutoFixDecisionAggregate.From(MakeObservation(
                Skipped,
                1,
                0,
                0.35,
                timestamp: DateTimeOffset.FromUnixTimeSeconds(1_700_000_000 - (index * 86_400)),
                reason: $"aggregate-{index}",
                aggregateOnly: true)))
            .ToList();
        File.WriteAllText(aggregateFile, new JsonArray([.. aggregates.Select(a => (JsonNode)a.ToJson())]).ToJsonString());

        var store = TestStore(aggregateMemoryCap: 5, aggregateFileSizeCap: 700);
        store.Bootstrap();

        Assert.True(store.Aggregates.Count <= 5);
        Assert.True(new FileInfo(aggregateFile).Length <= 700);
        Assert.Equal(store.Aggregates.OrderByDescending(a => a.Day), store.Aggregates);
    }
}

// Port of: TypingDecisionLogTests (Packages/PapugaKit/Tests/PapugaKitTests/TypingDecisionLogTests.swift), 2 tests,
// plus the Windows check of spec 13 section 11.3 that Clear deletes the three history files.
public sealed class TypingDecisionLogTests : DecisionStoreFolder
{
    private static AutoFixDecisionObservation Observation(
        AutoFixDecisionOutcome outcome,
        string source,
        string? target,
        long seconds,
        AutoFixDecisionCandidateOrigin? origin = null,
        bool aggregateOnly = false) =>
        MakeObservation(
            outcome,
            0.1,
            0.7,
            0.35,
            timestamp: DateTimeOffset.FromUnixTimeSeconds(seconds),
            selectedCandidate: target,
            source: source,
            candidateOrigin: origin,
            aggregateOnly: aggregateOnly,
            confidence: 0.9,
            signalKind: AutoFixDecisionSignalKind.Replacement,
            bundleId: "com.apple.Notes");

    private void WriteObservations(params AutoFixDecisionObservation[] records) =>
        File.WriteAllText(
            Path.Combine(Folder, "auto-fix-decisions.jsonl"),
            string.Join("\n", records.Select(AutoFixDecisionHistoryStore.EncodeLine)) + "\n");

    [Fact]
    public void Load_returns_shown_decisions_and_undos_newest_first_with_counts()
    {
        WriteObservations(
            Observation(AutoFixDecisionOutcome.Replaced, "ghbdtn", "привіт", 1_700_000_100),
            Observation(AutoFixDecisionOutcome.Proposed, "teh", "the", 1_700_000_300, AutoFixDecisionCandidateOrigin.Spelling),
            Observation(AutoFixDecisionOutcome.RuleApplied, "brb", "be right back", 1_700_000_200, AutoFixDecisionCandidateOrigin.CustomRule),
            Observation(AutoFixDecisionOutcome.Skipped, "hello", null, 1_700_000_050),
            Observation(AutoFixDecisionOutcome.Replaced, "hidden", "x", 1_700_000_060, aggregateOnly: true));
        File.WriteAllText(
            Path.Combine(Folder, "replacement-history.jsonl"),
            new ReplacementHistoryEntry(ReplacementHistoryKind.AutoFixUndone, "ghbdtn", "привіт", DateTimeOffset.FromUnixTimeSeconds(1_700_000_400)).ToJsonLine() + "\n"
            + new ReplacementHistoryEntry(ReplacementHistoryKind.AutoFixApplied, "a", "b", DateTimeOffset.FromUnixTimeSeconds(1_700_000_010)).ToJsonLine() + "\n");

        var decisions = TypingDecisionLog.Load(Folder);

        Assert.Equal([TypingDecisionKind.Undone, TypingDecisionKind.Hint, TypingDecisionKind.Replaced, TypingDecisionKind.Replaced], decisions.Select(d => d.Kind));
        Assert.Equal([null, TypingDecisionOrigin.Spelling, TypingDecisionOrigin.Rule, TypingDecisionOrigin.Layout], decisions.Select(d => d.Origin));
        Assert.Equal("ghbdtn", decisions[^1].Original);
        Assert.Equal(0.9, decisions[^1].Confidence);
        var counts = new TypingDecisionCounts(decisions);
        Assert.Equal([4, 2, 1, 1], new[] { counts.Signals, counts.Replaced, counts.Hints, counts.Undone });
    }

    [Fact]
    public void Load_of_an_empty_directory_is_empty_and_clear_removes_the_files()
    {
        Assert.Empty(TypingDecisionLog.Load(Folder));
        WriteObservations(Observation(AutoFixDecisionOutcome.Replaced, "ghbdtn", "привіт", 1_700_000_100));
        Assert.Single(TypingDecisionLog.Load(Folder));
        TypingDecisionLog.Clear(Folder);
        Assert.Empty(TypingDecisionLog.Load(Folder));
    }

    [Fact]
    public void Clear_deletes_the_three_history_files()
    {
        var clock = Clock;
        var history = new ReplacementHistoryStore(Folder, clock, retention: ReplacementHistoryRetention.Forever);
        var decisions = new AutoFixDecisionHistoryStore(Folder, clock, retention: ReplacementHistoryRetention.Forever);
        history.Record(new ReplacementHistoryEntry(ReplacementHistoryKind.AutoFixUndone, "ghbdtn", "привіт", clock.UtcNow));
        decisions.Record(MakeObservation(AutoFixDecisionOutcome.Replaced, 0.1, 0.7, 0.35, signalKind: AutoFixDecisionSignalKind.Replacement));
        decisions.Record(MakeObservation(AutoFixDecisionOutcome.Skipped, 1, 0, 0.35, aggregateOnly: true));
        string[] files = ["replacement-history.jsonl", "auto-fix-decisions.jsonl", "auto-fix-decision-aggregates.json"];
        Assert.All(files, name => Assert.True(File.Exists(Path.Combine(Folder, name)), name));

        // Through the running stores (Decisions tab "Clear everything" with the engine on) ...
        history.ClearAll();
        decisions.ClearAll();
        Assert.All(files, name => Assert.False(File.Exists(Path.Combine(Folder, name)), name));
        Assert.Empty(history.Entries);
        Assert.Empty(decisions.Entries);
        Assert.Empty(decisions.Aggregates);

        // ... and from disk alone (engine off).
        decisions.Record(MakeObservation(AutoFixDecisionOutcome.Replaced, 0.1, 0.7, 0.35, signalKind: AutoFixDecisionSignalKind.Replacement));
        decisions.Record(MakeObservation(AutoFixDecisionOutcome.Skipped, 1, 0, 0.35, aggregateOnly: true));
        history.Record(new ReplacementHistoryEntry(ReplacementHistoryKind.ManualSwitch, "ghbdtn", "привіт", clock.UtcNow));
        TypingDecisionLog.Clear(Folder);
        Assert.All(files, name => Assert.False(File.Exists(Path.Combine(Folder, name)), name));
    }
}
