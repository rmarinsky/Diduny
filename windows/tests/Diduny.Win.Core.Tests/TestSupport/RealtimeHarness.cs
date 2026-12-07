using Diduny.Win.Core.Net;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Tests.TestSupport;

/// <summary>A <see cref="CloudRealtimeClient"/> on fake sockets and hand-fired delays, with every event recorded.</summary>
internal sealed class RealtimeHarness
{
    public static readonly ClientIdentity Identity = new("1.0.0", "112", AppChannel.Release, "10.0.26100", "x86_64");

    private readonly Lock gate = new();
    private readonly List<RealtimeConnectionStatus> statuses = [];
    private readonly List<RealtimeSegmentBoundary> boundaries = [];
    private readonly List<IReadOnlyList<RealtimeToken>> tokenBatches = [];
    private readonly List<RealtimeTranscriptionException> errors = [];

    public RealtimeHarness(
        FakeSocketFactory? factory = null,
        Func<bool, CancellationToken, Task<string?>>? accessToken = null,
        Func<RealtimeUsage?>? cachedUsage = null,
        IMonotonicClock? clock = null)
    {
        Factory = factory ?? new FakeSocketFactory(new FakeRealtimeSocket());
        Client = new CloudRealtimeClient(
            () => "https://proxy.test/",
            accessToken ?? ((_, _) => Task.FromResult<string?>("access-token")),
            Identity,
            Factory.Create,
            Delays.Delay,
            clock,
            cachedUsage);
        Client.StatusChanged += s => Record(statuses, s);
        Client.SegmentBoundaryReceived += b => Record(boundaries, b);
        Client.TokensReceived += t => Record(tokenBatches, t);
        Client.ErrorOccurred += e => Record(errors, e);
    }

    public CloudRealtimeClient Client { get; }

    public FakeSocketFactory Factory { get; }

    public TestDelays Delays { get; } = new();

    public IReadOnlyList<RealtimeConnectionStatus> Statuses => Snapshot(statuses);

    public IReadOnlyList<RealtimeSegmentBoundary> Boundaries => Snapshot(boundaries);

    public IReadOnlyList<IReadOnlyList<RealtimeToken>> TokenBatches => Snapshot(tokenBatches);

    public IReadOnlyList<RealtimeTranscriptionException> Errors => Snapshot(errors);

    public static string ProxyReady => """{"type":"proxy_ready"}""";

    /// <summary>Connects on the next scripted socket and answers proxy_ready once the config arrived.</summary>
    public async Task<FakeRealtimeSocket> ConnectReady(RealtimeSessionOptions? options = null)
    {
        var index = Factory.Created.Count;
        var connect = Client.ConnectAsync(options ?? new RealtimeSessionOptions());
        var socket = await AnswerProxyReady(index);
        await connect;
        return socket;
    }

    /// <summary>Waits for the first socket from number <paramref name="index"/> on that sends its config (refused
    /// upgrades send nothing), then sends proxy_ready.</summary>
    public async Task<FakeRealtimeSocket> AnswerProxyReady(int index)
    {
        FakeRealtimeSocket? Configured() => Factory.Created.Skip(index).FirstOrDefault(s => s.Sent.Count >= 1);
        await Wait.Until(() => Configured() is not null);
        var socket = Configured()!;
        socket.PushText(ProxyReady);
        return socket;
    }

    private void Record<T>(List<T> list, T item)
    {
        lock (gate)
        {
            list.Add(item);
        }
    }

    private List<T> Snapshot<T>(List<T> list)
    {
        lock (gate)
        {
            return [.. list];
        }
    }
}
