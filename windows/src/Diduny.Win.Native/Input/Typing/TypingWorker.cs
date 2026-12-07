using System.Collections.Concurrent;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Time;
using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Native.Input.Typing;

/// <summary>What the worker asks the system about the window a key went to (production:
/// <see cref="WindowsTypingContext"/>; tests: a fake).</summary>
public interface ITypingContextProbe
{
    /// <summary>Process id, image file name (lowercase, null when unknown) and whether it runs above Diduny's integrity
    /// level. Cached by the implementation.</summary>
    (uint ProcessId, string? ImageName, bool Elevated) Describe(nint window);

    /// <summary>The layout is an IME, or the window's IME is open (spec 13 section 6.8).</summary>
    bool ImeActive(nint layout, nint window);
}

// Spec 13 section 2.1: the typing worker plays the Mac main actor. The ported controller has no locks because only this
// thread touches it.
/// <summary>
/// One dedicated MTA thread with a <see cref="SynchronizationContext"/>: it drains <see cref="TypingInputRing"/>, makes
/// the key text (<see cref="KeyText"/>), checks the window in front (built-in app rule, elevation, IME) and calls the
/// <see cref="ITypingInputSink"/>. It is also the controller's <see cref="IClock"/>: its timers run here.
/// </summary>
public sealed class TypingWorker : IClock, IDisposable
{
    private const double LatencyLogInterval = 600;

    private readonly TypingKeySource source;
    private readonly ITypingContextProbe probe;
    private readonly KeyText keyText;
    private readonly HookLatencyHistogram? latency;
    private readonly AutoResetEvent wake = new(false);
    private readonly ConcurrentQueue<Action> posted = new();
    private readonly List<Timer> timers = [];
    private readonly Thread thread;
    private readonly ManualResetEventSlim started = new();
    private volatile bool stopping;
    private ITypingInputSink? sink;

    private nint lastWindow;
    private bool windowKnown;
    private (uint ProcessId, string? ImageName, WindowsAppRule Rule) context;
    private bool idleNotified;
    private long lastDropped;
    private long lastLoggedTotal;
    private double nextLatencyLog;

    public TypingWorker(TypingKeySource source, ITypingContextProbe probe, KeyText keyText, HookLatencyHistogram? latency = null)
    {
        this.source = source;
        this.probe = probe;
        this.keyText = keyText;
        this.latency = latency;
        thread = new Thread(Run) { IsBackground = true, Name = "Diduny typing worker" };
        thread.SetApartmentState(ApartmentState.MTA);
    }

    public double Now => SystemClock.Instance.Now;

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

    public bool IsOnWorker => Environment.CurrentManagedThreadId == thread.ManagedThreadId;

    /// <summary>The built-in rule of the window the last key went to (P8 integration: the Mistyping page's elevated
    /// line). Read on the worker only.</summary>
    public WindowsAppRule CurrentRule => context.Rule;

    /// <summary>Starts the thread and the source. <paramref name="sink"/> is called on the worker only.</summary>
    public void Start(ITypingInputSink inputSink)
    {
        sink = inputSink;
        source.Wake = wake;
        thread.Start();
        started.Wait();
        source.Enabled = true;
        Log.Input.Info($"typing worker started");
    }

    /// <summary>Runs <paramref name="action"/> on the worker.</summary>
    public void Post(Action action)
    {
        posted.Enqueue(action);
        wake.Set();
    }

    /// <summary>Runs <paramref name="action"/> on the worker and waits for it (not from the worker itself).</summary>
    public void Send(Action action)
    {
        if (IsOnWorker)
        {
            action();
            return;
        }

        using var done = new ManualResetEventSlim();
        Exception? failure = null;
        Post(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                done.Set();
            }
        });
        done.Wait();
        if (failure is not null)
        {
            throw new InvalidOperationException("typing worker work failed", failure);
        }
    }

    public IScheduledWork Schedule(double delaySeconds, Action work)
    {
        var timer = new Timer(Now + delaySeconds, work);
        if (IsOnWorker)
        {
            timers.Add(timer);
        }
        else
        {
            Post(() => timers.Add(timer));
        }

        return timer;
    }

    private void Run()
    {
        SynchronizationContext.SetSynchronizationContext(new WorkerContext(this));
        nextLatencyLog = Now + LatencyLogInterval;
        started.Set();
        while (!stopping)
        {
            wake.WaitOne(NextTimeoutMilliseconds());
            if (stopping)
            {
                break;
            }

            Drain();
            while (posted.TryDequeue(out var action))
            {
                Guard(action);
            }

            RunDueTimers();
            LogLatency();
        }
    }

    private void Drain()
    {
        if (sink is not { } s)
        {
            return;
        }

        var dropped = source.Dropped;
        if (dropped != lastDropped)
        {
            Log.Input.Warning($"typing ring dropped count={dropped - lastDropped}");
            lastDropped = dropped;
            keyText.Reset();
            Guard(() => s.OnContextChanged(TypingContextChange.Overflow));
        }

        while (source.Ring.TryRead(out var e))
        {
            switch (e.Kind)
            {
                case TypingInputKind.MouseDown:
                    keyText.Reset();
                    Guard(() => s.OnMouseDown(e.X, e.Y));
                    break;
                case TypingInputKind.ProposalKey:
                    Guard(() => s.OnProposalKey((TypingProposalKey)e.VirtualKey));
                    break;
                default:
                    KeyDown(s, e);
                    if (TypingKeySource.IsBoundary(e.ScanCode) && source.IsHolding)
                    {
                        // The hook held the keys after this boundary (TypingKeySource.HoldAfterBoundary); the
                        // controller has judged the word (and written, switched and released, if it fixed it).
                        source.ReleaseHeldKeys();
                    }
                    break;
            }
        }
    }

    private void KeyDown(ITypingInputSink s, in TypingKeyEvent e)
    {
        if (!windowKnown || e.Window != lastWindow)
        {
            var changed = windowKnown;
            windowKnown = true;
            lastWindow = e.Window;
            idleNotified = false;
            var (pid, image, elevated) = probe.Describe(e.Window);
            context = (pid, image, WindowsAppPolicy.For(image, elevated, pid == (uint)Environment.ProcessId));
            keyText.Reset();
            if (changed)
            {
                Guard(() => s.OnContextChanged(TypingContextChange.ForegroundChanged));
            }
        }

        if (context.Rule.Policy == WindowsBuiltInPolicy.Disabled || probe.ImeActive(e.Layout, e.Window))
        {
            if (!idleNotified)
            {
                idleNotified = true;
                Log.Input.Info($"typing idle for window reason={Log.Public(context.Rule.Policy == WindowsBuiltInPolicy.Disabled ? context.Rule.Reason.ToString() : "ime")}");
                keyText.Reset();
                Guard(() => s.OnContextChanged(TypingContextChange.Idle));
            }

            return;
        }

        idleNotified = false;
        var (text, role) = keyText.Translate(e);
        var key = new TypedKey(
            e.ScanCode, e.VirtualKey, e.Modifiers, text, role, e.Time, KeyboardLayouts.Id(e.Layout), e.Window,
            context.ProcessId, context.ImageName, context.Rule);
        Guard(() => s.OnKeyDown(key));
    }

    private void LogLatency()
    {
        if (latency is null || Now < nextLatencyLog)
        {
            return;
        }

        nextLatencyLog = Now + LatencyLogInterval;
        var snapshot = latency.Snapshot();
        if (snapshot.Total != lastLoggedTotal)
        {
            lastLoggedTotal = snapshot.Total;
            Log.Input.Info($"hook_ms {Log.Public(snapshot.Describe())}");
        }
    }

    private int NextTimeoutMilliseconds()
    {
        var timeout = latency is null ? 1000.0 : Math.Max(0, (nextLatencyLog - Now) * 1000);
        foreach (var t in timers)
        {
            timeout = Math.Min(timeout, Math.Max(0, (t.Deadline - Now) * 1000));
        }

        return (int)Math.Ceiling(Math.Min(timeout, 1000));
    }

    private void RunDueTimers()
    {
        var now = Now;
        for (var i = 0; i < timers.Count;)
        {
            var t = timers[i];
            if (t.Cancelled)
            {
                timers.RemoveAt(i);
                continue;
            }

            if (t.Deadline <= now)
            {
                timers.RemoveAt(i);
                Guard(t.Work);
                continue;
            }

            i++;
        }
    }

    private static void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            // Never let a controller bug stop the worker. The exception type and code only.
            Log.Input.Error($"typing worker work failed {Log.Error(ex)}");
        }
    }

    public void Dispose()
    {
        source.Enabled = false;
        source.ReleaseHeldKeys();
        if (thread.IsAlive)
        {
            stopping = true;
            wake.Set();
            thread.Join(TimeSpan.FromSeconds(2));
        }

        source.Wake = null;
        started.Dispose();
        wake.Dispose();
    }

    private sealed class Timer(double deadline, Action work) : IScheduledWork
    {
        public double Deadline { get; } = deadline;

        public Action Work { get; } = work;

        public bool Cancelled { get; private set; }

        public void Cancel() => Cancelled = true;
    }

    /// <summary>Continuations of <c>await</c> on the worker come back to the worker.</summary>
    private sealed class WorkerContext(TypingWorker worker) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => worker.Post(() => d(state));

        public override void Send(SendOrPostCallback d, object? state) => worker.Send(() => d(state));

        public override SynchronizationContext CreateCopy() => this;
    }
}
