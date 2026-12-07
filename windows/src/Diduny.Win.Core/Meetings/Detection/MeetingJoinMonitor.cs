using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Meetings.Detection;

// Port of: DetectedMeeting / MeetingPresenceEvent (Diduny/Core/Services/MeetingJoinMonitor.swift)
/// <summary>A joined or ended call with its id: the prompt of one call is closed by that call's id.</summary>
public sealed record DetectedCallEvent(CallEventKind Kind, Guid CallId, CallClient Client)
{
    public CallEvent ToCallEvent() => new(Kind, Client, Client.DisplayName());
}

// Port of: MeetingJoinMonitor (Diduny/Core/Services/MeetingJoinMonitor.swift), the decision core (spec 11 section 7.1).
/// <summary>
/// Polls the call snapshot every second (and at once on <see cref="RequestPoll"/>) and turns it into joined / ended
/// events. idle → candidate → prompted → ended: a client seen again at least 1 s later joins; a prompted call with no
/// sighting for 30 s ends. The snapshot runs off the caller's thread; state changes are locked; events are raised on the
/// poll's continuation (the UI thread when started there). Logs hold only the client id and the state change.
/// </summary>
public sealed class MeetingJoinMonitor : ICallActivity, IDisposable
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    public const double JoinAfterSeconds = 1;
    public const double EndAfterSeconds = 30;

    private readonly Func<CancellationToken, Task<IReadOnlyList<AppSignal>>> snapshot;
    private readonly Func<bool> isEnabled;
    private readonly Func<double> now;
    private readonly Func<TimeSpan, CancellationToken, Task> sleep;
    private readonly object gate = new();
    private State state = State.Idle;
    private CallClient candidateClient;
    private double candidateSince;
    private Guid promptedId;
    private CallClient promptedClient;
    private double lastSeenAt;
    private CancellationTokenSource? polling;
    private bool scanInFlight;
    private uint scanGeneration;

    /// <param name="snapshot">One scan; runs off the UI thread (the native provider uses the thread pool).</param>
    /// <param name="isEnabled">Settings › <c>meetingSuggestionsEnabled</c>; false: <see cref="Start"/> does nothing.</param>
    /// <param name="now">Monotonic seconds.</param>
    /// <param name="sleep">The wait between polls; throwing ends the loop (tests).</param>
    public MeetingJoinMonitor(
        Func<CancellationToken, Task<IReadOnlyList<AppSignal>>> snapshot,
        Func<bool> isEnabled,
        Func<double>? now = null,
        Func<TimeSpan, CancellationToken, Task>? sleep = null)
    {
        this.snapshot = snapshot;
        this.isEnabled = isEnabled;
        this.now = now ?? (() => Environment.TickCount64 / 1000.0);
        this.sleep = sleep ?? Task.Delay;
    }

    private enum State
    {
        Idle,
        Candidate,
        Prompted,
        Ended,
    }

    /// <summary>The <see cref="ICallActivity"/> event: joined and ended, without the call id.</summary>
    public event Action<CallEvent>? Changed;

    /// <summary>Joined and ended with the call id (the prompt and the call-ended offer use it).</summary>
    public event Action<DetectedCallEvent>? Detected;

    /// <summary>A call is going on now (joined and not yet ended).</summary>
    public bool IsCallActive
    {
        get
        {
            lock (gate)
            {
                return state == State.Prompted;
            }
        }
    }

    public bool IsRunning
    {
        get
        {
            lock (gate)
            {
                return polling is not null;
            }
        }
    }

    /// <summary>Starts the 1 s poll unless the setting is off or it runs already.</summary>
    public void Start()
    {
        CancellationTokenSource cts;
        lock (gate)
        {
            if (!isEnabled() || polling is not null)
            {
                return;
            }

            cts = new CancellationTokenSource();
            polling = cts;
        }

        Log.App.Info($"call detector started");
        _ = LoopAsync(cts.Token);
    }

    /// <summary>Stops polling and forgets the call; a scan still running is ignored when it returns.</summary>
    public void Stop()
    {
        CancellationTokenSource? cts;
        lock (gate)
        {
            scanGeneration++;
            cts = polling;
            polling = null;
            scanInFlight = false;
            state = State.Idle;
        }

        if (cts is not null)
        {
            cts.Cancel();
            cts.Dispose();
            Log.App.Info($"call detector stopped");
        }
    }

    /// <summary>A known app started, came to the foreground or a new audio session opened: scan now.</summary>
    public void RequestPoll()
    {
        CancellationToken token;
        lock (gate)
        {
            if (polling is null)
            {
                return;
            }

            token = polling.Token;
        }

        _ = PollOnceAsync(token);
    }

    public void Dispose() => Stop();

    private async Task LoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await PollOnceAsync(token);
            try
            {
                await sleep(PollInterval, token);
            }
            catch (Exception)
            {
                return;
            }
        }
    }

    private async Task PollOnceAsync(CancellationToken token)
    {
        uint generation;
        lock (gate)
        {
            generation = scanGeneration;
            if (polling is null || scanInFlight)
            {
                return;
            }

            scanInFlight = true;
        }

        IReadOnlyList<AppSignal> signals;
        try
        {
            signals = await snapshot(token);
        }
        catch (Exception ex)
        {
            Log.App.Warning($"call scan failed {Log.Error(ex)}");
            signals = [];
        }

        DetectedCallEvent? detected;
        lock (gate)
        {
            if (generation != scanGeneration)
            {
                return;
            }

            scanInFlight = false;
            if (polling is null)
            {
                return;
            }

            detected = IngestLocked(signals, now());
        }

        if (detected is not null)
        {
            Raise(detected);
        }
    }

    private void Raise(DetectedCallEvent detected)
    {
        Detected?.Invoke(detected);
        Changed?.Invoke(detected.ToCallEvent());
    }

    /// <summary>One scan's signals at <paramref name="at"/> (seconds): the event, if this scan makes one.</summary>
    public DetectedCallEvent? Ingest(IReadOnlyList<AppSignal> signals, double at)
    {
        lock (gate)
        {
            return IngestLocked(signals, at);
        }
    }

    private DetectedCallEvent? IngestLocked(IReadOnlyList<AppSignal> signals, double at)
    {
        if (state == State.Prompted)
        {
            if (signals.Any(s => s.IsValid && s.Client == promptedClient))
            {
                lastSeenAt = at;
                return null;
            }

            if (at - lastSeenAt < EndAfterSeconds)
            {
                return null;
            }

            state = State.Ended;
            Log.App.Info($"Meeting {Log.Public(promptedClient.RawValue())}: prompted -> ended");
            return new DetectedCallEvent(CallEventKind.Ended, promptedId, promptedClient);
        }

        if (PreferredSignal(signals) is not { } signal)
        {
            if (state == State.Candidate)
            {
                state = State.Idle;
            }

            return null;
        }

        switch (state)
        {
            case State.Idle:
            case State.Ended:
                state = State.Candidate;
                candidateClient = signal.Client;
                candidateSince = at;
                Log.App.Debug($"Meeting {Log.Public(signal.Client.RawValue())}: idle -> candidate");
                return null;
            case State.Candidate when candidateClient != signal.Client:
                candidateClient = signal.Client;
                candidateSince = at;
                Log.App.Debug($"Meeting {Log.Public(signal.Client.RawValue())}: candidate -> candidate");
                return null;
            case State.Candidate:
                if (at - candidateSince < JoinAfterSeconds)
                {
                    return null;
                }

                state = State.Prompted;
                promptedId = Guid.NewGuid();
                promptedClient = candidateClient;
                lastSeenAt = at;
                Log.App.Info($"Meeting {Log.Public(promptedClient.RawValue())}: candidate -> prompted");
                return new DetectedCallEvent(CallEventKind.Joined, promptedId, promptedClient);
            default:
                return null;
        }
    }

    // Port of: preferredSignal: the foreground call window, then input and output both active, then the client order.
    private static AppSignal? PreferredSignal(IReadOnlyList<AppSignal> signals) =>
        signals.Where(s => s.IsValid)
            .OrderBy(s => s.CallWindowIsForeground ? 0 : 1)
            .ThenBy(s => s.InputActive && s.OutputActive ? 0 : 1)
            .ThenBy(s => IndexOf(s.Client))
            .FirstOrDefault();

    private static int IndexOf(CallClient client)
    {
        for (var i = 0; i < CallClients.All.Count; i++)
        {
            if (CallClients.All[i] == client)
            {
                return i;
            }
        }

        return int.MaxValue;
    }
}
