using Diduny.Win.Core.Logging;
using Diduny.Win.Native.Audio;
using Diduny.Win.Native.Clipboard;
using Diduny.Win.Native.Shell;

namespace Diduny.Win.Main;

/// <summary>The real microphone privacy check (registry) and the ms-settings link.</summary>
public sealed class NativeMicrophonePermission : IMicrophonePermission
{
    public bool? IsAllowed() => MicrophonePrivacy.Read() switch
    {
        MicrophoneAccess.Allowed => true,
        MicrophoneAccess.Denied => false,
        _ => null,
    };

    public void OpenSettings() => _ = Windows.System.Launcher.LaunchUriAsync(new Uri(MicrophonePrivacy.SettingsUri));
}

/// <summary>The HKCU Run value "Diduny" (or "Diduny DEV" / "Diduny TEST") for the running exe.</summary>
public sealed class RegistryStartupRegistration : IStartupRegistration
{
    private readonly LaunchAtLogin run = new(Core.Settings.AppChannelExtensions.DataFolderName(Services.AppInfo.Channel));

    public void Apply(bool enabled)
    {
        try
        {
            if (Environment.ProcessPath is string exe)
            {
                run.Set(enabled, exe);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Log.App.Warning($"launch at login change failed {Log.Error(ex)}");
        }
    }
}

/// <summary>Copy from the Recordings list: a normal clipboard item (the user asked for it), so it may enter history.</summary>
public sealed class NativeTextClipboard : ITextClipboard
{
    // OPEN-QUESTION: the Mac uses the type's clipboardCopyBehavior; spec 05 section 3.4 does not say whether a manual
    // copy stays out of clipboard history on Windows. Default: it is a normal copy.
    public bool SetText(string text) => ClipboardWriter.SetText(text, excludeFromHistory: false);
}

/// <summary>The active capture devices from WASAPI. <see cref="Refresh"/> reads them again.</summary>
public sealed class NativeMicrophoneList : IMicrophoneList
{
    private IReadOnlyList<MicrophoneDevice> devices = [];

    public NativeMicrophoneList() => Refresh();

    public IReadOnlyList<MicrophoneDevice> Devices => devices;

    public event EventHandler? Changed;

    public void Refresh()
    {
        try
        {
            devices = [.. MicCapture.ListDevices().Select(d => new MicrophoneDevice(d.Id, d.Name))];
        }
        catch (Exception ex) when (ex is MicUnavailableException or System.Runtime.InteropServices.COMException)
        {
            Log.Audio.Warning($"microphone list failed {Log.Error(ex)}");
            devices = [];
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
