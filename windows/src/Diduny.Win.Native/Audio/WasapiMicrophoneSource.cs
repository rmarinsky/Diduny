using Diduny.Win.Core.Audio;
using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Native.Shell;

namespace Diduny.Win.Native.Audio;

// Port of: the AudioRecorderService start/stop/cancel surface with its device fallback (spec 01 section 2.1 steps
// 3-5 and 10), over MicCapture.
/// <summary>
/// <see cref="IMicrophoneSource"/> over <see cref="MicCapture"/>: 100 ms s16le chunks (<see cref="Pcm16Chunker"/>),
/// the meter level 20 times a second, the 5 s hardware start timeout, and the start fallbacks.
/// </summary>
public sealed class WasapiMicrophoneSource : IMicrophoneSource
{
    /// <summary>Spec 01 section 2.1 step 10 (<c>audioOperationTimeout</c>).</summary>
    public static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Spec 01 section 3.3: the mic tail at Stop, at most 100 ms.</summary>
    public static readonly TimeSpan TailTimeout = TimeSpan.FromMilliseconds(100);

    private readonly Lock gate = new();
    private MicCapture? capture;
    private Pcm16Chunker chunker = new();
    private bool discarding;

    public event Action<byte[]>? AudioChunk;

    public event Action<float>? LevelChanged;

    public event Action? DeviceLost;

    public async Task<MicrophoneStartResult> StartAsync(string? preferredDeviceId, CancellationToken cancellationToken)
    {
        if (MicrophonePrivacy.Read() == MicrophoneAccess.Denied)
        {
            throw new MicrophoneAccessDeniedException();
        }

        var start = Task.Run(() => StartWithFallback(preferredDeviceId), CancellationToken.None);
        MicrophoneStartResult result;
        try
        {
            result = await start.WaitAsync(StartTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            // A start that finishes after the timeout or the cancel must not leave the microphone open.
            _ = start.ContinueWith(_ => Cancel(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            if (ex is TimeoutException)
            {
                Log.Audio.Warning($"mic start timed out");
            }

            throw;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            Cancel();
            cancellationToken.ThrowIfCancellationRequested();
        }

        return result;
    }

    public Task StopAsync()
    {
        MicCapture? running;
        lock (gate)
        {
            running = capture;
            capture = null;
        }

        if (running is null)
        {
            return Task.CompletedTask;
        }

        return Task.Run(() =>
        {
            // The capture thread delivers the buffer that was filling and the resampler tail before it ends.
            running.Stop(TailTimeout);
            byte[]? tail;
            lock (gate)
            {
                tail = chunker.Flush();
            }

            if (tail is not null)
            {
                AudioChunk?.Invoke(tail);
            }

            running.Dispose();
        });
    }

    public void Cancel()
    {
        MicCapture? running;
        lock (gate)
        {
            running = capture;
            capture = null;
            discarding = true;
        }

        if (running is not null)
        {
            _ = Task.Run(() =>
            {
                running.Stop(TimeSpan.Zero);
                running.Dispose();
            });
        }
    }

    private MicrophoneStartResult StartWithFallback(string? preferredDeviceId)
    {
        IReadOnlyList<MicDevice> devices;
        try
        {
            devices = MicCapture.ListDevices();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or MicUnavailableException)
        {
            Log.Audio.Warning($"mic list failed {Log.Error(ex)}");
            devices = [];
        }

        if (devices.Count == 0)
        {
            throw new NoMicrophoneException();
        }

        // Preferred (MicCapture falls back to the default itself when it is missing), then the default, then the
        // other active devices. OPEN-QUESTION: spec 01 orders the rest built-in, wired, Bluetooth; WASAPI gives no
        // transport here, so the rest go in enumeration order.
        var candidates = new List<string?> { preferredDeviceId };
        if (preferredDeviceId is not null)
        {
            candidates.Add(null);
        }

        candidates.AddRange(devices.Select(d => (string?)d.Id).Where(id => id != preferredDeviceId));

        Exception? last = null;
        for (var i = 0; i < candidates.Count; i++)
        {
            var id = candidates[i];
            var mic = new MicCapture(id);
            Attach(mic);
            lock (gate)
            {
                chunker = new Pcm16Chunker();
                discarding = false;
            }

            try
            {
                mic.Start();
            }
            catch (MicUnavailableException ex)
            {
                Log.Audio.Warning($"mic start failed attempt={i + 1} {Log.Error(ex)}");
                mic.Dispose();
                last = ex;
                continue;
            }

            var device = mic.Device ?? new MicDevice(id ?? string.Empty, string.Empty);
            var usedFallback = preferredDeviceId is not null && (i > 0 || mic.UsedFallback);
            var isDefault = id is null || (i == 0 && mic.UsedFallback);
            lock (gate)
            {
                capture = mic;
            }

            Log.Audio.Info($"mic source started attempt={i + 1} fallback={usedFallback}");
            return new MicrophoneStartResult(
                new RecordingDeviceInfo
                {
                    Uid = device.Id,
                    Name = device.Name,
                    // OPEN-QUESTION: MicCapture does not expose the endpoint transport and mix format yet; the row
                    // stores "unknown" and the recorded format (16 kHz mono).
                    TransportType = "unknown",
                    SampleRate = 16000,
                    ChannelCount = 1,
                    WasDefaultRoute = isDefault,
                },
                UsedFallback: usedFallback,
                FallbackIsSystemDefault: usedFallback && isDefault);
        }

        throw last ?? new MicUnavailableException("Microphone could not be opened");
    }

    private void Attach(MicCapture mic)
    {
        mic.Pcm16 += pcm =>
        {
            List<byte[]>? chunks = null;
            float? level = null;
            lock (gate)
            {
                if (discarding || (capture is not null && capture != mic))
                {
                    return;
                }

                chunker.Add(pcm, c => (chunks ??= []).Add(c), l => level = l);
            }

            if (level is { } value)
            {
                LevelChanged?.Invoke(value);
            }

            if (chunks is not null)
            {
                foreach (var chunk in chunks)
                {
                    AudioChunk?.Invoke(chunk);
                }
            }
        };
        mic.DeviceLost += () => DeviceLost?.Invoke();
    }
}
