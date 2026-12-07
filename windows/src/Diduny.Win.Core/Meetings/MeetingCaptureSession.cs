using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Meetings;

/// <summary>What <see cref="MeetingCaptureSession.StartAsync"/> started.</summary>
/// <param name="MicrophoneError">System + microphone, but the microphone did not start: the meeting records system
/// audio only. Null when the microphone records or was not asked for.</param>
public sealed record MeetingCaptureStarted(Guid RecordingId, string DirectoryPath, bool CapturesMicrophone, Exception? MicrophoneError);

/// <summary>What a stopped capture holds (spec 03 section 2.2 steps 6 to 8).</summary>
/// <param name="StitchedPath">All chunks joined; null when no chunk could be read.</param>
/// <param name="SkippedChunks">Chunks the stitch could not use. Above 0: the row goes to needsRecovery.</param>
public sealed record MeetingCaptureStopped(Guid RecordingId, string? StitchedPath, string TracksPath, long TotalFrames, int SkippedChunks, int ChunkCount);

// Port of: MeetingRecorderService (Diduny/Core/Services/MeetingRecorderService.swift) and the capture orchestration of
// SystemAudioCaptureService (start, stop, the sleep flush, status messages).
/// <summary>
/// One meeting capture: the sources (WASAPI loopback and mic through <see cref="IMeetingAudioSources"/>), the mixer and
/// the chunk writer on one <see cref="IMeetingWorkQueue"/>. Call Start/Stop/Cancel/Release from one thread; events
/// come on the capture threads or the queue.
/// </summary>
public sealed class MeetingCaptureSession
{
    /// <summary>The suspend handler's cap (spec 03 section 2.4).</summary>
    public static readonly TimeSpan SleepFlushCap = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan StopDrainTimeout = TimeSpan.FromSeconds(30);

    private readonly InProgressRecordingStore store;
    private readonly IMeetingAudioSources sources;
    private readonly IMeetingWorkQueue queue;
    private readonly IMonotonicClock clock;
    private readonly IWallClock wallClock;
    private readonly double chunkDurationSeconds;
    private IMeetingAudioSource? system;
    private IMeetingAudioSource? microphone;
    private volatile MeetingMixer? mixer;
    private volatile MeetingChunkWriter? writer;
    private volatile bool failed;

    public MeetingCaptureSession(
        InProgressRecordingStore store,
        IMeetingAudioSources sources,
        IMeetingWorkQueue queue,
        IMonotonicClock clock,
        IWallClock wallClock,
        double chunkDurationSeconds = MeetingChunkWriter.ChunkDurationSeconds)
    {
        this.store = store;
        this.sources = sources;
        this.queue = queue;
        this.clock = clock;
        this.wallClock = wallClock;
        this.chunkDurationSeconds = chunkDurationSeconds;
    }

    /// <summary>Each mixed block, on the queue, before it is written: the realtime socket and the silence VAD.</summary>
    public event Action<float[]>? MixedSamples;

    /// <summary>A source was lost, came back, or gave up (capture thread).</summary>
    public event Action<MeetingSourceKind, MeetingSourceStatus>? SourceStatusChanged;

    /// <summary>Informational: a source was silent for 5 s (no UI in v1).</summary>
    public event Action<MeetingSourceKind>? SourceSilent;

    /// <summary>The capture broke mid-meeting (system audio gone, chunk rotation failed). The folder stays.</summary>
    public event Action<Exception>? CaptureFailed;

    public bool IsRecording { get; private set; }

    public Guid? RecordingId { get; private set; }

    public string? DirectoryPath => writer?.DirectoryPath;

    /// <summary>Frames written so far.</summary>
    public long WrittenFrames => writer?.TotalFrames ?? 0;

    /// <summary>
    /// Spec 03 section 2.1 step 8: new UUID and folder, <c>chunk_001.wav</c> and <c>tracks.wav</c>, the manifest, then
    /// the microphone (when asked) and the loopback. A microphone that does not start leaves system audio only. Throws
    /// <see cref="IOException"/> when the files cannot be created, or the loopback start error.
    /// </summary>
    public async Task<MeetingCaptureStarted> StartAsync(
        MeetingAudioSource audioSource,
        string? preferredMicrophoneId,
        float micGain,
        float systemGain,
        CancellationToken cancellationToken,
        InProgressRecordingManifest.RecordingTypeKind type = InProgressRecordingManifest.RecordingTypeKind.Meeting) // P6 S2
    {
        if (IsRecording)
        {
            throw new InvalidOperationException("Already recording");
        }

        var recordingId = Guid.NewGuid();
        failed = false;
        MeetingChunkWriter chunkWriter;
        try
        {
            chunkWriter = new MeetingChunkWriter(store, recordingId, type, clock, wallClock, chunkDurationSeconds);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Audio.Error($"Meeting: could not create the in-progress files {Log.Error(ex)}");
            TryCleanup(recordingId);
            throw new IOException("Failed to create recording file", ex);
        }

        writer = chunkWriter;
        RecordingId = recordingId;
        Exception? micError = null;
        var captureMic = false;
        try
        {
            if (audioSource == MeetingAudioSource.SystemPlusMicrophone)
            {
                var mic = sources.CreateMicrophone(preferredMicrophoneId);
                Wire(mic, MeetingSourceKind.Microphone);
                try
                {
                    await mic.StartAsync(cancellationToken);
                    microphone = mic;
                    captureMic = true;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Spec 03 section 3.3: blocked or missing mic → system audio only, with the message.
                    micError = ex;
                    Log.Audio.Warning($"Meeting: microphone did not start, system audio only {Log.Error(ex)}");
                    mic.Dispose();
                }
            }

            var newMixer = new MeetingMixer(captureMic, micGain, systemGain, clock);
            newMixer.Output += block =>
            {
                MixedSamples?.Invoke(block.Mixed);
                writer?.Write(block);
            };
            newMixer.SourceSilent += kind => SourceSilent?.Invoke(kind);
            mixer = newMixer;

            var loopback = sources.CreateSystemAudio();
            Wire(loopback, MeetingSourceKind.System);
            system = loopback;
            await loopback.StartAsync(cancellationToken);
        }
        catch
        {
            await StopSourcesAsync();
            queue.Drain(StopDrainTimeout);
            CloseWriterQuietly();
            TryCleanup(recordingId);
            writer = null;
            mixer = null;
            RecordingId = null;
            throw;
        }

        IsRecording = true;
        Log.Audio.Info($"Meeting capture started (microphone={captureMic})");
        return new MeetingCaptureStarted(recordingId, chunkWriter.DirectoryPath, captureMic, micError);
    }

    /// <summary>Stop (spec 03 section 2.2 steps 6 to 8): stops the sources, flushes the mixer, closes the files,
    /// updates the manifest, then stitches into <c>stitched.wav</c>. The folder stays.</summary>
    public async Task<MeetingCaptureStopped> StopAsync()
    {
        var id = RecordingId ?? throw new InvalidOperationException("Not recording");
        await StopSourcesAsync();
        MeetingChunksClosed? closed = null;
        queue.Enqueue(() =>
        {
            mixer?.FlushRemaining();
            closed = writer?.Close();
        });
        queue.Drain(StopDrainTimeout);
        var directory = writer!.DirectoryPath;
        Reset();

        closed ??= new MeetingChunksClosed([], 0, Path.Combine(directory, InProgressRecordingStore.TracksFileName));
        var target = Path.Combine(directory, InProgressRecordingStore.StitchedFileName);
        var chunks = closed.ChunkPaths;
        try
        {
            var result = await Task.Run(() => MeetingChunkStitcher.Stitch(chunks, target));
            Log.Audio.Info($"Meeting stop: {result.AppendedChunkCount} chunks stitched, {result.SkippedChunks.Count} skipped");
            return new MeetingCaptureStopped(id, result.OutputPath, closed.TracksPath, result.TotalFrames, result.SkippedChunks.Count, chunks.Count);
        }
        catch (Exception ex) when (ex is MeetingChunkStitcher.StitchException or IOException or UnauthorizedAccessException)
        {
            Log.Audio.Error($"Meeting stop: stitch failed {Log.Error(ex)}");
            return new MeetingCaptureStopped(id, null, closed.TracksPath, closed.TotalFrames, Math.Max(chunks.Count, 1), chunks.Count);
        }
    }

    /// <summary>Cancel without saving: stops and deletes the in-progress folder.</summary>
    public async Task CancelAsync()
    {
        var id = RecordingId;
        await ReleaseForRecoveryAsync();
        if (id is { } recordingId)
        {
            TryCleanup(recordingId);
        }
    }

    /// <summary>Stops after a capture error, a sleep or a failed save, keeping every chunk. Returns the id.</summary>
    public async Task<Guid?> ReleaseForRecoveryAsync()
    {
        var id = RecordingId;
        if (id is null)
        {
            return null;
        }

        await StopSourcesAsync();
        queue.Enqueue(CloseWriterQuietly);
        queue.Drain(StopDrainTimeout);
        Reset();
        Log.Audio.Info($"Meeting capture released for recovery");
        return id;
    }

    /// <summary>
    /// Suspend (spec 03 section 2.4 steps 1 and 2), synchronous: the queued blocks are written, the current chunk and
    /// the tracks file close, the manifest gets <c>recordingInterruptedBySleep</c>. Waits at most
    /// <see cref="SleepFlushCap"/>. False when nothing records or the cap passed. Safe to call twice.
    /// </summary>
    public bool FlushForSleep()
    {
        if (writer is not { } current)
        {
            return false;
        }

        queue.Enqueue(() =>
        {
            try
            {
                current.FlushForSleep();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Audio.Error($"Meeting sleep flush failed: {Log.Error(ex)}");
            }
        });
        var done = queue.Drain(SleepFlushCap);
        Log.Audio.Info($"[Sleep] meeting chunk flushed: {done}");
        return done;
    }

    private void Wire(IMeetingAudioSource source, MeetingSourceKind kind)
    {
        source.Block += block => queue.Enqueue(() => Mix(kind, block.Samples));
        source.StatusChanged += status =>
        {
            SourceStatusChanged?.Invoke(kind, status);
            if (kind == MeetingSourceKind.System && status == MeetingSourceStatus.Unavailable)
            {
                Fail(new IOException("System audio unavailable"));
            }
        };
    }

    private void Mix(MeetingSourceKind kind, float[] samples)
    {
        if (failed || mixer is not { } current)
        {
            return;
        }

        try
        {
            if (kind == MeetingSourceKind.System)
            {
                current.AddSystem(samples);
            }
            else
            {
                current.AddMicrophone(samples);
            }
        }
        catch (IOException ex)
        {
            Fail(ex);
        }
    }

    private void Fail(Exception error)
    {
        if (failed)
        {
            return;
        }

        failed = true;
        Log.Audio.Error($"Meeting capture failed: {Log.Error(error)}");
        CaptureFailed?.Invoke(error);
    }

    private async Task StopSourcesAsync()
    {
        foreach (var source in new[] { system, microphone })
        {
            if (source is null)
            {
                continue;
            }

            try
            {
                await source.StopAsync();
            }
            catch (Exception ex)
            {
                Log.Audio.Warning($"Meeting source stop failed: {Log.Error(ex)}");
            }

            source.Dispose();
        }

        system = null;
        microphone = null;
    }

    private void CloseWriterQuietly()
    {
        try
        {
            writer?.Close();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Audio.Warning($"Meeting writer close failed: {Log.Error(ex)}");
        }
    }

    private void Reset()
    {
        writer = null;
        mixer = null;
        RecordingId = null;
        IsRecording = false;
    }

    private void TryCleanup(Guid recordingId)
    {
        try
        {
            store.Cleanup(recordingId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Audio.Warning($"Meeting in-progress cleanup failed: {Log.Error(ex)}");
        }
    }
}
