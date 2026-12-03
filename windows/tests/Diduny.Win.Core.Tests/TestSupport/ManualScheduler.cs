using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Tests.TestSupport;

// Port of: ManualScheduler (DidunyTests/Support/ShortcutTestDoubles.swift)

/// <summary>
/// Runs due work synchronously inside <see cref="Advance(double)"/>, in deadline order. Also a clock, so one
/// object can drive both the press times and the timeouts of a type. Work scheduled during an advance runs
/// in the same advance when it is due.
/// </summary>
internal sealed class ManualScheduler : IDelayScheduler, IMonotonicClock
{
    /// <summary>Sums such as 1.19 + 0.01 must reach a 1.2 s deadline.</summary>
    private const double Tolerance = 1e-9;

    private readonly List<Work> pending = [];
    private int nextOrder;

    public double Now { get; private set; }

    public int PendingCount => pending.Count(w => w.Action is not null);

    public IScheduledWork Schedule(double delaySeconds, Action work)
    {
        var item = new Work(Now + delaySeconds, nextOrder, work);
        nextOrder += 1;
        pending.Add(item);
        return item;
    }

    public void Advance(double delta) => AdvanceTo(Now + delta);

    public void AdvanceTo(double target)
    {
        while (true)
        {
            var next = pending
                .Where(w => w.Action is not null && w.Deadline <= target + Tolerance)
                .OrderBy(w => w.Deadline)
                .ThenBy(w => w.Order)
                .FirstOrDefault();
            if (next is null)
            {
                break;
            }

            Now = Math.Max(Now, next.Deadline);
            var action = next.Action;
            next.Action = null;
            action?.Invoke();
        }

        Now = Math.Max(Now, target);
        pending.RemoveAll(w => w.Action is null);
    }

    private sealed class Work(double deadline, int order, Action action) : IScheduledWork
    {
        public double Deadline { get; } = deadline;

        public int Order { get; } = order;

        public Action? Action { get; set; } = action;

        public void Cancel() => Action = null;
    }
}
