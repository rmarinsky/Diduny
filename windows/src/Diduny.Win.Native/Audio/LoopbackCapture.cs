using System.Runtime.InteropServices;
using Diduny.Win.Core.Logging;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;
using Windows.Win32.System.Threading;

namespace Diduny.Win.Native.Audio;

/// <summary>
/// P0 loopback spike (spec 03 sections 3.1 and 3.2). Full-system loopback of the default render endpoint, as on the
/// Mac: Diduny's own sounds are not excluded. Event-driven, also woken by a timer of one buffer period, because
/// loopback sends no events in silence on some builds. Gaps are filled with zeros from the stream clock (QPC
/// position of each packet), so the file keeps wall-clock time. The spike writes the mix format as is
/// (usually 48 kHz float stereo); resampling to 16 kHz mono is P3 work.
/// </summary>
public sealed unsafe class LoopbackCapture : IDisposable
{
    private const long ReferenceTimesPerSecond = 10_000_000;

    /// <summary>A gap longer than this between packets is a clock error, not silence (the wall-clock fill covers real silence).</summary>
    private const long MaxGapSeconds = 10;

    private readonly Thread thread;
    private readonly string outputPath;
    private volatile bool stopRequested;
    private Exception? failure;

    public LoopbackCapture(string outputPath)
    {
        this.outputPath = outputPath;
        thread = new Thread(Run) { IsBackground = true, Name = "Diduny loopback capture" };
    }

    public LoopbackStats Stats { get; } = new();

    public void Start() => thread.Start();

    public LoopbackStats Stop()
    {
        stopRequested = true;
        thread.Join();
        if (failure is not null)
        {
            throw new InvalidOperationException("Loopback capture failed", failure);
        }

        return Stats;
    }

    public void Dispose()
    {
        if (thread.IsAlive)
        {
            stopRequested = true;
            thread.Join();
        }
    }

    private void Run()
    {
        try
        {
            Capture();
        }
        catch (Exception ex)
        {
            failure = ex;
            Log.Audio.Error($"loopback capture failed {Log.Error(ex)}");
        }
    }

    private void Capture()
    {
        PInvoke.CoInitializeEx(null, COINIT.COINIT_MULTITHREADED).ThrowOnFailure();
        uint taskIndex = 0;
        var mmcss = PInvoke.AvSetMmThreadCharacteristics("Audio", ref taskIndex);

        var enumeratorType = Type.GetTypeFromCLSID(typeof(MMDeviceEnumerator).GUID)!;
        var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(enumeratorType)!;
        enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out var device);

        device.Activate(typeof(IAudioClient).GUID, CLSCTX.CLSCTX_ALL, null, out var clientObject);
        var client = (IAudioClient)clientObject;

        client.GetMixFormat(out var mixFormat);
        var format = *mixFormat;
        var formatBytes = new byte[sizeof(WAVEFORMATEX) + format.cbSize];
        Marshal.Copy((nint)mixFormat, formatBytes, 0, formatBytes.Length);

        client.GetDevicePeriod(out var defaultPeriod, out _);
        // A 100 ms buffer; the loop wakes on events or every period.
        client.Initialize(
            AUDCLNT_SHAREMODE.AUDCLNT_SHAREMODE_SHARED,
            PInvoke.AUDCLNT_STREAMFLAGS_LOOPBACK | PInvoke.AUDCLNT_STREAMFLAGS_EVENTCALLBACK,
            ReferenceTimesPerSecond / 10,
            0,
            mixFormat,
            null);
        PInvoke.CoTaskMemFree(mixFormat);

        using var bufferEvent = PInvoke.CreateEvent(null, false, false, null);
        client.SetEventHandle((HANDLE)bufferEvent.DangerousGetHandle());
        // The generic GetService<T> helper goes through the WinRT marshaller and fails the cast; use plain COM.
        var captureIid = typeof(IAudioCaptureClient).GUID;
        client.GetService(&captureIid, out var capturePointer);
        var capture = (IAudioCaptureClient)Marshal.GetObjectForIUnknown((nint)capturePointer);
        Marshal.Release((nint)capturePointer);

        var sampleRate = format.nSamplesPerSec;
        var blockAlign = format.nBlockAlign;
        Stats.SampleRate = sampleRate;
        Stats.Channels = format.nChannels;
        var periodMs = (uint)Math.Max(1, defaultPeriod / 10_000);

        using var writer = new WavWriter(outputPath, formatBytes);
        PInvoke.QueryPerformanceFrequency(out var qpcFrequency);
        PInvoke.QueryPerformanceCounter(out var startQpc);
        // Packet QPC positions are in 100 ns units.
        var startRef = (long)((Int128)startQpc * ReferenceTimesPerSecond / qpcFrequency);
        long framesWritten = 0;
        var zeros = new byte[blockAlign * (int)(sampleRate / 10)];

        void WriteSilence(long frames)
        {
            Stats.SilenceFramesFilled += frames;
            while (frames > 0)
            {
                var n = (int)Math.Min(frames, zeros.Length / blockAlign);
                writer.Write(zeros.AsSpan(0, n * blockAlign));
                framesWritten += n;
                frames -= n;
            }
        }

        client.Start();
        Log.Audio.Info($"loopback started rate={sampleRate} channels={format.nChannels} period={periodMs}ms");

        while (!stopRequested)
        {
            PInvoke.WaitForSingleObject(bufferEvent, periodMs);

            while (true)
            {
                capture.GetNextPacketSize(out var packetFrames);
                if (packetFrames == 0)
                {
                    break;
                }

                capture.GetBuffer(out var data, out var frames, out var flags, out _, out var qpcPosition);

                // Place the packet on the wall-clock timeline; fill a gap before it with zeros.
                var expectedStart = (long)((Int128)((long)qpcPosition - startRef) * sampleRate / ReferenceTimesPerSecond);
                var gap = expectedStart - framesWritten;
                if (gap > MaxGapSeconds * sampleRate)
                {
                    // A clock jump, not silence: never write minutes of zeros from one bad timestamp.
                    Stats.ClockAnomalies++;
                    Log.Audio.Warning($"loopback packet clock jumped {gap} frames - ignoring the gap");
                }
                else if (gap > 0)
                {
                    WriteSilence(gap);
                }

                var silent = (flags & (uint)_AUDCLNT_BUFFERFLAGS.AUDCLNT_BUFFERFLAGS_SILENT) != 0;
                if ((flags & (uint)_AUDCLNT_BUFFERFLAGS.AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY) != 0)
                {
                    Stats.Discontinuities++;
                    Log.Audio.Warning($"loopback discontinuity at frame {framesWritten}");
                }

                if (silent)
                {
                    WriteSilence(frames);
                }
                else
                {
                    writer.Write(new ReadOnlySpan<byte>(data, (int)(frames * blockAlign)));
                    framesWritten += frames;
                    Stats.AudioFrames += frames;
                }

                Stats.Packets++;
                capture.ReleaseBuffer(frames);
            }

            // Nothing plays: loopback sends nothing, so advance the file to the wall clock, minus one period of slack
            // for a packet that may still arrive.
            PInvoke.QueryPerformanceCounter(out var nowQpc);
            var wallFrames = (long)((Int128)(nowQpc - startQpc) * sampleRate / qpcFrequency);
            var slack = sampleRate * periodMs * 2 / 1000;
            if (wallFrames - slack > framesWritten)
            {
                WriteSilence(wallFrames - slack - framesWritten);
            }
        }

        client.Stop();
        PInvoke.QueryPerformanceCounter(out var endQpc);
        var totalWallFrames = (long)((Int128)(endQpc - startQpc) * sampleRate / qpcFrequency);
        if (totalWallFrames > framesWritten)
        {
            WriteSilence(totalWallFrames - framesWritten);
        }

        Stats.WallSeconds = (double)(endQpc - startQpc) / qpcFrequency;
        Stats.FileSeconds = (double)framesWritten / sampleRate;
        Log.Audio.Info($"loopback stopped wall={Stats.WallSeconds:0.000}s file={Stats.FileSeconds:0.000}s packets={Stats.Packets} discontinuities={Stats.Discontinuities}");

        mmcss.Dispose();

        Marshal.ReleaseComObject(capture);
        Marshal.ReleaseComObject(client);
        Marshal.ReleaseComObject(device);
        Marshal.ReleaseComObject(enumerator);
    }
}

public sealed class LoopbackStats
{
    public uint SampleRate { get; set; }

    public int Channels { get; set; }

    public long Packets { get; set; }

    public long AudioFrames { get; set; }

    public long SilenceFramesFilled { get; set; }

    public long Discontinuities { get; set; }

    public long ClockAnomalies { get; set; }

    public double WallSeconds { get; set; }

    public double FileSeconds { get; set; }
}

/// <summary>A WAV file with a format chunk copied from WASAPI; the header is patched on dispose.</summary>
internal sealed class WavWriter : IDisposable
{
    private readonly FileStream stream;
    private readonly int formatLength;
    private long dataBytes;

    public WavWriter(string path, byte[] waveFormat)
    {
        stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        formatLength = waveFormat.Length;
        using var w = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        w.Write("RIFF"u8);
        w.Write(0u);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write((uint)waveFormat.Length);
        w.Write(waveFormat);
        w.Write("data"u8);
        w.Write(0u);
    }

    public void Write(ReadOnlySpan<byte> bytes)
    {
        stream.Write(bytes);
        dataBytes += bytes.Length;
    }

    public void Dispose()
    {
        stream.Position = 4;
        stream.Write(BitConverter.GetBytes((uint)(4 + 8 + formatLength + 8 + dataBytes)));
        stream.Position = 12 + 8 + formatLength + 4;
        stream.Write(BitConverter.GetBytes((uint)dataBytes));
        stream.Dispose();
    }
}
