using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Realtime;

/// <summary>What one realtime session asks for. Read once per session, so a reconnect sends the same config.</summary>
public sealed record RealtimeSessionOptions
{
    public IReadOnlyList<string> LanguageHints { get; init; } = [];

    public bool StrictLanguageHints { get; init; }

    public RealtimeAudioConfig AudioConfig { get; init; } = RealtimeAudioConfig.DefaultPcm16kMono;

    public RealtimeTranslationConfig? Translation { get; init; }

    /// <summary>True for meetings, false for dictation and voice translation.</summary>
    public bool EnableSpeakerDiarization { get; init; } = true;

    /// <summary>Asks the proxy for a <c>cleaned</c> frame before <c>finished</c> (Mac <c>nextSessionCleanupFillerWords</c>).</summary>
    public IReadOnlyList<string>? CleanupFillerWords { get; init; }

    /// <summary>The person's vocabulary; never logged.</summary>
    public SpeechUserContext? UserContext { get; init; }
}

// Port of: CloudRealtimeService (Diduny/Core/Services/CloudRealtimeService.swift)
/// <summary>
/// The realtime client of the proxy WebSocket <c>/api/v1/realtime</c> (spec 07 section 8, spec 01 section 3.5).
/// Connect: upgrade with the identity headers and <c>Authorization: Bearer</c> (never in the URL), send the config
/// as the first text frame, flush the pre-connect audio, then wait at most 10 s for <c>proxy_ready</c>.
/// Stop: <see cref="FinalizeAsync"/>, then <see cref="DisconnectAsync"/>. Drops reconnect 3 times after 2, 4 and 8 s,
/// except after Stop, on 1001, 402 and 426. Events are raised on a pool thread; handlers must not block.
/// </summary>
public sealed class CloudRealtimeClient : IAsyncDisposable
{
    public const int MaxReconnectAttempts = 3;
    public const int GoingAwayCloseCode = 1001;
    public const int NormalCloseCode = 1000;
    public const string FinalizeFrame = """{"type":"finalize"}""";

    public static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan ProxyReadyTimeout = TimeSpan.FromSeconds(10);

    private static readonly JsonSerializerOptions FrameJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(1);

    private readonly Func<string> proxyBaseUrl;
    private readonly Func<bool, CancellationToken, Task<string?>> accessToken;
    private readonly ClientIdentity identity;
    private readonly Func<IRealtimeSocket> socketFactory;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private readonly IMonotonicClock clock;
    private readonly Func<RealtimeUsage?>? cachedUsage;

    // lifecycle state, guarded by gate
    private readonly Lock gate = new();
    private readonly PreConnectAudioBuffer pendingAudio = new();
    private Connection? current;
    private CancellationTokenSource sessionCts = new();
    private RealtimeSessionOptions options = new();
    private TaskCompletionSource? proxyReadyTcs;
    private bool connectInProgress;
    private bool isConnected;
    private bool sessionActive;
    private bool isSessionEnding;
    private bool didWarnPendingAudioOverflow;
    private int reconnectAttempt;
    private int audioBytesSent;
    private int audioChunkCount;
    private string? requestId;
    private string? serverCleanedText;
    private bool cleanedTextCoversSession = true;

    // finalize state, guarded by finalizeGate
    private readonly Lock finalizeGate = new();
    private bool awaitingFinalizeResponse;
    private bool didReceiveFinishedSignal;
    private TaskCompletionSource? finishedTcs;
    private bool finalizeEndedEarly;
    private double? lastRealtimeTokenAt;
    private int finalizeTokenCount;
    private int finalizeCharacterCount;

    /// <param name="proxyBaseUrl">The proxy base URL (spec 07 section 1).</param>
    /// <param name="accessToken">The session token; <c>forceRefresh: true</c> after a 401 on the upgrade. Null connects without a token.</param>
    /// <param name="identity">The identity headers on the upgrade request.</param>
    /// <param name="socketFactory">A new socket per connection. Default: <see cref="ClientWebSocketRealtimeSocket"/>.</param>
    /// <param name="delay">Waits (proxy_ready timeout, finalize, backoff). Default: <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</param>
    /// <param name="clock">Durations and the finalize quiet window. Default: <see cref="SystemClock"/>.</param>
    /// <param name="cachedUsage">Cached usage: a used-up quota fails before the connect, and gives the 402 numbers.</param>
    public CloudRealtimeClient(
        Func<string> proxyBaseUrl,
        Func<bool, CancellationToken, Task<string?>> accessToken,
        ClientIdentity identity,
        Func<IRealtimeSocket>? socketFactory = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        IMonotonicClock? clock = null,
        Func<RealtimeUsage?>? cachedUsage = null)
    {
        this.proxyBaseUrl = proxyBaseUrl;
        this.accessToken = accessToken;
        this.identity = identity;
        this.socketFactory = socketFactory ?? (() => new ClientWebSocketRealtimeSocket());
        this.delay = delay ?? Task.Delay;
        this.clock = clock ?? SystemClock.Instance;
        this.cachedUsage = cachedUsage;
    }

    /// <summary>Tokens of one server frame, in order, without <c>&lt;end&gt;</c>/<c>&lt;fin&gt;</c>.</summary>
    public event Action<IReadOnlyList<RealtimeToken>>? TokensReceived;

    /// <summary><c>&lt;end&gt;</c>, <c>&lt;fin&gt;</c>, <c>finished</c> or a 1001 close, after the tokens before it.</summary>
    public event Action<RealtimeSegmentBoundary>? SegmentBoundaryReceived;

    public event Action<RealtimeConnectionStatus>? StatusChanged;

    /// <summary>Its message can hold server text: never log it.</summary>
    public event Action<RealtimeTranscriptionException>? ErrorOccurred;

    /// <summary>X-Request-Id of the latest upgrade request, for diagnostics.</summary>
    public string? RequestId
    {
        get
        {
            lock (gate)
            {
                return requestId;
            }
        }
    }

    /// <summary>The proxy's cleaned text, or null when not asked, not received, or the session reconnected
    /// (a cleaned frame then covers only the new socket's audio).</summary>
    public string? ServerCleanedText
    {
        get
        {
            lock (gate)
            {
                return cleanedTextCoversSession ? serverCleanedText : null;
            }
        }
    }

    /// <summary>The pre-connect buffer dropped its oldest audio in this session (a stalled connect or reconnect):
    /// the live text misses words (spec 03 section 2.2 step 11).</summary>
    public bool DidDropAudio
    {
        get
        {
            lock (gate)
            {
                return didWarnPendingAudioOverflow;
            }
        }
    }

    // MARK: - Connect

    /// <summary>Opens a session. Returns after <c>proxy_ready</c>. Audio sent from now on is buffered until the socket is up.</summary>
    public async Task ConnectAsync(RealtimeSessionOptions sessionOptions)
    {
        CancellationToken sessionToken;
        lock (gate)
        {
            options = sessionOptions;
            sessionCts = new CancellationTokenSource();
            sessionToken = sessionCts.Token;
            reconnectAttempt = 0;
            sessionActive = true;
            pendingAudio.RemoveAll();
            didWarnPendingAudioOverflow = false;
            serverCleanedText = null;
            cleanedTextCoversSession = true;
        }

        try
        {
            await ConnectWebSocketAsync(sessionToken);
        }
        catch (Exception exception)
        {
            await DisconnectAsync();
            if (exception is RealtimeTranscriptionException)
            {
                throw;
            }

            throw RealtimeTranscriptionException.ConnectionFailed("Disconnected while connecting", exception);
        }
    }

    private async Task ConnectWebSocketAsync(CancellationToken sessionToken)
    {
        if (cachedUsage?.Invoke() is { HasUnlimitedAccess: false, RemainingMs: <= 0 } usage)
        {
            throw RealtimeTranscriptionException.UsageLimit(usage);
        }

        // Pending audio stays: audio buffered during a reconnect backoff must reach the new connection.
        Connection? old;
        lock (gate)
        {
            old = current;
            current = null;
            isConnected = false;
            audioBytesSent = 0;
            audioChunkCount = 0;
            isSessionEnding = false;
            connectInProgress = true;
            proxyReadyTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        await ShutdownAsync(old);

        Connection? connection = null;
        try
        {
            StatusChanged?.Invoke(RealtimeConnectionStatus.Connecting);
            ThrowIfSessionEnded();
            var uri = MakeWebSocketUri(proxyBaseUrl())
                ?? throw RealtimeTranscriptionException.ConnectionFailed("Invalid WebSocket URL");

            var token = await accessToken(false, sessionToken);
            // A disconnect during the await found no socket to close; opening one now would leak a billed session.
            ThrowIfSessionEnded();
            var socket = await OpenSocketAsync(uri, token, sessionToken);
            connection = new Connection(socket);
            RealtimeSessionOptions sessionOptions;
            lock (gate)
            {
                if (!sessionActive)
                {
                    current = null;
                }
                else
                {
                    current = connection;
                }

                sessionOptions = options;
            }

            connection.SendLoop = Task.Run(() => SendLoopAsync(connection), CancellationToken.None);
            ThrowIfSessionEnded();

            var config = MakeConnectionConfig(sessionOptions);
            Log.Transcription.Info(
                $"Cloud RT: sending config, hints: {sessionOptions.LanguageHints.Count}, translation: {sessionOptions.Translation is not null}, cleanup: {sessionOptions.CleanupFillerWords is not null}, user_context: {Log.Public(config.ContainsKey("user_context") ? "set" : "none")}");
            try
            {
                await SendAsync(connection, config.ToJsonString(FrameJson));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw RealtimeTranscriptionException.ConnectionFailed("Config send failed", exception);
            }

            TaskCompletionSource ready;
            int flushedChunks = 0, flushedBytes = 0;
            lock (gate)
            {
                if (current != connection)
                {
                    throw RealtimeTranscriptionException.ConnectionFailed("Disconnected while connecting");
                }

                isConnected = true;
                // Audio captured while connecting goes right after the config, in order. Safe before proxy_ready:
                // the proxy buffers frames until the engine is ready.
                while (pendingAudio.RemoveFirst() is { } chunk)
                {
                    connection.Outbox.Writer.TryWrite(new Outgoing(null, chunk, null));
                    audioBytesSent += chunk.Length;
                    audioChunkCount += 1;
                    flushedChunks += 1;
                    flushedBytes += chunk.Length;
                }

                ready = proxyReadyTcs!;
            }

            if (flushedChunks > 0)
            {
                Log.Transcription.Info($"Cloud RT: flushed {flushedChunks} buffered audio chunks ({flushedBytes} bytes)");
            }

            Log.Transcription.Info($"Cloud RT: config sent, WebSocket connected");
            connection.ReceiveLoop = Task.Run(() => ReceiveLoopAsync(connection), CancellationToken.None);

            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(connection.Cts.Token))
            {
                var timeout = delay(ProxyReadyTimeout, timeoutCts.Token);
                var first = await Task.WhenAny(ready.Task, timeout);
                await timeoutCts.CancelAsync();
                if (first != ready.Task)
                {
                    ready.TrySetException(RealtimeTranscriptionException.ConnectionFailed("Proxy did not send ready signal"));
                }
            }

            await ready.Task;
            lock (gate)
            {
                connectInProgress = false;
            }

            StatusChanged?.Invoke(RealtimeConnectionStatus.Connected);
        }
        catch
        {
            Connection? failed;
            lock (gate)
            {
                connectInProgress = false;
                isConnected = false;
                failed = current ?? connection;
                if (current == failed)
                {
                    current = null;
                }
            }

            await ShutdownAsync(failed);
            throw;
        }
    }

    private async Task<IRealtimeSocket> OpenSocketAsync(Uri uri, string? token, CancellationToken sessionToken)
    {
        var refreshed = false;
        while (true)
        {
            var socket = socketFactory();
            var id = Guid.NewGuid().ToString("D");
            lock (gate)
            {
                requestId = id;
            }

            try
            {
                await socket.ConnectAsync(uri, MakeUpgradeHeaders(identity, token, id), sessionToken);
                return socket;
            }
            catch (RealtimeUpgradeRefusedException refused)
            {
                await socket.DisposeAsync();
                Log.Transcription.Warning($"Cloud RT: upgrade refused, status {refused.StatusCode}, request {Log.Public(id)}");
                switch (refused.StatusCode)
                {
                    case 401 when !refreshed:
                        // Spec 07 section 3: refresh the session once, then connect again once.
                        refreshed = true;
                        token = await accessToken(true, sessionToken);
                        ThrowIfSessionEnded();
                        continue;
                    case 401:
                        throw new RealtimeTranscriptionException(RealtimeErrorKind.SessionExpired, "Session expired", refused);
                    case 402:
                        throw RealtimeTranscriptionException.UsageLimit(cachedUsage?.Invoke());
                    case 426:
                        throw new RealtimeTranscriptionException(RealtimeErrorKind.UpgradeRequired, "Update Diduny to continue", refused);
                    default:
                        throw RealtimeTranscriptionException.ConnectionFailed(
                            string.Create(CultureInfo.InvariantCulture, $"WebSocket upgrade failed ({refused.StatusCode})"), refused);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await socket.DisposeAsync();
                Log.Transcription.Warning($"Cloud RT: connect failed {Log.Error(exception)}");
                throw RealtimeTranscriptionException.ConnectionFailed("WebSocket connect failed", exception);
            }
            catch
            {
                await socket.DisposeAsync();
                throw;
            }
        }
    }

    private void ThrowIfSessionEnded()
    {
        lock (gate)
        {
            if (!sessionActive)
            {
                throw RealtimeTranscriptionException.ConnectionFailed("Disconnected while connecting");
            }
        }
    }

    private bool IsSessionActive()
    {
        lock (gate)
        {
            return sessionActive;
        }
    }

    // MARK: - Send audio

    /// <summary>One s16le 16 kHz mono chunk (100 ms = 3200 bytes). Before the socket is ready, during a reconnect
    /// backoff or while the buffer drains, the chunk joins the pre-connect buffer (15 s, oldest dropped first).
    /// Outside a session the chunk is dropped. Any thread; the bytes are copied.</summary>
    public void SendAudio(ReadOnlySpan<byte> chunk)
    {
        if (chunk.IsEmpty)
        {
            return;
        }

        var data = chunk.ToArray();
        bool overflowed;
        int chunkNumber;
        lock (gate)
        {
            if (!isConnected || !pendingAudio.IsEmpty || current is null)
            {
                if (!sessionActive)
                {
                    return;
                }

                pendingAudio.Append(data);
                overflowed = pendingAudio.DidOverflow && !didWarnPendingAudioOverflow;
                if (overflowed)
                {
                    didWarnPendingAudioOverflow = true;
                }

                chunkNumber = 0;
            }
            else
            {
                overflowed = false;
                current.Outbox.Writer.TryWrite(new Outgoing(null, data, null));
                audioBytesSent += data.Length;
                audioChunkCount += 1;
                chunkNumber = audioChunkCount;
            }
        }

        if (overflowed)
        {
            Log.Transcription.Warning($"Cloud RT: pre-connect audio buffer overflow, dropping the oldest audio");
        }

        if (chunkNumber == 1)
        {
            Log.Transcription.Debug($"Cloud RT: first audio chunk, {data.Length} bytes");
        }
    }

    // MARK: - Finalize

    /// <summary>Stop: send <c>{"type":"finalize"}</c>, wait the profile delay, send an EMPTY TEXT frame, then wait for
    /// <c>finished</c> up to the profile timeout. Never throws.</summary>
    public async Task<RealtimeFinalizeResult> FinalizeAsync(RealtimeFinalizeProfile profile)
    {
        Connection? connection;
        lock (gate)
        {
            connection = isConnected ? current : null;
            if (connection is not null)
            {
                // Record Stop before any await: the close may come before finished is processed.
                isSessionEnding = true;
            }
        }

        if (connection is null)
        {
            return RealtimeFinalizeResult.Skipped with { ProfileName = profile.Name };
        }

        var startedAt = clock.Now;
        TaskCompletionSource finished;
        lock (finalizeGate)
        {
            awaitingFinalizeResponse = true;
            didReceiveFinishedSignal = false;
            finalizeEndedEarly = false;
            lastRealtimeTokenAt = null;
            finalizeTokenCount = 0;
            finalizeCharacterCount = 0;
            finishedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            finished = finishedTcs;
        }

        RealtimeFinalizeResult result;
        try
        {
            await SendAsync(connection, FinalizeFrame);
            Log.Transcription.Info($"Cloud RT: finalize sent ({Log.Public(profile.Name)})");
            if (profile.ControlMessageDelayMs > 0)
            {
                try
                {
                    await delay(TimeSpan.FromMilliseconds(profile.ControlMessageDelayMs), connection.Cts.Token);
                }
                catch (OperationCanceledException)
                {
                }
            }

            // The engine ends a stream only on an empty TEXT frame; an empty binary frame is audio.
            await SendAsync(connection, string.Empty);
            Log.Transcription.Info($"Cloud RT: empty frame sent (finalize)");

            using (var timeoutCts = new CancellationTokenSource())
            {
                var timeout = delay(TimeSpan.FromSeconds(profile.TimeoutSeconds), timeoutCts.Token);
                await Task.WhenAny(finished.Task, timeout);
                await timeoutCts.CancelAsync();
            }

            var snapshot = ReadFinalizeState();
            bool endedEarly;
            lock (finalizeGate)
            {
                endedEarly = finalizeEndedEarly;
            }

            if (snapshot.Finished)
            {
                result = MakeFinalizeResult(profile, startedAt, snapshot, timedOut: false, quietWindowReached: true);
            }
            else if (endedEarly)
            {
                // [Win] The server sent an error or closed the socket: no finished signal can come, so the wait
                // ends at once instead of running out the profile timeout.
                Log.Transcription.Info($"Cloud RT: finalize ended early, the session closed without a finished signal");
                result = MakeFinalizeResult(profile, startedAt, snapshot, timedOut: false, quietWindowReached: true);
            }
            else
            {
                var quiet = snapshot.LastTokenAt is not { } last || clock.Now - last >= profile.QuietWindowSeconds;
                Log.Transcription.Warning($"Cloud RT: finalize timeout, finished signal was not received");
                result = MakeFinalizeResult(profile, startedAt, snapshot, timedOut: true, quietWindowReached: quiet);
            }
        }
        catch (Exception exception)
        {
            Log.Transcription.Error($"Cloud RT: finalize error {Log.Error(exception)}");
            result = MakeFinalizeResult(profile, startedAt, ReadFinalizeState(), timedOut: false, quietWindowReached: false);
        }

        lock (finalizeGate)
        {
            awaitingFinalizeResponse = false;
            didReceiveFinishedSignal = false;
            lastRealtimeTokenAt = null;
            finishedTcs = null;
        }

        Log.Transcription.Info(
            $"Cloud RT: finalize result profile={Log.Public(result.ProfileName)}, finished={result.DidReceiveFinishedSignal}, timedOut={result.TimedOut}, quiet={result.QuietWindowReached}, durationMs={result.DurationMs}, tokensAfterFinalize={result.TokensAfterFinalize}, charsAfterFinalize={result.CharactersAfterFinalize}");
        return result;
    }

    // MARK: - Disconnect

    /// <summary>Ends the session: no reconnect, the buffer is dropped, the socket closes with 1000.</summary>
    public async Task DisconnectAsync()
    {
        Log.Transcription.Info($"Cloud RT: disconnecting");
        TaskCompletionSource? ready;
        Connection? connection;
        CancellationTokenSource session;
        int chunks, bytes;
        lock (gate)
        {
            ready = proxyReadyTcs;
            connection = current;
            current = null;
            isConnected = false;
            sessionActive = false;
            pendingAudio.RemoveAll();
            session = sessionCts;
            chunks = audioChunkCount;
            bytes = audioBytesSent;
        }

        // Unblock a connect waiting for proxy_ready, and kill a reconnect that waits in its backoff.
        ready?.TrySetException(RealtimeTranscriptionException.ConnectionFailed("Disconnected while connecting"));
        await session.CancelAsync();
        await ShutdownAsync(connection);
        StatusChanged?.Invoke(RealtimeConnectionStatus.Disconnected);
        Log.Transcription.Info($"Cloud RT: disconnected after {chunks} audio chunks ({bytes} bytes)");
    }

    public ValueTask DisposeAsync() => new(DisconnectAsync());

    /// <summary>The session failed for good: stop buffering, drop the buffer.</summary>
    private void EndBufferingSession()
    {
        lock (gate)
        {
            sessionActive = false;
            pendingAudio.RemoveAll();
        }
    }

    // MARK: - Receive

    private async Task ReceiveLoopAsync(Connection connection)
    {
        while (true)
        {
            RealtimeSocketFrame frame;
            try
            {
                frame = await connection.Socket.ReceiveAsync(connection.Cts.Token);
            }
            catch (Exception) when (connection.Cts.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                Log.Transcription.Info($"Cloud RT: receive ended {Log.Error(exception)}");
                HandleDisconnect(connection, closeCode: null);
                return;
            }

            switch (frame.Kind)
            {
                case RealtimeSocketFrameKind.Close:
                    Log.Transcription.Info($"Cloud RT: WebSocket closed, code {Log.Public(frame.CloseStatus?.ToString(CultureInfo.InvariantCulture) ?? "none")}");
                    HandleDisconnect(connection, frame.CloseStatus);
                    return;
                case RealtimeSocketFrameKind.Text:
                    Log.Transcription.Debug($"Cloud RT: received text message, {Encoding.UTF8.GetByteCount(frame.Text!)} bytes");
                    ParseResponse(frame.Text!);
                    break;
                case RealtimeSocketFrameKind.Binary:
                    Log.Transcription.Debug($"Cloud RT: received binary message, {frame.Data!.Length} bytes");
                    try
                    {
                        ParseResponse(new UTF8Encoding(false, true).GetString(frame.Data));
                    }
                    catch (DecoderFallbackException)
                    {
                    }

                    break;
            }
        }
    }

    private void ParseResponse(string text)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            Log.Transcription.Error($"Cloud RT: parse error, {text.Length} chars");
            return;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                var type = root.TryGetProperty("type", out var typeValue) && typeValue.ValueKind == JsonValueKind.String
                    ? typeValue.GetString()
                    : null;
                if (type == "proxy_ready")
                {
                    TaskCompletionSource? ready;
                    lock (gate)
                    {
                        ready = proxyReadyTcs;
                    }

                    ready?.TrySetResult();
                    Log.Transcription.Info($"Cloud RT: received proxy_ready");
                    return;
                }

                // Cleaned text the proxy sends right before finished (when the config asked for it).
                if (type == "cleaned" && root.TryGetProperty("text", out var cleaned) && cleaned.ValueKind == JsonValueKind.String)
                {
                    lock (gate)
                    {
                        serverCleanedText = cleaned.GetString();
                    }

                    return;
                }

                if (root.TryGetProperty("error", out var proxyError) && proxyError.ValueKind == JsonValueKind.String
                    && !root.TryGetProperty("tokens", out _))
                {
                    var error = RealtimeTranscriptionException.ConnectionFailed(proxyError.GetString()!);
                    Log.Transcription.Error($"Cloud RT: proxy error");
                    // An error before proxy_ready fails the connect now instead of after the 10 s timeout.
                    TaskCompletionSource? ready;
                    lock (gate)
                    {
                        ready = proxyReadyTcs;
                    }

                    ready?.TrySetException(error);
                    ErrorOccurred?.Invoke(error);
                    StatusChanged?.Invoke(RealtimeConnectionStatus.Failed(RealtimeFailureReason.ProxyError));
                    return;
                }
            }

            RealtimeResponse response;
            try
            {
                response = RealtimeResponse.Decode(root);
            }
            catch (JsonException)
            {
                Log.Transcription.Error($"Cloud RT: parse error, {text.Length} chars");
                return;
            }

            if (response.ErrorMessage is { } message)
            {
                var code = response.ErrorCode ?? "unknown";
                var error = RealtimeTranscriptionException.ConnectionFailed($"{code}: {message}");
                Log.Transcription.Error($"Cloud RT: server error {Log.Public(code)}");
                EndFinalizeWaitEarly();
                ErrorOccurred?.Invoke(error);
                StatusChanged?.Invoke(RealtimeConnectionStatus.Failed(RealtimeFailureReason.EngineError));
                return;
            }

            if (response.Tokens is { Count: > 0 } apiTokens)
            {
                var buffered = new List<RealtimeToken>();
                foreach (var token in apiTokens)
                {
                    if (token.Text.Length == 0)
                    {
                        continue;
                    }

                    if (SegmentBoundary(token.Text) is { } boundary)
                    {
                        // Flush the tokens before the boundary to keep the order.
                        if (buffered.Count > 0)
                        {
                            MarkTokenArrival(buffered);
                            TokensReceived?.Invoke(buffered);
                            buffered = [];
                        }

                        SegmentBoundaryReceived?.Invoke(boundary);
                        continue;
                    }

                    buffered.Add(new RealtimeToken(
                        token.Text,
                        token.IsFinal,
                        token.Speaker,
                        token.StartMs ?? 0,
                        token.EndMs ?? 0,
                        token.Language,
                        token.SourceLanguage,
                        token.TranslationStatus));
                }

                if (buffered.Count > 0)
                {
                    MarkTokenArrival(buffered);
                    TokensReceived?.Invoke(buffered);
                }
            }

            if (response.Finished == true)
            {
                MarkFinishedSignalReceived();
                Log.Transcription.Info($"Cloud RT: received finished signal");
                SegmentBoundaryReceived?.Invoke(RealtimeSegmentBoundary.Endpoint);
            }
        }
    }

    // MARK: - Reconnect

    /// <summary>A drop or a server close. 1001: graceful end, no reconnect. After Stop or finished: no reconnect.</summary>
    private void HandleDisconnect(Connection connection, int? closeCode)
    {
        bool endingSession;
        bool connecting;
        TaskCompletionSource? ready;
        lock (gate)
        {
            if (current != connection || !isConnected)
            {
                return;
            }

            isConnected = false;
            endingSession = isSessionEnding;
            connecting = connectInProgress;
            ready = proxyReadyTcs;
        }

        // A connect waiting for proxy_ready must not hang; that connect then decides what follows.
        ready?.TrySetException(RealtimeTranscriptionException.ConnectionFailed("Connection lost while connecting"));
        if (connecting)
        {
            return;
        }

        // A stopped or completed session must not restart, whatever the callback order.
        if (endingSession)
        {
            EndFinalizeWaitEarly();
            EndBufferingSession();
            StatusChanged?.Invoke(RealtimeConnectionStatus.Disconnected);
            return;
        }

        // 1001 Going Away: the proxy ended the session (8-hour cap or restart). Keep the text, show no error,
        // and emit an endpoint so the caller finalises its transcript.
        if (closeCode == GoingAwayCloseCode)
        {
            Log.Transcription.Info($"Cloud RT: 1001 Going Away, not reconnecting");
            EndBufferingSession();
            StatusChanged?.Invoke(RealtimeConnectionStatus.Disconnected);
            SegmentBoundaryReceived?.Invoke(RealtimeSegmentBoundary.Endpoint);
            return;
        }

        ScheduleReconnectOrFail();
    }

    private void ScheduleReconnectOrFail()
    {
        int attempt;
        bool withinLimit;
        CancellationToken sessionToken;
        lock (gate)
        {
            if (!sessionActive)
            {
                return;
            }

            attempt = reconnectAttempt + 1;
            withinLimit = attempt <= MaxReconnectAttempts;
            if (withinLimit)
            {
                reconnectAttempt = attempt;
                // The caller falls back to its own cleanup of the full transcript.
                cleanedTextCoversSession = false;
            }

            sessionToken = sessionCts.Token;
        }

        if (!withinLimit)
        {
            Log.Transcription.Error($"Cloud RT: max reconnect attempts reached");
            EndBufferingSession();
            StatusChanged?.Invoke(RealtimeConnectionStatus.Failed(RealtimeFailureReason.ReconnectExhausted));
            return;
        }

        var backoff = TimeSpan.FromSeconds(Math.Pow(2, attempt)); // 2 s, 4 s, 8 s
        Log.Transcription.Info($"Cloud RT: reconnecting (attempt {attempt})");
        StatusChanged?.Invoke(RealtimeConnectionStatus.Reconnecting(attempt));
        _ = Task.Run(() => ReconnectAsync(backoff, sessionToken), CancellationToken.None);
    }

    private async Task ReconnectAsync(TimeSpan backoff, CancellationToken sessionToken)
    {
        try
        {
            await delay(backoff, sessionToken);
        }
        catch (OperationCanceledException)
        {
            Log.Transcription.Info($"Cloud RT: reconnect cancelled, the session ended during the backoff");
            return;
        }

        if (sessionToken.IsCancellationRequested || !IsSessionActive())
        {
            return;
        }

        try
        {
            await ConnectWebSocketAsync(sessionToken);
            lock (gate)
            {
                reconnectAttempt = 0;
            }

            Log.Transcription.Info($"Cloud RT: reconnected");
        }
        catch (Exception) when (sessionToken.IsCancellationRequested || !IsSessionActive())
        {
            // Disconnected meanwhile.
        }
        catch (RealtimeTranscriptionException terminal) when (terminal.IsTerminal)
        {
            // 402, 426 or a second 401: reconnecting cannot help.
            Log.Transcription.Warning($"Cloud RT: reconnect refused ({terminal.Kind}), not reconnecting");
            EndBufferingSession();
            ErrorOccurred?.Invoke(terminal);
            StatusChanged?.Invoke(RealtimeConnectionStatus.Failed(terminal.FailureReason));
        }
        catch (Exception exception)
        {
            // OPEN-QUESTION: the Mac raises onError here; a failed attempt is logged only, so the panel keeps
            // "Reconnecting" instead of flashing "failed" between attempts. The last attempt reports Failed.
            Log.Transcription.Error($"Cloud RT: reconnect failed {Log.Error(exception)}");
            ScheduleReconnectOrFail();
        }
    }

    // MARK: - Send loop

    private static void Enqueue(Connection connection, Outgoing item)
    {
        if (!connection.Outbox.Writer.TryWrite(item))
        {
            item.Done?.TrySetException(RealtimeTranscriptionException.ConnectionFailed("Socket closed"));
        }
    }

    private static Task SendAsync(Connection connection, string text)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(connection, new Outgoing(text, null, done));
        return done.Task;
    }

    /// <summary>One sender per socket, so frames leave in the order they were queued.</summary>
    private static async Task SendLoopAsync(Connection connection)
    {
        var reader = connection.Outbox.Reader;
        Exception? failure = null;
        try
        {
            await foreach (var item in reader.ReadAllAsync(connection.Cts.Token))
            {
                try
                {
                    if (item.Data is { } data)
                    {
                        await connection.Socket.SendBinaryAsync(data, connection.Cts.Token);
                    }
                    else
                    {
                        await connection.Socket.SendTextAsync(item.Text!, connection.Cts.Token);
                    }

                    item.Done?.TrySetResult();
                }
                catch (Exception exception)
                {
                    // The receive loop sees the drop and drives the reconnect; the rest of this socket's queue is lost.
                    Log.Transcription.Warning($"Cloud RT: send failed {Log.Error(exception)}");
                    item.Done?.TrySetException(exception);
                    failure = exception;
                    break;
                }
            }
        }
        catch (OperationCanceledException exception)
        {
            failure = exception;
        }
        finally
        {
            connection.Outbox.Writer.TryComplete();
            while (reader.TryRead(out var rest))
            {
                rest.Done?.TrySetException(failure ?? RealtimeTranscriptionException.ConnectionFailed("Socket closed"));
            }
        }
    }

    private static async Task ShutdownAsync(Connection? connection)
    {
        if (connection is null)
        {
            return;
        }

        connection.Outbox.Writer.TryComplete();
        try
        {
            if (connection.SendLoop is { } sendLoop)
            {
                await sendLoop.WaitAsync(ShutdownTimeout);
            }

            using var closeTimeout = new CancellationTokenSource(ShutdownTimeout);
            await connection.Socket.CloseAsync(NormalCloseCode, closeTimeout.Token);
        }
        catch (Exception exception)
        {
            Log.Transcription.Debug($"Cloud RT: close {Log.Error(exception)}");
        }

        await connection.Cts.CancelAsync();
        await connection.Socket.DisposeAsync();
    }

    // MARK: - Finalize state

    private void MarkTokenArrival(List<RealtimeToken> tokens)
    {
        lock (finalizeGate)
        {
            if (awaitingFinalizeResponse)
            {
                lastRealtimeTokenAt = clock.Now;
                finalizeTokenCount += tokens.Count;
                finalizeCharacterCount += tokens.Sum(t => new StringInfo(t.Text).LengthInTextElements);
            }
        }
    }

    /// <summary>A finalize in progress stops waiting: the session ended without a finished signal.</summary>
    private void EndFinalizeWaitEarly()
    {
        lock (finalizeGate)
        {
            if (awaitingFinalizeResponse && !didReceiveFinishedSignal)
            {
                finalizeEndedEarly = true;
                finishedTcs?.TrySetResult();
            }
        }
    }

    private void MarkFinishedSignalReceived()
    {
        lock (gate)
        {
            isSessionEnding = true;
        }

        lock (finalizeGate)
        {
            if (awaitingFinalizeResponse)
            {
                didReceiveFinishedSignal = true;
                finishedTcs?.TrySetResult();
            }
        }
    }

    private FinalizeSnapshot ReadFinalizeState()
    {
        lock (finalizeGate)
        {
            return new FinalizeSnapshot(didReceiveFinishedSignal, lastRealtimeTokenAt, finalizeTokenCount, finalizeCharacterCount);
        }
    }

    private RealtimeFinalizeResult MakeFinalizeResult(
        RealtimeFinalizeProfile profile, double startedAt, FinalizeSnapshot snapshot, bool timedOut, bool quietWindowReached) =>
        new(
            profile.Name,
            snapshot.Finished,
            (int)((clock.Now - startedAt) * 1000),
            snapshot.TokenCount,
            snapshot.CharacterCount,
            timedOut,
            quietWindowReached);

    // MARK: - Builders

    /// <summary>The proxy base with https → wss (http → ws) plus <c>/api/v1/realtime</c>; null when not ws:// or wss://.</summary>
    public static Uri? MakeWebSocketUri(string proxyBaseUrl)
    {
        var proxyBase = proxyBaseUrl.Trim('/')
            .Replace("https://", "wss://", StringComparison.Ordinal)
            .Replace("http://", "ws://", StringComparison.Ordinal);
        return Uri.TryCreate(proxyBase + "/api/v1/realtime", UriKind.Absolute, out var uri)
            && (uri.Scheme == "ws" || uri.Scheme == "wss")
            ? uri
            : null;
    }

    // Port of: CloudRealtimeService.makeUpgradeRequest
    /// <summary>The upgrade headers: identity, X-Request-Id and the token in <c>Authorization</c>, never in the URL.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> MakeUpgradeHeaders(ClientIdentity identity, string? accessToken, string requestId)
    {
        var headers = new List<KeyValuePair<string, string>>(identity.Headers()) { new("X-Request-Id", requestId) };
        if (accessToken is not null)
        {
            headers.Add(new("Authorization", "Bearer " + accessToken));
        }

        return headers;
    }

    // Port of: CloudRealtimeService.makeConnectionConfig
    public static JsonObject MakeConnectionConfig(RealtimeSessionOptions options)
    {
        var config = new JsonObject
        {
            ["audio_format"] = options.AudioConfig.AudioFormat,
            ["sample_rate"] = options.AudioConfig.SampleRate,
            ["num_channels"] = options.AudioConfig.NumChannels,
            ["enable_speaker_diarization"] = options.EnableSpeakerDiarization,
        };

        if (options.LanguageHints.Count > 0)
        {
            config["language_hints"] = new JsonArray([.. options.LanguageHints.Select(h => (JsonNode)h)]);
            // Contract: any hints present are strict, whatever StrictLanguageHints says.
            config["language_hints_strict"] = true;
        }

        if (MakeTranslationPayload(options.Translation) is { } translation)
        {
            config["translation"] = translation;
        }

        if (options.CleanupFillerWords is { } fillers)
        {
            config["cleanup"] = new JsonObject { ["filler_words"] = new JsonArray([.. fillers.Select(f => (JsonNode)f)]) };
        }

        options.UserContext?.Apply(config);
        return config;
    }

    // Port of: CloudRealtimeService.makeTranslationPayload
    public static JsonObject? MakeTranslationPayload(RealtimeTranslationConfig? config) => config switch
    {
        RealtimeTranslationConfig.TwoWay twoWay => new JsonObject
        {
            ["type"] = "two_way",
            ["language_a"] = twoWay.LanguageA,
            ["language_b"] = twoWay.LanguageB,
        },
        RealtimeTranslationConfig.OneWay oneWay => new JsonObject
        {
            ["type"] = "one_way",
            ["target_language"] = oneWay.TargetLanguage,
        },
        _ => null,
    };

    /// <summary><c>&lt;end&gt;</c> → endpoint, <c>&lt;fin&gt;</c> → finalize (after trim, case-insensitive).</summary>
    internal static RealtimeSegmentBoundary? SegmentBoundary(string rawTokenText) => rawTokenText.Trim().ToLowerInvariant() switch
    {
        "<end>" => RealtimeSegmentBoundary.Endpoint,
        "<fin>" => RealtimeSegmentBoundary.Finalize,
        _ => null,
    };

    private readonly record struct FinalizeSnapshot(bool Finished, double? LastTokenAt, int TokenCount, int CharacterCount);

    private sealed record Outgoing(string? Text, byte[]? Data, TaskCompletionSource? Done);

    private sealed class Connection(IRealtimeSocket socket)
    {
        public IRealtimeSocket Socket { get; } = socket;

        public CancellationTokenSource Cts { get; } = new();

        public Channel<Outgoing> Outbox { get; } = Channel.CreateUnbounded<Outgoing>(new UnboundedChannelOptions { SingleReader = true });

        public Task? SendLoop { get; set; }

        public Task? ReceiveLoop { get; set; }
    }
}
