using Diduny.Win.Core.Meetings;

namespace Diduny.Win.Core.Engines.Switch;

// Port of: MeetingEngineSession (Diduny/App/MeetingEngineController.swift)
/// <summary>One live engine for one stretch of a recording. Each has its own service instance.</summary>
public interface IEngineSession
{
    /// <summary>Fed by the fan-out on the capture thread, only while this session is current.</summary>
    Action<byte[]> AudioConsumer { get; }

    /// <summary>Connects or loads; completes when the engine can take audio.</summary>
    Task StartAsync(CancellationToken cancellationToken);

    /// <summary>Finishes the tail, capped when <paramref name="cap"/> is set, then disconnects. True when the engine
    /// confirmed the end.</summary>
    Task<bool> FinishAsync(TimeSpan? cap);

    /// <summary>Disconnects at once and drops every callback.</summary>
    Task CancelAsync();
}

// Port of: MeetingEngineController (Diduny/App/MeetingEngineController.swift), the part a dictation uses: clicks, the
// connect with its budget, the cut, the tail hand-over and shutdown. The meeting parts (pair restarts, reconnect gaps,
// quota cut, markers' turn counts) come with P6.
/// <summary>
/// Runs <see cref="MeetingSwitchMachine"/> against real sessions: one per target, the fan-out, the tail hand-over.
/// One per recording. Call it on one thread with a single-threaded synchronization context (the UI thread).
/// </summary>
public sealed class EngineSwitchController
{
    public static readonly TimeSpan TailCap = TimeSpan.FromSeconds(2);

    private readonly EngineSwitchEnvironment env;
    private readonly Dictionary<ulong, IEngineSession> sessions = [];
    private readonly Dictionary<ulong, CancellationTokenSource> connects = [];

    /// <summary>Sessions in text order: the head writes, the others wait so a tail lands above the new text.</summary>
    private readonly List<ulong> textOrder = [];
    private Task? tail;
    private bool isShutDown;

    public EngineSwitchController(MeetingEngineTarget start, string afterStopEngine, EngineAudioFanOut fanOut, EngineSwitchEnvironment environment)
    {
        Machine = new MeetingSwitchMachine(start, afterStopEngine);
        FanOut = fanOut;
        env = environment;
    }

    public MeetingSwitchMachine Machine { get; }

    public EngineAudioFanOut FanOut { get; }

    public static TimeSpan ConnectBudget(MeetingEngineTarget target) =>
        TimeSpan.FromSeconds(target?.Engine == MeetingEngineIds.Whisper ? 45 : 15);

    /// <summary>True when <paramref name="id"/> is the session whose text the panel shows now.</summary>
    public bool IsTextHead(ulong id) => textOrder.Count > 0 && textOrder[0] == id;

    /// <summary>The first engine, already connecting on today's path; fed from now on.</summary>
    public void BeginInitial()
    {
        if (Machine.RunningId is not { } id)
        {
            return;
        }

        if (env.MakeSession(Machine.Running, id) is not { } session)
        {
            Send(new SwitchEvent.Dropped(id, true, FanOut.DeliveredFrames));
            return;
        }

        sessions[id] = session;
        textOrder.Add(id);
        FanOut.SetConsumer(session.AudioConsumer);
    }

    public void Click(MeetingEngineTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (isShutDown)
        {
            return;
        }

        var failure = target.IsLive ? env.Readiness(target) : null;
        Send(new SwitchEvent.Click(target, failure, CutPoint(FanOut.DeliveredFrames)));
    }

    /// <summary>Stop (<paramref name="finalize"/>) or Cancel. A switch still connecting is cancelled; the tails land,
    /// then the current engine finishes.</summary>
    public async Task<bool> ShutdownAsync(bool finalize)
    {
        if (isShutDown)
        {
            return true;
        }

        foreach (var effect in Machine.Handle(new SwitchEvent.End()))
        {
            Run(effect);
        }

        env.Changed();
        isShutDown = true;
        if (!finalize)
        {
            FanOut.SetConsumer(null);
            foreach (var cts in connects.Values)
            {
                cts.Cancel();
            }

            connects.Clear();
            var open = sessions.Values.ToList();
            sessions.Clear();
            textOrder.Clear();
            foreach (var session in open)
            {
                await session.CancelAsync();
            }

            return true;
        }

        if (tail is not null)
        {
            await tail;
        }

        var confirmed = true;
        if (Machine.RunningId is { } id && sessions.Remove(id, out var running))
        {
            confirmed = await running.FinishAsync(null);
        }

        FanOut.SetConsumer(null);
        return confirmed;
    }

    private MeetingCutPoint CutPoint(int frame) => new(frame, 0, 0);

    private void Send(SwitchEvent switchEvent)
    {
        var before = Machine.RunningId;
        foreach (var effect in Machine.Handle(switchEvent))
        {
            switch (effect)
            {
                case SwitchEffect.StopCurrent:
                    Retire(before);
                    env.DidCut(Machine.Running);
                    break;
                case SwitchEffect.CutTo:
                    Retire(before);
                    env.DidCut(Machine.Running);
                    break;
                default:
                    Run(effect);
                    break;
            }
        }

        env.Changed();
    }

    private void Run(SwitchEffect effect)
    {
        switch (effect)
        {
            case SwitchEffect.StartSession start:
                _ = StartSwitchAsync(start.Id, start.Target);
                break;
            case SwitchEffect.CancelSession cancel:
                CancelSessionObject(cancel.Id);
                break;
            default:
                break;
        }
    }

    private async Task StartSwitchAsync(ulong id, MeetingEngineTarget target)
    {
        if (env.MakeSession(target, id) is not { } session)
        {
            Send(new SwitchEvent.SessionFailed(id, EngineFailure.Other));
            return;
        }

        sessions[id] = session;
        using var cts = new CancellationTokenSource();
        connects[id] = cts;
        var connect = session.StartAsync(cts.Token);
        var budget = env.Delay(ConnectBudget(target), cts.Token);
        var first = await Task.WhenAny(connect, budget);
        connects.Remove(id);
        if (first == budget)
        {
            if (!budget.IsCanceled && Machine.PendingId == id)
            {
                CancelSessionObject(id);
                Send(new SwitchEvent.SessionFailed(id, EngineFailure.TimedOut));
            }

            return;
        }

        await cts.CancelAsync();
        if (connect.Exception is { } error)
        {
            if (Machine.PendingId == id)
            {
                CancelSessionObject(id);
                Send(new SwitchEvent.SessionFailed(id, env.FailureFrom(error.InnerException ?? error, target)));
            }

            return;
        }

        // Stale, or shut down: this session disconnects itself.
        if (connect.IsCanceled || isShutDown || Machine.PendingId != id || !sessions.TryGetValue(id, out var current) || current != session)
        {
            sessions.Remove(id);
            await session.CancelAsync();
            return;
        }

        // The cut: frame and consumer in one lock section.
        var frame = FanOut.SetConsumer(session.AudioConsumer);
        textOrder.Add(id);
        Send(new SwitchEvent.SessionReady(id, CutPoint(frame)));
    }

    private void CancelSessionObject(ulong id)
    {
        if (connects.Remove(id, out var cts))
        {
            cts.Cancel();
        }

        if (sessions.Remove(id, out var session))
        {
            _ = session.CancelAsync();
        }
    }

    /// <summary>The old engine finishes in the background, capped; new text waits until its tail is in.</summary>
    private void Retire(ulong? id)
    {
        if (!Machine.Running.IsLive)
        {
            FanOut.SetConsumer(null);
        }

        if (id is not { } retired || !sessions.TryGetValue(retired, out var session))
        {
            return;
        }

        var previous = tail;
        tail = RetireAsync(previous, retired, session);
    }

    private async Task RetireAsync(Task? previous, ulong id, IEngineSession session)
    {
        if (previous is not null)
        {
            await previous;
        }

        await session.FinishAsync(TailCap);
        sessions.Remove(id);
        textOrder.Remove(id);
        env.TailFinished(id);
        env.Changed();
    }
}

/// <summary>What <see cref="EngineSwitchController"/> needs from its owner (Swift <c>MeetingEngineController.Environment</c>).</summary>
public sealed class EngineSwitchEnvironment
{
    /// <summary>The pre-check; null when the target may connect.</summary>
    public required Func<MeetingEngineTarget, EngineFailure?> Readiness { get; init; }

    /// <summary>A new session for the target with the controller's id; null when the engine cannot run now.</summary>
    public required Func<MeetingEngineTarget, ulong, IEngineSession?> MakeSession { get; init; }

    /// <summary>A live session became current, or the recording went to after-Stop only.</summary>
    public Action<MeetingEngineTarget> DidCut { get; init; } = _ => { };

    /// <summary>The old engine's tail is in: its provisional text stays (Swift <c>closeTurn</c>).</summary>
    public Action<ulong> TailFinished { get; init; } = _ => { };

    /// <summary>Panel state changed.</summary>
    public Action Changed { get; init; } = () => { };

    /// <summary>A connect error to the failure line (Swift <c>MeetingEngineController.failure(from:target:)</c>).</summary>
    public Func<Exception, MeetingEngineTarget, EngineFailure> FailureFrom { get; init; } = DefaultFailure;

    /// <summary>The connect budget's timer. Tests inject their own.</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    public static EngineFailure DefaultFailure(Exception error, MeetingEngineTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return error switch
        {
            EngineFailureException engineFailure => engineFailure.Failure,
            _ when target.Engine == MeetingEngineIds.Whisper => EngineFailure.NoModel,
            HttpRequestException or System.Net.WebSockets.WebSocketException or System.Net.Sockets.SocketException => EngineFailure.NoInternet,
            Realtime.RealtimeTranscriptionException { Kind: Realtime.RealtimeErrorKind.UsageLimitExceeded } => EngineFailure.NoQuota,
            Realtime.RealtimeTranscriptionException { Kind: Realtime.RealtimeErrorKind.ConnectionFailed } => EngineFailure.NoInternet,
            _ => EngineFailure.Other,
        };
    }
}
