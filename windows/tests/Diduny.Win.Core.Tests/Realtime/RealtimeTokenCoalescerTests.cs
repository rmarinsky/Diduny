using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Tests.TestSupport;

namespace Diduny.Win.Core.Tests.Realtime;

// Port of: RealtimeTokenCoalescerTests (DidunyTests/RealtimeTokenCoalescerTests.swift)
// All 6 tests ported. The Swift tests sleep real time; these drive the interval with ManualScheduler.
public sealed class RealtimeTokenCoalescerTests
{
    private readonly ManualScheduler scheduler = new();
    private readonly List<IReadOnlyList<CoalescedTranscriptEvent>> flushes = [];

    private RealtimeTokenCoalescer Make(double interval) => new(scheduler, flushes.Add, interval);

    private static RealtimeToken Token(string text, bool isFinal = true) => new(text, isFinal);

    private List<string> TokenTexts() =>
        [.. flushes.SelectMany(f => f).OfType<CoalescedTranscriptEvent.Tokens>().SelectMany(t => t.Items).Select(t => t.Text)];

    [Fact]
    public void CoalescesManyBatchesIntoFewFlushesPreservingFinalOrder()
    {
        var coalescer = Make(0.05);
        for (var i = 0; i < 20; i++)
        {
            coalescer.Add([Token($"t{i}")]);
        }

        scheduler.Advance(0.2);

        Assert.True(flushes.Count < 20, "batches must be merged, not delivered per message");
        Assert.Equal(Enumerable.Range(0, 20).Select(i => $"t{i}"), TokenTexts());
    }

    [Fact]
    public void MergeKeepsOnlyLatestNonFinalSnapshot()
    {
        var coalescer = Make(10);
        coalescer.Add([Token("hello wor", isFinal: false)]);
        coalescer.Add([Token("hello world", isFinal: false)]);
        coalescer.Add([Token("hello ", isFinal: true), Token("world, hi", isFinal: false)]);
        coalescer.FlushNow();

        Assert.Equal(["hello ", "world, hi"], TokenTexts());
    }

    [Fact]
    public void AllFinalMessageClearsSnapshotInMergedFlush()
    {
        var coalescer = Make(10);
        coalescer.Add([Token("provisional", isFinal: false)]);
        coalescer.Add([Token("final.", isFinal: true)]);
        coalescer.FlushNow();

        Assert.Equal(["final."], TokenTexts());
    }

    [Fact]
    public void BoundaryStaysOrderedRelativeToTokenRuns()
    {
        var coalescer = Make(10);
        coalescer.Add([Token("before")]);
        coalescer.AddBoundary(RealtimeSegmentBoundary.Endpoint);
        coalescer.Add([Token("after")]);
        coalescer.FlushNow();

        var flush = Assert.Single(flushes);
        Assert.Equal(3, flush.Count);
        Assert.Equal("before", Assert.Single(Assert.IsType<CoalescedTranscriptEvent.Tokens>(flush[0]).Items).Text);
        Assert.IsType<CoalescedTranscriptEvent.SegmentBoundary>(flush[1]);
        Assert.Equal("after", Assert.Single(Assert.IsType<CoalescedTranscriptEvent.Tokens>(flush[2]).Items).Text);
    }

    [Fact]
    public void FlushNowDeliversPendingImmediately()
    {
        var coalescer = Make(10);
        coalescer.Add([Token("tail")]);
        coalescer.FlushNow();

        Assert.Equal(["tail"], TokenTexts());
        Assert.Equal(0, scheduler.PendingCount);
    }

    [Fact]
    public void EmptyAddDoesNotScheduleFlush()
    {
        var coalescer = Make(0.02);
        coalescer.Add([]);
        scheduler.Advance(0.08);

        Assert.Empty(flushes);
        Assert.Equal(0, scheduler.PendingCount);
    }
}
