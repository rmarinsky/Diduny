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

    /// <summary>Modes and shortcuts: records new keys through the hook (P2).</summary>
    public IShortcutRecorder ShortcutRecorder { get; init; } = new NoShortcutRecorder();

    /// <summary>Account, Plan (P4): billing/me, checkout, renewal. Null hides the Plan group.</summary>
    public Core.Billing.IBillingService? Billing { get; init; }

    /// <summary>P6 S5: Account Sign-in methods (Add an email), Telegram and Notifications; null hides them.</summary>
    public IAccountExtrasSource? AccountExtras { get; init; }

    /// <summary>About (P4): runs the Velopack check (the host applies a downloaded update when idle).</summary>
    public Func<Task<UpdateCheckResult>> CheckForUpdates { get; init; } = () => Task.FromResult(UpdateCheckResult.NotInstalled);

    /// <summary>About (P4): the newest version the last update check found.</summary>
    public Func<string?> LatestVersion { get; init; } = () => null;

    /// <summary>About, Diagnostics (P4): where the settings file and the logs are.</summary>
    public AppPaths Paths { get; init; } = AppPaths.ForChannel(AppInfo.Channel);

    /// <summary>Modes and shortcuts, "Add an app": apps with a window open now.</summary>
    public Func<IReadOnlyList<string>> RunningApps { get; init; } = Native.Shell.RunningApps.WithWindows;

    /// <summary>P5 S1: the Engines page (Local models, Providers); null hides it.</summary>
    public Pages.Engines.EnginePageServices? Engines { get; init; }

    /// <summary>P7 A: calendar providers and the connection (Meetings, Calendar tab); null hides the tab.</summary>
    public CalendarComposition? Calendar { get; init; }
    /// <summary>P7 D: trim, versions, transcribe again, Translate (spec 12 section 9); null hides them.</summary>
    public IRecordingTools? RecordingTools { get; init; }
    /// <summary>P7 B: the calendar reminder settings (Meetings page groups, Vocabulary "Meetings"); null hides them.</summary>
    public Calendar.CalendarSettingsSource? CalendarReminders { get; init; }

    /// <summary>P8 S5: words and replacements learned from typing (Vocabulary "Waiting for you", the Overview pending card); null hides them.</summary>
    public Core.Vocabulary.VocabularyStore? VocabularyLearning { get; init; }

    /// <summary>P10 CLI: General → Agents (command line tool, skill, settings file). Null hides the group.</summary>
    public IAgentsSettings? Agents { get; init; }
}
