using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Realtime;

// Port of: CoalescedTranscriptEvent (Diduny/Core/Services/RealtimeTokenCoalescer.swift)
/// <summary>Ordered output of the coalescer: merged token runs and segment boundaries, in arrival order.</summary>
public abstract record CoalescedTranscriptEvent
{
    private CoalescedTranscriptEvent()
    {
    }

    public sealed record Tokens(IReadOnlyList<RealtimeToken> Items) : CoalescedTranscriptEvent;

    public sealed record SegmentBoundary(RealtimeSegmentBoundary Boundary) : CoalescedTranscriptEvent;
}

// Port of: RealtimeTokenCoalescer (Diduny/Core/Services/RealtimeTokenCoalescer.swift)
/// <summary>
/// Merges per-frame token batches into at most one flush per <c>interval</c> (100 ms: spec 01, panel updates).
/// Final tokens accumulate; non-final tokens are a full snapshot of the provisional tail, so only the latest
/// batch's snapshot survives a merge. <c>onFlush</c> runs on the scheduler's thread (the app passes a UI-thread
/// scheduler) or on the caller of <see cref="FlushNow"/>.
/// </summary>
public sealed class RealtimeTokenCoalescer
{
    public const double DefaultIntervalSeconds = 0.1;

    private readonly Lock gate = new();
    private readonly List<CoalescedTranscriptEvent> events = [];
    private readonly List<RealtimeToken> runFinals = [];
    private readonly IDelayScheduler scheduler;
    private readonly double intervalSeconds;
    private readonly Action<IReadOnlyList<CoalescedTranscriptEvent>> onFlush;
    private List<RealtimeToken> runLatestNonFinals = [];
    private bool hasOpenRun;
    private IScheduledWork? flushWork;

    public RealtimeTokenCoalescer(
        IDelayScheduler scheduler,
        Action<IReadOnlyList<CoalescedTranscriptEvent>> onFlush,
        double intervalSeconds = DefaultIntervalSeconds)
    {
        this.scheduler = scheduler;
        this.onFlush = onFlush;
        this.intervalSeconds = intervalSeconds;
    }

    /// <summary>Queues one frame's tokens; schedules a flush unless one is pending. Any thread.</summary>
    public void Add(IReadOnlyList<RealtimeToken> tokens)
    {
        if (tokens.Count == 0)
        {
            return;
        }

        lock (gate)
        {
            runFinals.AddRange(tokens.Where(t => t.IsFinal));
            // Snapshot semantics: this frame's non-finals REPLACE the previous ones (an all-final frame clears them).
            runLatestNonFinals = [.. tokens.Where(t => !t.IsFinal)];
            hasOpenRun = true;
            ScheduleFlushLocked();
        }
    }

    /// <summary>Queues a boundary in order relative to the token batches.</summary>
    public void AddBoundary(RealtimeSegmentBoundary boundary)
    {
        lock (gate)
        {
            CloseRunLocked();
            events.Add(new CoalescedTranscriptEvent.SegmentBoundary(boundary));
            ScheduleFlushLocked();
        }
    }

    /// <summary>Delivers everything queued now: at stop, so the tail is in the store before it is read.</summary>
    public void FlushNow()
    {
        lock (gate)
        {
            flushWork?.Cancel();
            flushWork = null;
        }

        DeliverPending();
    }

    private void ScheduleFlushLocked()
    {
        if (flushWork is not null)
        {
            return;
        }

        flushWork = scheduler.Schedule(intervalSeconds, DeliverPending);
    }

    private void CloseRunLocked()
    {
        if (!hasOpenRun)
        {
            return;
        }

        List<RealtimeToken> run = [.. runFinals, .. runLatestNonFinals];
        if (run.Count > 0)
        {
            events.Add(new CoalescedTranscriptEvent.Tokens(run));
        }

        runFinals.Clear();
        runLatestNonFinals = [];
        hasOpenRun = false;
    }

    private void DeliverPending()
    {
        List<CoalescedTranscriptEvent> toDeliver;
        lock (gate)
        {
            flushWork = null;
            CloseRunLocked();
            toDeliver = [.. events];
            events.Clear();
        }

        if (toDeliver.Count > 0)
        {
            onFlush(toDeliver);
        }
    }
}
