using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Onboarding;
using Diduny.Win.Core.Settings;
using Diduny.Win.EdgePanel;
using Diduny.Win.Main;
using Diduny.Win.Native.Overlay;
using Diduny.Win.Services;
using Microsoft.UI.Xaml;

namespace Diduny.Win.Onboarding;

/// <summary>
/// Dev-only harness: the setup guide on fakes, for screenshots and manual checks, with no tray, hook or dictation.
/// Settings go to a throw-away folder, so the user's settings.json is not touched. It runs beside a running Diduny
/// (its own single-instance scope). Arguments:
/// <list type="bullet">
/// <item><c>--screen=welcome|signIn|capturePanel|microphone|pinTray|practice|ready</c> (default: the resume rule)</item>
/// <item><c>--reached=&lt;screen&gt;</c>: the furthest screen stored before the start (checks the resume rule)</item>
/// <item><c>--theme=light|dark</c> (default: follow Windows), <c>--lang=en|uk</c></item>
/// <item><c>--signed-out</c>, <c>--show-tab</c> (the real edge tab stays on screen from Capture panel on)</item>
/// <item><c>--ui-testing-reduce-motion</c>: the panel preview shows expanded at once</item>
/// </list>
/// </summary>
public static class OnboardingDemo
{
    public const string Flag = "--onboarding-demo";

    public static bool IsRequested(IEnumerable<string> args) => args.Contains(Flag);

    public static void Show(string[] args)
    {
        string? Value(string name) => args.FirstOrDefault(a => a.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..];

        var folder = Path.Combine(Path.GetTempPath(), "diduny-onboarding-demo");
        Directory.CreateDirectory(folder);
        var settingsPath = Path.Combine(folder, "settings.json");
        File.Delete(settingsPath);
        // Dev only: a crash of the demo leaves its stack in the demo folder (no user data is involved).
        Application.Current.UnhandledException += (_, e) => File.WriteAllText(Path.Combine(folder, "crash.txt"), e.Exception.ToString());
        var settings = SettingsStore.Load(settingsPath);
        settings.AppLanguage = Value("--lang") ?? "system";
        settings.OnboardingScreenReached = Value("--reached");
        var strings = new Localizer(settings.AppLanguage);
        var signedIn = !args.Contains("--signed-out");

        var services = new MainWindowServices
        {
            Strings = strings,
            Settings = settings,
            Channel = AppChannel.Dev,
            Recordings = new FakeRecordingsSource(folder, empty: true),
            Account = new FakeAccountSource(signedIn),
            Microphones = new FakeMicrophoneList(),
            MicrophonePermission = new FakeMicrophonePermission(true),
            Startup = new FakeStartupRegistration(),
            Clipboard = new FakeTextClipboard(),
        };

        // The real panel controller, so the preview copies its real texts; its tab shows only with --show-tab.
        var tab = new EdgeTabWindow(null, null, strings["EdgeTab_Name"]);
        var panel = new EdgePanelController(tab, strings) { IsSignedIn = signedIn };
        panel.SetTranslateInto(settings.DefaultTranslationTargetLanguage, settings.YourLanguages);
        panel.SetTranslateMeetingTile(MeetingEngineIds.DidunyCloud, TranslationLanguagePair.DefaultPair);
        panel.SetMeetingAudioSource(settings.MeetingAudioSource);

        var manager = new OnboardingManager(settings);
        var start = Enum.TryParse<OnboardingScreen>(Value("--screen"), ignoreCase: true, out var parsed)
            ? parsed
            : manager.StartScreen(signedIn);
        var view = new OnboardingView(services, manager, new DemoDictation(), () => true, panel.CreateHomePreview, billingAvailable: false, start)
        {
            RequestedTheme = Value("--theme") switch
            {
                "light" => ElementTheme.Light,
                "dark" => ElementTheme.Dark,
                _ => ElementTheme.Default,
            },
        };
        var showTab = args.Contains("--show-tab");
        view.ScreenShown += shown =>
        {
            manager.DidShowScreen(shown);
            if (showTab)
            {
                tab.KeepVisible = OnboardingFlow.KeepsEdgeTabVisible(shown);
            }
        };

        var window = new OnboardingWindow(strings["Onboarding_WindowTitle"], view);
        window.Finished += () =>
        {
            panel.Dispose();
            tab.Dispose();
            Application.Current.Exit();
        };
        Log.Ui.Info($"demo: onboarding screen={start}");
        window.Activate();
    }

    /// <summary>No dictation in the demo: Practice only logs.</summary>
    private sealed class DemoDictation : IOnboardingDictation
    {
        public event Action<DictationState>? StateChanged
        {
            add { }
            remove { }
        }

        public DictationState State => DictationState.Idle;

        public void Toggle() => Log.Ui.Info($"demo: toggle dictation");
    }
}
