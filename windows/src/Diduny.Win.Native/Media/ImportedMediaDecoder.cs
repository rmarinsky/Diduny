using System.Runtime.InteropServices;
using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Logging;
using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;

namespace Diduny.Win.Native.Media;

// Port of: ImportedMediaAudioPreparer (Diduny/Core/Services/ImportedMediaAudioPreparer.swift)
/// <summary>
/// Decodes an imported media file to <c>%TEMP%\Diduny\import-&lt;uuid&gt;.wav</c>, 16 kHz mono 16-bit, and returns
/// its duration (spec 14 section 5). As on the Mac, the duration is the sum of the real sample durations, never the
/// container timeline (a live recorder can write a timeline much longer than the audio): a first pass reads the
/// compressed samples without decoding them and refuses a file over 300 minutes before it is decoded; the decode pass
/// counts output frames and stops at the limit too. Media Foundation first; the managed readers when Media Foundation
/// cannot open the file or is missing. Cancel or failure deletes the WAV. Runs on a thread-pool (MTA) thread. Logs only
/// durations, the reader and HRESULTs.
/// </summary>
public sealed class ImportedMediaDecoder(string? temporaryDirectory = null) : IImportedMediaPreparer
{
    // MF_E_* codes (mferror.h).
    internal const int MfEInvalidStreamNumber = unchecked((int)0xC00D36B3);
    internal const int MfEInvalidMediaType = unchecked((int)0xC00D36B4);
    internal const int MfEUnsupportedByteStreamType = unchecked((int)0xC00D36C4);
    internal const int MfETopoCodecNotFound = unchecked((int)0xC00D5212);
    private const uint MfVersion = 0x00020070; // MF_SDK_VERSION << 16 | MF_API_VERSION
    private const uint MfStartupNoSocket = 1;
    private const long TicksPerSecond = 10_000_000;
    private const int ChunkFrames = 32768;
    private const uint FirstAudioStream = unchecked((uint)MF_SOURCE_READER_CONSTANTS.MF_SOURCE_READER_FIRST_AUDIO_STREAM);
    private const uint AllStreams = unchecked((uint)MF_SOURCE_READER_CONSTANTS.MF_SOURCE_READER_ALL_STREAMS);

    private readonly string directory = temporaryDirectory ?? ImportedMediaRules.DefaultTemporaryDirectory;

    /// <summary>Tests: a lower limit than 300 minutes.</summary>
    internal double MaximumDurationSeconds { get; init; } = ImportedMediaRules.MaximumDurationSeconds;

    /// <summary>Tests: behave as Windows N without the Media Feature Pack.</summary>
    internal bool MediaFoundationAvailable { get; init; } = true;

    /// <summary>Which reader decoded the last file: "mf" or the managed signature (tests and the log).</summary>
    internal string? LastReader { get; private set; }

    public Task<PreparedAudio> PrepareAsync(string sourcePath, CancellationToken cancellationToken) =>
        Task.Run(() => Prepare(sourcePath, cancellationToken), cancellationToken);

    private PreparedAudio Prepare(string sourcePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(sourcePath))
        {
            throw new MediaPreparationException(MediaPreparationFailure.ExtractionFailed, ImportedMediaRules.HresultDetail(unchecked((int)0x80070002)));
        }

        Directory.CreateDirectory(directory);
        var output = Path.Combine(directory, ImportedMediaRules.NewImportFileName());
        var started = Environment.TickCount64;
        try
        {
            var duration = Decode(sourcePath, output, cancellationToken);
            ImportedMediaRules.Validate(duration);
            Log.Audio.Info($"imported media prepared reader={Log.Public(LastReader)} duration={duration:F2}s ms={Environment.TickCount64 - started}");
            return new PreparedAudio(output, duration);
        }
        catch (Exception ex)
        {
            TryDelete(output);
            if (ex is MediaPreparationException prepared)
            {
                Log.Audio.Warning($"imported media failed failure={prepared.Failure} detail={Log.Public(prepared.Detail ?? "-")}");
            }
            else if (ex is not OperationCanceledException)
            {
                Log.Audio.Warning($"imported media failed {Log.Error(ex)}");
            }

            if (ex is MediaPreparationException or OperationCanceledException)
            {
                throw;
            }

            if (ex is InvalidDataException or EndOfStreamException or IOException or ArgumentException)
            {
                throw new MediaPreparationException(MediaPreparationFailure.ExtractionFailed, ImportedMediaRules.HresultDetail(ex.HResult));
            }

            throw;
        }
    }

    private double Decode(string sourcePath, string output, CancellationToken cancellationToken)
    {
        var signature = ManagedAudioReaders.Sniff(sourcePath);
        if (!StartMediaFoundation())
        {
            if (signature == MediaSignature.Unknown)
            {
                throw new MediaPreparationException(MediaPreparationFailure.MediaFoundationMissing);
            }

            return DecodeManaged(signature, sourcePath, output, cancellationToken);
        }

        try
        {
            try
            {
                return DecodeWithMediaFoundation(sourcePath, output, cancellationToken);
            }
            catch (COMException ex) when (IsUnsupported(ex.HResult))
            {
                Log.Audio.Info($"media foundation cannot open the file hr={Log.Public(ImportedMediaRules.HresultDetail(ex.HResult))}");
                TryDelete(output);
                if (signature == MediaSignature.Unknown)
                {
                    throw new MediaPreparationException(MediaPreparationFailure.UnsupportedFormat);
                }

                return DecodeManaged(signature, sourcePath, output, cancellationToken);
            }
            catch (COMException ex) when (ex.HResult == MfEInvalidStreamNumber)
            {
                throw new MediaPreparationException(MediaPreparationFailure.NoAudioTrack);
            }
            catch (COMException ex)
            {
                throw new MediaPreparationException(MediaPreparationFailure.ExtractionFailed, ImportedMediaRules.HresultDetail(ex.HResult));
            }
        }
        finally
        {
            PInvoke.MFShutdown();
        }
    }

    internal static bool IsUnsupported(int hresult) =>
        hresult is MfEUnsupportedByteStreamType or MfETopoCodecNotFound or MfEInvalidMediaType;

    private bool StartMediaFoundation()
    {
        if (!MediaFoundationAvailable)
        {
            return false;
        }

        try
        {
            return PInvoke.MFStartup(MfVersion, MfStartupNoSocket).Succeeded;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Log.Audio.Warning($"media foundation missing {Log.Error(ex)}");
            return false;
        }
    }

    private double DecodeManaged(MediaSignature signature, string sourcePath, string output, CancellationToken cancellationToken)
    {
        LastReader = signature.ToString();
        using var sink = new PreparedWavSink(output, MaximumDurationSeconds, cancellationToken);
        ManagedAudioReaders.Decode(signature, sourcePath, sink);
        return sink.Finish();
    }

    private unsafe double DecodeWithMediaFoundation(string sourcePath, string output, CancellationToken cancellationToken)
    {
        LastReader = "mf";

        // Pass 1: the real sample durations of the compressed stream, not decoded (Mac audioSampleDurationSeconds).
        var sampleSeconds = SumSampleDurations(sourcePath, cancellationToken);
        if (sampleSeconds > MaximumDurationSeconds)
        {
            throw new MediaPreparationException(MediaPreparationFailure.DurationLimitExceeded);
        }

        // Pass 2: decode to float at the native rate and channel count, then 16 kHz mono.
        using var sink = new PreparedWavSink(output, MaximumDurationSeconds, cancellationToken);
        var reader = OpenReader(sourcePath);
        try
        {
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

            var (rate, channels) = CurrentFormat(reader);
            sink.Begin(rate, channels);
            ReadAll(
                reader,
                (sample, flags) =>
                {
                    // The AAC decoder can first announce HE-AAC (double rate, stereo) and correct it with the first
                    // sample: read the type again and restart the resampler.
                    if (flags.HasFlag(MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED))
                    {
                        (rate, channels) = CurrentFormat(reader);
                        sink.Begin(rate, channels);
                    }

                    return WriteFloatSample(sample, channels, sink);
                },
                cancellationToken);
        }
        finally
        {
            Marshal.ReleaseComObject(reader);
        }

        return sink.Finish();
    }

    private static (int Rate, int Channels) CurrentFormat(IMFSourceReader reader)
    {
        reader.GetCurrentMediaType(FirstAudioStream, out var actual);
        try
        {
            actual.GetUINT32(PInvoke.MF_MT_AUDIO_SAMPLES_PER_SECOND, out var rate);
            actual.GetUINT32(PInvoke.MF_MT_AUDIO_NUM_CHANNELS, out var channels);
            return ((int)rate, (int)channels);
        }
        finally
        {
            Marshal.ReleaseComObject(actual);
        }
    }

    private double SumSampleDurations(string sourcePath, CancellationToken cancellationToken)
    {
        var reader = OpenReader(sourcePath);
        try
        {
            long ticks = 0;
            var limitTicks = (long)(MaximumDurationSeconds * TicksPerSecond);
            ReadAll(
                reader,
                (sample, _) =>
                {
                    sample.GetSampleDuration(out var duration);
                    ticks += Math.Max(0, duration);
                    return ticks <= limitTicks;
                },
                cancellationToken);
            return (double)ticks / TicksPerSecond;
        }
        finally
        {
            Marshal.ReleaseComObject(reader);
        }
    }

    private static IMFSourceReader OpenReader(string sourcePath)
    {
        PInvoke.MFCreateSourceReaderFromURL(sourcePath, null, out var reader).ThrowOnFailure();
        try
        {
            reader.SetStreamSelection(AllStreams, false);
            reader.SetStreamSelection(FirstAudioStream, true);
            return reader;
        }
        catch
        {
            Marshal.ReleaseComObject(reader);
            throw;
        }
    }

    /// <summary>Reads samples to the end of the stream; <paramref name="onSample"/> returns false to stop.</summary>
    private static unsafe void ReadAll(IMFSourceReader reader, Func<IMFSample, MF_SOURCE_READER_FLAG, bool> onSample, CancellationToken cancellationToken)
    {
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

            try
            {
                if (((MF_SOURCE_READER_FLAG)flags).HasFlag(MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ERROR))
                {
                    throw new MediaPreparationException(MediaPreparationFailure.ExtractionFailed, "read");
                }

                if (sample is not null && !onSample(sample, (MF_SOURCE_READER_FLAG)flags))
                {
                    return;
                }

                if (((MF_SOURCE_READER_FLAG)flags).HasFlag(MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ENDOFSTREAM))
                {
                    return;
                }
            }
            finally
            {
                if (sample is not null)
                {
                    Marshal.ReleaseComObject(sample);
                }
            }
        }
    }

    private static unsafe bool WriteFloatSample(IMFSample sample, int channels, PreparedWavSink sink)
    {
        sample.ConvertToContiguousBuffer(out var buffer);
        try
        {
            byte* data;
            uint length;
            uint max;
            buffer.Lock(&data, &max, &length);
            try
            {
                var total = (int)(length / 4 / (uint)channels) * channels;
                var samples = new ReadOnlySpan<float>(data, total);
                for (var offset = 0; offset < total; offset += ChunkFrames * channels)
                {
                    sink.Write(samples.Slice(offset, Math.Min(ChunkFrames * channels, total - offset)));
                }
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

        return true;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Audio.Warning($"imported media temp file stays {Log.Error(ex)}");
        }
    }
}
