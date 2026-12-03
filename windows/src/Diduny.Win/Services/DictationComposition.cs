using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Session;
using Diduny.Win.Core.Settings;
using Diduny.Win.EdgePanel;
using Diduny.Win.Main;
using Diduny.Win.Native.Audio;
using Diduny.Win.Native.Clipboard;
using Diduny.Win.Native.Input;
using Diduny.Win.Native.Security;
using Diduny.Win.Native.Shell;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.Services;

/// <summary>
/// The P1 dictation, composed: proxy clients, session, library, recovery, microphone, paste, the keyboard hook and the
/// edge panel around <see cref="DictationController"/>. No business logic: it only connects the parts. Create and
/// use it on the UI thread.
/// </summary>
public sealed class DictationComposition : IDisposable
{
    private readonly DispatcherQueue dispatcher;
    private readonly EdgePanelController panel;
    private readonly HttpClient http;
    private readonly DictationGestureRouter router;

    public DictationComposition(
        DispatcherQueue dispatcher,
        AppPaths paths,
        SettingsStore settings,
        Localizer strings,
        EdgePanelController panel,
        Func<KeyboardHook?> hook,
        Func<bool> isRestartingForUpdate,
        Action<string> showToast,
        Action? upgradeRequired)
    {
        this.dispatcher = dispatcher;
        this.panel = panel;
        var channel = AppInfo.Channel;
        var identity = AppInfo.Identity;

        http = ProxyTransport.CreateHttpClient(identity);
        var transport = new ProxyTransport(http, () => settings.ProxyBaseUrl(channel)) { UpgradeRequired = upgradeRequired };
        Auth = new AuthService(transport, new CredentialSecretStore(CredentialTarget(channel)));
        var usage = new UsageService(Auth, transport);
        var cloud = new CloudDictationServices(
            Auth,
            new CloudTranscriptionService(Auth, transport),
            new TranscriptCleanupService(Auth, transport),
            () => new CloudRealtimeClient(
                () => settings.ProxyBaseUrl(channel).ToString(),
                AccessTokenAsync,
                identity));

        Library = new RecordingsLibrary(paths, new RecordingsLibraryStorageOptions { RetentionPolicy = settings.HistoryRetentionPolicyFor });
        var recovery = new RecoveryStateManager(paths);
        var dictationSettings = new SettingsStoreDictationSettings(settings);
        var delivery = new TrackingDelivery(new DictationDelivery());
        var panelAdapter = new EdgeDictationPanel(panel, strings, showToast);
        var feedback = new DictationPanelPresenter(panelAdapter, () => delivery.LastOutcome);

        Controller = new DictationController(new DictationControllerDependencies
        {
            Microphone = new WasapiMicrophoneSource(),
            Delivery = delivery,
            Feedback = feedback,
            Keyboard = new HookKeyboard(hook),
            Host = new Host(isRestartingForUpdate),
            Settings = dictationSettings,
            Cloud = cloud,
            Library = Library,
            Recovery = recovery,
            Post = action => dispatcher.TryEnqueue(() => action()),
            Scheduler = new DispatcherDelayScheduler(dispatcher),
        });
        Recovery = new DictationRecovery(Library, recovery, cloud, dictationSettings, delivery, feedback);
        router = new DictationGestureRouter(Controller, () => strings["Live_EscKey"]);

        Recordings = new LibraryRecordingsSource(Library, Recovery, strings);
        Account = new AuthAccountSource(Auth, usage);

        // Windows addition: a hands-free start that never recorded (signed out, no microphone) leaves the gesture's
        // hands-free flag on, which blocks the next hold. Idle and error clear it (the controller already does on cancel).
        var keyboard = new HookKeyboard(hook);
        Controller.StateChanged += state =>
        {
            if (state is DictationState.Idle or DictationState.Error)
            {
                keyboard.ResetHandsFreeMode();
            }
        };

        panel.IsSignedIn = Auth.IsLoggedIn;
        Auth.Changed += (_, _) => dispatcher.TryEnqueue(() => panel.IsSignedIn = Auth.IsLoggedIn);
        panel.TranscribeRequested += () => Run(Controller.ToggleAsync, "tile");
        panel.StopRequested += () => Run(Controller.StopFromPanelAsync, "panel stop");

        async Task<string?> AccessTokenAsync(bool forceRefresh, CancellationToken cancellationToken)
        {
            if (forceRefresh)
            {
                try
                {
                    await Auth.RefreshTokensAsync(cancellationToken);
                }
                catch (Exception ex) when (ex is AuthException or HttpRequestException or TimeoutException or AppUpgradeRequiredException)
                {
                    Log.Network.Warning($"realtime token refresh failed {Log.Error(ex)}");
                    return null;
                }
            }

            return await Auth.GetAccessTokenAsync(cancellationToken);
        }
    }

    public AuthService Auth { get; }

    public RecordingsLibrary Library { get; }

    public DictationController Controller { get; }

    public DictationRecovery Recovery { get; }

    public LibraryRecordingsSource Recordings { get; }

    public AuthAccountSource Account { get; }

    /// <summary>Loads the library, then turns a dictation that a killed process left behind into a "Needs
    /// processing" row (spec 08 section 7.1).</summary>
    public async Task StartAsync()
    {
        try
        {
            await Library.LoadAsync();
            Log.App.Info($"library loaded rows={Library.Items.Count}");
            if (await Recovery.PromoteOrphanedRecordingAsync() is { } id)
            {
                Log.App.Info($"orphaned dictation promoted id={id}");
            }
        }
        catch (Exception ex)
        {
            Log.App.Error($"library start failed {Log.Error(ex)}");
        }
    }

    /// <summary>Runs a dictation gesture. False when the gesture is not a dictation gesture.</summary>
    public bool HandleGesture(GestureEvent gesture)
    {
        DictationGesture? mapped = gesture.Kind switch
        {
            GestureKind.DictationHoldStart => DictationGesture.HoldStart,
            GestureKind.DictationHoldStop => DictationGesture.HoldStop,
            GestureKind.DictationHoldAbort => DictationGesture.HoldAbort,
            GestureKind.DictationToggle => DictationGesture.Toggle,
            GestureKind.CancelProgress => DictationGesture.EscapeProgress,
            GestureKind.Cancel => DictationGesture.Escape,
            GestureKind.ForceSubmit => DictationGesture.ForceSubmit,
            _ => null,
        };
        if (mapped is not { } dictationGesture)
        {
            return false;
        }

        Run(() => router.HandleAsync(dictationGesture, gesture.A, gesture.B, gesture.Flag), "gesture");
        return true;
    }

    /// <summary>Tray, sidebar "Start recording": toggle.</summary>
    public void Toggle() => Run(Controller.ToggleAsync, "toggle");

    public void Dispose()
    {
        if (Controller.State is DictationState.Recording or DictationState.Processing)
        {
            Run(() => Controller.CancelAsync(), "exit");
        }

        Library.Dispose();
        http.Dispose();
    }

    /// <summary>Spec 08 section 10: <c>Diduny/&lt;channel&gt;/&lt;key&gt;</c> with dev, test or release.</summary>
    private static string CredentialTarget(AppChannel channel) => channel.HeaderValue();

    private static async void Run(Func<Task> action, string source)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Log.App.Error($"dictation {Log.Public(source)} failed {Log.Error(ex)}");
        }
    }

    /// <summary>The engine arms Esc ×N and Ctrl+Enter with one "recording" flag, so Force submit follows Esc cancel.</summary>
    private sealed class HookKeyboard(Func<KeyboardHook?> hook) : IDictationKeyboardHooks
    {
        public void ActivateEscapeCancel() => Invoke(engine => engine.SetRecording(true));

        public void DeactivateEscapeCancel() => Invoke(engine => engine.SetRecording(false));

        public void ActivateForceSubmit()
        {
        }

        public void DeactivateForceSubmit()
        {
        }

        public void ResetHandsFreeMode() => Invoke(engine => engine.ResetHandsFreeMode());

        private void Invoke(Action<KeyboardGestureEngine> action)
        {
            if (hook() is { } h)
            {
                h.Invoke(() => action(h.Engine));
            }
        }
    }

    private sealed class Host(Func<bool> isRestartingForUpdate) : IDictationHost
    {
        // P1 ships only dictation; voice translation (P2) and meetings (P3) join this check when they ship.
        public bool IsAnotherModeActive => false;

        public bool IsRestartingForUpdate => isRestartingForUpdate();

        public void BeginKeepAwake() => KeepAwake.Begin();

        public void EndKeepAwake() => KeepAwake.End();
    }
}
