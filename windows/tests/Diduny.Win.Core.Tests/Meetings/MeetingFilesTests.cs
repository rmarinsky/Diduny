using System.Text;
using System.Text.Json;
using Diduny.Win.Core.Audio;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Tests.Library;

namespace Diduny.Win.Core.Tests.Meetings;

// Port of: MeetingChunkStitcherTests (DidunyTests/MeetingChunkStitcherTests.swift), InProgressRecordingStoreTests
// (store part, DidunyTests/InProgressRecordingStoreTests.swift), the tracks tests of SpeakerLabelsTests
// (test_tracksFile_headerIsRepairedWhenNeverClosed, test_tracksUndoMixGainSoChannelsCompareRealLevels).
// Skipped: testRepairRefusesAFileOverFourGiBWithAClearError (writes a 4 GiB file on NTFS, which is not sparse by
// default); MeetingTracksReader tests (speaker labels are P6).
// Plus the Windows mixer, chunk writer and capture session rules of spec 03 section 3.4.
public sealed class MeetingFilesTests : LibraryTestBase
{
    private string Dir => Path.Combine(Root, "chunks");

    private string Chunk(string name, double seconds) => MeetingAudio.WriteChunk(Path.Combine(Dir, name), seconds);

    // MARK: - Stitcher: interrupted chunks

    [Fact]
    public void Repaired_copy_restores_audio_of_a_killed_chunk_and_leaves_the_source_alone()
    {
        var chunk = Chunk("chunk_001.wav", 2);
        MeetingAudio.ZeroDataSize(chunk);
        File.AppendAllBytes(chunk, [0]); // a killed writer can stop mid-sample
        var original = File.ReadAllBytes(chunk);
        Assert.Equal(0, MeetingWav.FrameCount(chunk));

        var copy = Path.Combine(Dir, "repaired.wav");
        Assert.True(MeetingChunkStitcher.WriteRepairedCopy(chunk, copy));

        Assert.Equal(32000, MeetingWav.FrameCount(copy));
        Assert.Equal(original, File.ReadAllBytes(chunk));
    }

    [Fact]
    public void Repaired_copy_leaves_a_closed_wav_with_chunks_after_data_alone()
    {
        var chunk = Chunk("tail.wav", 1);
        File.AppendAllBytes(chunk, [.. "LIST"u8.ToArray(), 4, 0, 0, 0, .. "INFO"u8.ToArray()]);
        var copy = Path.Combine(Dir, "repaired.wav");
        Assert.False(MeetingChunkStitcher.WriteRepairedCopy(chunk, copy));
        Assert.False(File.Exists(copy));
    }

    [Fact]
    public void Repaired_copy_fixes_a_declared_size_beyond_the_file()
    {
        var chunk = Chunk("over.wav", 1);
        var bytes = File.ReadAllBytes(chunk);
        bytes[40] = 0xFF;
        bytes[41] = 0xFF;
        bytes[42] = 0xFF;
        bytes[43] = 0x7F;
        File.WriteAllBytes(chunk, bytes);

        var copy = Path.Combine(Dir, "repaired.wav");
        Assert.True(MeetingChunkStitcher.WriteRepairedCopy(chunk, copy));
        Assert.Equal(16000, MeetingWav.FrameCount(copy));
    }

    [Fact]
    public void Windows_repaired_copy_keeps_audio_written_after_the_last_header_patch()
    {
        // The writer patched the header at 1 s; the process died at 2 s.
        var chunk = Chunk("stale.wav", 2);
        var bytes = File.ReadAllBytes(chunk);
        BitConverter.GetBytes(32000u).CopyTo(bytes, 40);
        File.WriteAllBytes(chunk, bytes);

        var copy = Path.Combine(Dir, "repaired.wav");
        Assert.True(MeetingChunkStitcher.WriteRepairedCopy(chunk, copy));
        Assert.Equal(32000, MeetingWav.FrameCount(copy));
    }

    [Fact]
    public void Has_no_audio_only_for_files_without_audio_bytes()
    {
        Directory.CreateDirectory(Dir);
        var empty = Path.Combine(Dir, "empty.wav");
        File.WriteAllBytes(empty, []);
        Assert.True(MeetingChunkStitcher.HasNoAudio(empty));
        var headerOnly = Path.Combine(Dir, "header.wav");
        File.WriteAllBytes(headerOnly, MeetingWav.Header(0, 1));
        Assert.True(MeetingChunkStitcher.HasNoAudio(headerOnly));
        var garbage = Path.Combine(Dir, "garbage.wav");
        File.WriteAllText(garbage, "not audio");
        Assert.False(MeetingChunkStitcher.HasNoAudio(garbage));
        Assert.False(MeetingChunkStitcher.HasNoAudio(Chunk("real.wav", 1)));
    }

    [Fact]
    public void Repaired_copy_ignores_properly_closed_and_non_wav_files()
    {
        var copy = Path.Combine(Dir, "repaired.wav");
        Assert.False(MeetingChunkStitcher.WriteRepairedCopy(Chunk("closed.wav", 1), copy));
        var garbage = Path.Combine(Dir, "garbage.wav");
        File.WriteAllText(garbage, "not audio");
        Assert.False(MeetingChunkStitcher.WriteRepairedCopy(garbage, copy));
        Assert.False(File.Exists(copy));
    }

    // MARK: - Stitcher: stitch

    [Fact]
    public void Stitch_empty_list_throws()
    {
        var error = Assert.Throws<MeetingChunkStitcher.StitchException>(() => MeetingChunkStitcher.Stitch([], Path.Combine(Root, "out.wav")));
        Assert.Equal(MeetingChunkStitcher.StitchErrorKind.NoChunks, error.Kind);
    }

    [Fact]
    public void Stitch_single_chunk_copies_and_returns_duration()
    {
        var output = Path.Combine(Root, "out.wav");
        var result = MeetingChunkStitcher.Stitch([Chunk("a.wav", 2)], output);
        Assert.Equal(2, result.TotalDurationSeconds, 3);
        Assert.Empty(result.SkippedChunks);
        Assert.Equal(1, result.AppendedChunkCount);
        Assert.Equal(32000, MeetingWav.FrameCount(output));
    }

    [Fact]
    public void Stitch_single_empty_chunk_throws_all_unreadable()
    {
        Directory.CreateDirectory(Dir);
        var empty = Path.Combine(Dir, "empty.wav");
        File.WriteAllBytes(empty, []);
        var error = Assert.Throws<MeetingChunkStitcher.StitchException>(() => MeetingChunkStitcher.Stitch([empty], Path.Combine(Root, "out.wav")));
        Assert.Equal(MeetingChunkStitcher.StitchErrorKind.AllChunksUnreadable, error.Kind);
    }

    [Fact]
    public void Stitch_three_chunks_duration_is_the_sum()
    {
        var output = Path.Combine(Root, "out.wav");
        var result = MeetingChunkStitcher.Stitch([Chunk("1.wav", 1), Chunk("2.wav", 2), Chunk("3.wav", 0.5)], output);
        Assert.Equal(3.5, result.TotalDurationSeconds, 3);
        Assert.Equal(3, result.AppendedChunkCount);
        Assert.Equal(56000, MeetingWav.FrameCount(output));
        Assert.Equal(56000, result.TotalFrames);
    }

    [Fact]
    public void Stitch_skips_an_empty_chunk()
    {
        Directory.CreateDirectory(Dir);
        var empty = Path.Combine(Dir, "2.wav");
        File.WriteAllBytes(empty, []);
        var result = MeetingChunkStitcher.Stitch([Chunk("1.wav", 1), empty, Chunk("3.wav", 1)], Path.Combine(Root, "out.wav"));
        Assert.Equal([2], result.SkippedChunks);
        Assert.Equal(2, result.TotalDurationSeconds, 3);
    }

    [Fact]
    public void Stitch_all_chunks_empty_throws_all_unreadable()
    {
        Directory.CreateDirectory(Dir);
        var a = Path.Combine(Dir, "a.wav");
        var b = Path.Combine(Dir, "b.wav");
        File.WriteAllBytes(a, []);
        File.WriteAllBytes(b, []);
        var error = Assert.Throws<MeetingChunkStitcher.StitchException>(() => MeetingChunkStitcher.Stitch([a, b], Path.Combine(Root, "out.wav")));
        Assert.Equal(MeetingChunkStitcher.StitchErrorKind.AllChunksUnreadable, error.Kind);
    }

    [Fact]
    public void Stitch_leading_empty_chunk_skipped_first_readable_defines_the_format()
    {
        Directory.CreateDirectory(Dir);
        var empty = Path.Combine(Dir, "1.wav");
        File.WriteAllBytes(empty, []);
        var other = MeetingAudio.WriteChunk(Path.Combine(Dir, "3.wav"), 1, sampleRate: 8000);
        var result = MeetingChunkStitcher.Stitch([empty, Chunk("2.wav", 1), other], Path.Combine(Root, "out.wav"));
        Assert.Equal([1, 3], result.SkippedChunks);
        Assert.Equal(1, result.AppendedChunkCount);
    }

    // MARK: - Tracks

    [Fact]
    public void Tracks_file_header_is_repaired_when_never_closed()
    {
        var path = Path.Combine(Root, "tracks.wav");
        var writer = new MeetingTracksWriter(path);
        writer.Append(Enumerable.Repeat(0.1f, 1600).ToArray(), []);
        writer.Close();
        var bytes = File.ReadAllBytes(path);
        Array.Clear(bytes, 40, 4); // crash: size fields still say 0
        File.WriteAllBytes(path, [.. bytes, 1]); // and half a frame

        Assert.True(MeetingTracksWriter.RepairHeader(path));
        var (_, layout) = MeetingWav.ReadLayout(path);
        Assert.Equal(2, layout!.Channels);
        Assert.Equal(1600, MeetingWav.FrameCount(path));
    }

    [Fact]
    public void Tracks_channels_are_mic_then_system_and_a_short_side_is_silence()
    {
        var path = Path.Combine(Root, "tracks.wav");
        var writer = new MeetingTracksWriter(path);
        writer.Append([0.5f, 0.5f], [-0.5f]);
        writer.Close();
        var data = File.ReadAllBytes(path).AsSpan(44);
        Assert.Equal(MeetingWav.ToInt16(0.5f), BitConverter.ToInt16(data[..2]));
        Assert.Equal(MeetingWav.ToInt16(-0.5f), BitConverter.ToInt16(data[2..4]));
        Assert.Equal(0, BitConverter.ToInt16(data[6..8]));
        Assert.Equal(2, MeetingWav.FrameCount(path));
    }

    [Fact]
    public void Tracks_undo_the_mix_gain_so_channels_compare_real_levels()
    {
        var undone = MeetingMixer.Ungained([0.03f, -0.3f], 0.3f);
        Assert.Equal(0.1f, undone[0], 4);
        Assert.Equal(-1f, undone[1], 4);
        Assert.Equal([0.5f], MeetingMixer.Ungained([0.5f], 0));
    }

    [Fact]
    public void Two_channel_tracks_compress_to_flac_with_the_same_frames()
    {
        var path = Path.Combine(Root, "tracks.wav");
        var writer = new MeetingTracksWriter(path);
        writer.Append(MeetingAudio.Tone(20000), []);
        writer.Close();
        var flac = Path.Combine(Root, "tracks.flac");
        FlacWriter.EncodeWav(path, flac);
        Assert.Equal(20000, FlacWriter.ReadTotalSamples(flac));
    }

    // MARK: - Store and manifest

    private InProgressRecordingStore Store => new(Paths.InProgressRecordingsDirectory);

    private static InProgressRecordingManifest Manifest(Guid id) => new()
    {
        Id = id,
        SchemaVersion = 1,
        Type = InProgressRecordingManifest.RecordingTypeKind.Meeting,
        StartedAt = MeetingTestClock.Start,
        AudioConfig = InProgressRecordingManifest.AudioConfigInfo.MeetingChunks,
        Chunks = [new() { Index = 1, Filename = "chunk_001.wav", ByteCount = 0, DurationSeconds = 0 }],
        LastWriteAt = MeetingTestClock.Start,
        RecordingInterruptedBySleep = false,
    };

    [Fact]
    public void Chunk_path_creates_the_uppercase_uuid_folder()
    {
        var id = Guid.NewGuid();
        var path = Store.ChunkPath(id, 12);
        Assert.Equal("chunk_012.wav", Path.GetFileName(path));
        Assert.True(Directory.Exists(Path.Combine(Paths.InProgressRecordingsDirectory, id.ToString("D").ToUpperInvariant())));
    }

    [Fact]
    public void Write_manifest_round_trips_and_leaves_no_temp_file()
    {
        var id = Guid.NewGuid();
        var manifest = Manifest(id);
        Store.WriteManifest(manifest, id);
        var read = Store.ReadManifest(id)!;
        Assert.Equal(manifest with { Chunks = read.Chunks }, read);
        Assert.Equal(manifest.Chunks, read.Chunks);
        Assert.Equal([InProgressRecordingStore.ManifestFileName], Directory.GetFiles(Store.DirectoryPath(id)).Select(Path.GetFileName));
        var text = File.ReadAllText(Path.Combine(Store.DirectoryPath(id), "manifest.json"));
        Assert.Contains("\n", text, StringComparison.Ordinal);
        Assert.True(text.IndexOf("\"audioConfig\"", StringComparison.Ordinal) < text.IndexOf("\"type\"", StringComparison.Ordinal));
    }

    [Fact]
    public void Read_manifest_of_a_missing_id_returns_null_and_a_damaged_one_throws()
    {
        Assert.Null(Store.ReadManifest(Guid.NewGuid()));
        var id = Guid.NewGuid();
        File.WriteAllText(Path.Combine(Store.DirectoryPath(id), "manifest.json"), "{ broken");
        Assert.ThrowsAny<JsonException>(() => Store.ReadManifest(id));
    }

    [Fact]
    public void Cleanup_removes_the_folder_and_listing_ignores_non_uuid_names()
    {
        var id = Guid.NewGuid();
        Store.DirectoryPath(id);
        Directory.CreateDirectory(Path.Combine(Paths.InProgressRecordingsDirectory, ".x.deleting-1"));
        Assert.Equal([id], Store.AllInProgressRecordingIds());
        Store.Cleanup(id);
        Assert.Empty(Store.AllInProgressRecordingIds());
    }

    [Fact]
    public void Manifest_fixture_decodes_and_encodes_to_the_same_json()
    {
        var json = File.ReadAllText(Fixture("in_progress_manifest.example.json"));
        var manifest = JsonSerializer.Deserialize<InProgressRecordingManifest>(json, Diduny.Win.Core.Library.LibraryJson.Options)!;
        Assert.Equal(3, manifest.Chunks.Count);
        Assert.Null(manifest.Chunks[2].ClosedAt);
        var id = manifest.Id;
        Store.WriteManifest(manifest, id);
        JsonAssert.Equivalent(json, File.ReadAllText(Path.Combine(Store.DirectoryPath(id), "manifest.json")));
    }

    // MARK: - Mixer

    private readonly MeetingTestClock clock = new();

    [Fact]
    public void Mixer_applies_gain_clips_and_mixes_the_overlap()
    {
        var mixer = new MeetingMixer(captureMicrophone: true, micGain: 2f, systemGain: 0.5f, clock);
        var blocks = new List<MeetingMixedBlock>();
        mixer.Output += blocks.Add;
        mixer.AddSystem([0.4f, 0.4f, 0.4f]);
        Assert.Empty(blocks);
        mixer.AddMicrophone([0.3f, 0.9f]);
        var block = Assert.Single(blocks);
        Assert.Equal([0.2f + 0.6f, 1f], block.Mixed, (a, b) => Math.Abs(a - b) < 1e-5);
        Assert.Equal([0.3f, 0.5f], block.TrackMic, (a, b) => Math.Abs(a - b) < 1e-5); // 0.9 × 2 clipped to 1, / 2
        Assert.Equal([0.4f, 0.4f], block.TrackSystem, (a, b) => Math.Abs(a - b) < 1e-5);

        mixer.FlushRemaining();
        Assert.Equal(2, blocks.Count);
        Assert.False(blocks[1].AllowRotation);
        Assert.Single(blocks[1].Mixed);
    }

    [Fact]
    public void Mixer_flushes_a_single_source_above_8000_frames()
    {
        var mixer = new MeetingMixer(captureMicrophone: true, micGain: 1f, systemGain: 0.3f, clock);
        var blocks = new List<MeetingMixedBlock>();
        mixer.Output += blocks.Add;
        mixer.AddSystem(MeetingAudio.Tone(8000));
        Assert.Empty(blocks);
        mixer.AddSystem(MeetingAudio.Tone(1));
        var block = Assert.Single(blocks);
        Assert.Equal(8001, block.Mixed.Length);
        Assert.Empty(block.TrackMic);
    }

    [Fact]
    public void System_only_passes_samples_through_without_gain()
    {
        var mixer = new MeetingMixer(captureMicrophone: false, micGain: 1f, systemGain: 0.3f, clock);
        var blocks = new List<MeetingMixedBlock>();
        mixer.Output += blocks.Add;
        float[] samples = [0.5f, -0.5f];
        mixer.AddSystem(samples);
        mixer.AddMicrophone([0.9f]);
        var block = Assert.Single(blocks);
        Assert.Equal(samples, block.Mixed);
        Assert.Equal(samples, block.TrackSystem);
    }

    [Fact]
    public void Silence_event_fires_once_per_source_after_5_seconds()
    {
        var mixer = new MeetingMixer(captureMicrophone: true, micGain: 1f, systemGain: 1f, clock);
        var silent = new List<MeetingSourceKind>();
        mixer.SourceSilent += silent.Add;
        for (var i = 0; i < 60; i++)
        {
            clock.Advance(0.1);
            mixer.AddSystem(MeetingAudio.Silence());
            mixer.AddMicrophone(MeetingAudio.Tone());
        }

        Assert.Equal([MeetingSourceKind.System], silent);
        mixer.AddSystem(MeetingAudio.Tone());
        for (var i = 0; i < 60; i++)
        {
            clock.Advance(0.1);
            mixer.AddSystem(MeetingAudio.Silence(16));
        }

        Assert.Equal([MeetingSourceKind.System, MeetingSourceKind.System], silent);
    }

    // MARK: - Chunk writer and capture session

    private MeetingChunkWriter NewWriter(Guid id) =>
        new(Store, id, InProgressRecordingManifest.RecordingTypeKind.Meeting, clock, clock);

    private void WriteSeconds(MeetingChunkWriter writer, double seconds)
    {
        for (var i = 0; i < seconds * 10; i++)
        {
            clock.Advance(0.1);
            writer.Write(new MeetingMixedBlock(MeetingAudio.Tone(), [], MeetingAudio.Tone()));
        }
    }

    [Fact]
    public void Writer_rotates_every_300_seconds_and_keeps_the_manifest_current()
    {
        var id = Guid.NewGuid();
        var writer = NewWriter(id);
        var first = Store.ReadManifest(id)!;
        Assert.Equal(MeetingTestClock.Start, first.StartedAt);
        Assert.Single(first.Chunks);

        WriteSeconds(writer, 301);
        Assert.Equal(2, writer.CurrentChunkIndex);
        var rotated = Store.ReadManifest(id)!;
        Assert.Equal(2, rotated.Chunks.Count);
        Assert.NotNull(rotated.Chunks[0].ClosedAt);
        Assert.InRange(rotated.Chunks[0].DurationSeconds, 300, 300.2); // rotation lands on the next 100 ms block
        Assert.Equal((long)Math.Round(rotated.Chunks[0].DurationSeconds * 16000) * 2 + 44, rotated.Chunks[0].ByteCount);
        Assert.Null(rotated.Chunks[1].ClosedAt);

        var closed = writer.Close();
        Assert.Equal(2, closed.ChunkPaths.Count);
        var final = Store.ReadManifest(id)!;
        Assert.NotNull(final.Chunks[1].ClosedAt);
        Assert.InRange(final.Chunks[1].DurationSeconds, 0.8, 1);
        Assert.Equal(301 * 16000, MeetingWav.FrameCount(Path.Combine(Store.DirectoryPath(id), InProgressRecordingStore.TracksFileName)));
    }

    [Fact]
    public void Writer_patches_the_headers_every_30_seconds()
    {
        var id = Guid.NewGuid();
        var writer = NewWriter(id);
        WriteSeconds(writer, 29);
        var chunk = Path.Combine(Store.DirectoryPath(id), "chunk_001.wav");
        Assert.Equal(0, MeetingWav.FrameCount(chunk));
        WriteSeconds(writer, 2);
        Assert.Equal(30 * 16000, MeetingWav.FrameCount(chunk));
        writer.Close();
    }

    [Fact]
    public void Sleep_flush_closes_the_chunk_and_marks_the_manifest()
    {
        var id = Guid.NewGuid();
        var writer = NewWriter(id);
        WriteSeconds(writer, 12);
        writer.FlushForSleep();
        writer.FlushForSleep();
        var manifest = Store.ReadManifest(id)!;
        Assert.True(manifest.RecordingInterruptedBySleep);
        Assert.NotNull(manifest.Chunks[0].ClosedAt);
        Assert.Equal(12 * 16000, MeetingWav.FrameCount(Path.Combine(Store.DirectoryPath(id), "chunk_001.wav")));
        Assert.False(writer.IsOpen);
    }

    [Fact]
    public async Task A_65_minute_run_writes_14_chunks_and_stitches_to_the_wall_clock_length()
    {
        var sources = new FakeMeetingAudioSources();
        var session = new MeetingCaptureSession(Store, sources, new InlineMeetingWorkQueue(), clock, clock);
        var started = await session.StartAsync(MeetingAudioSource.SystemOnly, null, 1, 0.3f, TestContext.Current.CancellationToken);
        Assert.False(started.CapturesMicrophone);
        Assert.False(sources.Microphone.Started);

        const double seconds = (65 * 60) + 10;
        var block = MeetingAudio.Tone();
        var silence = MeetingAudio.Silence();
        for (var i = 0; i < seconds * 10; i++)
        {
            clock.Advance(0.1);
            // A pause in playback: the loopback delivers zeros (spec 03 section 3.2), the file keeps wall time.
            sources.System.Emit(i % 600 < 300 ? block : silence);
        }

        var stopped = await session.StopAsync();
        Assert.Equal(14, stopped.ChunkCount);
        Assert.Equal(0, stopped.SkippedChunks);
        Assert.Equal(seconds, (double)stopped.TotalFrames / 16000, 0);
        Assert.Equal(seconds, (double)MeetingWav.FrameCount(stopped.StitchedPath!)!.Value / 16000, 0);
        var manifest = Store.ReadManifest(started.RecordingId)!;
        Assert.Equal(Enumerable.Range(1, 14), manifest.Chunks.Select(c => c.Index));
        Assert.All(manifest.Chunks, c => Assert.NotNull(c.ClosedAt));
        Assert.Equal(14, Directory.GetFiles(started.DirectoryPath, "chunk_*.wav").Length);
        Assert.True(sources.System.Stopped);
    }

    [Fact]
    public async Task Microphone_that_does_not_start_leaves_system_audio_only()
    {
        var sources = new FakeMeetingAudioSources { MicrophoneStartError = new MicrophoneBlockedException() };
        var session = new MeetingCaptureSession(Store, sources, new InlineMeetingWorkQueue(), clock, clock);
        var started = await session.StartAsync(MeetingAudioSource.SystemPlusMicrophone, "usb", 1, 0.3f, TestContext.Current.CancellationToken);
        Assert.False(started.CapturesMicrophone);
        Assert.IsType<MicrophoneBlockedException>(started.MicrophoneError);
        Assert.True(sources.Microphone.Disposed);
        Assert.Equal("usb", sources.RequestedMicrophone);
        await session.CancelAsync();
        Assert.False(Directory.Exists(started.DirectoryPath));
    }

    private sealed class MicrophoneBlockedException : Exception
    {
        public MicrophoneBlockedException()
            : base("blocked")
        {
        }
    }

    [Fact]
    public void Header_has_16_kHz_16_bit_layout()
    {
        var layout = MeetingWav.Parse(MeetingWav.Header(64, 2))!;
        Assert.Equal(44, layout.DataOffset);
        Assert.Equal(4, layout.BlockAlign);
        Assert.Equal(16000, layout.SampleRate);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(MeetingWav.Header(0, 1), 0, 4));
    }
}
