using Diduny.Win.Core.Settings;
using Diduny.Win.Services;

namespace Diduny.Win.Main;

/// <summary>Everything the P1 pages need. The host fills it once and passes it to <see cref="MainWindow.UsePages"/>.</summary>
public sealed class MainWindowServices
{
    public required Localizer Strings { get; init; }

    public required SettingsStore Settings { get; init; }

    /// <summary>Decides whether Account shows the proxy URL field (dev and test builds, feature account-proxy-url).</summary>
    public required AppChannel Channel { get; init; }

    public required IRecordingsSource Recordings { get; init; }

    public required IAccountSource Account { get; init; }

    public required IMicrophoneList Microphones { get; init; }

    public IMicrophonePermission MicrophonePermission { get; init; } = new NativeMicrophonePermission();

    public IStartupRegistration Startup { get; init; } = new RegistryStartupRegistration();

    public ITextClipboard Clipboard { get; init; } = new NativeTextClipboard();
}
