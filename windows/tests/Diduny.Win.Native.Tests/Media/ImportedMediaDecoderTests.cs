using Diduny.Win.Core.Audio;
using Diduny.Win.Core.Batches;
using Diduny.Win.Native.Media;

namespace Diduny.Win.Native.Tests.Media;

// Port of: ImportedMediaAudioPreparerTests (DidunyTests/ImportedMediaAudioPreparerTests.swift), the decode tests, on
// the generated fixtures of tests/assets/media (spec 14 section 5.5). Nothing is played: every file is decoded to a
// temp WAV and read back into memory.
public sealed class ImportedMediaDecoderTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "diduny-media-test-" + Guid.NewGuid().ToString("N"));

    public ImportedMediaDecoderTests() => Directory.CreateDirectory(directory);

    public void Dispose()
    {
        Directory.Delete(directory, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Assets", "media", name);

    private string Work => Path.Combine(directory, "work");

    private ImportedMediaDecoder Decoder(bool mediaFoundation = true, double? limit = null) => new(Work)
    {
        MediaFoundationAvailable = mediaFoundation,
        MaximumDurationSeconds = limit ?? ImportedMediaRules.MaximumDurationSeconds,
    };

    private string[] LeftWavs() => Directory.Exists(Work) ? Directory.GetFiles(Work, "import-*.wav") : [];

    // Mac test_prepare_writesCompactAudioOnlyM4A: a 1 s 44.1 kHz stereo WAV. Windows writes 16 kHz mono WAV (Q98).
    [Fact]
    public async Task Prepare_writes_a_16k_mono_wav_with_the_real_duration()
    {
        var source = Path.Combine(directory, "source.wav");
        WriteStereoTone(source, seconds: 1, rate: 44100);

        var prepared = await Decoder().PrepareAsync(source, TestContext.Current.CancellationToken);

        Assert.Equal(Work, Path.GetDirectoryName(prepared.WavPath));
        Assert.StartsWith("import-", Path.GetFileName(prepared.WavPath), StringComparison.Ordinal);
        Assert.InRange(prepared.DurationSeconds, 0.95, 1.05);
        var samples = Pcm16WavWriter.ReadSamples(prepared.WavPath, out var rate);
        Assert.Equal(16000, rate);
        Assert.InRange(samples.Length, 15200, 16800);
        Assert.InRange(Rms(samples), 1500, 3000); // 0.1 amplitude sine: RMS 0.0707 * 32767 = 2317
        File.Delete(prepared.WavPath);
    }

    [Theory]
    [InlineData("tone.mp3", 2.0)]
    [InlineData("tone.m4a", 2.0)]
    [InlineData("tone-video.mp4", 2.0)]
    [InlineData("tone.ogg", 2.0)]
    [InlineData("tone.opus", 2.0)]
    [InlineData("tone.aiff", 1.0)]
    public async Task Fixtures_decode_to_their_duration(string name, double seconds)
    {
        var prepared = await Decoder().PrepareAsync(Fixture(name), TestContext.Current.CancellationToken);

        Assert.InRange(prepared.DurationSeconds, seconds - 0.1, seconds + 0.1);
        var samples = Pcm16WavWriter.ReadSamples(prepared.WavPath, out _);
        Assert.True(Rms(samples) > 1000, "the 440 Hz tone is in the output");
        File.Delete(prepared.WavPath);
    }

    // Mac test_prepare_videoFixture_extractsAudioOnly, the negative half: a video with no audio track.
    [Fact]
    public async Task Video_without_audio_has_no_audio_track()
    {
        var error = await Assert.ThrowsAsync<MediaPreparationException>(() => Decoder().PrepareAsync(Fixture("video-only.mp4"), TestContext.Current.CancellationToken));
        Assert.Equal(MediaPreparationFailure.NoAudioTrack, error.Failure);
        Assert.Empty(LeftWavs());
    }

    [Fact]
    public async Task Truncated_file_fails_and_leaves_no_wav()
    {
        var error = await Assert.ThrowsAsync<MediaPreparationException>(() => Decoder().PrepareAsync(Fixture("truncated.mp4"), TestContext.Current.CancellationToken));
        Assert.Contains(error.Failure, new[] { MediaPreparationFailure.UnsupportedFormat, MediaPreparationFailure.ExtractionFailed, MediaPreparationFailure.InvalidDuration });
        Assert.Empty(LeftWavs());
    }

    [Fact]
    public async Task Unknown_file_is_an_unsupported_format()
    {
        var source = Path.Combine(directory, "notes.bin");
        await File.WriteAllTextAsync(source, "not media at all, just text", TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<MediaPreparationException>(() => Decoder().PrepareAsync(source, TestContext.Current.CancellationToken));
        Assert.Equal(MediaPreparationFailure.UnsupportedFormat, error.Failure);
        Assert.Empty(LeftWavs());
    }

    // Mac test_prepare_acceptsLiveRecordedM4AWithInflatedContainerTimeline; spec 14 section 5.5: a 3-minute mp4 whose
    // container claims 6 hours reads as 3 minutes (within 1 s).
    [Fact]
    public async Task Inflated_container_timeline_reads_as_the_real_three_minutes()
    {
        var prepared = await Decoder().PrepareAsync(Fixture("inflated-6h.mp4"), TestContext.Current.CancellationToken);

        Assert.InRange(prepared.DurationSeconds, 179, 181);
        File.Delete(prepared.WavPath);
    }

    // Spec 14 section 5.5: 301 minutes of silence → DurationLimitExceeded before the file is decoded.
    [Fact]
    public async Task File_of_301_minutes_is_refused_before_it_is_decoded()
    {
        var source = Path.Combine(directory, "long.wav");
        WriteSilentWav(source, seconds: 301 * 60, rate: 8000, bits: 8);
        var started = Environment.TickCount64;

        var error = await Assert.ThrowsAsync<MediaPreparationException>(() => Decoder().PrepareAsync(source, TestContext.Current.CancellationToken));

        Assert.Equal(MediaPreparationFailure.DurationLimitExceeded, error.Failure);
        Assert.Empty(LeftWavs());
        Assert.True(Environment.TickCount64 - started < 60_000, "the refusal does not decode five hours of audio");
    }

    [Fact]
    public async Task Decode_pass_also_stops_at_the_limit()
    {
        var source = Path.Combine(directory, "three.wav");
        WriteStereoTone(source, seconds: 3, rate: 16000);

        var error = await Assert.ThrowsAsync<MediaPreparationException>(() => Decoder(mediaFoundation: false, limit: 2).PrepareAsync(source, TestContext.Current.CancellationToken));

        Assert.Equal(MediaPreparationFailure.DurationLimitExceeded, error.Failure);
        Assert.Empty(LeftWavs());
    }

    // Spec 14 section 5.5: cancel during a long decode → no WAV left in the temp folder.
    [Fact]
    public async Task Cancel_during_a_long_decode_leaves_no_wav()
    {
        var source = Path.Combine(directory, "long-tone.wav");
        WriteStereoTone(source, seconds: 600, rate: 48000);
        using var cancel = new CancellationTokenSource();
        var task = Decoder().PrepareAsync(source, cancel.Token);
        while (LeftWavs().Length == 0 && !task.IsCompleted)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Empty(LeftWavs());
    }

    // Q97: Windows N without the Media Feature Pack. Ogg, AIFF and WAV still work; other formats show the pack message.
    [Theory]
    [InlineData("tone.ogg", 2.0)]
    [InlineData("tone.opus", 2.0)]
    [InlineData("tone.aiff", 1.0)]
    public async Task Without_media_foundation_the_managed_readers_decode(string name, double seconds)
    {
        var decoder = Decoder(mediaFoundation: false);
        var prepared = await decoder.PrepareAsync(Fixture(name), TestContext.Current.CancellationToken);

        Assert.NotEqual("mf", decoder.LastReader);
        Assert.InRange(prepared.DurationSeconds, seconds - 0.1, seconds + 0.1);
        Assert.True(Rms(Pcm16WavWriter.ReadSamples(prepared.WavPath, out _)) > 1000);
        File.Delete(prepared.WavPath);
    }

    [Fact]
    public async Task Without_media_foundation_wav_decodes_and_mp4_shows_the_feature_pack_message()
    {
        var source = Path.Combine(directory, "source.wav");
        WriteStereoTone(source, seconds: 1, rate: 44100);
        var decoder = Decoder(mediaFoundation: false);

        var prepared = await decoder.PrepareAsync(source, TestContext.Current.CancellationToken);
        Assert.Equal("Wav", decoder.LastReader);
        Assert.InRange(prepared.DurationSeconds, 0.95, 1.05);

        var error = await Assert.ThrowsAsync<MediaPreparationException>(() => decoder.PrepareAsync(Fixture("tone-video.mp4"), TestContext.Current.CancellationToken));
        Assert.Equal(MediaPreparationFailure.MediaFoundationMissing, error.Failure);
    }

    [Fact]
    public void Signatures_pick_the_managed_reader()
    {
        Assert.Equal(MediaSignature.OggVorbis, ManagedAudioReaders.Sniff(Fixture("tone.ogg")));
        Assert.Equal(MediaSignature.OggOpus, ManagedAudioReaders.Sniff(Fixture("tone.opus")));
        Assert.Equal(MediaSignature.Aiff, ManagedAudioReaders.Sniff(Fixture("tone.aiff")));
        Assert.Equal(MediaSignature.Unknown, ManagedAudioReaders.Sniff(Fixture("tone.m4a")));
        Assert.Equal(16000, ManagedAudioReaders.ReadExtended([0x40, 0x0C, 0xFA, 0, 0, 0, 0, 0, 0, 0]));
    }

    [Fact]
    public async Task Missing_file_is_an_extraction_failure_with_the_hresult_only()
    {
        var error = await Assert.ThrowsAsync<MediaPreparationException>(() => Decoder().PrepareAsync(Path.Combine(directory, "secret-name.mp3"), TestContext.Current.CancellationToken));
        Assert.Equal(MediaPreparationFailure.ExtractionFailed, error.Failure);
        Assert.Equal("0x80070002", error.Detail);
    }

    private static double Rms(short[] samples)
    {
        if (samples.Length == 0)
        {
            return 0;
        }

        double sum = 0;
        foreach (var s in samples)
        {
            sum += (double)s * s;
        }

        return Math.Sqrt(sum / samples.Length);
    }

    private static void WriteStereoTone(string path, int seconds, int rate)
    {
        var frames = seconds * rate;
        using var stream = new FileStream(path, FileMode.Create);
        using var w = new BinaryWriter(stream);
        WriteHeader(w, rate, channels: 2, bits: 16, dataBytes: frames * 4L);
        var buffer = new byte[rate * 4];
        for (var second = 0; second < seconds; second++)
        {
            for (var f = 0; f < rate; f++)
            {
                var v = (short)Math.Round(0.1 * Math.Sin(((second * rate) + f) * 2 * Math.PI * 440 / rate) * 32767);
                BitConverter.TryWriteBytes(buffer.AsSpan(f * 4), v);
                BitConverter.TryWriteBytes(buffer.AsSpan((f * 4) + 2), v);
            }

            w.Write(buffer);
        }
    }

    // Silence: the header and a file extended to its length (NTFS gives zeros without writing them).
    private static void WriteSilentWav(string path, int seconds, int rate, int bits)
    {
        var dataBytes = (long)seconds * rate * (bits / 8);
        using var stream = new FileStream(path, FileMode.Create);
        using (var w = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            WriteHeader(w, rate, channels: 1, bits, dataBytes);
        }

        // 8-bit WAV is unsigned, so zeros are a constant offset, not silence; only the duration matters here.
        stream.SetLength(44 + dataBytes);
    }

    private static void WriteHeader(BinaryWriter w, int rate, int channels, int bits, long dataBytes)
    {
        var blockAlign = channels * bits / 8;
        w.Write("RIFF"u8);
        w.Write((uint)Math.Min(uint.MaxValue, 36 + dataBytes));
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(16u);
        w.Write((ushort)1);
        w.Write((ushort)channels);
        w.Write((uint)rate);
        w.Write((uint)(rate * blockAlign));
        w.Write((ushort)blockAlign);
        w.Write((ushort)bits);
        w.Write("data"u8);
        w.Write((uint)dataBytes);
    }
}
