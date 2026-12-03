namespace Diduny.Win.Core.Audio;

/// <summary>
/// Converts interleaved float audio at any rate to 16 kHz mono signed 16-bit, as Mono16kConverter
/// (Diduny/Core/Services/AudioRecorderService.swift) does with AVAudioConverter on the Mac. Channels are down-mixed by
/// mean (spec 01 section 3.3), then a streaming windowed-sinc low-pass resampler runs.
/// Windows deviation: spec 01 names the Media Foundation resampler; this pure C# resampler gives the same output
/// format, needs no COM and can be unit-tested. Streaming: feed buffers in order, then call <see cref="Flush"/> once.
/// </summary>
public sealed class Mono16kResampler
{
    public const int OutputRate = 16000;

    private readonly int channels;
    private readonly double step;
    private readonly double cutoff;
    private readonly int halfWidth;
    private readonly List<float> history = [];
    private long historyStart;
    private long inputCount;
    private double nextOutput;

    public Mono16kResampler(int inputRate, int channels)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(inputRate, 8000);
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        InputRate = inputRate;
        this.channels = channels;
        step = (double)inputRate / OutputRate;
        // Pass band up to about 7.2 kHz: 0.9 of the output Nyquist, relative to the input rate.
        cutoff = Math.Min(1.0, (double)OutputRate / inputRate) * 0.9;
        halfWidth = (int)Math.Ceiling(8 / cutoff);
    }

    public int InputRate { get; }

    /// <summary>Converts the next interleaved buffer; returns the 16 kHz samples that are ready.</summary>
    public short[] Process(ReadOnlySpan<float> interleaved)
    {
        var frames = interleaved.Length / channels;
        for (var f = 0; f < frames; f++)
        {
            float sum = 0;
            for (var c = 0; c < channels; c++)
            {
                sum += interleaved[(f * channels) + c];
            }

            history.Add(sum / channels);
        }

        inputCount += frames;
        return Produce(final: false);
    }

    /// <summary>Returns the last samples (the filter tail) at the end of the stream.</summary>
    public short[] Flush() => Produce(final: true);

    private short[] Produce(bool final)
    {
        var output = new List<short>();
        var limit = final ? inputCount : inputCount - halfWidth - 1;
        while (nextOutput < limit)
        {
            output.Add(ToPcm16(Sample(nextOutput)));
            nextOutput += step;
        }

        // Keep only what the next output samples can still read.
        var keepFrom = (long)Math.Floor(nextOutput) - halfWidth;
        var drop = (int)Math.Clamp(keepFrom - historyStart, 0, history.Count);
        if (drop > 0)
        {
            history.RemoveRange(0, drop);
            historyStart += drop;
        }

        return [.. output];
    }

    private double Sample(double t)
    {
        var center = (long)Math.Floor(t);
        double acc = 0;
        for (var k = center - halfWidth + 1; k <= center + halfWidth; k++)
        {
            var i = k - historyStart;
            if (i < 0 || i >= history.Count)
            {
                continue;
            }

            var x = t - k;
            acc += history[(int)i] * Kernel(x);
        }

        return acc;
    }

    private double Kernel(double x)
    {
        if (Math.Abs(x) >= halfWidth)
        {
            return 0;
        }

        var arg = Math.PI * cutoff * x;
        var sinc = Math.Abs(arg) < 1e-9 ? 1.0 : Math.Sin(arg) / arg;
        // Blackman window over the kernel width.
        var w = 0.42 + (0.5 * Math.Cos(Math.PI * x / halfWidth)) + (0.08 * Math.Cos(2 * Math.PI * x / halfWidth));
        return cutoff * sinc * w;
    }

    private static short ToPcm16(double v) => (short)Math.Clamp(Math.Round(v * 32767), short.MinValue, short.MaxValue);
}
