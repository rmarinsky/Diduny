using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.Switch;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Meetings.Engine;

// Port of: RealtimeEngineSession (Diduny/App/MeetingEngineController.swift), the Diduny Cloud case.
/// <summary>
/// Diduny Cloud for a meeting: one <see cref="IMeetingRealtimeSession"/> with its own coalescer, so a switch treats
/// every engine alike. The client buffers audio until its socket is up, so the consumer is ready before the connect.
/// Windows rule (P3): a reconnect or a dropped pre-connect buffer means the server may have missed audio
/// (<see cref="MissedAudio"/>); the meeting then does not keep this session's text as the final transcript.
/// </summary>
public sealed class CloudMeetingLiveTranscriber : IEngineSession
{
    private readonly IMeetingRealtimeSession session;
    private readonly RealtimeSessionOptions options;
    private readonly RealtimeTokenCoalescer? coalescer;
    private MeetingSessionCallbacks? callbacks;
    private volatile bool hadDisconnect;
    private volatile bool connected;
    private int closed;

    /// <param name="coalesce">False for a Translate meeting (Mac <c>coalesce: translationPair == nil</c>): every batch
    /// goes on as it came.</param>
    public CloudMeetingLiveTranscriber(IMeetingRealtimeSession session, RealtimeSessionOptions options, IDelayScheduler scheduler, MeetingSessionCallbacks callbacks, bool coalesce = true)
    {
        this.session = session;
        this.options = options;
        this.callbacks = callbacks;
        coalescer = coalesce ? new RealtimeTokenCoalescer(scheduler, events => this.callbacks?.Tokens(events)) : null;
        session.TokensReceived += OnTokens;
        session.SegmentBoundaryReceived += OnBoundary;
        session.StatusChanged += OnStatus;
        AudioConsumer = pcm => session.SendAudio(pcm);
    }

    public Action<byte[]> AudioConsumer { get; }

    /// <summary>A reconnect, a failure or a dropped pre-connect buffer: frames may be missing on the server.</summary>
    public bool MissedAudio => hadDisconnect || session.DidDropAudio;

    public bool Connected => connected;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await session.ConnectAsync(options).WaitAsync(cancellationToken);
            connected = true;
            Log.Transcription.Info($"Meeting RT connected");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            hadDisconnect = true;
            Log.Transcription.Warning($"Meeting RT connection failed: {Log.Error(ex)}");
            throw;
        }
    }

    /// <summary>Finalize (profile safe), capped when <paramref name="cap"/> is set, then close and flush.</summary>
    public async Task<bool> FinishAsync(TimeSpan? cap)
    {
        var confirmed = false;
        try
        {
            if (connected)
            {
                var finalize = session.FinalizeAsync(RealtimeFinalizeProfile.Safe);
                var result = cap is { } limit ? await finalize.WaitAsync(limit) : await finalize;
                confirmed = result.DidReceiveFinishedSignal;
            }
        }
        catch (Exception ex) when (ex is TimeoutException or RealtimeTranscriptionException or InvalidOperationException or IOException)
        {
            Log.Transcription.Warning($"Meeting RT finish failed: {Log.Error(ex)}");
        }

        await CloseAsync(flush: true);
        Log.Transcription.Info($"Meeting RT stop: finished={confirmed}");
        return confirmed;
    }

    public Task CancelAsync() => CloseAsync(flush: false);

    private async Task CloseAsync(bool flush)
    {
        if (Interlocked.Exchange(ref closed, 1) == 1)
        {
            return;
        }

        try
        {
            await session.DisconnectAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or RealtimeTranscriptionException)
        {
            Log.Transcription.Warning($"Meeting RT disconnect failed: {Log.Error(ex)}");
        }

        session.TokensReceived -= OnTokens;
        session.SegmentBoundaryReceived -= OnBoundary;
        session.StatusChanged -= OnStatus;
        if (flush)
        {
            coalescer?.FlushNow();
        }

        callbacks = null;
    }

    private void OnTokens(IReadOnlyList<RealtimeToken> tokens)
    {
        if (coalescer is not null)
        {
            coalescer.Add(tokens);
        }
        else
        {
            callbacks?.Tokens([new CoalescedTranscriptEvent.Tokens(tokens)]);
        }
    }

    private void OnBoundary(RealtimeSegmentBoundary boundary)
    {
        if (coalescer is not null)
        {
            coalescer.AddBoundary(boundary);
        }
        else
        {
            callbacks?.Tokens([new CoalescedTranscriptEvent.SegmentBoundary(boundary)]);
        }
    }

    private void OnStatus(RealtimeConnectionStatus status)
    {
        if (status is RealtimeConnectionStatus.ReconnectingStatus or RealtimeConnectionStatus.FailedStatus)
        {
            hadDisconnect = true;
        }

        callbacks?.Status(status);
        if (status is RealtimeConnectionStatus.FailedStatus { Reason: RealtimeFailureReason.UsageLimit })
        {
            callbacks?.Error(RealtimeTranscriptionException.UsageLimit(null));
        }
    }
}

// Port of: RealtimeEngineSession over an own engine and WhisperEngineSession (Diduny/App/MeetingEngineController.swift).
/// <summary>
/// An <see cref="ILiveTranscriber"/> (ElevenLabs realtime, the Whisper preview) as a meeting session. Its committed
/// text grows; the new part becomes a final token, the provisional text a non-final one. A failure is a terminal drop
/// (<see cref="RealtimeFailureReason.EngineError"/>), so the meeting records on with that stretch after Stop.
/// </summary>
public sealed class LiveTranscriberSession : IEngineSession
{
    private readonly ILiveTranscriber transcriber;
    private readonly EngineRequest request;
    private readonly Lock gate = new();
    private MeetingSessionCallbacks? callbacks;
    private string committed = string.Empty;
    private int closed;

    public LiveTranscriberSession(ILiveTranscriber transcriber, EngineRequest request, MeetingSessionCallbacks callbacks)
    {
        this.transcriber = transcriber;
        this.request = request;
        this.callbacks = callbacks;
        transcriber.TextChanged += OnText;
        transcriber.Failed += OnFailed;
        AudioConsumer = pcm => transcriber.Append(pcm);
    }

    public Action<byte[]> AudioConsumer { get; }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await transcriber.StartAsync(request, cancellationToken);
        callbacks?.Status(RealtimeConnectionStatus.Connected);
    }

    public async Task<bool> FinishAsync(TimeSpan? cap)
    {
        var confirmed = true;
        try
        {
            var text = await transcriber.FinishAsync(cap ?? TimeSpan.FromSeconds(30), CancellationToken.None);
            OnText(text, string.Empty);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            confirmed = false;
            Log.Transcription.Warning($"Meeting live engine finish failed: {Log.Error(ex)}");
        }

        await CloseAsync(cancel: false);
        return confirmed;
    }

    public Task CancelAsync() => CloseAsync(cancel: true);

    private async Task CloseAsync(bool cancel)
    {
        if (Interlocked.Exchange(ref closed, 1) == 1)
        {
            return;
        }

        transcriber.TextChanged -= OnText;
        transcriber.Failed -= OnFailed;
        callbacks = null;
        if (cancel)
        {
            try
            {
                await transcriber.CancelAsync();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.Transcription.Warning($"Meeting live engine cancel failed: {Log.Error(ex)}");
            }
        }

        await transcriber.DisposeAsync();
    }

    /// <summary>The committed delta as one final token and the provisional text as a non-final one.</summary>
    public static IReadOnlyList<RealtimeToken> Tokens(string previousCommitted, string committedText, string provisionalText)
    {
        var tokens = new List<RealtimeToken>();
        var added = committedText.StartsWith(previousCommitted, StringComparison.Ordinal)
            ? committedText[previousCommitted.Length..]
            : committedText;
        if (added.Trim().Length > 0)
        {
            tokens.Add(new RealtimeToken(Spaced(previousCommitted, added), true, null, 0, 0));
        }

        tokens.Add(new RealtimeToken(provisionalText.Trim().Length > 0 ? Spaced(committedText, provisionalText) : string.Empty, false, null, 0, 0));
        return tokens;
    }

    private static string Spaced(string before, string text) =>
        before.Length > 0 && !char.IsWhiteSpace(before[^1]) && text.Length > 0 && !char.IsWhiteSpace(text[0]) ? " " + text : text;

    private void OnText(string committedText, string provisionalText)
    {
        IReadOnlyList<RealtimeToken> tokens;
        lock (gate)
        {
            tokens = Tokens(committed, committedText, provisionalText);
            committed = committedText;
        }

        callbacks?.Tokens([new CoalescedTranscriptEvent.Tokens(tokens)]);
    }

    private void OnFailed(EngineFailure failure)
    {
        Log.Transcription.Warning($"Meeting live engine failed: {Log.Public(failure)}");
        callbacks?.Status(RealtimeConnectionStatus.Failed(RealtimeFailureReason.EngineError));
    }
}
