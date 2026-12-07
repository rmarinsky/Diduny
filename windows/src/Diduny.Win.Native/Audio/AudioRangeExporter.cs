using System.Runtime.InteropServices;
using Diduny.Win.Core.Audio;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;
using Windows.Win32.System.Com.StructuredStorage;
using Windows.Win32.System.Variant;

namespace Diduny.Win.Native.Audio;

// Port of: AudioTrimService (Diduny/Core/Services/AudioTrimService.swift)
/// <summary>
/// Makes the temporary selected audio for a transcription of a trimmed recording (spec 12 section 9.1). The stored file
/// (FLAC or WAV) is decoded with the Media Foundation Source Reader, the range is cut by sample position, and
/// <c>%TEMP%\diduny-trim-&lt;UUID&gt;.wav</c> is written as 16 kHz mono 16-bit PCM in 32,768-frame chunks. The
/// original is never written. The caller deletes the file after the job (also on failure). Logs the duration only.
/// Windows: the Mac keeps the source format; the Windows engines all take 16 kHz mono (the queue's WAV format).
/// </summary>
public static class AudioRangeExporter
{
    public const int ChunkFrames = 32768;
    private const uint MfVersion = 0x00020070; // MF_SDK_VERSION << 16 | MF_API_VERSION
    private const uint MfStartupNoSocket = 1;
    private const long TicksPerSecond = 10_000_000;
    private const uint FirstAudioStream = unchecked((uint)MF_SOURCE_READER_CONSTANTS.MF_SOURCE_READER_FIRST_AUDIO_STREAM);

    /// <summary>A new <c>%TEMP%\diduny-trim-&lt;UUID&gt;.wav</c> path.</summary>
    public static string NewTempPath() =>
        Path.Combine(Path.GetTempPath(), "diduny-trim-" + Guid.NewGuid().ToString("D").ToUpperInvariant() + ".wav");

    /// <summary>The selected audio as a new temp WAV; <paramref name="source"/> itself when <paramref name="range"/> is null.</summary>
    public static Task<string> PrepareAudioAsync(string source, AudioTrimRange? range, CancellationToken cancellationToken = default)
    {
        if (range is not { } selected)
        {
            return Task.FromResult(source);
        }

        return Task.Run(
            () =>
            {
                var destination = NewTempPath();
                Export(source, selected, destination, cancellationToken);
                return destination;
            },
            cancellationToken);
    }

    /// <summary>
    /// Writes the range of <paramref name="source"/> to <paramref name="destination"/>. Throws
    /// <see cref="InvalidDataException"/> for a range outside the audio or unreadable audio; a partly written
    /// destination is deleted.
    /// </summary>
    public static void Export(string source, AudioTrimRange range, string destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(range);
        if (!double.IsFinite(range.StartSeconds) || !double.IsFinite(range.EndSeconds) || range.StartSeconds < 0 || range.StartSeconds >= range.EndSeconds)
        {
            throw new InvalidDataException("Invalid range.");
        }

        Marshal.ThrowExceptionForHR(PInvoke.MFStartup(MfVersion, MfStartupNoSocket));
        var writer = new Pcm16WavWriter(destination);
        var written = false;
        try
        {
            ExportCore(source, range, writer, cancellationToken);
            written = true;
        }
        catch (COMException ex)
        {
            throw new InvalidDataException("The audio could not be read.", ex);
        }
        finally
        {
            writer.Dispose();
            PInvoke.MFShutdown();
            if (!written)
            {
                TryDelete(destination);
            }
        }

        Log.Audio.Info($"trimmed audio written duration={writer.DurationSeconds:F2}s");
    }

    private static unsafe void ExportCore(string source, AudioTrimRange range, Pcm16WavWriter writer, CancellationToken cancellationToken)
    {
        PInvoke.MFCreateSourceReaderFromURL(source, null, out var reader).ThrowOnFailure();
        try
        {
            reader.SetStreamSelection(unchecked((uint)MF_SOURCE_READER_CONSTANTS.MF_SOURCE_READER_ALL_STREAMS), false);
            reader.SetStreamSelection(FirstAudioStream, true);

            PInvoke.MFCreateMediaType(out var wanted).ThrowOnFailure();
            try
            {
                wanted.SetGUID(PInvoke.MF_MT_MAJOR_TYPE, PInvoke.MFMediaType_Audio);
                wanted.SetGUID(PInvoke.MF_MT_SUBTYPE, PInvoke.MFAudioFormat_Float);
                reader.SetCurrentMediaType(FirstAudioStream, null, wanted);
            }
            finally
            {
                Marshal.ReleaseComObject(wanted);
            }

            reader.GetCurrentMediaType(FirstAudioStream, out var actual);
            uint rate;
            uint channels;
            try
            {
                actual.GetUINT32(PInvoke.MF_MT_AUDIO_SAMPLES_PER_SECOND, out rate);
                actual.GetUINT32(PInvoke.MF_MT_AUDIO_NUM_CHANNELS, out channels);
            }
            finally
            {
                Marshal.ReleaseComObject(actual);
            }

            if (rate == 0 || channels == 0)
            {
                throw new InvalidDataException("No audio stream.");
            }

            var startFrame = (long)Math.Round(range.StartSeconds * rate);
            var endFrame = (long)Math.Round(range.EndSeconds * rate);
            Seek(reader, startFrame * TicksPerSecond / rate);

            var resampler = new Mono16kResampler((int)rate, (int)channels);
            var chunk = new float[ChunkFrames * channels];
            long? position = null;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                uint flags;
                long timestamp;
                IMFSample_unmanaged* raw = null;
                reader.ReadSample(FirstAudioStream, 0, null, &flags, &timestamp, &raw);
                IMFSample? sample = null;
                if (raw is not null)
                {
                    sample = (IMFSample)Marshal.GetObjectForIUnknown((nint)raw);
                    Marshal.Release((nint)raw);
                }

                if (((MF_SOURCE_READER_FLAG)flags).HasFlag(MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ENDOFSTREAM) || sample is null)
                {
                    if (sample is not null)
                    {
                        Marshal.ReleaseComObject(sample);
                    }

                    break;
                }

                try
                {
                    // The first sample after the seek may start before the range; later ones follow on.
                    position ??= (long)Math.Round(timestamp * (double)rate / TicksPerSecond);
                    sample.ConvertToContiguousBuffer(out var buffer);
                    try
                    {
                        byte* data;
                        uint length;
                        uint max;
                        buffer.Lock(&data, &max, &length);
                        try
                        {
                            var frames = length / 4 / channels;
                            var samples = new ReadOnlySpan<float>(data, (int)(frames * channels));
                            var from = Math.Max(0, startFrame - position.Value);
                            var to = Math.Min(frames, endFrame - position.Value);
                            for (var f = from; f < to; f += ChunkFrames)
                            {
                                var count = (int)Math.Min(ChunkFrames, to - f);
                                samples.Slice((int)(f * channels), count * (int)channels).CopyTo(chunk);
                                writer.Write(resampler.Process(chunk.AsSpan(0, count * (int)channels)));
                            }

                            position += frames;
                        }
                        finally
                        {
                            buffer.Unlock();
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(buffer);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(sample);
                }

                if (position >= endFrame)
                {
                    break;
                }
            }

            // Mac: the range must lie within the audio (AudioTrimRange.isValid for the file's own length).
            if ((position ?? 0) < endFrame - 1)
            {
                throw new InvalidDataException("The range is beyond the audio.");
            }

            writer.Write(resampler.Flush());
        }
        finally
        {
            Marshal.ReleaseComObject(reader);
        }
    }

    private static void Seek(IMFSourceReader reader, long ticks)
    {
        if (ticks <= 0)
        {
            return;
        }

        var position = default(PROPVARIANT);
        position.Anonymous.Anonymous.vt = VARENUM.VT_I8;
        position.Anonymous.Anonymous.Anonymous.hVal = ticks;
        try
        {
            reader.SetCurrentPosition(Guid.Empty, position);
        }
        catch (COMException ex)
        {
            // Not seekable: the reader reads from the start and the frames before the range are skipped.
            Log.Audio.Warning($"trim seek failed, reading from the start {Log.Error(ex)}");
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Audio.Warning($"trim temp file stays {Log.Error(ex)}");
        }
    }
}
