using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.ElevenLabs;
using Diduny.Win.Core.Engines.Switch;
using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Meetings.Engine;

// Port of: MeetingSessionCallbacks (Diduny/App/MeetingEngineController.swift)
/// <summary>What a session reports. Sessions call these on any thread; the controller posts them to its own thread
/// and drops anything from a session that is no longer current (C5).</summary>
public sealed class MeetingSessionCallbacks(
    Action<IReadOnlyList<CoalescedTranscriptEvent>> tokens,
    Action<RealtimeConnectionStatus> status,
    Action<Exception> error)
{
    public Action<IReadOnlyList<CoalescedTranscriptEvent>> Tokens { get; } = tokens;

    public Action<RealtimeConnectionStatus> Status { get; } = status;

    public Action<Exception> Error { get; } = error;
}

/// <summary>What <see cref="MeetingEngineController"/> needs from its owner (Swift <c>MeetingEngineController.Environment</c>).</summary>
public sealed class MeetingEngineEnvironment
{
    /// <summary>The cut frame, read inside the fan-out's lock; null reads the fan-out's own count.</summary>
    public Func<int>? ReadFrame { get; init; }

    public Func<double> Elapsed { get; init; } = () => 0;

    public Func<int> Turns { get; init; } = () => 0;

    public Func<string> FinalText { get; init; } = () => string.Empty;

    /// <summary>The pre-check; null when the target may connect.</summary>
    public required Func<MeetingEngineTarget, EngineFailure?> Readiness { get; init; }

    /// <summary>A new session for the target; null when the engine cannot run now.</summary>
    public required Func<MeetingEngineTarget, MeetingSessionCallbacks, IEngineSession?> MakeSession { get; init; }

    public Action<IReadOnlyList<CoalescedTranscriptEvent>> ApplyTokens { get; init; } = _ => { };

    public Action<RealtimeConnectionStatus> ApplyStatus { get; init; } = _ => { };

    public Action<Exception> ApplyError { get; init; } = _ => { };

    /// <summary>The old engine's tail is in; closes its provisional text and turn.</summary>
    public Action CloseTurn { get; init; } = () => { };

    /// <summary>A live session became current, or the meeting went to Record only.</summary>
    public Action<MeetingEngineTarget> DidCut { get; init; } = _ => { };

    /// <summary>A new pair is now live (Translate meeting's Between).</summary>
    public Action<TranslationLanguagePair> CommitPair { get; init; } = _ => { };

    /// <summary>A meeting's Translate field changed at a cut; null is Off.</summary>
    public Action<TranslationLanguagePair?> CommitTranslation { get; init; } = _ => { };

    /// <summary>Panel state changed.</summary>
    public Action<MeetingSwitchMachine> DidChange { get; init; } = _ => { };

    /// <summary>Posts a session callback to the controller's thread. Default: inline.</summary>
    public Action<Action> Post { get; init; } = action => action();

    /// <summary>The connect budget's and the tail cap's timer. Tests inject their own.</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;
}

// Port of: MeetingEngineController (Diduny/App/MeetingEngineController.swift)
/// <summary>
/// Runs <see cref="MeetingSwitchMachine"/> against real sessions: one per target, the fan-out, the tail hand-over.
/// One per recording. Call it on one thread with a single-threaded synchronization context (the UI thread). Everything
/// it does not own (capture, the file) a switch never touches.
/// </summary>
public sealed class MeetingEngineController
{
    public static readonly TimeSpan TailCap = TimeSpan.FromSeconds(2);

    private readonly MeetingEngineEnvironment env;
    private readonly Dictionary<ulong, IEngineSession> sessions = [];
    private readonly Dictionary<ulong, CancellationTokenSource> connects = [];

    /// <summary>Sessions in text order: the head writes, the others wait so a tail lands above the marker.</summary>
    private readonly List<ulong> textOrder = [];
    private readonly Dictionary<ulong, List<IReadOnlyList<CoalescedTranscriptEvent>>> heldEvents = [];
    private readonly Dictionary<ulong, int> spanOfSession = [];
    private readonly Dictionary<int, string> liveTexts = [];
    private Task? tail;
    private int snapshotLength;

    /// <summary>Frame where the running Diduny session started reconnecting; null while connected.</summary>
    private int? reconnectingSince;
    private bool lastFinishConfirmed = true;
    private bool isShutDown;

    /// <summary>A meeting's Translate pick waiting for its cut; set with <see cref="hasPendingTranslation"/>.</summary>
    private TranslationLanguagePair? pendingTranslation;
    private bool hasPendingTranslation;

    public MeetingEngineController(MeetingEngineTarget start, string afterStopEngine, MeetingEngineEnvironment environment, MeetingAudioFanOut? fanOut = null)
    {
        Machine = new MeetingSwitchMachine(start, afterStopEngine);
        FanOut = fanOut ?? new MeetingAudioFanOut();
        env = environment;
    }

    public MeetingSwitchMachine Machine { get; }

    public MeetingAudioFanOut FanOut { get; }

    /// <summary>Live text per span, snapshotted when its session has finished (D4).</summary>
    public IReadOnlyDictionary<int, string> LiveTexts => liveTexts;

    /// <summary>The pair a restarting session connects with; read by the session factory.</summary>
    public TranslationLanguagePair? PendingPair { get; private set; }

    /// <summary>What the current Diduny Cloud session of a meeting translates; a cut to any other target clears it.</summary>
    public TranslationLanguagePair? LiveTranslation { get; private set; }

    /// <summary>What a session about to connect translates: the pending pick, else the current one.</summary>
    public TranslationLanguagePair? SessionTranslation => hasPendingTranslation ? pendingTranslation : LiveTranslation;

    public static TimeSpan ConnectBudget(MeetingEngineTarget target) =>
        TimeSpan.FromSeconds(target?.Engine == MeetingEngineIds.Whisper ? 45 : 15);

    /// <summary>The first engine: fed from now on and connecting in the background, because a recording never waits for
    /// the network (the service buffers until its socket is up). The task completes when the connect has finished.</summary>
    public Task BeginInitial()
    {
        if (Machine.RunningId is not { } id)
        {
            return Task.CompletedTask;
        }

        if (env.MakeSession(Machine.Running, Callbacks(id)) is not { } session)
        {
            MarkFailedRunning(id);
            return Task.CompletedTask;
        }

        sessions[id] = session;
        spanOfSession[id] = 0;
        textOrder.Clear();
        textOrder.Add(id);
        FanOut.SetConsumer(session.AudioConsumer);
        var cts = new CancellationTokenSource();
        connects[id] = cts;
        return InitialConnectAsync(id, session, cts);
    }

    // MARK: - Input

    public void Click(MeetingEngineTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (isShutDown)
        {
            return;
        }

        if (!target.IsLive)
        {
            SettleReconnect();
        }

        PendingPair = null;
        ClearPendingTranslation();
        var failure = target.IsLive ? env.Readiness(target) : null;
        Send(new SwitchEvent.Click(target, failure, CutPoint()));
    }

    /// <summary>Translate meeting's Between. The pair counts only from the cut; a failure or a newer click drops it.</summary>
    public void RestartLive(TranslationLanguagePair pair)
    {
        ArgumentNullException.ThrowIfNull(pair);
        if (isShutDown || !Machine.Running.IsLive || Machine.IsConnecting)
        {
            return;
        }

        PendingPair = pair;
        Send(new SwitchEvent.RestartLive(pair.ShortLabel, env.Readiness(Machine.Running)));
    }

    /// <summary>A meeting's Translate field: the same restart, counted only from the cut. <paramref name="label"/> is the
    /// localized marker text ("translating EN ↔ UK" or "transcribing").</summary>
    public void RestartLive(TranslationLanguagePair? translation, string label)
    {
        if (isShutDown || !Machine.Running.IsLive || Machine.IsConnecting)
        {
            return;
        }

        pendingTranslation = translation;
        hasPendingTranslation = true;
        Send(new SwitchEvent.RestartLive(label, env.Readiness(Machine.Running)));
    }

    /// <summary><c>usageLimitExceeded</c> on connect or reconnect (D2 trigger 1).</summary>
    public void QuotaExhausted()
    {
        if (isShutDown)
        {
            return;
        }

        SettleReconnect();
        Send(new SwitchEvent.QuotaExhausted(CutPoint()));
    }

    /// <summary>Stop (<paramref name="finalize"/>): cancels a pending switch, lets the tails land, then finishes the
    /// current engine. Cancel, sleep, capture error: no tail, nothing may write status or text from here on.</summary>
    public async Task<bool> ShutdownAsync(bool finalize)
    {
        if (isShutDown)
        {
            return lastFinishConfirmed;
        }

        SettleReconnect();
        foreach (var effect in Machine.Handle(new SwitchEvent.End()))
        {
            Run(effect);
        }

        env.DidChange(Machine);
        if (!finalize)
        {
            await CancelEverythingAsync();
            return true;
        }

        isShutDown = true;
        if (tail is not null)
        {
            await tail;
        }

        tail = null;
        var confirmed = true;
        if (Machine.RunningId is { } id && sessions.TryGetValue(id, out var session))
        {
            confirmed = await session.FinishAsync(null);
            if (connects.Remove(id, out var cts))
            {
                cts.Cancel();
            }

            sessions.Remove(id);
            Snapshot(id);
        }

        FanOut.SetConsumer(null);
        lastFinishConfirmed = confirmed;
        return confirmed;
    }

    private async Task CancelEverythingAsync()
    {
        isShutDown = true;
        FanOut.SetConsumer(null);
        foreach (var cts in connects.Values)
        {
            cts.Cancel();
        }

        connects.Clear();
        tail = null;
        var open = sessions.Values.ToList();
        sessions.Clear();
        textOrder.Clear();
        heldEvents.Clear();
        foreach (var session in open)
        {
            await session.CancelAsync();
        }
    }

    // MARK: - Machine

    private MeetingCutPoint CutPoint() => new(env.ReadFrame?.Invoke() ?? FanOut.DeliveredFrames, env.Elapsed(), env.Turns());

    private void Send(SwitchEvent switchEvent)
    {
        var before = Machine.RunningId;
        foreach (var effect in Machine.Handle(switchEvent))
        {
            switch (effect)
            {
                case SwitchEffect.StopCurrent:
                    Retire(before);
                    env.ApplyStatus(RealtimeConnectionStatus.Disconnected);
                    env.DidCut(Machine.Running);
                    CommitTranslation();
                    break;
                case SwitchEffect.CutTo:
                    Retire(before);
                    if (PendingPair is { } pair)
                    {
                        env.CommitPair(pair);
                    }

                    env.ApplyStatus(RealtimeConnectionStatus.Connected);
                    env.DidCut(Machine.Running);
                    CommitTranslation();
                    break;
                default:
                    Run(effect);
                    break;
            }
        }

        if (!Machine.IsConnecting)
        {
            PendingPair = null;
            ClearPendingTranslation();
        }

        env.DidChange(Machine);
    }

    private void ClearPendingTranslation()
    {
        pendingTranslation = null;
        hasPendingTranslation = false;
    }

    /// <summary>At a cut: the pending pick, or what the running session still translates (only Diduny Cloud does).</summary>
    private void CommitTranslation()
    {
        var translation = hasPendingTranslation ? pendingTranslation
            : Machine.Running == MeetingEngineTarget.Live(MeetingEngineIds.DidunyCloud) ? LiveTranslation : null;
        if (translation == LiveTranslation)
        {
            return;
        }

        LiveTranslation = translation;
        env.CommitTranslation(translation);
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
                // CutTo and StopCurrent are handled in Send, which knows the old session.
                break;
        }
    }

    private async Task StartSwitchAsync(ulong id, MeetingEngineTarget target)
    {
        if (env.MakeSession(target, Callbacks(id)) is not { } session)
        {
            Send(new SwitchEvent.SessionFailed(id, EngineFailure.Other));
            return;
        }

        sessions[id] = session;
        var cts = new CancellationTokenSource();
        connects[id] = cts;
        var connect = StartSessionAsync(session, cts.Token);
        var budget = env.Delay(ConnectBudget(target), cts.Token);
        var first = await Task.WhenAny(connect, budget);
        if (first == budget)
        {
            if (!budget.IsCanceled && Machine.PendingId == id)
            {
                CancelSessionObject(id);
                Send(new SwitchEvent.SessionFailed(id, EngineFailure.TimedOut));
            }

            // Cancelled or timed out: a connect that still returns closes what it opened.
            if (await connect is null)
            {
                await session.CancelAsync();
            }

            return;
        }

        if (connects.TryGetValue(id, out var current) && current == cts)
        {
            connects.Remove(id);
        }

        cts.Cancel();
        if (await connect is { } error)
        {
            if (Machine.PendingId == id)
            {
                CancelSessionObject(id);
                Send(new SwitchEvent.SessionFailed(id, Failure(error, Machine.Selected)));
            }

            return;
        }

        // Stale, or the controller is shut down: this session disconnects itself.
        if (Machine.PendingId != id || !sessions.TryGetValue(id, out var made) || made != session || isShutDown)
        {
            if (sessions.TryGetValue(id, out var same) && same == session)
            {
                sessions.Remove(id);
            }

            await session.CancelAsync();
            return;
        }

        SessionReady(id, session);
    }

    /// <summary>The session's connect; its error as the result, so a cancelled budget never throws here.</summary>
    private static async Task<Exception?> StartSessionAsync(IEngineSession session, CancellationToken cancellationToken)
    {
        try
        {
            await session.StartAsync(cancellationToken);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    /// <summary>The cut: frame and consumer in one lock section.</summary>
    private void SessionReady(ulong id, IEngineSession session)
    {
        SettleReconnect();
        var frame = FanOut.SetConsumer(session.AudioConsumer, env.ReadFrame);
        textOrder.Add(id);
        spanOfSession[id] = Machine.History.Count;
        Send(new SwitchEvent.SessionReady(id, new MeetingCutPoint(frame, env.Elapsed(), env.Turns())));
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

        if (connects.Remove(retired, out var cts))
        {
            cts.Cancel();
        }

        tail = RetireAsync(tail, retired, session);
    }

    private async Task RetireAsync(Task? previous, ulong id, IEngineSession session)
    {
        if (previous is not null)
        {
            await previous;
        }

        try
        {
            await session.FinishAsync(TailCap);
        }
        catch (Exception ex)
        {
            Log.Transcription.Warning($"Meeting switch: tail failed {Log.Error(ex)}");
        }

        TailFinished(id);
    }

    private void TailFinished(ulong id)
    {
        if (isShutDown && !sessions.ContainsKey(id))
        {
            return;
        }

        sessions.Remove(id);
        env.CloseTurn();
        Snapshot(id);
        Machine.Handle(new SwitchEvent.TailFinished(env.Turns()));
        textOrder.Remove(id);
        if (textOrder.Count > 0 && heldEvents.Remove(textOrder[0], out var held))
        {
            foreach (var events in held)
            {
                Apply(events);
            }
        }

        env.DidChange(Machine);
    }

    private void Snapshot(ulong id)
    {
        if (!spanOfSession.TryGetValue(id, out var span))
        {
            return;
        }

        var text = env.FinalText();
        var added = (snapshotLength < text.Length ? text[snapshotLength..] : string.Empty).Trim();
        snapshotLength = text.Length;
        if (added.Length > 0)
        {
            liveTexts[span] = added;
        }
    }

    // MARK: - Initial session

    private async Task InitialConnectAsync(ulong id, IEngineSession session, CancellationTokenSource cts)
    {
        var error = await StartSessionAsync(session, cts.Token);
        if (connects.TryGetValue(id, out var current) && current == cts)
        {
            connects.Remove(id);
        }

        if (error is null)
        {
            // A connect returning after Stop must still close what it opened.
            if (!sessions.ContainsKey(id))
            {
                await session.CancelAsync();
            }

            return;
        }

        if (isShutDown || cts.IsCancellationRequested || Machine.RunningId != id)
        {
            return;
        }

        env.ApplyError(error);
        if (IsUsageLimit(error))
        {
            QuotaExhausted();
            return;
        }

        MarkFailedRunning(id);
        env.ApplyStatus(RealtimeConnectionStatus.Failed(RealtimeFailureReason.ProxyError));
    }

    private void MarkFailedRunning(ulong id) => Send(new SwitchEvent.Dropped(id, true, env.ReadFrame?.Invoke() ?? FanOut.DeliveredFrames));

    // MARK: - Session callbacks

    private MeetingSessionCallbacks Callbacks(ulong id) => new(
        events => env.Post(() => Receive(events, id)),
        status => env.Post(() => Receive(status, id)),
        error => env.Post(() => Receive(error, id)));

    private void Receive(IReadOnlyList<CoalescedTranscriptEvent> events, ulong id)
    {
        if (!sessions.ContainsKey(id) || !textOrder.Contains(id))
        {
            return; // Stale or still connecting.
        }

        if (textOrder[0] == id)
        {
            Apply(events);
        }
        else
        {
            if (!heldEvents.TryGetValue(id, out var held))
            {
                heldEvents[id] = held = [];
            }

            held.Add(events);
        }
    }

    private void Apply(IReadOnlyList<CoalescedTranscriptEvent> events)
    {
        env.ApplyTokens(events);
        var hasWords = events.Any(e => e is CoalescedTranscriptEvent.Tokens tokens && tokens.Items.Any(t => t.Text.Length > 0));
        if (hasWords)
        {
            Machine.Handle(new SwitchEvent.WordsArrived());
        }
    }

    private void Receive(RealtimeConnectionStatus status, ulong id)
    {
        if (Machine.RunningId != id || !sessions.ContainsKey(id))
        {
            return;
        }

        env.ApplyStatus(status);
        if (DropSignal(status, Machine.Running.Engine) is { } terminal)
        {
            var frame = reconnectingSince ?? env.ReadFrame?.Invoke() ?? FanOut.DeliveredFrames;
            reconnectingSince = !terminal && Machine.Running.Engine == MeetingEngineIds.DidunyCloud ? frame : null;
            Send(new SwitchEvent.Dropped(id, terminal, frame));
        }

        if (status is RealtimeConnectionStatus.ConnectedStatus && reconnectingSince is { } from)
        {
            reconnectingSince = null;
            if (LostAudio(from, env.ReadFrame?.Invoke() ?? FanOut.DeliveredFrames) is not { } lost)
            {
                return;
            }

            // The text so far belongs before the gap; what comes from now on, after it.
            Snapshot(id);
            Send(new SwitchEvent.AudioLost(id, lost.From, lost.To));
            spanOfSession[id] = Machine.History.Count - 1;
        }
    }

    /// <summary>A cut or Stop while still reconnecting: from where it dropped, nothing was transcribed live.</summary>
    private void SettleReconnect()
    {
        if (reconnectingSince is not { } from || Machine.RunningId is not { } id)
        {
            return;
        }

        reconnectingSince = null;
        Send(new SwitchEvent.AudioLost(id, from, null));
    }

    private void Receive(Exception error, ulong id)
    {
        if (Machine.RunningId != id)
        {
            return;
        }

        env.ApplyError(error);
        if (IsUsageLimit(error))
        {
            QuotaExhausted();
        }
    }

    // MARK: - Rules

    /// <summary>Diduny keeps the last <see cref="PreConnectAudioBuffer.DefaultMaxBytes"/> (16 kHz mono s16le) while
    /// reconnecting and sends it after; anything older is lost. Null when the buffer covered the whole reconnect.</summary>
    public static (int From, int To)? LostAudio(int from, int to, int bufferedFrames = PreConnectAudioBuffer.DefaultMaxBytes / 2)
    {
        var end = to - bufferedFrames;
        return end > from ? (from, end) : null;
    }

    /// <summary>D2: a Diduny reconnect or any failure is a drop. ElevenLabs reconnects as its normal rotation (C21), so
    /// only a failure counts. Null: not a drop. The value says whether it is terminal.</summary>
    public static bool? DropSignal(RealtimeConnectionStatus status, string engine) => status switch
    {
        RealtimeConnectionStatus.FailedStatus => true,
        RealtimeConnectionStatus.ReconnectingStatus => engine == MeetingEngineIds.ElevenLabs ? null : false,
        RealtimeConnectionStatus.DisconnectedStatus => engine == MeetingEngineIds.DidunyCloud ? false : null,
        _ => null,
    };

    public static bool IsUsageLimit(Exception error) =>
        error is RealtimeTranscriptionException { Kind: RealtimeErrorKind.UsageLimitExceeded }
        || error is EngineFailureException { Failure: EngineFailure.NoQuota };

    public static EngineFailure Failure(Exception error, MeetingEngineTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return error switch
        {
            _ when IsUsageLimit(error) => EngineFailure.NoQuota,
            ElevenLabsException => EngineFailure.NeedsKey,
            EngineFailureException failure => failure.Failure,
            _ when target.Engine == MeetingEngineIds.Whisper => EngineFailure.NoModel,
            HttpRequestException or System.Net.WebSockets.WebSocketException or System.Net.Sockets.SocketException => EngineFailure.NoInternet,
            RealtimeTranscriptionException { Kind: RealtimeErrorKind.ConnectionFailed } => EngineFailure.NoInternet,
            _ => EngineFailure.Other,
        };
    }

    /// <summary>Readiness to the failure line. Not downloaded on Parakeet is not a failure (it is never live anyway).</summary>
    public static EngineFailure? Failure(EngineReadiness readiness, string engine)
    {
        ArgumentNullException.ThrowIfNull(readiness);
        _ = engine;
        return readiness.State switch
        {
            EngineReadinessState.Ready => null,
            EngineReadinessState.NotDownloaded => EngineFailure.NoModel,
            EngineReadinessState.NoQuota => EngineFailure.NoQuota,
            EngineReadinessState.SignedOut => EngineFailure.SignedOut,
            EngineReadinessState.NeedsKey => EngineFailure.NeedsKey,
            _ => EngineFailure.Other,
        };
    }
}
