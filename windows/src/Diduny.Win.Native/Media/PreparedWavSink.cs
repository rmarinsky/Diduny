using Diduny.Win.Core.Audio;
using Diduny.Win.Core.Batches;

namespace Diduny.Win.Native.Media;

/// <summary>
/// The output side of media preparation (spec 14 section 5.2 steps 3-5): interleaved float at the source rate goes
/// through the 16 kHz mono resampler into the WAV; output frames are counted, the limit and the cancellation token are
/// checked after each buffer.
/// </summary>
internal sealed class PreparedWavSink : IDisposable
{
    private readonly Pcm16WavWriter writer;
    private readonly double maximumDurationSeconds;
    private readonly CancellationToken cancellationToken;
    private TableMono16kResampler? resampler;
    private long frames;

    public PreparedWavSink(string path, double maximumDurationSeconds, CancellationToken cancellationToken)
    {
        writer = new Pcm16WavWriter(path, ImportedMediaRules.OutputSampleRate);
        this.maximumDurationSeconds = maximumDurationSeconds;
        this.cancellationToken = cancellationToken;
    }

    public long Frames => frames;

    /// <summary>Starts the resampler for the source format; a second call (the format changed) first writes the tail.</summary>
    public void Begin(int sampleRate, int channels)
    {
        if (resampler is not null)
        {
            Append(resampler.Flush());
        }

        if (sampleRate < 8000 || channels < 1)
        {
            throw new MediaPreparationException(MediaPreparationFailure.UnsupportedFormat);
        }

        resampler = new TableMono16kResampler(sampleRate, channels);
    }

    public void Write(ReadOnlySpan<float> interleaved)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Append(resampler!.Process(interleaved));
    }

    /// <summary>Writes the filter tail and returns the duration in seconds.</summary>
    public double Finish()
    {
        if (resampler is not null)
        {
            Append(resampler.Flush());
        }

        return (double)frames / ImportedMediaRules.OutputSampleRate;
    }

    public void Dispose() => writer.Dispose();

    private void Append(short[] samples)
    {
        writer.Write(samples);
        frames += samples.Length;
        if (ImportedMediaRules.ExceedsLimit(frames, ImportedMediaRules.OutputSampleRate, maximumDurationSeconds))
        {
            throw new MediaPreparationException(MediaPreparationFailure.DurationLimitExceeded);
        }
    }
}
