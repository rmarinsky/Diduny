using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Meetings;

/// <summary>What a closed recording holds (Swift <c>lastRecordingStats</c> plus the chunk list).</summary>
public sealed record MeetingChunksClosed(IReadOnlyList<string> ChunkPaths, long TotalFrames, string TracksPath);

// Port of: the file side of SystemAudioCaptureService (writeSamples, appendTracks, rotateChunkIfNeededOnFileWriteQueue,
// synchronousFlushForSleep) and the manifest side of MeetingRecorderService (initial manifest, handleChunkRotated,
// the last-chunk update in stopRecording) (Diduny/Core/Services/*.swift).
/// <summary>
/// Writes the mixed blocks to 16 kHz mono 16-bit chunks in <c>InProgressRecordings\&lt;uuid&gt;\</c>, rotated every
/// 300 s of wall time, and the 2-channel <c>tracks.wav</c>. Patches headers and flushes to disk every 30 s. Keeps
/// <c>manifest.json</c> current; a failed manifest write is logged and the recording goes on.
/// Not thread-safe: call from the writer queue.
/// </summary>
public sealed class MeetingChunkWriter
{
    public const double ChunkDurationSeconds = 300;
    public const double FlushIntervalSeconds = 30;

    private readonly InProgressRecordingStore store;
    private readonly IMonotonicClock clock;
    private readonly IWallClock wallClock;
    private readonly double chunkDurationSeconds;
    private readonly List<string> chunkPaths = [];
    private InProgressRecordingManifest manifest;
    private Pcm16WavFile? chunk;
    private MeetingTracksWriter? tracks;
    private double chunkStartedAt;
    private double lastFlushAt;
    private long totalFrames;

    /// <summary>Creates the folder, opens <c>chunk_001.wav</c> and <c>tracks.wav</c>, writes the first manifest.
    /// Throws when the files cannot be created.</summary>
    public MeetingChunkWriter(
        InProgressRecordingStore store,
        Guid recordingId,
        InProgressRecordingManifest.RecordingTypeKind type,
        IMonotonicClock clock,
        IWallClock wallClock,
        double chunkDurationSeconds = ChunkDurationSeconds)
    {
        this.store = store;
        this.clock = clock;
        this.wallClock = wallClock;
        this.chunkDurationSeconds = chunkDurationSeconds;
        RecordingId = recordingId;
        var directory = store.DirectoryPath(recordingId);
        DirectoryPath = directory;
        OpenChunk(1);
        try
        {
            tracks = new MeetingTracksWriter(Path.Combine(directory, InProgressRecordingStore.TracksFileName));
        }
        catch
        {
            chunk?.Close();
            throw;
        }

        lastFlushAt = clock.Now;
        var now = wallClock.UtcNow;
        manifest = new InProgressRecordingManifest
        {
            Id = recordingId,
            SchemaVersion = InProgressRecordingManifest.CurrentSchemaVersion,
            Type = type,
            StartedAt = now,
            AudioConfig = InProgressRecordingManifest.AudioConfigInfo.MeetingChunks,
            Chunks = [NewEntry(1)],
            LastWriteAt = now,
            RecordingInterruptedBySleep = false,
        };
        WriteManifest();
    }

    /// <summary>The chunk index was rotated to (closed index, new index).</summary>
    public event Action<int, int>? ChunkRotated;

    public Guid RecordingId { get; }

    public string DirectoryPath { get; }

    public int CurrentChunkIndex { get; private set; }

    public long TotalFrames => totalFrames;

    public bool IsOpen => chunk is not null;

    public InProgressRecordingManifest Manifest => manifest;

    /// <summary>Writes one block. Throws <see cref="IOException"/> when the next chunk cannot be opened (rotation
    /// failure: a capture error; the closed chunks stay).</summary>
    public void Write(MeetingMixedBlock block)
    {
        if (chunk is null)
        {
            return;
        }

        var pcm = new short[block.Mixed.Length];
        for (var i = 0; i < pcm.Length; i++)
        {
            pcm[i] = MeetingWav.ToInt16(block.Mixed[i]);
        }

        chunk.Append(pcm);
        totalFrames += pcm.Length;
        tracks?.Append(block.TrackMic, block.TrackSystem);

        if (clock.Now - lastFlushAt >= FlushIntervalSeconds)
        {
            lastFlushAt = clock.Now;
            chunk.PatchHeader();
            tracks?.PatchHeader();
        }

        if (block.AllowRotation)
        {
            RotateIfNeeded();
        }
    }

    /// <summary>Normal stop: closes the current chunk and the tracks file, marks the last chunk closed.</summary>
    public MeetingChunksClosed Close()
    {
        CloseCurrentChunk(interruptedBySleep: false);
        return new MeetingChunksClosed([.. chunkPaths], totalFrames, Path.Combine(DirectoryPath, InProgressRecordingStore.TracksFileName));
    }

    /// <summary>
    /// Sleep (spec 03 section 2.4): closes the current chunk and the tracks file now and writes the manifest with
    /// <c>recordingInterruptedBySleep</c>. Idempotent. The last chunk's <c>closedAt</c> stays null when its close failed.
    /// </summary>
    public void FlushForSleep() => CloseCurrentChunk(interruptedBySleep: true);

    private void CloseCurrentChunk(bool interruptedBySleep)
    {
        var closedOk = true;
        var current = chunk;
        chunk = null;
        if (current is not null)
        {
            try
            {
                current.Close();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                closedOk = false;
                Log.Audio.Error($"Meeting chunk close failed: {Log.Error(ex)}");
            }
        }

        try
        {
            tracks?.Close();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Audio.Error($"Meeting tracks close failed: {Log.Error(ex)}");
        }

        tracks = null;
        if (current is null && !(interruptedBySleep && !manifest.RecordingInterruptedBySleep))
        {
            return;
        }

        var now = wallClock.UtcNow;
        var entries = manifest.Chunks.ToList();
        if (current is not null && entries.Count > 0)
        {
            entries[^1] = entries[^1] with
            {
                ClosedAt = closedOk ? now : null,
                ByteCount = FileSize(current.Path),
                DurationSeconds = (double)current.Frames / MeetingWav.SampleRate,
            };
        }

        manifest = manifest with
        {
            Chunks = entries,
            LastWriteAt = now,
            RecordingInterruptedBySleep = manifest.RecordingInterruptedBySleep || interruptedBySleep,
        };
        WriteManifest();
    }

    private void RotateIfNeeded()
    {
        if (chunk is null || clock.Now - chunkStartedAt < chunkDurationSeconds)
        {
            return;
        }

        var closed = chunk;
        var closedIndex = CurrentChunkIndex;
        chunk = null;
        closed.Close();
        var closedAt = wallClock.UtcNow;
        var newIndex = closedIndex + 1;
        try
        {
            OpenChunk(newIndex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Audio.Error($"[ChunkRotate] failed to open chunk {newIndex}: {Log.Error(ex)}");
            throw new IOException("Chunk rotation failed", ex);
        }

        Log.Audio.Info($"[ChunkRotate] closed chunk {closedIndex} ({closed.DataBytes} B); opened chunk {newIndex}");
        var entries = manifest.Chunks.ToList();
        var closedEntry = entries.FindIndex(e => e.Index == closedIndex);
        if (closedEntry >= 0)
        {
            entries[closedEntry] = entries[closedEntry] with
            {
                ClosedAt = closedAt,
                ByteCount = FileSize(closed.Path),
                DurationSeconds = (double)closed.Frames / MeetingWav.SampleRate,
            };
        }

        if (!entries.Any(e => e.Index == newIndex))
        {
            entries.Add(NewEntry(newIndex));
        }

        manifest = manifest with { Chunks = entries, LastWriteAt = closedAt };
        WriteManifest();
        ChunkRotated?.Invoke(closedIndex, newIndex);
    }

    private void OpenChunk(int index)
    {
        var path = Path.Combine(DirectoryPath, InProgressRecordingStore.ChunkFileName(index));
        chunk = new Pcm16WavFile(path, 1);
        chunkPaths.Add(path);
        CurrentChunkIndex = index;
        chunkStartedAt = clock.Now;
    }

    private void WriteManifest()
    {
        try
        {
            store.WriteManifest(manifest, RecordingId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Audio.Warning($"Meeting manifest write failed: {Log.Error(ex)}");
        }
    }

    private static InProgressRecordingManifest.ChunkEntry NewEntry(int index) => new()
    {
        Index = index,
        Filename = InProgressRecordingStore.ChunkFileName(index),
        ByteCount = 0,
        DurationSeconds = 0,
    };

    private static long FileSize(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
