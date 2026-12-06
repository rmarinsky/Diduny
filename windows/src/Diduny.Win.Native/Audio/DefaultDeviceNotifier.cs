using System.Runtime.InteropServices;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;

namespace Diduny.Win.Native.Audio;

/// <summary>
/// <c>IMMNotificationClient</c> that reports a change of the default eConsole endpoint of one flow (spec 03 sections
/// 3.2 and 3.3). The callback runs on a system thread: it only sets a flag or queues work. Keep a reference to this
/// object until <see cref="Dispose"/>; the enumerator does not hold one.
/// </summary>
internal sealed class DefaultDeviceNotifier : IMMNotificationClient, IDisposable
{
    private readonly EDataFlow flow;
    private readonly Action changed;
    private readonly IMMDeviceEnumerator enumerator;
    private bool registered;

    public DefaultDeviceNotifier(IMMDeviceEnumerator enumerator, EDataFlow flow, Action changed)
    {
        this.enumerator = enumerator;
        this.flow = flow;
        this.changed = changed;
        enumerator.RegisterEndpointNotificationCallback(this);
        registered = true;
    }

    public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, PCWSTR pwstrDefaultDeviceId)
    {
        if (flow == this.flow && role == ERole.eConsole)
        {
            changed();
        }
    }

    public void OnDeviceStateChanged(PCWSTR pwstrDeviceId, DEVICE_STATE dwNewState)
    {
    }

    public void OnDeviceAdded(PCWSTR pwstrDeviceId)
    {
    }

    public void OnDeviceRemoved(PCWSTR pwstrDeviceId)
    {
    }

    public void OnPropertyValueChanged(PCWSTR pwstrDeviceId, PROPERTYKEY key)
    {
    }

    public void Dispose()
    {
        if (registered)
        {
            registered = false;
            try
            {
                enumerator.UnregisterEndpointNotificationCallback(this);
            }
            catch (COMException)
            {
                // The audio service went away: nothing to unregister.
            }
        }
    }
}
