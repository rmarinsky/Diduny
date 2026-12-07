using Diduny.Win.Core.Audio;

namespace Diduny.Win.Native.Media;

/// <summary>
/// The <see cref="Mono16kResampler"/> filter (mean down-mix, Blackman-windowed sinc, pass band 0.9 of the output
/// Nyquist) with its kernel taps computed once per phase instead of once per output sample. Spec 14 section 5.2 feeds
/// imported files to <see cref="Mono16kResampler"/>; that one evaluates three trigonometric functions per tap and needs
/// hours for a 5-hour file, so the file path uses this table form (same output within rounding, see its tests).
/// Phases: the exact rational phases when there are at most <see cref="MaxPhases"/>, else the position is rounded to
/// 1/<see cref="MaxPhases"/> of an input sample. Streaming: feed buffers in order, then call <see cref="Flush"/> once.
/// </summary>
internal sealed class TableMono16kResampler
{
    public const int OutputRate = Mono16kResampler.OutputRate;
    public const int MaxPhases = 4096;

    private readonly int channels;
    private readonly int inputRate;
    private readonly int halfWidth;
    private readonly int phases;
    private readonly bool exact;
    private readonly float[][] table;
    private float[] history = new float[1 << 14];
    private int historyCount;
    private long historyStart;
    private long inputCount;
    private long outputIndex;

    public TableMono16kResampler(int inputRate, int channels)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(inputRate, 8000);
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        this.inputRate = inputRate;
        this.channels = channels;
        var cutoff = Math.Min(1.0, (double)OutputRate / inputRate) * 0.9;
        halfWidth = (int)Math.Ceiling(8 / cutoff);
        var exactPhases = OutputRate / Gcd(inputRate, OutputRate);
        exact = exactPhases <= MaxPhases;
        phases = exact ? exactPhases : MaxPhases;
        table = new float[phases + 1][];
        for (var p = 0; p <= phases; p++)
        {
            var frac = (double)p / phases;
            var taps = new float[2 * halfWidth];
            for (var j = 0; j < taps.Length; j++)
            {
                taps[j] = (float)Kernel(frac + halfWidth - 1 - j, cutoff, halfWidth);
            }

            table[p] = taps;
        }
    }

    /// <summary>Converts the next interleaved buffer; returns the 16 kHz samples that are ready.</summary>
    public short[] Process(ReadOnlySpan<float> interleaved)
    {
        var frames = interleaved.Length / channels;
        EnsureCapacity(historyCount + frames);
        for (var f = 0; f < frames; f++)
        {
            float sum = 0;
            for (var c = 0; c < channels; c++)
            {
                sum += interleaved[(f * channels) + c];
            }

            history[historyCount++] = sum / channels;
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
        while (true)
        {
            // t = outputIndex * inputRate / 16000, split into the whole input sample and the phase.
            var numerator = outputIndex * inputRate;
            var center = numerator / OutputRate;
            var remainder = numerator % OutputRate;
            if (numerator >= limit * OutputRate)
            {
                break;
            }

            var phase = exact
                ? (int)(remainder * phases / OutputRate)
                : (int)Math.Round((double)remainder * phases / OutputRate);

            output.Add(ToPcm16(Dot(center, table[phase])));
            outputIndex++;
        }

        // Keep only what the next output samples can still read.
        var keepFrom = (outputIndex * inputRate / OutputRate) - halfWidth;
        var drop = (int)Math.Clamp(keepFrom - historyStart, 0, historyCount);
        if (drop > 0)
        {
            Array.Copy(history, drop, history, 0, historyCount - drop);
            historyCount -= drop;
            historyStart += drop;
        }

        return [.. output];
    }

    private double Dot(long center, float[] taps)
    {
        double acc = 0;
        var first = center - halfWidth + 1;
        for (var j = 0; j < taps.Length; j++)
        {
            var i = first + j - historyStart;
            if (i < 0 || i >= historyCount)
            {
                continue;
            }

            acc += history[i] * taps[j];
        }

        return acc;
    }

    private void EnsureCapacity(int needed)
    {
        if (needed <= history.Length)
        {
            return;
        }

        var size = history.Length;
        while (size < needed)
        {
            size *= 2;
        }

        Array.Resize(ref history, size);
    }

    private static double Kernel(double x, double cutoff, int halfWidth)
    {
        if (Math.Abs(x) >= halfWidth)
        {
            return 0;
        }

        var arg = Math.PI * cutoff * x;
        var sinc = Math.Abs(arg) < 1e-9 ? 1.0 : Math.Sin(arg) / arg;
        var w = 0.42 + (0.5 * Math.Cos(Math.PI * x / halfWidth)) + (0.08 * Math.Cos(2 * Math.PI * x / halfWidth));
        return cutoff * sinc * w;
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }

        return a;
    }

    private static short ToPcm16(double v) => (short)Math.Clamp(Math.Round(v * 32767), short.MinValue, short.MaxValue);
}
