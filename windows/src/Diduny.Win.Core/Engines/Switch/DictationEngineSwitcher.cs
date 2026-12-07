using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Engines.Switch;

/// <summary>What <see cref="DictationEngineSwitcher"/> needs (Swift <c>DictationEngineSwitcher.Environment</c>).</summary>
public sealed class DictationSwitchEnvironment
{
    public required Func<MeetingEngineTarget, EngineFailure?> Readiness { get; init; }

    /// <summary>A new live session and the sink its text also feeds; null when the engine cannot run now. The id lets
    /// the session ask <see cref="DictationEngineSwitcher.IsTextHead"/> before it shows text.</summary>
    public required Func<MeetingEngineTarget, ulong, (IEngineSession Session, DictationSpanSink Sink)?> MakeSession { get; init; }

    /// <summary>The old engine's tail is in: its provisional text stays (Swift <c>closeTurn</c>).</summary>
    public Action CloseTurn { get; init; } = () => { };

    public Action<MeetingEngineTarget> DidCut { get; init; } = _ => { };

    public Action Changed { get; init; } = () => { };

    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    public Func<Exception, MeetingEngineTarget, EngineFailure> FailureFrom { get; init; } = EngineSwitchEnvironment.DefaultFailure;
}

// Port of: DictationEngineSwitcher (Diduny/App/DictationEngineSwitcher.swift)
/// <summary>
/// Engine switching during a dictation or a voice translation, on ADR-0013's pieces: <see cref="EngineSwitchController"/>
/// runs <see cref="MeetingSwitchMachine"/> against the sessions, <see cref="EngineAudioFanOut"/> gives each buffer to one
/// engine, and a stale connect cancels itself. The session the recording started with stays on today's path; it becomes
/// the controller's first session only at the first pick, so a recording without a pick runs exactly as before.
/// </summary>
public sealed class DictationEngineSwitcher
{
    private readonly DictationSwitchEnvironment env;
    private readonly Func<Task<RealtimeSessionStopResult>> startStop;
    private readonly Func<Task> startCancel;
    private readonly Dictionary<int, DictationSpanSink> sinks = [];
    private readonly Dictionary<ulong, DictationSpanSink> sinksBySession = [];
    private Action<byte[]>? startConsumer;
    private Task<RealtimeSessionStopResult>? startStopTask;

    /// <param name="startStop">Today's stop of the start session (finalize).</param>
    /// <param name="startCancel">Today's cancel of the start session.</param>
    public DictationEngineSwitcher(MeetingEngineTarget start, Func<Task<RealtimeSessionStopResult>> startStop, Func<Task> startCancel, DictationSwitchEnvironment environment)
    {
        Start = start;
        this.startStop = startStop;
        this.startCancel = startCancel;
        env = environment;
    }

    public MeetingEngineTarget Start { get; }

    public EngineAudioFanOut FanOut { get; } = new();

    public EngineSwitchController? Controller { get; private set; }

    public int CapturedFrames => FanOut.DeliveredFrames;

    public bool DidSwitch => (Controller?.Machine.History.Count ?? 1) > 1;

    public IReadOnlyList<MeetingEngineSpan> History => Controller?.Machine.History ?? [new MeetingEngineSpan(Start, 0)];

    /// <summary>What the panel names now.</summary>
    public MeetingEngineTarget Selected => Controller?.Machine.Selected ?? Start;

    /// <summary>The engine that receives audio now.</summary>
    public MeetingEngineTarget Running => Controller?.Machine.Running ?? Start;

    /// <summary>A switch connects now; null otherwise.</summary>
    public MeetingEngineTarget? Connecting => Controller?.Machine.PendingTarget;

    public EngineFailure? Failure => Controller?.Machine.Failure;

    /// <summary>Every engine this recording ran on, after its cuts.</summary>
    public IReadOnlyList<string> Engines => [.. History.Select(span => span.Target.Engine)];

    /// <summary>True once a pick made the controller; Stop and Cancel then go through <see cref="ShutdownAsync"/>.</summary>
    public bool IsActive => Controller is not null;

    /// <summary>The live text of each live span after the first, after <see cref="ShutdownAsync"/>.</summary>
    public IReadOnlyDictionary<int, SpanText> LaterSpanTexts => sinks.ToDictionary(pair => pair.Key, pair => pair.Value.SpanText);

    /// <summary>Install before the recorder starts. Counts captured frames, then hands the buffer to whichever engine is
    /// current; <paramref name="startConsumer"/> is today's callback.</summary>
    public Action<byte[]> AudioCallback(Action<byte[]>? startConsumer)
    {
        this.startConsumer = startConsumer;
        FanOut.SetConsumer(startConsumer);
        return FanOut.Deliver;
    }

    /// <summary>True when the session <paramref name="id"/> may write the panel text now (the old tail is in).</summary>
    public bool IsTextHead(ulong id) => Controller?.IsTextHead(id) ?? false;

    public void Click(MeetingEngineTarget target)
    {
        if (Controller is null)
        {
            if (target == Start)
            {
                return;
            }

            MakeController();
        }

        Controller!.Click(target);
    }

    /// <summary>Stop (<paramref name="finalize"/>) or Cancel. A switch still connecting is cancelled; the current engine finishes.</summary>
    public async Task ShutdownAsync(bool finalize)
    {
        if (Controller is { } controller)
        {
            await controller.ShutdownAsync(finalize);
        }
    }

    /// <summary>Today's stop result of the start session, once a pick ran it; null when it never had one.</summary>
    public async Task<RealtimeSessionStopResult?> StartResultAsync() =>
        startStopTask is null ? null : await startStopTask;

    private void MakeController()
    {
        var initialMade = !Start.IsLive;
        Controller = new EngineSwitchController(Start, Start.Engine, FanOut, new EngineSwitchEnvironment
        {
            Readiness = env.Readiness,
            MakeSession = (target, id) =>
            {
                if (!initialMade)
                {
                    initialMade = true;
                    return new StartAdapter(this, startConsumer ?? (_ => { }));
                }

                if (env.MakeSession(target, id) is not { } made)
                {
                    return null;
                }

                sinksBySession[id] = made.Sink;
                return made.Session;
            },
            DidCut = target =>
            {
                if (Controller is { } controller && target.IsLive && controller.Machine.RunningId is { } id
                    && sinksBySession.TryGetValue(id, out var sink))
                {
                    sinks[controller.Machine.History.Count - 1] = sink;
                }

                env.DidCut(target);
            },
            TailFinished = _ => env.CloseTurn(),
            Changed = env.Changed,
            Delay = env.Delay,
            FailureFrom = env.FailureFrom,
        });
        Controller.BeginInitial();
    }

    /// <summary>The start session's tail: today's stop, capped for the cut; Stop waits for all of it.</summary>
    private async Task FinishStartAsync(TimeSpan? cap)
    {
        startStopTask ??= startStop();
        if (cap is { } limit)
        {
            await Task.WhenAny(startStopTask, env.Delay(limit, CancellationToken.None));
        }
        else
        {
            await startStopTask;
        }
    }

    private Task CancelStartAsync() => startStopTask is null ? startCancel() : Task.CompletedTask;

    /// <summary>The session the recording started with, as the controller's first session.</summary>
    private sealed class StartAdapter(DictationEngineSwitcher owner, Action<byte[]> consumer) : IEngineSession
    {
        public Action<byte[]> AudioConsumer { get; } = consumer;

        // Already connecting or connected on today's path.
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<bool> FinishAsync(TimeSpan? cap)
        {
            await owner.FinishStartAsync(cap);
            return true;
        }

        public Task CancelAsync() => owner.CancelStartAsync();
    }
}
