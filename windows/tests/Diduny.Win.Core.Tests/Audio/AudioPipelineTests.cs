using Diduny.Win.Core.Audio;

namespace Diduny.Win.Core.Tests.Audio;

public sealed class AudioPipelineTests
{
    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(0.001f, 0f)]
    [InlineData(1f, 1f)]
    [InlineData(0.1f, 2f / 3)]
    public void Level_maps_60_dB_to_0_1(float rms, float expected) =>
        Assert.Equal(expected, AudioLevel.Normalized(rms), 3);

    [Theory]
    [InlineData(48000, 2)]
    [InlineData(44100, 1)]
    [InlineData(16000, 1)]
    [InlineData(96000, 4)]
    public void Resampler_keeps_duration_and_a_1kHz_tone(int rate, int channels)
    {
        var resampler = new Mono16kResampler(rate, channels);
        var output = new List<short>();
        // 2 s of a 1 kHz tone at 0.5, fed in 10 ms buffers.
        var frames = rate * 2;
        var chunk = rate / 100;
        for (var start = 0; start < frames; start += chunk)
        {
            var n = Math.Min(chunk, frames - start);
            var buffer = new float[n * channels];
            for (var i = 0; i < n; i++)
            {
                var v = 0.5f * MathF.Sin(2 * MathF.PI * 1000 * (start + i) / rate);
                for (var c = 0; c < channels; c++)
                {
                    buffer[(i * channels) + c] = v;
                }
            }

            output.AddRange(resampler.Process(buffer));
        }

        output.AddRange(resampler.Flush());
        Assert.InRange(output.Count, 31990, 32010);
        // Amplitude in the middle stays 0.5 (±3 %), and the tone is still 1 kHz: 16 samples per period.
        var middle = output.Skip(8000).Take(16000).Select(s => s / 32767.0).ToArray();
        Assert.InRange(middle.Max(), 0.485, 0.515);
        var crossings = 0;
        for (var i = 1; i < middle.Length; i++)
        {
            if (middle[i - 1] < 0 && middle[i] >= 0)
            {
                crossings++;
            }
        }

        Assert.InRange(crossings, 999, 1001);
    }

    [Fact]
    public void Resampler_removes_tones_above_8kHz()
    {
        var resampler = new Mono16kResampler(48000, 1);
        var input = Enumerable.Range(0, 48000).Select(i => 0.5f * MathF.Sin(2 * MathF.PI * 12000 * i / 48000)).ToArray();
        var output = resampler.Process(input).Concat(resampler.Flush()).Skip(1000).Take(10000).ToArray();
        Assert.True(output.Max(s => Math.Abs((int)s)) < 32767 * 0.01, "12 kHz must not alias into the 16 kHz output");
    }

    [Fact]
    public void Stereo_is_down_mixed_by_mean()
    {
        var resampler = new Mono16kResampler(16000, 2);
        var input = new float[2000];
        for (var i = 0; i < 1000; i++)
        {
            input[2 * i] = 0.4f;
            input[(2 * i) + 1] = 0.0f;
        }

        var output = resampler.Process(input).Concat(resampler.Flush()).ToArray();
        Assert.InRange(output[500] / 32767.0, 0.19, 0.21);
    }

    [Fact]
    public void Wav_round_trips_and_a_file_without_final_sizes_still_reads()
    {
        var path = Path.Combine(Path.GetTempPath(), $"diduny-test-{Guid.NewGuid():N}.wav");
        try
        {
            var samples = Enumerable.Range(0, 40000).Select(i => (short)(i % 2000)).ToArray();
            using (var writer = new Pcm16WavWriter(path))
            {
                writer.Write(samples);
                Assert.Equal(2.5, writer.DurationSeconds);
            }

            Assert.Equal(samples, Pcm16WavWriter.ReadSamples(path, out var rate));
            Assert.Equal(16000, rate);

            // A killed process: the data size in the header is stale.
            var bytes = File.ReadAllBytes(path);
            BitConverter.GetBytes(0u).CopyTo(bytes, 40);
            File.WriteAllBytes(path, bytes);
            Assert.Equal(samples, Pcm16WavWriter.ReadSamples(path, out _));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
