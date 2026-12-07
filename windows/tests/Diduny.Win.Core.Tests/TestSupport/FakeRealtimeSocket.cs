using System.Net.WebSockets;
using System.Threading.Channels;
using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Tests.TestSupport;

/// <summary>A scripted socket: the test pushes server frames and reads the frames the client sent.</summary>
internal sealed class FakeRealtimeSocket : IRealtimeSocket
{
    private readonly Lock gate = new();
    private readonly Channel<Func<RealtimeSocketFrame>> incoming = Channel.CreateUnbounded<Func<RealtimeSocketFrame>>();
    private readonly List<RealtimeSocketFrame> sent = [];
    private readonly TaskCompletionSource upgradeGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int receiveCalls;

    /// <param name="refuseWith">An HTTP status that refuses the upgrade.</param>
    /// <param name="holdUpgrade">The upgrade waits for <see cref="ReleaseUpgrade"/>.</param>
    public FakeRealtimeSocket(int? refuseWith = null, bool holdUpgrade = false)
    {
        RefuseWith = refuseWith;
        if (!holdUpgrade)
        {
            upgradeGate.SetResult();
        }
    }

    public int? RefuseWith { get; }

    public Uri? Uri { get; private set; }

    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; private set; } = [];

    public bool UpgradeStarted { get; private set; }

    public int? ClosedWith { get; private set; }

    public bool Disposed { get; private set; }

    public IReadOnlyList<RealtimeSocketFrame> Sent
    {
        get
        {
            lock (gate)
            {
                return [.. sent];
            }
        }
    }

    public int ReceiveCalls
    {
        get
        {
            lock (gate)
            {
                return receiveCalls;
            }
        }
    }

    public string? Header(string name) => Headers.FirstOrDefault(h => h.Key == name).Value;

    public void ReleaseUpgrade() => upgradeGate.TrySetResult();

    public void PushText(string text) => incoming.Writer.TryWrite(() => RealtimeSocketFrame.OfText(text));

    public void PushClose(int code) => incoming.Writer.TryWrite(() => RealtimeSocketFrame.OfClose(code));

    /// <summary>The connection drops without a close frame.</summary>
    public void PushDrop() => incoming.Writer.TryWrite(() => throw new WebSocketException("dropped"));

    /// <summary>Pushes a frame and waits until the client asked for the next one, so the frame is handled.</summary>
    public async Task PushTextAndWait(string text)
    {
        var before = ReceiveCalls;
        PushText(text);
        await Wait.Until(() => ReceiveCalls > before);
    }

    public async Task ConnectAsync(Uri uri, IReadOnlyList<KeyValuePair<string, string>> headers, CancellationToken cancellationToken)
    {
        Uri = uri;
        Headers = headers;
        UpgradeStarted = true;
        await upgradeGate.Task.WaitAsync(cancellationToken);
        if (RefuseWith is { } status)
        {
            throw new RealtimeUpgradeRefusedException(status);
        }
    }

    public Task SendTextAsync(string text, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            sent.Add(RealtimeSocketFrame.OfText(text));
        }

        return Task.CompletedTask;
    }

    public Task SendBinaryAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            sent.Add(RealtimeSocketFrame.OfBinary(data.ToArray()));
        }

        return Task.CompletedTask;
    }

    public async Task<RealtimeSocketFrame> ReceiveAsync(CancellationToken cancellationToken)
    {
        lock (gate)
        {
            receiveCalls += 1;
        }

        var next = await incoming.Reader.ReadAsync(cancellationToken);
        return next();
    }

    public Task CloseAsync(int closeCode, CancellationToken cancellationToken)
    {
        ClosedWith = closeCode;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

/// <summary>Hands out scripted sockets in order; extra connects get a socket that refuses with 503.</summary>
internal sealed class FakeSocketFactory(params FakeRealtimeSocket[] sockets)
{
    private readonly Queue<FakeRealtimeSocket> queue = new(sockets);
    private readonly List<FakeRealtimeSocket> created = [];

    public IReadOnlyList<FakeRealtimeSocket> Created
    {
        get
        {
            lock (created)
            {
                return [.. created];
            }
        }
    }

    public void Enqueue(FakeRealtimeSocket socket)
    {
        lock (created)
        {
            queue.Enqueue(socket);
        }
    }

    public IRealtimeSocket Create()
    {
        lock (created)
        {
            var socket = queue.Count > 0 ? queue.Dequeue() : new FakeRealtimeSocket(refuseWith: 503);
            created.Add(socket);
            return socket;
        }
    }
}

/// <summary>Delays the test completes by hand. Each delay is recorded; <see cref="AutoComplete"/> ones finish at once.</summary>
internal sealed class TestDelays
{
    private readonly Lock gate = new();
    private readonly List<(TimeSpan Duration, TaskCompletionSource Done)> pending = [];
    private readonly List<TimeSpan> requested = [];

    public Func<TimeSpan, bool> AutoComplete { get; set; } = _ => false;

    public IReadOnlyList<TimeSpan> Requested
    {
        get
        {
            lock (gate)
            {
                return [.. requested];
            }
        }
    }

    public Task Delay(TimeSpan duration, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            requested.Add(duration);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (AutoComplete(duration))
        {
            return Task.CompletedTask;
        }

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cancellationToken.Register(() => done.TrySetCanceled(cancellationToken));
        lock (gate)
        {
            pending.Add((duration, done));
        }

        return done.Task;
    }

    public bool HasPending(TimeSpan duration)
    {
        lock (gate)
        {
            return pending.Any(p => p.Duration == duration && !p.Done.Task.IsCompleted);
        }
    }

    /// <summary>Waits for a pending delay of <paramref name="duration"/> and completes it.</summary>
    public async Task Fire(TimeSpan duration)
    {
        await Wait.Until(() => HasPending(duration));
        lock (gate)
        {
            pending.First(p => p.Duration == duration && !p.Done.Task.IsCompleted).Done.TrySetResult();
        }
    }
}

internal static class Wait
{
    public static async Task Until(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException("Condition not met in time");
            }

            await Task.Delay(5);
        }
    }
}
