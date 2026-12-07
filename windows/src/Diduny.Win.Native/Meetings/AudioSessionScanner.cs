using System.Runtime.InteropServices;
using Diduny.Win.Core.Meetings.Detection;
using Windows.Win32;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;

namespace Diduny.Win.Native.Meetings;

/// <summary>
/// Spec 11 section 7.2, the Core Audio per-process I/O of the Mac: every active capture (input) and render (output)
/// endpoint, its <c>IAudioSessionManager2</c> sessions, each session that is <c>AudioSessionStateActive</c> with its
/// process id. PIDs map to client images through <see cref="ProcessTable"/> (WebView2 walk, own tree excluded).
/// Throws <see cref="COMException"/> when the session API is not there; the caller then reads the ConsentStore.
/// </summary>
internal static class AudioSessionScanner
{
    public static IReadOnlyList<CallAudioProcess> Scan(ProcessTable processes)
    {
        var input = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var output = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var type = Type.GetTypeFromCLSID(typeof(MMDeviceEnumerator).GUID)!;
        var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
        try
        {
            Collect(enumerator, EDataFlow.eCapture, processes, input);
            Collect(enumerator, EDataFlow.eRender, processes, output);
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }

        return input.Union(output, StringComparer.OrdinalIgnoreCase)
            .Select(image => new CallAudioProcess(image, input.Contains(image), output.Contains(image)))
            .ToList();
    }

    private static unsafe void Collect(IMMDeviceEnumerator enumerator, EDataFlow flow, ProcessTable processes, HashSet<string> images)
    {
        enumerator.EnumAudioEndpoints(flow, DEVICE_STATE.DEVICE_STATE_ACTIVE, out var collection);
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
                    try
                    {
                        CollectSessions(manager, processes, images);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(manager);
                    }
                }
                catch (COMException)
                {
                    // One endpoint went away meanwhile; the others still count.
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

    private static void CollectSessions(IAudioSessionManager2 manager, ProcessTable processes, HashSet<string> images)
    {
        var sessions = manager.GetSessionEnumerator();
        try
        {
            sessions.GetCount(out var count);
            for (var i = 0; i < count; i++)
            {
                sessions.GetSession(i, out var control);
                try
                {
                    if (control is not IAudioSessionControl2 session)
                    {
                        continue;
                    }

                    session.GetState(out var state);
                    if (state != AudioSessionState.AudioSessionStateActive)
                    {
                        continue;
                    }

                    // The system sounds session has no single process (pid 0).
                    session.GetProcessId(out var pid);
                    if (processes.ClientImage(pid) is { } image)
                    {
                        images.Add(image);
                    }
                }
                catch (COMException)
                {
                    // The session closed meanwhile.
                }
                finally
                {
                    Marshal.ReleaseComObject(control);
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(sessions);
        }
    }
}
