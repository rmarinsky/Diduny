using System.Runtime.InteropServices;
using Diduny.Win.Core.Audio;
using Diduny.Win.Core.Logging;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;
using Windows.Win32.System.Power;

namespace Diduny.Win.Native.Audio;

/// <summary>A capture endpoint. <see cref="Name"/> is a device name: never log it.</summary>
public sealed record MicDevice(string Id, string Name);

/// <summary>Thrown when no microphone can be opened ("No microphone found", spec 01 section 1.3).</summary>
public sealed class MicUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Microphone capture for dictation (spec 01 section 3.3), the Windows side of AudioRecorderService
/// (Diduny/Core/Services/AudioRecorderService.swift). WASAPI shared mode, event-driven, on its own MMCSS "Audio"
/// thread. The mix format is down-mixed and resampled to 16 kHz mono s16le (<see cref="Mono16kResampler"/>), and each
/// converted buffer goes to <see cref="Pcm16"/> on the capture thread; the consumers (WAV file, realtime pipe, VAD)
/// copy what they need. The PC stays awake while it records.
/// </summary>
public sealed unsafe class MicCapture : IDisposable
{
    private const long ReferenceTimesPerSecond = 10_000_000;
    private const int AudclntEDeviceInvalidated = unchecked((int)0x88890004);
    private static readonly Guid SubtypeIeeeFloat = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly Guid SubtypePcm = new("00000001-0000-0010-8000-00aa00389b71");
    private readonly string? preferredDeviceId;
    private readonly ManualResetEventSlim opened = new();
    private Thread? thread;
    private volatile bool stopRequested;
    private Exception? openFailure;

    public MicCapture(string? preferredDeviceId) => this.preferredDeviceId = preferredDeviceId;

    /// <summary>16 kHz mono s16le, raised on the capture thread.</summary>
    public event Action<short[]>? Pcm16;

    /// <summary>The 0...1 meter level of each buffer (AudioLevel.normalized), raised on the capture thread.</summary>
    public event Action<float>? Level;

    /// <summary>The device went away mid-recording ("Microphone disconnected"). The audio so far is kept.</summary>
    public event Action? DeviceLost;

    public MicDevice? Device { get; private set; }

    /// <summary>True when the preferred device was not available and the default one is used instead.</summary>
    public bool UsedFallback { get; private set; }

    public static IReadOnlyList<MicDevice> ListDevices()
    {
        var enumerator = CreateEnumerator();
        try
        {
            enumerator.EnumAudioEndpoints(EDataFlow.eCapture, DEVICE_STATE.DEVICE_STATE_ACTIVE, out var collection);
            collection.GetCount(out var count);
            var result = new List<MicDevice>((int)count);
            for (uint i = 0; i < count; i++)
            {
                collection.Item(i, out var device);
                result.Add(Describe(device));
                Marshal.ReleaseComObject(device);
            }

            Marshal.ReleaseComObject(collection);
            return result;
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }
    }

    /// <summary>Opens the device and starts capture. Throws <see cref="MicUnavailableException"/> when no device opens.</summary>
    public void Start()
    {
        thread = new Thread(Run) { IsBackground = true, Name = "Diduny mic capture" };
        thread.Start();
        opened.Wait();
        if (openFailure is not null)
        {
            thread.Join();
            throw openFailure as MicUnavailableException ?? new MicUnavailableException("Microphone could not be opened", openFailure);
        }
    }

    /// <summary>Stops capture after the buffer that is filling now (at most <paramref name="tailTimeout"/>), and
    /// delivers the resampler tail.</summary>
    public void Stop(TimeSpan tailTimeout)
    {
        stopRequested = true;
        if (thread is not null && !thread.Join(tailTimeout + TimeSpan.FromSeconds(2)))
        {
            Log.Audio.Warning($"mic capture thread did not stop in time");
        }
    }

    public void Dispose()
    {
        if (thread is { IsAlive: true })
        {
            Stop(TimeSpan.FromMilliseconds(100));
        }

        opened.Dispose();
    }

    /// <summary>P6 S4: the id of the default capture device (the one a recording with no preference opens); null when none.</summary>
    public static string? DefaultDeviceId()
    {
        var enumerator = CreateEnumerator();
        try
        {
            enumerator.GetDefaultAudioEndpoint(EDataFlow.eCapture, ERole.eConsole, out var device);
            device.GetId(out var idPointer);
            var id = idPointer.ToString();
            PInvoke.CoTaskMemFree(idPointer.Value);
            Marshal.ReleaseComObject(device);
            return id;
        }
        catch (COMException)
        {
            return null;
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }
    }

    private static IMMDeviceEnumerator CreateEnumerator()
    {
        var type = Type.GetTypeFromCLSID(typeof(MMDeviceEnumerator).GUID)!;
        return (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
    }

    private static MicDevice Describe(IMMDevice device)
    {
        device.GetId(out var idPointer);
        var id = idPointer.ToString();
        PInvoke.CoTaskMemFree(idPointer.Value);
        var name = string.Empty;
        try
        {
            device.OpenPropertyStore(Windows.Win32.System.Com.STGM.STGM_READ, out var store);
            var key = PInvoke.PKEY_Device_FriendlyName;
            store.GetValue(&key, out var value);
            if (value.Anonymous.Anonymous.vt == Windows.Win32.System.Variant.VARENUM.VT_LPWSTR)
            {
                name = value.Anonymous.Anonymous.Anonymous.pwszVal.ToString();
            }

            PInvoke.PropVariantClear(ref value);
            Marshal.ReleaseComObject(store);
        }
        catch (COMException)
        {
            // A device without a name is still usable.
        }

        return new MicDevice(id, name);
    }

    private IMMDevice OpenDevice(IMMDeviceEnumerator enumerator)
    {
        if (!string.IsNullOrEmpty(preferredDeviceId))
        {
            try
            {
                enumerator.GetDevice(preferredDeviceId, out var preferred);
                preferred.GetState(out var state);
                if (state == DEVICE_STATE.DEVICE_STATE_ACTIVE)
                {
                    return preferred;
                }

                Marshal.ReleaseComObject(preferred);
            }
            catch (Exception ex) when (ex is COMException or ArgumentException)
            {
                // Unplugged, removed or a stale id (E_INVALIDARG): fall back to the default device.
            }

            UsedFallback = true;
        }

        try
        {
            // OPEN-QUESTION spec 01 section 3.3: eConsole or eCommunications; the Mac has one "System Default".
            enumerator.GetDefaultAudioEndpoint(EDataFlow.eCapture, ERole.eConsole, out var device);
            return device;
        }
        catch (COMException ex)
        {
            throw new MicUnavailableException("No microphone found", ex);
        }
    }

    private void Run()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        var awake = false;
        try
        {
            PInvoke.CoInitializeEx(null, COINIT.COINIT_MULTITHREADED).ThrowOnFailure();
            uint taskIndex = 0;
            using var mmcss = PInvoke.AvSetMmThreadCharacteristics("Audio", ref taskIndex);

            enumerator = CreateEnumerator();
            device = OpenDevice(enumerator);
            Device = Describe(device);
            device.Activate(typeof(IAudioClient).GUID, CLSCTX.CLSCTX_ALL, null, out var clientObject);
            client = (IAudioClient)clientObject;

            client.GetMixFormat(out var mixFormat);
            var format = ReadFormat(mixFormat);
            client.Initialize(AUDCLNT_SHAREMODE.AUDCLNT_SHAREMODE_SHARED, PInvoke.AUDCLNT_STREAMFLAGS_EVENTCALLBACK, ReferenceTimesPerSecond / 10, 0, mixFormat, null);
            PInvoke.CoTaskMemFree(mixFormat);

            using var bufferEvent = PInvoke.CreateEvent(null, false, false, null);
            client.SetEventHandle((HANDLE)bufferEvent.DangerousGetHandle());
            var captureIid = typeof(IAudioCaptureClient).GUID;
            client.GetService(&captureIid, out var capturePointer);
            capture = (IAudioCaptureClient)Marshal.GetObjectForIUnknown((nint)capturePointer);
            Marshal.Release((nint)capturePointer);

            var resampler = new Mono16kResampler((int)format.Rate, format.Channels);
            client.Start();
            awake = PInvoke.SetThreadExecutionState(EXECUTION_STATE.ES_CONTINUOUS | EXECUTION_STATE.ES_SYSTEM_REQUIRED) != 0;
            Log.Audio.Info($"mic started rate={format.Rate} channels={format.Channels} float={format.IsFloat} fallback={UsedFallback}");
            opened.Set();

            var floats = new float[format.Rate * format.Channels / 5];
            var stopping = false;
            while (true)
            {
                PInvoke.WaitForSingleObject(bufferEvent, stopping ? 100u : 200u);
                try
                {
                    Drain(capture, format, resampler, ref floats);
                }
                catch (COMException ex) when (ex.HResult == AudclntEDeviceInvalidated)
                {
                    Log.Audio.Warning($"mic device lost");
                    DeviceLost?.Invoke();
                    break;
                }

                if (stopping)
                {
                    break;
                }

                // Stop: one more wait for the buffer that was filling at Stop (spec 01: at most 100 ms), then drain.
                stopping = stopRequested;
            }

            var tail = resampler.Flush();
            if (tail.Length > 0)
            {
                Pcm16?.Invoke(tail);
            }

            client.Stop();
            Log.Audio.Info($"mic stopped");
        }
        catch (Exception ex)
        {
            if (!opened.IsSet)
            {
                openFailure = ex;
            }
            else
            {
                Log.Audio.Error($"mic capture failed {Log.Error(ex)}");
                DeviceLost?.Invoke();
            }
        }
        finally
        {
            if (awake)
            {
                PInvoke.SetThreadExecutionState(EXECUTION_STATE.ES_CONTINUOUS);
            }

            foreach (var o in new object?[] { capture, client, device, enumerator })
            {
                if (o is not null)
                {
                    Marshal.ReleaseComObject(o);
                }
            }

            opened.Set();
        }
    }

    private void Drain(IAudioCaptureClient capture, CaptureFormat format, Mono16kResampler resampler, ref float[] floats)
    {
        while (true)
        {
            capture.GetNextPacketSize(out var packetFrames);
            if (packetFrames == 0)
            {
                return;
            }

            capture.GetBuffer(out var data, out var frames, out var flags, out _, out _);
            var count = (int)frames * format.Channels;
            if (floats.Length < count)
            {
                floats = new float[count];
            }

            var span = floats.AsSpan(0, count);
            if ((flags & (uint)_AUDCLNT_BUFFERFLAGS.AUDCLNT_BUFFERFLAGS_SILENT) != 0)
            {
                span.Clear();
            }
            else
            {
                ToFloat(data, format, span);
            }

            capture.ReleaseBuffer(frames);
            var pcm = resampler.Process(span);
            if (pcm.Length > 0)
            {
                Level?.Invoke(AudioLevel.OfPcm16(pcm));
                Pcm16?.Invoke(pcm);
            }
        }
    }

    /// <summary>Interleaved samples of a shared-mode buffer as float; <paramref name="span"/> holds frames x channels.</summary>
    internal static void ToFloat(byte* data, CaptureFormat format, Span<float> span)
    {
        var count = span.Length;
        if (format.IsFloat)
        {
            new ReadOnlySpan<float>(data, count).CopyTo(span);
        }
        else if (format.BitsPerSample == 16)
        {
            var src = new ReadOnlySpan<short>(data, count);
            for (var i = 0; i < count; i++)
            {
                span[i] = src[i] / 32768f;
            }
        }
        else
        {
            var src = new ReadOnlySpan<int>(data, count);
            for (var i = 0; i < count; i++)
            {
                span[i] = src[i] / 2147483648f;
            }
        }
    }

    internal static CaptureFormat ReadFormat(WAVEFORMATEX* f)
    {
        var isFloat = f->wFormatTag == 3; // WAVE_FORMAT_IEEE_FLOAT
        var bits = f->wBitsPerSample;
        if (f->wFormatTag == 0xFFFE && f->cbSize >= 22) // WAVE_FORMAT_EXTENSIBLE
        {
            var ext = (WAVEFORMATEXTENSIBLE*)f;
            isFloat = ext->SubFormat == SubtypeIeeeFloat;
            if (!isFloat && ext->SubFormat != SubtypePcm)
            {
                throw new MicUnavailableException("Unsupported microphone format");
            }
        }

        if ((isFloat && bits != 32) || (!isFloat && bits is not (16 or 32)))
        {
            throw new MicUnavailableException("Unsupported microphone format");
        }

        return new CaptureFormat(f->nSamplesPerSec, f->nChannels, isFloat, bits);
    }

    internal readonly record struct CaptureFormat(uint Rate, int Channels, bool IsFloat, int BitsPerSample);
}
