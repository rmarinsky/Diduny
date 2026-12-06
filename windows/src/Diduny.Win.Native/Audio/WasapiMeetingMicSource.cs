using System.Runtime.InteropServices;
using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Native.Shell;
using Windows.Win32.Media.Audio;

namespace Diduny.Win.Native.Audio;

/// <summary>
/// The meeting's microphone (spec 03 sections 2.3 and 3.3) over the P1 <see cref="MicCapture"/>: 16 kHz mono float
/// blocks on the capture thread. Start throws <see cref="MicrophoneAccessDeniedException"/> when Windows privacy blocks
/// the mic (registry switch or <c>E_ACCESSDENIED</c> at activation) and <see cref="NoMicrophoneException"/> when no
/// mic opens. A lost device, or a new default mic while the mic follows the default, raises Lost and reopens after
/// 0.75 s (same device), 1.5 s and 3.0 s (system default); then Recovered, or Unavailable.
/// </summary>
public sealed class WasapiMeetingMicSource : IMeetingAudioSource
{
    private const int EAccessDenied = unchecked((int)0x80070005);

    private readonly string? preferredDeviceId;
    private readonly Lock gate = new();
    private readonly CancellationTokenSource stopCts = new();
    private MicCapture? current;
    private IMMDeviceEnumerator? enumerator;
    private DefaultDeviceNotifier? notifier;
    private volatile bool onDefaultRoute;
    private bool stopped;
    private bool recovering;

    public WasapiMeetingMicSource(string? preferredDeviceId) => this.preferredDeviceId = preferredDeviceId;

    public event Action<MeetingAudioBlock>? Block;

    public event Action<MeetingSourceStatus>? StatusChanged;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (MicrophonePrivacy.Read() == MicrophoneAccess.Denied)
        {
            throw new MicrophoneAccessDeniedException();
        }

        // MTA thread pool: the enumerator and its callback must not live on the UI thread.
        var open = Task.Run(
            () =>
            {
                IReadOnlyList<MicDevice> devices;
                try
                {
                    devices = MicCapture.ListDevices();
                }
                catch (COMException ex)
                {
                    throw new NoMicrophoneException("Microphone list failed", ex);
                }

                if (devices.Count == 0)
                {
                    throw new NoMicrophoneException();
                }

                Open(preferredDeviceId);
                var type = Type.GetTypeFromCLSID(typeof(MMDeviceEnumerator).GUID)!;
                enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
                notifier = new DefaultDeviceNotifier(enumerator, EDataFlow.eCapture, OnDefaultMicChanged);
            },
            CancellationToken.None);
        try
        {
            await open.WaitAsync(WasapiMicrophoneSource.StartTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            // A start that finishes after the timeout or the cancel must not leave the microphone open.
            _ = open.ContinueWith(_ => Dispose(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            if (ex is TimeoutException)
            {
                Log.Audio.Warning($"meeting mic start timed out");
                throw new NoMicrophoneException("Microphone start timed out", ex);
            }

            throw;
        }
    }

    public Task StopAsync()
    {
        MicCapture? mic;
        lock (gate)
        {
            stopped = true;
            mic = current;
        }

        stopCts.Cancel();
        if (mic is null)
        {
            return Task.CompletedTask;
        }

        return Task.Run(() =>
        {
            // The tail still reaches Block: current is cleared only after the capture thread ends.
            mic.Stop(WasapiMicrophoneSource.TailTimeout);
            lock (gate)
            {
                current = null;
            }

            mic.Dispose();
        });
    }

    public void Dispose()
    {
        MicCapture? mic;
        lock (gate)
        {
            stopped = true;
            mic = current;
            current = null;
        }

        stopCts.Cancel();
        mic?.Dispose();
        notifier?.Dispose();
        notifier = null;
        if (enumerator is not null)
        {
            Marshal.ReleaseComObject(enumerator);
            enumerator = null;
        }
    }

    internal static bool IsAccessDenied(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e.HResult == EAccessDenied)
            {
                return true;
            }
        }

        return false;
    }

    private void Open(string? deviceId)
    {
        var mic = new MicCapture(deviceId);
        mic.Pcm16 += pcm =>
        {
            if (ReferenceEquals(Volatile.Read(ref current), mic))
            {
                Block?.Invoke(new MeetingAudioBlock(Pcm16ToFloat.Convert(pcm)));
            }
        };
        mic.DeviceLost += () => BeginRecovery(mic);
        lock (gate)
        {
            current = mic;
        }

        try
        {
            mic.Start();
        }
        catch (MicUnavailableException ex)
        {
            lock (gate)
            {
                if (current == mic)
                {
                    current = null;
                }
            }

            mic.Dispose();
            if (IsAccessDenied(ex))
            {
                throw new MicrophoneAccessDeniedException("Microphone access denied", ex);
            }

            // OPEN-QUESTION: the port names two start errors; any other open failure is "no microphone", so the
            // meeting continues with system audio (spec 03 section 2.3: "continue with system audio only").
            throw new NoMicrophoneException("Microphone could not be opened", ex);
        }

        onDefaultRoute = deviceId is null || mic.UsedFallback;
        Log.Audio.Info($"meeting mic opened default={onDefaultRoute}");
    }

    private void OnDefaultMicChanged()
    {
        if (onDefaultRoute)
        {
            BeginRecovery(Volatile.Read(ref current));
        }
    }

    private void BeginRecovery(MicCapture? lost)
    {
        lock (gate)
        {
            if (stopped || recovering || lost is null || current != lost)
            {
                return;
            }

            recovering = true;
            current = null;
        }

        _ = Task.Run(() => RecoverAsync(lost));
    }

    private async Task RecoverAsync(MicCapture lost)
    {
        Log.Audio.Warning($"meeting mic lost");
        StatusChanged?.Invoke(MeetingSourceStatus.Lost);
        lost.Stop(TimeSpan.Zero);
        lost.Dispose();

        var delays = WasapiLoopbackSource.RecoveryDelays;
        for (var attempt = 0; attempt < delays.Count; attempt++)
        {
            try
            {
                await Task.Delay(delays[attempt], stopCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                // Spec 03 section 2.3: after the first failure, switch to the system default mic.
                Open(attempt == 0 ? preferredDeviceId : null);
            }
            catch (Exception ex) when (ex is NoMicrophoneException or MicrophoneAccessDeniedException)
            {
                Log.Audio.Warning($"meeting mic reopen failed attempt={attempt + 1} {Log.Error(ex)}");
                continue;
            }

            MicCapture? stray = null;
            lock (gate)
            {
                recovering = false;
                if (stopped)
                {
                    stray = current;
                    current = null;
                }
            }

            if (stray is not null)
            {
                stray.Dispose();
                return;
            }

            Log.Audio.Info($"meeting mic recovered attempt={attempt + 1}");
            StatusChanged?.Invoke(MeetingSourceStatus.Recovered);
            return;
        }

        // recovering stays true: an unavailable mic is not reopened during this meeting.
        Log.Audio.Warning($"meeting mic unavailable");
        StatusChanged?.Invoke(MeetingSourceStatus.Unavailable);
    }
}
