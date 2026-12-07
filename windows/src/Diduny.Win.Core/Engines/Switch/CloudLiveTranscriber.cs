using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Engines.Switch;

// Port of: RealtimeEngineSession over CloudRealtimeService (Diduny/App/AppDelegate+DictationEngineSwitch.swift,
// makeDictationEngineSession, the .didunyCloud case).
/// <summary>
/// Diduny Cloud as an <see cref="ILiveTranscriber"/>, over a new <see cref="IDictationRealtimeSession"/> (never the
/// session the recording started with), so a switch treats every engine alike. A voice translation keeps only the
/// tokens in the target language (<see cref="DictationSpanSink"/>). Events come on the socket's thread.
/// </summary>
public sealed class CloudLiveTranscriber : ILiveTranscriber
{
    private readonly IDictationRealtimeSession session;
    private readonly RealtimeSessionOptions options;
    private readonly DictationSpanSink sink;

    /// <param name="translatedInto">The voice translation's target; null for dictation.</param>
    public CloudLiveTranscriber(IDictationRealtimeSession session, RealtimeSessionOptions options, string? translatedInto)
    {
        this.session = session;
        this.options = options;
        sink = new DictationSpanSink(translatedInto);
        session.TokensReceived += OnTokens;
        session.StatusChanged += OnStatus;
    }

    public event Action<string, string>? TextChanged;

    public event Action<EngineFailure>? Failed;

    public Task StartAsync(EngineRequest request, CancellationToken cancellationToken) =>
        session.ConnectAsync(options).WaitAsync(cancellationToken);

    public void Append(ReadOnlyMemory<byte> pcm16) => session.SendAudio(pcm16.Span);

    public async Task<string> FinishAsync(TimeSpan tailCap, CancellationToken cancellationToken)
    {
        try
        {
            await session.FinalizeAsync(RealtimeFinalizeProfile.DictationFast).WaitAsync(tailCap, cancellationToken);
        }
        catch (TimeoutException)
        {
        }
        finally
        {
            await DisconnectAsync();
        }

        return sink.SpanText.Text;
    }

    public Task CancelAsync() => DisconnectAsync();

    public async ValueTask DisposeAsync() => await DisconnectAsync();

    private async Task DisconnectAsync()
    {
        session.TokensReceived -= OnTokens;
        session.StatusChanged -= OnStatus;
        await session.DisconnectAsync();
    }

    private void OnTokens(IReadOnlyList<RealtimeToken> tokens)
    {
        sink.Add(tokens);
        TextChanged?.Invoke(sink.FinalText, sink.ProvisionalText);
    }

    private void OnStatus(RealtimeConnectionStatus status)
    {
        if (status is RealtimeConnectionStatus.FailedStatus)
        {
            Failed?.Invoke(EngineFailure.NoInternet);
        }
    }
}
