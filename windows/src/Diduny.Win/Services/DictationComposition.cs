using Diduny.Win.Core.Billing;
using Diduny.Win.Core.Clipboard;
using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Dictation.Silence;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Engines.ElevenLabs;
using Diduny.Win.Core.Engines.Whisper;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.PasteMark;
using Diduny.Win.Core.Realtime;
using Diduny.Win.Core.Session;
using Diduny.Win.Core.Settings;
using Diduny.Win.EdgePanel;
using Diduny.Win.Main;
using Diduny.Win.Native.Audio;
using Diduny.Win.Native.Clipboard;
using Diduny.Win.Native.Input;
using Diduny.Win.Native.Security;
using Diduny.Win.Native.Selection;
using Diduny.Win.Native.Shell;
using Diduny.Win.Native.Whisper;
using Diduny.Win.PasteMark;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.Services;

/// <summary>
/// The dictation and the voice translation (P2), composed: proxy clients, session, library, recovery, microphone, paste,
/// the keyboard hook and the edge panel around two <see cref="DictationController"/>s (one per mode, one microphone).
/// No business logic: it only connects the parts. Create and use it on the UI thread.
/// </summary>
public sealed class DictationComposition : IDisposable
{
    private readonly DispatcherQueue dispatcher;
    private readonly EdgePanelController panel;
    private readonly HttpClient http;
    private readonly HttpClient vendorHttp;
    private readonly WhisperRuntime whisperRuntime;
    private readonly DictationGestureRouter router;
    private readonly DictationGestureRouter translationRouter;
    private readonly PasteMarkOverlay pasteMarkOverlay;

    public DictationComposition(
        DispatcherQueue dispatcher,
        AppPaths paths,
        SettingsStore settings,
        Localizer strings,
        EdgePanelController panel,
        Func<KeyboardHook?> hook,
        Func<bool> isRestartingForUpdate,
        Action<string> showToast,
        Action? upgradeRequired,
        Func<bool> isMeetingActive)
    {
        this.dispatcher = dispatcher;
        this.panel = panel;
        var channel = AppInfo.Channel;
        var identity = AppInfo.Identity;

        http = ProxyTransport.CreateHttpClient(identity);
        var transport = new ProxyTransport(http, () => settings.ProxyBaseUrl(channel)) { UpgradeRequired = upgradeRequired };
        // Google sign-in (spec 07 section 4.3): the loopback listener on 127.0.0.1 and the system browser.
        var googleTexts = new GoogleRedirectTexts(strings["Google_RedirectDone"], strings["Google_RedirectCancelled"]);
        Auth = new AuthService(
            transport,
            new CredentialSecretStore(CredentialTarget(channel)),
            makeGoogleSession: clientId => GoogleAuthorizationSession.Start(clientId, OpenInBrowser, googleTexts));
        var usage = new UsageService(Auth, transport);
        Transcription = new CloudTranscriptionService(Auth, transport);
        Cleanup = new TranscriptCleanupService(Auth, transport);
        RealtimeClients = () => new CloudRealtimeClient(
            () => settings.ProxyBaseUrl(channel).ToString(),
            AccessTokenAsync,
            identity);
        // P5 S2: vocabulary (user_context), Ctrl+Enter allow-list, stop after silence.
        UserContext = () => SpeechUserContext.Current(settings);
        var cloud = new CloudDictationServices(Auth, Transcription, Cleanup, RealtimeClients, UserContext);
        var silenceMonitors = new SettingsSilenceMonitorFactory(settings, SileroVadAdapter.Create);

        // P9: batches and groups lose the ids of deleted rows through the library delete (spec 14 section 13).
        BatchText = BatchComposition.Text(strings);
        BatchStorage = new Core.Batches.TranscriptionBatchStorage(paths, BatchText, System.Globalization.CultureInfo.GetCultureInfo(strings.Language));
        Library = new RecordingsLibrary(paths, new RecordingsLibraryStorageOptions { RetentionPolicy = settings.HistoryRetentionPolicyFor, BatchStorage = BatchStorage });
        var recovery = RecoveryState = new RecoveryStateManager(paths);
        var dictationSettings = DictationSettings = new SettingsStoreDictationSettings(settings);
        var delivery = new TrackingDelivery(new DictationDelivery(() => settings.ForceSubmitCtrlEnterApps));
        var panelAdapter = new EdgeDictationPanel(panel, strings, showToast);
        // P5 S5: PasteMark, the logo at the caret after Stop (spec 10 section 14); one mark for both modes.
        pasteMarkOverlay = new PasteMarkOverlay(dispatcher, hook);
        var pasteMark = pasteMarkOverlay.Controller = new PasteMarkController(new CaretGeometry(), pasteMarkOverlay);
        var feedback = new DictationPanelPresenter(panelAdapter, () => delivery.LastOutcome)
        {
            PasteMark = pasteMark,
            AutoPaste = () => dictationSettings.AutoPaste,
            SilenceCountdown = panel.SetSilenceCountdown,
        };
        if (PasteMarkDemo.IsRequested())
        {
            PasteMarkDemo.Run(feedback, delivery);
        }

        var microphone = new WasapiMicrophoneSource();

        // P5 S1: own engines (Whisper on this PC, own ElevenLabs key), spec 10 sections 8, 9.
        vendorHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        Keys = new ProviderKeyStore(new CredentialSecretStore(CredentialTarget(channel)));
        WhisperModels = new WhisperModelManager(settings, vendorHttp);
        whisperRuntime = new WhisperRuntime(() => settings.WhisperModelUnloadAfter);
        var remoteDeletes = new RemoteDeletionQueue(
            RemoteDeletionQueue.DefaultFilePath,
            new Dictionary<string, IRemoteTranscriptDeleter> { [MeetingEngineIds.ElevenLabs] = new ElevenLabsTranscriptDeleter(vendorHttp) },
            Keys.Key);
        Engines = new TranscriptionEngines(settings, WhisperModels, whisperRuntime, Keys, vendorHttp, remoteDeletes);
        var translations = new TranslationClient(Auth, transport);
        TranslationClient = translations; // P6 S2
        var dictationEngines = new DictationEngines(Engines, settings, (text, target, ct) => translations.TranslateAsync(text, "auto", target, null, ct));

        // P5 S3: the live panel's engine switch, output picker and spoken translation commands, on S1's engines.
        var liveOptions = new LiveDictationOptions(dispatcher, settings, strings, panel, cloud, translations, new DictationSwitchEngines(Engines, settings));
        EnginePages = new Main.Pages.Engines.EnginePageServices(
            WhisperModels, Keys, Engines.Modes, new ElevenLabsAccount(new ElevenLabsAccountService(vendorHttp)), remoteDeletes);
        _ = remoteDeletes.ProcessAsync();

        Controller = new DictationController(new DictationControllerDependencies
        {
            Microphone = microphone,
            Delivery = delivery,
            Feedback = feedback,
            Keyboard = new HookKeyboard(hook),
            Host = new Host(isRestartingForUpdate, () => IsInProgress(Translation!) || isMeetingActive()),
            Settings = dictationSettings,
            Cloud = cloud,
            Engines = dictationEngines,
            Library = Library,
            Recovery = recovery,
            Post = action => dispatcher.TryEnqueue(() => action()),
            Scheduler = new DispatcherDelayScheduler(dispatcher),
            SilenceMonitors = silenceMonitors,
            RecordDelivery = (text, pasted) => RecordClipboardDelivery(text, ClipboardEntryOrigin.Dictated, pasted), // P5 S4
            LiveOptions = liveOptions,
        });
        // Voice translation (spec 02 section 1.A): its own state machine on the same microphone, library and panel.
        Translation = new DictationController(new DictationControllerDependencies
        {
            Mode = DictationMode.Translation,
            // OPEN-QUESTION: the Mac picks the pair by the current keyboard language; Windows uses the default pair
            // until the layout reader of Convert lands (the pair only adds speech hints).
            Translation = new SettingsStoreVoiceTranslationSettings(settings),
            Microphone = microphone,
            Delivery = delivery,
            Feedback = new DictationPanelPresenter(panelAdapter, () => delivery.LastOutcome, () => Translation?.TranslationTargetLanguage)
            {
                PasteMark = pasteMark,
                AutoPaste = () => dictationSettings.AutoPaste,
                SilenceCountdown = panel.SetSilenceCountdown,
            },
            Keyboard = new HookKeyboard(hook, translation: true),
            Host = new Host(isRestartingForUpdate, () => IsInProgress(Controller) || isMeetingActive()),
            Settings = dictationSettings,
            Cloud = cloud,
            Engines = dictationEngines,
            Library = Library,
            Recovery = recovery,
            Post = action => dispatcher.TryEnqueue(() => action()),
            Scheduler = new DispatcherDelayScheduler(dispatcher),
            SilenceMonitors = silenceMonitors,
            RecordDelivery = (text, pasted) => RecordClipboardDelivery(text, ClipboardEntryOrigin.Translated, pasted), // P5 S4
            LiveOptions = liveOptions,
        });
        Recovery = new DictationRecovery(Library, recovery, cloud, dictationSettings, delivery, feedback);
        router = new DictationGestureRouter(Controller, () => strings["Live_EscKey"]);
        translationRouter = new DictationGestureRouter(Translation, () => strings["Live_EscKey"]);

        Recordings = new LibraryRecordingsSource(Library, Recovery, strings);
        Account = new AuthAccountSource(Auth, usage);
        Billing = new BillingService(Auth, transport, () => strings.Language == "uk-UA" ? "UA" : "EN");

        // Windows addition: a hands-free start that never recorded (signed out, no microphone) leaves the gesture's
        // hands-free flag on, which blocks the next hold. Idle and error clear it (the controller already does on cancel).
        var keyboard = new HookKeyboard(hook);
        void ResetHandsFree(DictationState state)
        {
            if (state is DictationState.Idle or DictationState.Error)
            {
                keyboard.ResetHandsFreeMode();
            }
        }

        Controller.StateChanged += ResetHandsFree;
        Translation.StateChanged += ResetHandsFree;

        panel.IsSignedIn = Auth.IsLoggedIn;
        Auth.Changed += (_, _) => dispatcher.TryEnqueue(() => panel.IsSignedIn = Auth.IsLoggedIn);
        panel.TranscribeRequested += () => Run(() => Controller.ToggleAsync(), "tile");
        panel.TranslateRequested += target => Run(() => Translation.ToggleAsync(target), "translate tile");
        panel.StopRequested += () => Run(Active.StopFromPanelAsync, "panel stop");
        panel.SetTranslateInto(settings.DefaultTranslationTargetLanguage, settings.YourLanguages);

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

    /// <summary>P5 S2: the vocabulary sent as <c>user_context</c> (dictation, translation, meetings).</summary>
    public Func<SpeechUserContext?> UserContext { get; }
    /// <summary>P5 S4: the clipboard history's Diduny entry for a delivered dictation or voice translation.</summary>
    public Action<string, ClipboardEntryOrigin, bool> RecordClipboardDelivery { get; set; } = (_, _, _) => { };
    /// <summary>P5 S1: own provider keys (Credential Manager).</summary>
    public ProviderKeyStore Keys { get; }

    /// <summary>P5 S1: the Whisper model catalog and downloads.</summary>
    public WhisperModelManager WhisperModels { get; }

    /// <summary>P5 S1: engine readiness and routing.</summary>
    public TranscriptionEngines Engines { get; }

    /// <summary>P6 S2: the Diduny text translation (Translate meeting's after-Stop step).</summary>
    public TranslationClient TranslationClient { get; }

    /// <summary>P5 S1: what the Engines page needs.</summary>
    public Main.Pages.Engines.EnginePageServices EnginePages { get; }

    public CloudTranscriptionService Transcription { get; }

    /// <summary>Account, Plan (P4, spec 07 section 9.2).</summary>
    public BillingService Billing { get; }

    public TranscriptCleanupService Cleanup { get; }

    /// <summary>A new realtime client per session (dictation, translation, meeting).</summary>
    public Func<CloudRealtimeClient> RealtimeClients { get; }

    public SettingsStoreDictationSettings DictationSettings { get; }

    public RecoveryStateManager RecoveryState { get; }

    public RecordingsLibrary Library { get; }

    /// <summary>P9: <c>transcription_batches.json</c> (batches and groups).</summary>
    public Core.Batches.TranscriptionBatchStorage BatchStorage { get; }

    /// <summary>P9: the batch texts in the UI language.</summary>
    public Core.Batches.BatchText BatchText { get; }

    public DictationController Controller { get; }

    /// <summary>The voice translation (Right Shift ×2, Translate tile, tray).</summary>
    public DictationController Translation { get; }

    /// <summary>The controller that records or processes now: the translation while it does, else the dictation.</summary>
    private DictationController Active => IsInProgress(Translation) ? Translation : Controller;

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

    /// <summary>Runs a dictation or voice translation gesture. False when the gesture is neither.</summary>
    public bool HandleGesture(GestureEvent gesture)
    {
        if (gesture.Kind == GestureKind.VoiceTranslationToggle)
        {
            Run(() => translationRouter.HandleAsync(DictationGesture.Toggle), "translation gesture");
            return true;
        }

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

        // Esc ×3 and Ctrl+Enter go to the mode that records (the hook arms them for either mode).
        var target = (gesture.Kind is GestureKind.CancelProgress or GestureKind.Cancel or GestureKind.ForceSubmit) && IsInProgress(Translation)
            ? translationRouter
            : router;
        Run(() => target.HandleAsync(dictationGesture, gesture.A, gesture.B, gesture.Flag), "gesture");
        return true;
    }

    /// <summary>Tray, sidebar "Start recording": toggle.</summary>
    public void Toggle() => Run(() => Controller.ToggleAsync(), "toggle");

    /// <summary>Tray "Translation": toggle with the Settings target.</summary>
    public void ToggleTranslation() => Run(() => Translation.ToggleAsync(), "toggle translation");

    /// <summary>Swift <c>isStateInProgress</c>: recording or processing.</summary>
    public static bool IsInProgress(DictationController controller) =>
        controller.State is DictationState.Recording or DictationState.Processing;

    public void Dispose()
    {
        foreach (var controller in new[] { Controller, Translation })
        {
            if (IsInProgress(controller))
            {
                Run(() => controller.CancelAsync(), "exit");
            }
        }

        Library.Dispose();
        whisperRuntime.Dispose();
        vendorHttp.Dispose();
        http.Dispose();
        pasteMarkOverlay.Dispose();
    }

    /// <summary>Spec 08 section 10: <c>Diduny/&lt;channel&gt;/&lt;key&gt;</c> with dev, test or release.</summary>
    private static string CredentialTarget(AppChannel channel) => channel.HeaderValue();

    /// <summary>Opens a URL in the default browser. Never log the URL (it carries the Google state and challenge).</summary>
    private static void OpenInBrowser(Uri url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Network.Warning($"[Auth] browser did not open {Log.Error(ex)}");
        }
    }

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
    /// <param name="translation">P5 S2: the voice translation's controller reads its own push-to-talk gesture.</param>
    private sealed class HookKeyboard(Func<KeyboardHook?> hook, bool translation = false) : IDictationKeyboardHooks
    {
        // A volatile read of the gesture's state: the hook thread writes it.
        public bool IsHoldingToRecord => hook() is { } h && (translation ? h.Engine.VoiceTranslation : h.Engine.Dictation).IsHoldingToRecord;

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

    /// <param name="isOtherModeActive">The other mode or a meeting records or processes.</param>
    private sealed class Host(Func<bool> isRestartingForUpdate, Func<bool> isOtherModeActive) : IDictationHost
    {
        // Port of: AppDelegate.canStartRecording: one recording at a time; the blocked start shows "Stop current recording first".
        public bool IsAnotherModeActive => isOtherModeActive();

        public bool IsRestartingForUpdate => isRestartingForUpdate();

        public void BeginKeepAwake() => KeepAwake.Begin();

        public void EndKeepAwake() => KeepAwake.End();
    }
}
