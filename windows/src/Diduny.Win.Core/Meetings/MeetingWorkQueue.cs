using System.Threading.Channels;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Meetings;

/// <summary>
/// The single-threaded queue of the mixer and the file writer (the Mac <c>mixerQueue</c> and <c>fileWriteQueue</c>,
/// spec 03 section 3.1). Capture threads only enqueue; files are never written on a capture thread.
/// </summary>
public interface IMeetingWorkQueue
{
    void Enqueue(Action work);

    /// <summary>Waits until the work enqueued so far has run. False when <paramref name="timeout"/> passed first.</summary>
    bool Drain(TimeSpan timeout);
}

/// <summary>Production queue: one long-running consumer. Work that throws is logged; the queue goes on.</summary>
public sealed class SerialMeetingWorkQueue : IMeetingWorkQueue, IDisposable
{
    private readonly Channel<Action> channel = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task consumer;

    public SerialMeetingWorkQueue()
    {
        consumer = Task.Factory.StartNew(ConsumeAsync, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
    }

    public void Enqueue(Action work) => channel.Writer.TryWrite(work);

    public bool Drain(TimeSpan timeout)
    {
        using var done = new ManualResetEventSlim();
        if (!channel.Writer.TryWrite(done.Set))
        {
            return true;
        }

        return done.Wait(timeout);
    }

    public void Dispose()
    {
        channel.Writer.TryComplete();
        consumer.Wait(TimeSpan.FromSeconds(2));
    }

    private async Task ConsumeAsync()
    {
        await foreach (var work in channel.Reader.ReadAllAsync())
        {
            try
            {
                work();
            }
            catch (Exception ex)
            {
                Log.Audio.Error($"Meeting queue work failed: {Log.Error(ex)}");
            }
        }
    }
}
