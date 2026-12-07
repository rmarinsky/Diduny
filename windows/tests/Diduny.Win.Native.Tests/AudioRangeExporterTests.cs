using System.Buffers.Binary;
using Diduny.Win.Core.Audio;
using Diduny.Win.Core.Library;
using Diduny.Win.Native.Audio;

namespace Diduny.Win.Native.Tests;

// Port of: RecordingTrimTests.test_selectedExportUsesActualSamplesAndPreservesOriginalBytes
// (DidunyTests/RecordingTrimTests.swift), plus the spec 12 section 14.5 check: 60 s FLAC, range 10-20 s → 10.00 s ±10 ms.
public sealed class AudioRangeExporterTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "diduny-trim-test-" + Guid.NewGuid().ToString("N"));

    public AudioRangeExporterTests() => Directory.CreateDirectory(directory);

    public void Dispose()
    {
        Directory.Delete(directory, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static AudioTrimRange R(double start, double end) => new() { StartSeconds = start, EndSeconds = end };

    [Fact]
    public async Task Flac_range_10_to_20_gives_ten_seconds_of_the_right_samples()
    {
        // A slow ramp: the sample at t seconds is t / 60 * 20000.
        var wav = Path.Combine(directory, "meeting.wav");
        using (var writer = new Pcm16WavWriter(wav))
        {
            var samples = new short[60 * 16000];
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = (short)(i / 16000.0 / 60 * 20000);
            }

            writer.Write(samples);
        }

        var flac = Path.Combine(directory, "meeting.flac");
        FlacWriter.EncodeWav(wav, flac);
        var original = File.ReadAllBytes(flac);

        var output = await AudioRangeExporter.PrepareAudioAsync(flac, R(10, 20), TestContext.Current.CancellationToken);
        try
        {
            Assert.StartsWith(Path.Combine(Path.GetTempPath(), "diduny-trim-"), output, StringComparison.OrdinalIgnoreCase);
            var read = Pcm16WavWriter.ReadSamples(output, out var rate);
            Assert.Equal(16000, rate);
            Assert.InRange(read.Length / 16000.0, 9.99, 10.01);
            Assert.InRange(read[800], 3350 - 100, 3350 + 100); // 10.05 s
            Assert.Equal(original, File.ReadAllBytes(flac));
        }
        finally
        {
            File.Delete(output);
        }

        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task Stereo_48k_wav_is_cut_by_samples_and_the_original_stays()
    {
        var source = Path.Combine(directory, "input.wav");
        File.WriteAllBytes(source, StereoWav(48000, 2 * 48000));
        var original = File.ReadAllBytes(source);

        var output = await AudioRangeExporter.PrepareAudioAsync(source, R(0.5, 1.25), TestContext.Current.CancellationToken);
        try
        {
            Assert.NotEqual(source, output);
            var read = Pcm16WavWriter.ReadSamples(output, out _);
            Assert.InRange(read.Length / 16000.0, 0.74, 0.76);
        }
        finally
        {
            File.Delete(output);
        }

        Assert.Equal(original, File.ReadAllBytes(source));
        Assert.Equal(source, await AudioRangeExporter.PrepareAudioAsync(source, null, TestContext.Current.CancellationToken));

        var before = Directory.GetFiles(Path.GetTempPath(), "diduny-trim-*.wav").Length;
        await Assert.ThrowsAsync<InvalidDataException>(() => AudioRangeExporter.PrepareAudioAsync(source, R(0, 3), TestContext.Current.CancellationToken));
        Assert.Equal(before, Directory.GetFiles(Path.GetTempPath(), "diduny-trim-*.wav").Length);
        Assert.Equal(original, File.ReadAllBytes(source));
    }

    private static byte[] StereoWav(int rate, int frames)
    {
        var data = new byte[44 + (frames * 4)];
        var span = data.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], data.Length - 8);
        "WAVEfmt "u8.CopyTo(span[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], 2);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], rate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], rate * 4);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], 4);
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], frames * 4);
        for (var i = 0; i < frames; i++)
        {
            var value = (short)(i * 10000L / frames);
            BinaryPrimitives.WriteInt16LittleEndian(span[(44 + (i * 4))..], value);
            BinaryPrimitives.WriteInt16LittleEndian(span[(46 + (i * 4))..], value);
        }

        return data;
    }
}
