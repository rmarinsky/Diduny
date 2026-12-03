using Diduny.Win.Core.Time;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.EdgePanel;

/// <summary><see cref="IDelayScheduler"/> on a <see cref="DispatcherQueue"/>: work runs on the UI thread.</summary>
internal sealed class DispatcherDelayScheduler(DispatcherQueue queue) : IDelayScheduler
{
    public IScheduledWork Schedule(double delaySeconds, Action work)
    {
        var timer = queue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(Math.Max(0, delaySeconds));
        timer.IsRepeating = false;
        var item = new Work(timer);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!item.Cancelled)
            {
                work();
            }
        };
        timer.Start();
        return item;
    }

    private sealed class Work(DispatcherQueueTimer timer) : IScheduledWork
    {
        public bool Cancelled { get; private set; }

        public void Cancel()
        {
            Cancelled = true;
            timer.Stop();
        }
    }
}
