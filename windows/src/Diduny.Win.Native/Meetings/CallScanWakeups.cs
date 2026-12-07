using System.Runtime.InteropServices;
using Diduny.Win.Core.Logging;
using Diduny.Win.Native.Input;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Shell.PropertiesSystem;

namespace Diduny.Win.Native.Meetings;

/// <summary>
/// Scan at once instead of waiting for the next 1 s poll (spec 11 section 7.2): a new audio session on any active
/// endpoint (<c>IAudioSessionNotification</c>), an endpoint added or changed (<c>IMMNotificationClient</c>) and a
/// foreground change (the <c>EVENT_SYSTEM_FOREGROUND</c> hook of <see cref="ForegroundAppWatcher"/>). Callbacks only
/// call <paramref name="wake"/>; they read nothing. Create and dispose on any thread except the keyboard hook's.
/// </summary>
public sealed class CallScanWakeups : IDisposable
{
    private readonly Action wake;
    private readonly ForegroundAppWatcher foreground;
    private readonly List<(IAudioSessionManager2 Manager, SessionNotifier Notifier)> sessions = [];
    private IMMDeviceEnumerator? enumerator;
    private EndpointNotifier? endpoints;
    private bool disposed;

    public CallScanWakeups(Action wake)
    {
        this.wake = wake;
        foreground = new ForegroundAppWatcher(_ => wake());
        foreground.Start();
        Task.Run(Register).Wait(TimeSpan.FromSeconds(2));
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        foreground.Dispose();
        Task.Run(Unregister).Wait(TimeSpan.FromSeconds(2));
    }

    private void Register()
    {
        try
        {
            var type = Type.GetTypeFromCLSID(typeof(MMDeviceEnumerator).GUID)!;
            enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
            endpoints = new EndpointNotifier(wake);
            enumerator.RegisterEndpointNotificationCallback(endpoints);
            foreach (var flow in new[] { EDataFlow.eCapture, EDataFlow.eRender })
            {
                RegisterSessions(flow);
            }

            Log.Audio.Info($"call wakeups registered endpoints={sessions.Count}");
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            Log.Audio.Warning($"call wakeups unavailable {Log.Error(ex)}");
        }
    }

    private unsafe void RegisterSessions(EDataFlow flow)
    {
        enumerator!.EnumAudioEndpoints(flow, DEVICE_STATE.DEVICE_STATE_ACTIVE, out var collection);
        try
        {
            collection.GetCount(out var count);
            for (uint i = 0; i < count; i++)
            {
                collection.Item(i, out var device);
                try
                {
                    device.Activate(typeof(IAudioSessionManager2).GUID, CLSCTX.CLSCTX_ALL, null, out var managerObject);
                    var manager = (IAudioSessionManager2)managerObject;
                    // The session list must be read once before notifications arrive (IAudioSessionNotification docs).
                    var list = manager.GetSessionEnumerator();
                    list.GetCount(out _);
                    Marshal.ReleaseComObject(list);
                    var notifier = new SessionNotifier(wake);
                    manager.RegisterSessionNotification(notifier);
                    sessions.Add((manager, notifier));
                }
                catch (COMException)
                {
                    // That endpoint cannot report sessions; the 1 s poll still sees it.
                }
                finally
                {
                    Marshal.ReleaseComObject(device);
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(collection);
        }
    }

    private void Unregister()
    {
        foreach (var (manager, notifier) in sessions)
        {
            try
            {
                manager.UnregisterSessionNotification(notifier);
            }
            catch (COMException)
            {
                // The audio service went away.
            }

            Marshal.ReleaseComObject(manager);
        }

        sessions.Clear();
        if (enumerator is not null)
        {
            try
            {
                if (endpoints is not null)
                {
                    enumerator.UnregisterEndpointNotificationCallback(endpoints);
                }
            }
            catch (COMException)
            {
                // The audio service went away.
            }

            Marshal.ReleaseComObject(enumerator);
            enumerator = null;
        }
    }

    private sealed class SessionNotifier(Action wake) : IAudioSessionNotification
    {
        public void OnSessionCreated(IAudioSessionControl NewSession) => wake();
    }

    private sealed class EndpointNotifier(Action wake) : IMMNotificationClient
    {
        public void OnDeviceStateChanged(PCWSTR pwstrDeviceId, DEVICE_STATE dwNewState) => wake();

        public void OnDeviceAdded(PCWSTR pwstrDeviceId) => wake();

        public void OnDeviceRemoved(PCWSTR pwstrDeviceId) => wake();

        public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, PCWSTR pwstrDefaultDeviceId) => wake();

        public void OnPropertyValueChanged(PCWSTR pwstrDeviceId, PROPERTYKEY key)
        {
        }
    }
}
