using System.Net.WebSockets;
using System.Text;

namespace Diduny.Win.Core.Realtime;

/// <summary>One WebSocket connection, small enough for a fake in tests. Not thread-safe for concurrent sends:
/// <see cref="CloudRealtimeClient"/> sends from one loop.</summary>
public interface IRealtimeSocket : IAsyncDisposable
{
    /// <summary>Opens the socket. A refused upgrade throws <see cref="RealtimeUpgradeRefusedException"/>.</summary>
    Task ConnectAsync(Uri uri, IReadOnlyList<KeyValuePair<string, string>> headers, CancellationToken cancellationToken);

    Task SendTextAsync(string text, CancellationToken cancellationToken);

    Task SendBinaryAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);

    /// <summary>The next whole message, or a close frame. Throws when the connection drops.</summary>
    Task<RealtimeSocketFrame> ReceiveAsync(CancellationToken cancellationToken);

    /// <summary>Sends a close frame with <paramref name="closeCode"/>, best effort.</summary>
    Task CloseAsync(int closeCode, CancellationToken cancellationToken);
}

public enum RealtimeSocketFrameKind
{
    Text,
    Binary,
    Close,
}

public sealed record RealtimeSocketFrame(RealtimeSocketFrameKind Kind, string? Text = null, byte[]? Data = null, int? CloseStatus = null)
{
    public static RealtimeSocketFrame OfText(string text) => new(RealtimeSocketFrameKind.Text, Text: text);

    public static RealtimeSocketFrame OfBinary(byte[] data) => new(RealtimeSocketFrameKind.Binary, Data: data);

    public static RealtimeSocketFrame OfClose(int? closeStatus) => new(RealtimeSocketFrameKind.Close, CloseStatus: closeStatus);
}

/// <summary>The server answered the upgrade with an HTTP status instead of 101.</summary>
public sealed class RealtimeUpgradeRefusedException : Exception
{
    public RealtimeUpgradeRefusedException()
    {
    }

    public RealtimeUpgradeRefusedException(string message)
        : base(message)
    {
    }

    public RealtimeUpgradeRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public RealtimeUpgradeRefusedException(int statusCode, Exception? innerException = null)
        : base($"WebSocket upgrade refused with HTTP {statusCode}", innerException)
    {
        StatusCode = statusCode;
    }

    public int StatusCode { get; }
}

/// <summary>The production socket. <see cref="ClientWebSocketOptions.KeepAliveInterval"/> sends the 30 s ping.</summary>
public sealed class ClientWebSocketRealtimeSocket : IRealtimeSocket
{
    private readonly ClientWebSocket socket = new();

    public async Task ConnectAsync(Uri uri, IReadOnlyList<KeyValuePair<string, string>> headers, CancellationToken cancellationToken)
    {
        foreach (var (name, value) in headers)
        {
            socket.Options.SetRequestHeader(name, value);
        }

        socket.Options.KeepAliveInterval = CloudRealtimeClient.PingInterval;
        socket.Options.CollectHttpResponseDetails = true;
        try
        {
            await socket.ConnectAsync(uri, cancellationToken);
        }
        catch (WebSocketException exception) when (socket.HttpStatusCode != 0 && (int)socket.HttpStatusCode != 101)
        {
            throw new RealtimeUpgradeRefusedException((int)socket.HttpStatusCode, exception);
        }
    }

    public Task SendTextAsync(string text, CancellationToken cancellationToken) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, endOfMessage: true, cancellationToken);

    public Task SendBinaryAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) =>
        socket.SendAsync(data, WebSocketMessageType.Binary, endOfMessage: true, cancellationToken).AsTask();

    public async Task<RealtimeSocketFrame> ReceiveAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return RealtimeSocketFrame.OfClose(socket.CloseStatus is { } status ? (int)status : null);
            }

            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage)
            {
                continue;
            }

            var bytes = message.ToArray();
            return result.MessageType == WebSocketMessageType.Text
                ? RealtimeSocketFrame.OfText(Encoding.UTF8.GetString(bytes))
                : RealtimeSocketFrame.OfBinary(bytes);
        }
    }

    public async Task CloseAsync(int closeCode, CancellationToken cancellationToken)
    {
        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            await socket.CloseOutputAsync((WebSocketCloseStatus)closeCode, null, cancellationToken);
        }
    }

    public ValueTask DisposeAsync()
    {
        socket.Dispose();
        return ValueTask.CompletedTask;
    }
}
