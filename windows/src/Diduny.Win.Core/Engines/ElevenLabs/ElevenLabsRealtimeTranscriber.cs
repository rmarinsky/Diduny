using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Engines.ElevenLabs;

/// <summary>A text WebSocket; tests use a fake.</summary>
public interface IRealtimeTextTransport : IAsyncDisposable
{
    Task SendAsync(string text, CancellationToken cancellationToken);

    /// <summary>The next text message; null when the socket closed.</summary>
    Task<string?> ReceiveAsync(CancellationToken cancellationToken);
}

/// <summary><see cref="ClientWebSocket"/> with the <c>xi-api-key</c> header.</summary>
public sealed class ClientWebSocketTransport : IRealtimeTextTransport
{
    private readonly ClientWebSocket socket = new();

    private ClientWebSocketTransport()
    {
    }

    public static async Task<IRealtimeTextTransport> ConnectAsync(Uri url, string apiKey, CancellationToken cancellationToken)
    {
        var transport = new ClientWebSocketTransport();
        transport.socket.Options.SetRequestHeader("xi-api-key", apiKey);
        await transport.socket.ConnectAsync(url, cancellationToken).ConfigureAwait(false);
        return transport;
    }

    public Task SendAsync(string text, CancellationToken cancellationToken) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, cancellationToken);

    public async Task<string?> ReceiveAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            message.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return Encoding.UTF8.GetString(message.ToArray());
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (socket.State == WebSocketState.Open)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // Closing a dead socket.
        }

        socket.Dispose();
    }
}

// Port of: ElevenLabsRealtimeService (Diduny/Core/Providers/ElevenLabs/ElevenLabsRealtimeService.swift), dictation
// part: manual commits, Stop commits and waits for the answer. Not ported for P5 (meetings, P6): periodic commits,
// keepalive silence, reconnect after the session time limit or a drop.
/// <summary>
/// ElevenLabs live text with the user's key (spec 10 §8.5): <c>scribe_v2_realtime</c>, 16 kHz PCM. Committed text
/// only grows; a partial replaces the provisional tail. A server error or a drop ends the session (<see cref="Failed"/>);
/// committed text is kept.
/// </summary>
public sealed class ElevenLabsRealtimeTranscriber : ILiveTranscriber
{
    public const int SampleRate = 16_000;

    private readonly string apiKey;
    private readonly IReadOnlyList<string> languageHints;
    private readonly Func<Uri, string, CancellationToken, Task<IRealtimeTextTransport>> connect;
    private readonly object gate = new();
    private readonly List<byte[]> pendingAudio = [];
    private readonly CancellationTokenSource lifetime = new();
    private IRealtimeTextTransport? transport;
    private Task? receiveLoop;
    private Task sendChain = Task.CompletedTask;
    private string committed = string.Empty;
    private string provisional = string.Empty;
    private bool connected;
    private bool ended;
    private TaskCompletionSource? commitAnswer;

    public ElevenLabsRealtimeTranscriber(
        string apiKey,
        IReadOnlyList<string> languageHints,
        Func<Uri, string, CancellationToken, Task<IRealtimeTextTransport>>? connect = null)
    {
        this.apiKey = apiKey;
        this.languageHints = languageHints;
        this.connect = connect ?? ClientWebSocketTransport.ConnectAsync;
    }

    public event Action<string, string>? TextChanged;

    public event Action<EngineFailure>? Failed;

    /// <summary>The query: model, <c>pcm_16000</c>, manual commits, the first hint as <c>language_code</c>, the rest as
    /// <c>secondary_languages</c>; "auto" is dropped.</summary>
    public static Uri RequestUrl(IEnumerable<string> languageHints)
    {
        var query = new StringBuilder($"model_id={ElevenLabsProvider.RealtimeModelId}&audio_format=pcm_{SampleRate}&commit_strategy=manual");
        var languages = languageHints.Where(l => l.Length > 0 && !l.Equals("auto", StringComparison.OrdinalIgnoreCase)).ToList();
        for (var i = 0; i < languages.Count; i++)
        {
            query.Append(i == 0 ? "&language_code=" : "&secondary_languages=").Append(Uri.EscapeDataString(languages[i]));
        }

        return new UriBuilder(ElevenLabsProvider.RealtimeUrl) { Query = query.ToString() }.Uri;
    }

    /// <summary>Maps a server error <c>message_type</c>; null for other messages.</summary>
    public static ElevenLabsException? ErrorFor(string messageType) => messageType switch
    {
        "auth_error" => new(ElevenLabsErrorKind.InvalidKey),
        "quota_exceeded" => new(ElevenLabsErrorKind.QuotaExceeded),
        "unaccepted_terms" or "unaccepted_terms_error" => new(ElevenLabsErrorKind.TermsNotAccepted),
        "rate_limited" or "commit_throttled" or "queue_overflow" or "resource_exhausted" => new(ElevenLabsErrorKind.RateLimited),
        "session_time_limit_exceeded" or "input_error" or "invalid_request" or "chunk_size_exceeded"
            or "insufficient_audio_activity" or "transcriber_error" or "error" => new(ElevenLabsErrorKind.SessionEnded, messageType),
        _ => null,
    };

    public static string AudioFrame(ReadOnlySpan<byte> pcm16, bool commit)
    {
        // Sorted keys, as the Mac writes them.
        var payload = new JsonObject
        {
            ["audio_base_64"] = Convert.ToBase64String(pcm16),
            ["commit"] = commit,
            ["message_type"] = "input_audio_chunk",
            ["sample_rate"] = SampleRate,
        };
        return payload.ToJsonString();
    }

    public async Task StartAsync(EngineRequest request, CancellationToken cancellationToken)
    {
        IRealtimeTextTransport opened;
        string? first;
        try
        {
            opened = await connect(RequestUrl(languageHints), apiKey, cancellationToken).ConfigureAwait(false);
            first = await opened.ReceiveAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is WebSocketException or HttpRequestException or IOException)
        {
            throw new EngineFailureException(EngineFailure.NoInternet);
        }

        var type = MessageType(first);
        if (type != "session_started")
        {
            await opened.DisposeAsync().ConfigureAwait(false);
            var error = ErrorFor(type ?? string.Empty) ?? new ElevenLabsException(ElevenLabsErrorKind.InvalidResponse);
            Log.Transcription.Error($"ElevenLabs RT: start refused {Log.Public(type ?? "none")}");
            throw new EngineFailureException(error.Failure);
        }

        byte[][] buffered;
        lock (gate)
        {
            transport = opened;
            connected = true;
            buffered = [.. pendingAudio];
            pendingAudio.Clear();
        }

        Log.Transcription.Info($"ElevenLabs RT: session started, buffered={buffered.Length}");
        foreach (var chunk in buffered)
        {
            Send(AudioFrame(chunk, commit: false));
        }

        receiveLoop = Task.Run(() => ReceiveLoopAsync(opened), CancellationToken.None);
    }

    public void Append(ReadOnlyMemory<byte> pcm16)
    {
        if (pcm16.IsEmpty)
        {
            return;
        }

        lock (gate)
        {
            if (ended)
            {
                return;
            }

            if (!connected)
            {
                pendingAudio.Add(pcm16.ToArray());
                return;
            }
        }

        Send(AudioFrame(pcm16.Span, commit: false));
    }

    /// <summary>Commits the tail and waits up to <paramref name="tailCap"/> for its answer; returns the committed text.</summary>
    public async Task<string> FinishAsync(TimeSpan tailCap, CancellationToken cancellationToken)
    {
        TaskCompletionSource? answer = null;
        lock (gate)
        {
            if (connected && !ended)
            {
                answer = commitAnswer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        if (answer is not null)
        {
            Send(AudioFrame([], commit: true));
            await Task.WhenAny(answer.Task, Task.Delay(tailCap, cancellationToken)).ConfigureAwait(false);
        }

        await CloseAsync().ConfigureAwait(false);
        lock (gate)
        {
            // A partial that never got its commit stays as text (the Mac keeps the live text it showed).
            return provisional.Length == 0 ? committed : Join(committed, provisional);
        }
    }

    public Task CancelAsync() => CloseAsync();

    public async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
        lifetime.Dispose();
    }

    private void Send(string frame)
    {
        lock (gate)
        {
            var current = transport;
            if (current is null)
            {
                return;
            }

            sendChain = sendChain.ContinueWith(
                async _ =>
                {
                    try
                    {
                        await current.SendAsync(frame, lifetime.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException or IOException)
                    {
                        // The receive loop reports the drop.
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default).Unwrap();
        }
    }

    private async Task ReceiveLoopAsync(IRealtimeTextTransport socket)
    {
        try
        {
            while (await socket.ReceiveAsync(lifetime.Token).ConfigureAwait(false) is { } message)
            {
                Handle(message);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException or IOException)
        {
            // Treated as a drop below unless we closed it.
        }

        if (!lifetime.IsCancellationRequested)
        {
            Log.Transcription.Warning($"ElevenLabs RT: socket dropped");
            End(EngineFailure.NoInternet);
        }
    }

    private void Handle(string message)
    {
        string? type;
        string text;
        try
        {
            using var doc = JsonDocument.Parse(message);
            type = doc.RootElement.TryGetProperty("message_type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            text = doc.RootElement.TryGetProperty("text", out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() ?? string.Empty : string.Empty;
        }
        catch (JsonException)
        {
            return;
        }

        switch (type)
        {
            case "partial_transcript":
                if (text.Length == 0)
                {
                    return;
                }

                lock (gate)
                {
                    provisional = text;
                }

                RaiseText();
                break;
            case "committed_transcript":
                TaskCompletionSource? answer;
                lock (gate)
                {
                    provisional = string.Empty;
                    if (text.Length > 0)
                    {
                        committed = Join(committed, text);
                    }

                    answer = commitAnswer;
                    commitAnswer = null;
                }

                RaiseText();
                answer?.TrySetResult();
                break;
            default:
                if (ErrorFor(type ?? string.Empty) is { } error)
                {
                    Log.Transcription.Error($"ElevenLabs RT: server error {Log.Public(type)}");
                    End(error.Failure);
                }

                break;
        }
    }

    private void RaiseText()
    {
        string c, p;
        lock (gate)
        {
            (c, p) = (committed, provisional);
        }

        TextChanged?.Invoke(c, p);
    }

    private void End(EngineFailure failure)
    {
        TaskCompletionSource? answer;
        lock (gate)
        {
            if (ended)
            {
                return;
            }

            ended = true;
            connected = false;
            answer = commitAnswer;
        }

        answer?.TrySetResult();
        Failed?.Invoke(failure);
    }

    private async Task CloseAsync()
    {
        IRealtimeTextTransport? current;
        Task chain;
        lock (gate)
        {
            ended = true;
            connected = false;
            current = transport;
            transport = null;
            chain = sendChain;
        }

        await chain.ConfigureAwait(false);
        if (!lifetime.IsCancellationRequested)
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
        }

        if (current is not null)
        {
            await current.DisposeAsync().ConfigureAwait(false);
        }

        if (receiveLoop is { } loop)
        {
            await loop.ConfigureAwait(false);
        }
    }

    private static string Join(string a, string b) => a.Length == 0 ? b : a + " " + b;

    private static string? MessageType(string? message)
    {
        if (message is null)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(message);
            return doc.RootElement.TryGetProperty("message_type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
