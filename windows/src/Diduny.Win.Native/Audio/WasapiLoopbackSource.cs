using System.Runtime.InteropServices;
using Diduny.Win.Core.Audio;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;
using Windows.Win32.System.Threading;

namespace Diduny.Win.Native.Audio;

/// <summary>
/// The meeting's system audio (spec 03 section 3.2): full-system loopback of the default render endpoint (eRender,
/// eConsole), as on the Mac; Diduny's own sounds are not excluded (DECISIONS parity rules). Shared mode, event
/// callback, on its own MMCSS "Audio" thread, also woken every buffer period because loopback can send no events in
/// silence. Output: 16 kHz mono float blocks whose total length follows the wall clock: gaps (nothing plays, a lost
/// device) are zeros sized from the packet QPC positions (<see cref="LoopbackClock"/>). A lost stream or a new
/// default render device raises Lost, reopens after 0.75 s, 1.5 s, 3.0 s (spec 03 section 2.3) and raises Recovered,
/// or Unavailable when all three fail. The capture thread never writes files and never waits on the consumer.
/// <see cref="StartAsync"/> throws the COM error when no render device opens.
/// </summary>
public sealed class WasapiLoopbackSource : IMeetingAudioSource
{
    /// <summary>Spec 03 section 2.3: <c>initialRecoveryDelay = 0.75</c>, doubling, 3 re-opens.</summary>
    public static readonly IReadOnlyList<TimeSpan> RecoveryDelays =
        [TimeSpan.FromSeconds(0.75), TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(3.0)];

    private const long BufferTicks = LoopbackClock.TicksPerSecond / 10;

    /// <summary>Packet timestamp jitter below 20 ms is not a gap.</summary>
    private const long ToleranceTicks = LoopbackClock.TicksPerSecond / 50;

    /// <summary>The wall-clock fill stays 50 ms behind now: a packet for that time may still arrive.</summary>
    private const long SlackTicks = LoopbackClock.TicksPerSecond / 20;

    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ManualResetEventSlim stopEvent = new();
    private Thread? thread;
    private volatile bool deviceChanged;
    private LoopbackClock? clock;
    private Mono16kResampler? resampler;
    private float[] floats = [];
    private float[] zeros = [];
    private int rate;
    private int channels;
    private long qpcFrequency;

    public event Action<MeetingAudioBlock>? Block;

    public event Action<MeetingSourceStatus>? StatusChanged;

    /// <summary>16 kHz samples raised so far.</summary>
    internal long OutputSamples { get; private set; }

    internal long Discontinuities { get; private set; }

    internal long ClockAnomalies => clock?.ClockAnomalies ?? 0;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (thread is not null)
        {
            throw new InvalidOperationException("The loopback source was already started");
        }

        thread = new Thread(Run) { IsBackground = true, Name = "Diduny loopback capture" };
        thread.Start();
        try
        {
            await started.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await StopAsync().ConfigureAwait(false);
            throw;
        }
    }

    public Task StopAsync()
    {
        stopEvent.Set();
        var running = thread;
        return running is null ? Task.CompletedTask : Task.Run(running.Join);
    }

    public void Dispose()
    {
        stopEvent.Set();
        if (thread is { IsAlive: true } && !thread.Join(TimeSpan.FromSeconds(2)))
        {
            Log.Audio.Warning($"loopback thread did not stop in time");
            return;
        }

        stopEvent.Dispose();
    }

    private static IMMDeviceEnumerator CreateEnumerator()
    {
        var type = Type.GetTypeFromCLSID(typeof(MMDeviceEnumerator).GUID)!;
        return (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
    }

    private static long NowTicks(long frequency)
    {
        PInvoke.QueryPerformanceCounter(out var now);
        return (long)((Int128)now * LoopbackClock.TicksPerSecond / frequency);
    }

    private unsafe void Run()
    {
        IMMDeviceEnumerator? enumerator = null;
        DefaultDeviceNotifier? notifier = null;
        LoopbackStream? stream = null;
        try
        {
            PInvoke.CoInitializeEx(null, COINIT.COINIT_MULTITHREADED).ThrowOnFailure();
            uint taskIndex = 0;
            using var mmcss = PInvoke.AvSetMmThreadCharacteristics("Audio", ref taskIndex);
            PInvoke.QueryPerformanceFrequency(out qpcFrequency);

            enumerator = CreateEnumerator();
            notifier = new DefaultDeviceNotifier(enumerator, EDataFlow.eRender, () => deviceChanged = true);
            stream = Open(enumerator);
            clock = new LoopbackClock(NowTicks(qpcFrequency), ToleranceTicks);
            started.TrySetResult();
            Log.Audio.Info($"loopback source started rate={rate} channels={channels} period={stream.PeriodMs}ms");

            while (!stopEvent.IsSet)
            {
                var lost = deviceChanged;
                if (!lost)
                {
                    try
                    {
                        Pump(stream);
                    }
                    catch (Exception ex) when (ex is COMException or UnauthorizedAccessException)
                    {
                        Log.Audio.Warning($"loopback stream lost {Log.Error(ex)}");
                        lost = true;
                    }
                }
                else
                {
                    Log.Audio.Info($"loopback default render device changed");
                }

                if (!lost)
                {
                    continue;
                }

                deviceChanged = false;
                stream.Dispose();
                stream = null;
                StatusChanged?.Invoke(MeetingSourceStatus.Lost);
                stream = Reopen(enumerator);
                if (stream is null)
                {
                    if (!stopEvent.IsSet)
                    {
                        Log.Audio.Warning($"loopback recovery failed");
                        StatusChanged?.Invoke(MeetingSourceStatus.Unavailable);
                    }

                    break;
                }

                Log.Audio.Info($"loopback recovered rate={rate} channels={channels}");
                StatusChanged?.Invoke(MeetingSourceStatus.Recovered);
            }

            // The output ends at the wall clock of Stop, then the resampler tail.
            EmitZeros(clock.CatchUp(NowTicks(qpcFrequency), 0, rate));
            Emit(resampler!.Flush());
            Log.Audio.Info($"loopback source stopped wall={clock.WrittenSeconds:0.000}s samples={OutputSamples} discontinuities={Discontinuities} anomalies={ClockAnomalies}");
        }
        catch (Exception ex)
        {
            if (!started.TrySetException(ex))
            {
                Log.Audio.Error($"loopback source failed {Log.Error(ex)}");
                StatusChanged?.Invoke(MeetingSourceStatus.Unavailable);
            }
            else
            {
                Log.Audio.Warning($"loopback source did not start {Log.Error(ex)}");
            }
        }
        finally
        {
            stream?.Dispose();
            notifier?.Dispose();
            if (enumerator is not null)
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
    }

    private LoopbackStream? Reopen(IMMDeviceEnumerator enumerator)
    {
        for (var attempt = 0; attempt < RecoveryDelays.Count; attempt++)
        {
            // Keep the output on the wall clock while the device is away, so the mixer keeps both sources aligned.
            var until = NowTicks(qpcFrequency) + RecoveryDelays[attempt].Ticks;
            while (NowTicks(qpcFrequency) < until)
            {
                if (stopEvent.Wait(100))
                {
                    return null;
                }

                EmitZeros(clock!.CatchUp(NowTicks(qpcFrequency), SlackTicks, rate));
            }

            try
            {
                deviceChanged = false;
                return Open(enumerator);
            }
            catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or MicUnavailableException)
            {
                Log.Audio.Warning($"loopback reopen failed attempt={attempt + 1} {Log.Error(ex)}");
            }
        }

        return null;
    }

    private unsafe LoopbackStream Open(IMMDeviceEnumerator enumerator)
    {
        enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out var device);
        IAudioClient? client = null;
        LoopbackStream? stream = null;
        try
        {
            device.Activate(typeof(IAudioClient).GUID, CLSCTX.CLSCTX_ALL, null, out var clientObject);
            client = (IAudioClient)clientObject;
            client.GetMixFormat(out var mixFormat);
            MicCapture.CaptureFormat format;
            uint periodMs;
            try
            {
                format = MicCapture.ReadFormat(mixFormat);
                client.GetDevicePeriod(out var defaultPeriod, out _);
                periodMs = (uint)Math.Max(1, defaultPeriod / 10_000);
                client.Initialize(
                    AUDCLNT_SHAREMODE.AUDCLNT_SHAREMODE_SHARED,
                    PInvoke.AUDCLNT_STREAMFLAGS_LOOPBACK | PInvoke.AUDCLNT_STREAMFLAGS_EVENTCALLBACK,
                    BufferTicks,
                    0,
                    mixFormat,
                    null);
            }
            finally
            {
                PInvoke.CoTaskMemFree(mixFormat);
            }

            stream = new LoopbackStream(device, client, format, periodMs);
            stream.Start();
            UseFormat(format);
            return stream;
        }
        catch
        {
            if (stream is not null)
            {
                stream.Dispose();
            }
            else
            {
                if (client is not null)
                {
                    Marshal.ReleaseComObject(client);
                }

                Marshal.ReleaseComObject(device);
            }

            throw;
        }
    }

    private void UseFormat(MicCapture.CaptureFormat format)
    {
        if (resampler is not null && (int)format.Rate == rate && format.Channels == channels)
        {
            return;
        }

        if (resampler is not null)
        {
            Emit(resampler.Flush());
        }

        rate = (int)format.Rate;
        channels = format.Channels;
        resampler = new Mono16kResampler(rate, channels);
        zeros = new float[rate / 10 * channels];
    }

    private unsafe void Pump(LoopbackStream stream)
    {
        PInvoke.WaitForSingleObject(stream.Event, stream.PeriodMs);
        var blockAlign = stream.Format.Channels * stream.Format.BitsPerSample / 8;
        while (true)
        {
            stream.Capture.GetNextPacketSize(out var packetFrames);
            if (packetFrames == 0)
            {
                break;
            }

            stream.Capture.GetBuffer(out var data, out var frames, out var flags, out _, out var qpcPosition);
            if ((flags & (uint)_AUDCLNT_BUFFERFLAGS.AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY) != 0)
            {
                Discontinuities++;
                Log.Audio.Warning($"loopback discontinuity count={Discontinuities}");
            }

            var placement = clock!.Place((long)qpcPosition, frames, rate);
            var keep = (int)(frames - placement.SkipFrames);
            var silent = (flags & (uint)_AUDCLNT_BUFFERFLAGS.AUDCLNT_BUFFERFLAGS_SILENT) != 0;
            var count = keep * channels;
            if (keep > 0 && !silent)
            {
                if (floats.Length < count)
                {
                    floats = new float[count];
                }

                MicCapture.ToFloat(data + (placement.SkipFrames * blockAlign), stream.Format, floats.AsSpan(0, count));
            }

            stream.Capture.ReleaseBuffer(frames);

            EmitZeros(placement.FillFrames);
            if (keep > 0)
            {
                if (silent)
                {
                    EmitZeros(keep);
                }
                else
                {
                    Emit(resampler!.Process(floats.AsSpan(0, count)));
                    clock.Advance(keep, rate);
                }
            }
        }

        // Nothing plays: loopback sends nothing, so advance the output to the wall clock.
        EmitZeros(clock!.CatchUp(NowTicks(qpcFrequency), SlackTicks, rate));
    }

    private void EmitZeros(long frames)
    {
        var chunk = zeros.Length / channels;
        while (frames > 0)
        {
            var n = (int)Math.Min(frames, chunk);
            Emit(resampler!.Process(zeros.AsSpan(0, n * channels)));
            clock!.Advance(n, rate);
            frames -= n;
        }
    }

    private void Emit(short[] pcm)
    {
        if (pcm.Length == 0)
        {
            return;
        }

        OutputSamples += pcm.Length;
        Block?.Invoke(new MeetingAudioBlock(Pcm16ToFloat.Convert(pcm)));
    }

    private sealed unsafe class LoopbackStream : IDisposable
    {
        private readonly IMMDevice device;
        private readonly IAudioClient client;
        private readonly Microsoft.Win32.SafeHandles.SafeFileHandle bufferEvent;
        private bool running;

        public LoopbackStream(IMMDevice device, IAudioClient client, MicCapture.CaptureFormat format, uint periodMs)
        {
            this.device = device;
            this.client = client;
            Format = format;
            PeriodMs = periodMs;
            bufferEvent = PInvoke.CreateEvent(null, false, false, null);
            Event = (HANDLE)bufferEvent.DangerousGetHandle();
            client.SetEventHandle(Event);
            // The generic GetService<T> helper goes through the WinRT marshaller and fails the cast; use plain COM.
            var captureIid = typeof(IAudioCaptureClient).GUID;
            client.GetService(&captureIid, out var capturePointer);
            Capture = (IAudioCaptureClient)Marshal.GetObjectForIUnknown((nint)capturePointer);
            Marshal.Release((nint)capturePointer);
        }

        public MicCapture.CaptureFormat Format { get; }

        public uint PeriodMs { get; }

        public HANDLE Event { get; }

        public IAudioCaptureClient Capture { get; }

        public void Start()
        {
            client.Start();
            running = true;
        }

        public void Dispose()
        {
            if (running)
            {
                try
                {
                    client.Stop();
                }
                catch (COMException)
                {
                    // An invalidated device cannot stop; releasing it is enough.
                }
            }

            Marshal.ReleaseComObject(Capture);
            Marshal.ReleaseComObject(client);
            Marshal.ReleaseComObject(device);
            bufferEvent.Dispose();
        }
    }
}
