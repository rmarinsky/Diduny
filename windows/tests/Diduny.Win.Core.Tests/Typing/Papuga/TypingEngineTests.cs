using Diduny.Win.Core.Tests.TestSupport;
using Diduny.Win.Core.Typing;
using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Core.Tests.Typing.Papuga;

// Port of: TypingEngineTests (Packages/PapugaKit/Tests/PapugaKitTests/TypingEngineTests.swift), 7 tests. events.jsonl
// (PapugaEventLog) has no Windows counterpart, so the files test checks the two history files.
public sealed class TypingEngineTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "TypingEngineTests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeHostCalls host = new();
    private readonly FakeLayoutsPort layouts = new();

    private string Directory => Path.Combine(root, "Typing");

    public void Dispose()
    {
        try
        {
            System.IO.Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Construction_creates_the_directory_and_does_not_start()
    {
        var engine = MakeEngine();

        Assert.True(System.IO.Directory.Exists(Directory));
        Assert.False(engine.IsRunning);
    }

    [Fact]
    public void Files_land_in_the_given_directory()
    {
        var engine = MakeEngine();
        var clock = new HarnessClock(new ManualScheduler());

        engine.ReplacementHistory.Record(new ReplacementHistoryEntry(ReplacementHistoryKind.AutoFixApplied, "ghbdsn", "привіт", clock.UtcNow));
        engine.DecisionHistory.Record(new AutoFixDecisionObservation
        {
            Source = "ghbdsn",
            Threshold = 0.35,
            ProposalWindow = 0.22,
            CandidateSeparation = 0.15,
            MinimumWordLength = 2,
            Outcome = AutoFixDecisionOutcome.Replaced,
            Scope = AutoFixDecisionScope.Word,
        });

        Assert.True(File.Exists(Path.Combine(Directory, ReplacementHistoryStore.FileName)));
        Assert.True(File.Exists(Path.Combine(Directory, AutoFixDecisionHistoryStore.DecisionsFileName)));
    }

    [Fact]
    public void History_settings_reach_both_stores()
    {
        var engine = MakeEngine(new TypingSettings
        {
            ReplacementHistoryEnabled = false,
            ReplacementHistoryRetention = ReplacementHistoryRetention.OneWeek.RawValue(),
        });

        Assert.False(engine.ReplacementHistory.IsEnabled);
        Assert.Equal(ReplacementHistoryRetention.OneWeek, engine.ReplacementHistory.Retention);
        Assert.False(engine.DecisionHistory.IsEnabled);
        Assert.Equal(ReplacementHistoryRetention.OneWeek, engine.DecisionHistory.Retention);
    }

    [Fact]
    public void Start_reports_its_result_and_stop_is_safe_twice()
    {
        var engine = MakeEngine();

        var started = engine.Start();
        Assert.Equal(started, engine.IsRunning);

        engine.Stop();
        engine.Stop();
        Assert.False(engine.IsRunning);
    }

    /// <summary>Overview's "Layout fixes" card counts manual conversions (Convert) as well as automatic fixes.</summary>
    [Fact]
    public void Convert_is_recorded_as_a_fix()
    {
        var engine = MakeEngine();

        engine.FinishLayoutConversion(new LayoutConversionResult("ghbdsn", "привіт", PapugaTestLayouts.EnId, PapugaTestLayouts.UkId));

        Assert.Equal(["ghbdsn"], host.Recorded);
        Assert.Equal([PapugaTestLayouts.UkId], layouts.Switches);
        var entry = Assert.Single(engine.ReplacementHistory.LoadEntriesSync());
        Assert.Equal(ReplacementHistoryKind.ManualSwitch, entry.Kind);
        Assert.Null(entry.VerificationSucceeded);
        Assert.Equal(ControllerHarness.AppId, entry.AppId);
    }

    /// <summary>Convert shows the swap hint, never the fix hint with its undo click.</summary>
    [Fact]
    public void Convert_shows_the_swap_hint_unless_hints_are_off()
    {
        foreach (var enabled in new[] { true, false })
        {
            var hints = new FakeHintPresenter();
            var engine = MakeEngine(new TypingSettings { AutoFixToastEnabled = enabled }, hints);

            engine.FinishLayoutConversion(new LayoutConversionResult("ghbdsn", "привіт", PapugaTestLayouts.EnId, PapugaTestLayouts.UkId));

            Assert.Equal(enabled ? 1 : 0, hints.SwapHints);
            Assert.Empty(hints.FixToasts);
        }
    }

    /// <summary>Windows (spec 13 section 10, Q82): the P2 flow switches the layout and shows "Swapped" itself, so the
    /// engine side only records the switch, counts it and drops the word buffer.</summary>
    [Fact]
    public void Record_layout_conversion_records_without_switching_or_hinting()
    {
        var hints = new FakeHintPresenter();
        var engine = MakeEngine(new TypingSettings(), hints);

        engine.RecordLayoutConversion(new LayoutConversionResult("ghbdsn", "привіт", PapugaTestLayouts.EnId, PapugaTestLayouts.UkId));

        Assert.Equal(["ghbdsn"], host.Recorded);
        Assert.Empty(layouts.Switches);
        Assert.Equal(0, hints.SwapHints);
        var entry = Assert.Single(engine.ReplacementHistory.LoadEntriesSync());
        Assert.Equal(ReplacementHistoryKind.ManualSwitch, entry.Kind);
        Assert.Equal("привіт", entry.Converted);
        Assert.Null(entry.VerificationSucceeded);
    }

    [Fact]
    public void Stop_writes_the_cadence_only_after_a_start()
    {
        var engine = MakeEngine();

        engine.Stop();
        Assert.Empty(host.CadenceGaps);

        if (engine.Start())
        {
            engine.Stop();
            engine.Stop();
            Assert.Single(host.CadenceGaps);
        }
    }

    private TypingEngine MakeEngine(TypingSettings? settings = null, IHintPresenter? presenter = null)
    {
        var field = new FakeFocusedField();
        var current = settings ?? new TypingSettings();
        return new TypingEngine(
            Directory,
            () => current,
            field,
            new FakeTextWriter(field),
            layouts,
            presenter,
            () => ControllerHarness.AppId,
            _ => null,
            action => action(),
            new FakeSpellChecker(),
            new FakeScorer(),
            host,
            new HarnessClock(new ManualScheduler()));
    }
}
