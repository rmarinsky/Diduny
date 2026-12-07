using Diduny.Win.Core.Billing;
using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Onboarding;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Core.Processing;
using Diduny.Win.Core.Settings;
using Diduny.Win.EdgePanel;
using Diduny.Win.Main;
using Diduny.Win.Native.Audio;
using Diduny.Win.Native.Input;
using Diduny.Win.Native.Overlay;
using Diduny.Win.Native.Shell;
using Diduny.Win.Onboarding;
using Diduny.Win.TextTranslation;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace Diduny.Win.Services;

/// <summary>
/// Connects the shell (main window, tray, edge tab and panel, toasts, updates) to Core and Native. No business logic.
/// The dictation (<see cref="DictationComposition"/>) runs the Right Alt gestures, the Transcribe tile, the tray item and
/// the sidebar button; the voice translation (P2) runs Right Shift ×2, the Translate tile and its tray item; Ctrl+Alt+H
/// opens the clipboard history (P5). The other gestures only log until their phase ships.
/// </summary>
public sealed partial class AppHost : IDisposable
{
    private const uint CmdDictation = 1;
    private const uint CmdTranslation = 2;
    private const uint CmdMeeting = 3;
    private const uint CmdMeetingTranslation = 4; // P6 S2
    private const uint CmdOpen = 10;
    private const uint CmdRecordings = 11;
    private const uint CmdNotes = 12; // P7 E
    private const uint CmdClipboardShowAll = 13; // P7 E
    private const uint CmdBatch = 14; // P9 batches
    private const uint CmdClipboardBase = 50; // P7 E: up to 20 rows (50-69)
    private const uint CmdUpdates = 20;
    private const uint CmdSettings = 21;
    private const uint CmdExit = 22;

    // P6 S4: Input submenu and work rows (ids per menu open).
    private const uint CmdProcessingCloud = 30;
    private const uint CmdProcessingLocal = 31;
    private const uint CmdMicDefault = 32;
    private const uint CmdWorkBase = 100;
    private const uint CmdMicBase = 1000;

    private readonly SingleInstance instance;
    private readonly string[] args;
    private readonly bool startInBackground;
    private readonly bool isolatedDemo;
    private readonly bool checkUpdatesOnStart;
    private readonly string? launchLink;
    private readonly DispatcherQueue dispatcher;
    private readonly AppPaths paths;
    private readonly FileLogSink logSink;
    private readonly SettingsStore settings;
    private readonly Localizer strings;
    private readonly ShortcutCaptureSession captureSession = new();
    private readonly UpdateService updates;
    private readonly List<Guid> trayWorkIds = []; // P6 S4
    private readonly List<string> trayMicIds = []; // P6 S4
    private readonly List<Core.Clipboard.ClipboardEntry> trayClipboardRows = []; // P7 E
    private MainWindow? mainWindow;
    private TrayIcon? tray;
    private EdgeTabWindow? edgeTab;
    private EdgePanelController? panel;
    private IDisposable? panelDemo;
    private DictationComposition? dictation;
    private MeetingComposition? meeting;
    private InplaceTranslationComposition? inplaceTranslation;
    private ConvertComposition? convert;
    private TextTranslationFlow? textTranslation;
    private ClipboardHistoryComposition? clipboardHistory;
    private CalendarComposition? calendar; // P7 A
    private NotesComposition? notes; // P7 E
    private BatchComposition? batches; // P9 batches
    private NativeMicrophoneList? microphones;
    private OnboardingManager? onboarding;
    private KeyboardHook? hook;
    private ForegroundAppWatcher? foreground;
    private bool layoutToggleIsCtrlShift;
    private bool shortcutsQueued;
    private bool notificationsRegistered;
    private bool restartingForUpdate;
    private bool updateWaitingForIdle;
    private MeetingTrayState meetingState;
    private Calendar.CalendarReminderComposition? calendarReminders; // P7 B
    private Calendar.CalendarSettingsSource? calendarSettings; // P7 B
    private Core.Vocabulary.VocabularyStore? vocabularyLearning; // P8 S5
    private AgentsComposition? agents; // P10 CLI

    public AppHost(SingleInstance instance, string[] args)
    {
        this.instance = instance;
        this.args = args;
        startInBackground = args.Contains("--background");
        // Dev and test builds only: the P0 update check runs without the tray menu (windows/docs/p0-checklist.md).
        checkUpdatesOnStart = AppInfo.Channel.AllowsEndpointOverride() && args.Contains("--check-for-updates");
        launchLink = DeepLink.Find(args);
        dispatcher = DispatcherQueue.GetForCurrentThread();
        // Dev and test builds: --panel-demo --demo-root=<folder> keeps settings and logs in that folder (EdgePanelDemo).
        var demoRoot = AppInfo.Channel.AllowsEndpointOverride() ? EdgePanelDemo.IsolatedRoot(args) : null;
        isolatedDemo = demoRoot is not null;
        paths = demoRoot is null ? AppPaths.ForChannel(AppInfo.Channel) : new AppPaths(demoRoot);
        logSink = new FileLogSink(paths.LogsDirectory);
        Log.AddSink(logSink);
        settings = SettingsStore.Load(paths.SettingsFile);
        // Dev and test builds: --panel-demo --lang=en|uk shows the panel in that language (parity captures).
        var demoLanguage = AppInfo.Channel.AllowsEndpointOverride() && EdgePanelDemo.IsRequested(args)
            ? args.FirstOrDefault(a => a.StartsWith("--lang=", StringComparison.Ordinal))?["--lang=".Length..]
            : null;
        strings = new Localizer(demoLanguage ?? settings.AppLanguage);
        updates = new UpdateService(AppInfo.Channel);
    }

    private bool MeetingBusy => meetingState != MeetingTrayState.Idle;

    private DictationState DictationState => dictation?.Controller.State ?? DictationState.Idle;

    private DictationState TranslationState => dictation?.Translation.State ?? DictationState.Idle;

    public void Start()
    {
        Log.App.Info($"start version={Log.Public(AppInfo.Version)} channel={AppInfo.Channel} language={Log.Public(strings.Language)} os={Log.Public(Environment.OSVersion.Version)}");

        StartEdgeTab();
        if (isolatedDemo)
        {
            // The installed app of this channel may run: no toasts, tray, keyboard hook, URL scheme or main window.
            panelDemo = EdgePanelDemo.Run(args, panel!);
            return;
        }

        RegisterNotifications();

        // Dev and test builds: --panel-demo drives the panel with scripted data instead of the dictation.
        var demo = AppInfo.Channel.AllowsEndpointOverride() && EdgePanelDemo.IsRequested(args);
        if (demo)
        {
            panelDemo = EdgePanelDemo.Run(args, panel!);
        }
        else
        {
            // P5 S4: the clipboard history first, so the deliveries and the round trips find it.
            clipboardHistory = new ClipboardHistoryComposition(dispatcher, paths, settings, strings, () => ShowSection(MainSection.General), ShowToast);
            dictation = new DictationComposition(
                dispatcher,
                paths,
                settings,
                strings,
                panel!,
                () => hook,
                () => restartingForUpdate,
                ShowToast,
                () => dispatcher.TryEnqueue(() => _ = CheckForUpdatesAsync()),
                () => meeting?.IsActive == true);
            meeting = new MeetingComposition(dispatcher, paths, settings, strings, panel!, dictation, () => hook, ShowToast);
            void OnModeStateChanged()
            {
                UpdateTray();
                if (updateWaitingForIdle)
                {
                    dispatcher.TryEnqueue(ApplyUpdateWhenIdle);
                }
            }

            dictation.Controller.StateChanged += _ => OnModeStateChanged();
            dictation.Translation.StateChanged += _ => OnModeStateChanged();
            meeting.Controller.StateChanged += state =>
            {
                // Port of: MenuBarContentView.meetingTitle: success and error read as idle.
                meetingState = state switch
                {
                    Core.Meetings.MeetingState.Recording => MeetingTrayState.Recording,
                    Core.Meetings.MeetingState.Processing => MeetingTrayState.Processing,
                    _ => MeetingTrayState.Idle,
                };
                OnModeStateChanged();
            };
            _ = StartLibraryAsync(dictation, meeting);
            dictation.RecordClipboardDelivery = clipboardHistory.RecordDelivery; // P5 S4
            inplaceTranslation = new InplaceTranslationComposition(
                dispatcher, settings, strings, dictation.Auth, ShowToast, () => dispatcher.TryEnqueue(() => _ = CheckForUpdatesAsync()), OnQuotaReached,
                text => clipboardHistory.RecordDelivery(text, Core.Clipboard.ClipboardEntryOrigin.Translated, pasted: true)); // P5 S4
            textTranslation = new TextTranslationFlow(dispatcher, settings, strings, dictation.Auth, OnQuotaReached);
            dictation.Transcription.UsageLimitReached += (_, _) => OnQuotaReached();
            meeting.CloudJobService.UsageLimitReached += (_, _) => OnQuotaReached(); // P9 jobs: a 402 on POST /api/v1/jobs
            StartCalendar(dictation, meeting); // P7 B
            StartVocabularyLearning(); // P8 S5
            CreateTypingEngine(); // P8 integration
        }

        mainWindow = new MainWindow(strings);
        mainWindow.HiddenToTray += OnHiddenToTray;
        if (dictation is not null)
        {
            microphones = new NativeMicrophoneList();
            // P10 CLI: the app side of the diduny command line tool (AgentCommands inbox, agent_status.json, settings file, skill).
            if (meeting is not null)
            {
                agents = new AgentsComposition(dispatcher, paths, settings, dictation, meeting, () => notes, () => vocabularyLearning);
            }

            // P10 CLI end
            var services = new MainWindowServices
            {
                Strings = strings,
                Settings = settings,
                Channel = AppInfo.Channel,
                Recordings = dictation.Recordings,
                Account = dictation.Account,
                Microphones = microphones,
                ShortcutRecorder = new HookShortcutRecorder(() => hook, dispatcher),
                Billing = dictation.Billing,
                CheckForUpdates = CheckForUpdatesAsync,
                LatestVersion = () => updates.LatestVersion,
                Paths = paths,
                Engines = dictation.EnginePages, // P5 S1
                AccountExtras = new AuthAccountExtrasSource(dictation.Auth), // P6 S5
                Calendar = calendar, // P7 A
                RecordingTools = RecordingToolsFor(dictation), // P7 D
                CalendarReminders = calendarSettings, // P7 B
                VocabularyLearning = vocabularyLearning, // P8 S5
                Agents = agents, // P10 CLI
            };
            mainWindow.UsePages(services);
            calendar?.Start(); // P7 A
            mainWindow.GeneralPage!.ClipboardClearRequested += () => clipboardHistory?.Store.Clear(); // P5 S4
            mainWindow.RecordingsPage!.Editor = new Main.Pages.Recordings.LibraryRecordingsEditor(dictation.Library); // P7 C
            UseNotesAndClipboardPages(dictation); // P7 E
            UseTypingPages(services, dictation.Library); // P8 S4
            UseBatches(dictation); // P9 batches
            agents?.Start(); // P10 CLI
            onboarding = StartOnboarding(dictation, services);
            dictation.Billing.Changed += (_, _) => dispatcher.TryEnqueue(() =>
            {
                if (mainWindow is not null)
                {
                    mainWindow.ShowsProBadge = dictation?.Billing.State?.IsPaid == true;
                }
            });
            mainWindow.StartRecordingRequested += () => dictation.Toggle();
            mainWindow.Activated += (_, e) =>
            {
                if (e.WindowActivationState != WindowActivationState.Deactivated)
                {
                    microphones.Refresh();
                }
            };

            // P6 S5: back from Telegram, read the link again while Account is open (spec 11 section 10.5).
            // OPEN-QUESTION Q42: on page load and on main-window activation only; no timer.
            mainWindow.Activated += (_, e) =>
            {
                if (e.WindowActivationState != WindowActivationState.Deactivated && mainWindow.CurrentSection == MainSection.Account)
                {
                    mainWindow.AccountPage?.OnWindowActivated();
                }
            };
        }

        if (!startInBackground && onboarding?.ShouldShowSetupGuide != true)
        {
            mainWindow.ShowAndActivate();
        }

        tray = new TrayIcon(AppInfo.TrayIconId) { BuildMenu = BuildTrayMenu };
        // OPEN-QUESTION Q11: Q11 says a flyout, but no spec describes it; spec 05 section 2.2 opens the main window.
        tray.Selected += ShowMainWindow;
        tray.Command += OnTrayCommand;
        UpdateTray();

        StartKeyboardHook();

        RegisterUrlScheme();
        instance.Listen(link => dispatcher.TryEnqueue(() => OnActivated(link)));
        if (launchLink is not null)
        {
            OnActivated(launchLink);
        }

        if (checkUpdatesOnStart)
        {
            _ = CheckForUpdatesAsync();
        }
    }

    /// <summary>
    /// The setup guide (spec 05 section 4): the first saved non-empty dictation completes it, wherever it starts; until
    /// then it opens at each launch instead of the main window. "Set up later" hides it for this launch.
    /// </summary>
    // P7 D: trim, versions, transcribe again (spec 12 section 9). The player of the Recordings page plays a trimmed
    // recording's selection only.
    private Main.LibraryRecordingTools RecordingToolsFor(DictationComposition composition)
    {
        var tools = new Main.LibraryRecordingTools(
            composition.Library, () => composition.Recordings.MeetingQueue, composition.Engines, composition.Keys, composition.TranslationClient, settings);
        Main.RecordingPlayer.RangeLookup = id => tools.Find(id) is { } recording ? Core.Library.Trim.RecordingTrimRules.ValidTrimRange(recording) : null;
        return tools;
    }

    private OnboardingManager StartOnboarding(DictationComposition composition, MainWindowServices services)
    {
        var manager = new OnboardingManager(settings);
        composition.Controller.StateChanged += state =>
        {
            var text = composition.Controller.LastTranscription;
            if (state != DictationState.Success || manager.HasCompletedOnboarding || string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            var saved = composition.Library.Items.Any(r => r.TranscriptionText == text);
            if (manager.DidSaveSuccessfulDictation(saved, text, services.MicrophonePermission.IsAllowed() != false))
            {
                Log.App.Info($"onboarding completed version={OnboardingManager.CurrentVersion}");
            }
        };

        if (!manager.ShouldShowSetupGuide)
        {
            return manager;
        }

        // Dev and test builds: --onboarding=<screen> opens that screen (parity captures, like the Mac --ui-testing-open).
        var start = AppInfo.Channel.AllowsEndpointOverride()
            && args.FirstOrDefault(a => a.StartsWith("--onboarding=", StringComparison.Ordinal)) is { } arg
            && Enum.TryParse<OnboardingScreen>(arg["--onboarding=".Length..], ignoreCase: true, out var parsed)
            ? parsed
            : manager.StartScreen(services.Account.SignedIn); // resume at the furthest screen (Mac currentStep)
        // OPEN-QUESTION Q10: billing is wired (dictation.Billing, Account page), but the onboarding has no Plans screen yet
        // (spec 05 section 4.2 step 7). Until that screen is built, Plans stays skipped.
        var view = new OnboardingView(
            services,
            manager,
            new ControllerOnboardingDictation(composition.Controller, composition.Toggle),
            () => TrayIconPin.IsPromoted(Environment.ProcessPath ?? string.Empty),
            () => panel?.CreateHomePreview(),
            billingAvailable: false,
            start);
        view.ScreenShown += shown =>
        {
            manager.DidShowScreen(shown);
            // From Capture panel on, the real edge tab stays on screen so the user can hover it and open the panel.
            if (edgeTab is not null)
            {
                edgeTab.KeepVisible = OnboardingFlow.KeepsEdgeTabVisible(shown);
            }
        };
        var window = new OnboardingWindow(strings["Onboarding_WindowTitle"], view);
        window.Finished += () =>
        {
            if (edgeTab is not null)
            {
                edgeTab.KeepVisible = false;
            }

            manager.HideSetupGuideForSession();
            ShowMainWindow();
        };
        Log.App.Info($"onboarding shown screen={start}");
        window.Activate();
        return manager;
    }

    // P7 B: calendar reminders, join, the tray calendar block and the detail's calendar line (spec 12 sections 4-6), over
    // stream A's connection (P7 A: providers, the connection and the recording linker, sections 1, 2, 6.2).
    private void StartCalendar(DictationComposition d, MeetingComposition m)
    {
        calendar = new CalendarComposition(
            dispatcher, paths, settings, strings, d.Library, () => mainWindow is { } w ? WinRT.Interop.WindowNative.GetWindowHandle(w) : 0);
        var connection = calendar.Connection;
        var reminders = new Core.Calendar.Reminders.ConnectionReminderSettings(connection);
        var actions = new Calendar.CalendarAppActions(
            () => ShowSection(MainSection.Account),
            () => ShowSection(MainSection.Recordings),
            () =>
            {
                mainWindow?.EnginesPage?.ShowProviders(false);
                ShowSection(MainSection.Models);
            },
            () =>
            {
                mainWindow?.MeetingsPage?.ShowCalendarTab();
                ShowSection(MainSection.Meetings);
            });
        var providers = calendar.Config.AnyConfigured;
        calendarReminders = new Calendar.CalendarReminderComposition(
            dispatcher, strings, m, d, () => hook, ShowToast, actions, providers ? connection : null, reminders, _ => connection.RefreshAsync(force: true));
        calendarReminders.TrayChanged += UpdateTray;
        connection.Changed += () => dispatcher.TryEnqueue(() => calendarSettings?.NotifyChanged());
        calendarSettings = new Calendar.CalendarSettingsSource
        {
            Reminders = reminders,
            IsConnected = () => connection.IsConnected,
            ProvidersConfigured = () => providers,
            MeetingDefaults = () => Core.Meetings.Detection.MeetingPromptDefaults.From(d.Engines.Modes),
        };
        Main.Pages.Detail.CalendarLineView.Source = providers
            ? new Calendar.LibraryCalendarLineSource(d.Library, () => connection, () => reminders.Preferences, new Calendar.CalendarTextFormatter(strings))
            : null;

        // Q56: read again on wake, unlock and network return (the 120 s timer covers the rest). The power and network
        // threads report; the read runs on the UI thread.
        if (providers)
        {
            void Reread() => dispatcher.TryEnqueue(() =>
            {
                if (calendar is not null)
                {
                    _ = connection.RefreshAsync(); // Honors a provider Retry-After.
                }
            });
            m.Power.Resumed += Reread;
            m.Power.SessionUnlocked += Reread;
            System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += (_, e) =>
            {
                if (e.IsAvailable)
                {
                    Reread();
                }
            };
        }
    }

    // P7 B end.

    // P8 S5: vocabulary learning (spec 13 section 11.2). The side files live in the app data folder. The typing
    // engine's ITypingHostCalls.Observe forwards here (on the typing worker; it is cheap); the speller is the bundled
    // Hunspell (en, uk and the typed language); the private-field check is S3's focused field on the worker.
    private void StartVocabularyLearning()
    {
        vocabularyLearning = new Core.Vocabulary.VocabularyStore(
            new Core.Vocabulary.SettingsVocabularyLearningSettings(settings),
            paths.Root,
            Core.Time.SystemWallClock.Instance,
            isKnownWord: Typing.TypingEngineHost.SpellerKnows,
            isPrivateField: () => typingEngine?.FocusedField is not { } field || Core.Vocabulary.VocabularyStore.PrivateField(field)());

        // Mac TypingSettingsModel.setLearnVocabulary: turning the switch off deletes every counter with its file.
        settings.Changed += key =>
        {
            if (key == SettingsStore.Keys.TypingLearnVocabulary && !settings.TypingLearnVocabulary)
            {
                vocabularyLearning.ClearTypedEvidence();
            }
        };
    }
    // P8 S5 end.

    // P8 integration: the typing engine (S2) over the Windows input side (S3), with the hint windows (S4) and
    // vocabulary learning (S5). The host starts it while typing.enabled is on, once the keyboard hook runs.
    private Typing.TypingEngineHost? typingEngine;
    private Core.Typing.Papuga.TypingDailyStatsStore? typingStats;

    private void CreateTypingEngine()
    {
        typingStats = new Core.Typing.Papuga.TypingDailyStatsStore(TypingDirectory);
        typingEngine = new Typing.TypingEngineHost(
            settings,
            TypingDirectory,
            () => TypingHints,
            typingStats,
            observation => vocabularyLearning?.Observe(observation));

        // Port of: TypingEngineHost.activate `clipboard.onShortcutPosted = { noteExternalEdit() }` (spec 13 section 8):
        // Diduny's own paste, copy or submit is an external edit. Unsubscribed in Dispose.
        Diduny.Win.Native.Input.InputInjector.ShortcutPosted += OnShortcutPosted;
    }

    private void OnShortcutPosted() => typingEngine?.NoteExternalEdit();

    // P8 integration end.

    /// <summary>The library loads once; then the dictation and the meeting recoveries run (spec 03 section 2.4).</summary>
    private static async Task StartLibraryAsync(DictationComposition dictation, MeetingComposition meeting)
    {
        await dictation.StartAsync();
        await meeting.PromoteOrphansAsync();
    }

    private void StartKeyboardHook()
    {
        layoutToggleIsCtrlShift = LayoutToggle.IsCtrlShift();
        Log.Input.Info($"layout toggle is Ctrl+Shift: {layoutToggleIsCtrlShift}");

        hook = new KeyboardHook(
            gesture => dispatcher.TryEnqueue(() => OnGesture(gesture)),
            output => new KeyboardGestureEngine((Core.Time.IDelayScheduler)output, captureSession, output));
        hook.Start();

        // Pass-through apps: the watcher thread publishes one flag the hook callback reads.
        var engine = hook.Engine;
        foreground = new ForegroundAppWatcher(on => engine.PassThrough = on);
        foreground.Start();
        CreateTypingInput(hook); // P8 S3

        ApplyShortcutSettings();
        settings.Changed += _ => dispatcher.TryEnqueue(() =>
        {
            if (!shortcutsQueued)
            {
                shortcutsQueued = true;
                dispatcher.TryEnqueue(DispatcherQueuePriority.Low, ApplyShortcutSettings);
            }
        });
    }

    // P8 S3: the Windows input side of the typing engine (spec 13 sections 2.1, 6). The engine host builds the hook
    // source, worker, focused field, writer and layouts over the running hook and starts them with the controller (S2)
    // while typing.enabled is on; otherwise nothing is enqueued and the hook only measures hook_ms.
    private void CreateTypingInput(KeyboardHook keyboardHook) => typingEngine?.Attach(keyboardHook);

    // P8 S3 end.

    /// <summary>A rebind works at once (00-plan P2): the stored settings go to the running hook, on its thread.</summary>
    private void ApplyShortcutSettings()
    {
        shortcutsQueued = false;
        if (hook is not { } h)
        {
            return;
        }

        var config = GestureEngineConfig.From(settings, layoutToggleIsCtrlShift);
        h.Invoke(() => h.Engine.Configure(config));
        foreground?.SetApps(settings.ShortcutPassThroughApps);
        if (mainWindow is not null)
        {
            mainWindow.DictationShortcutText = ShortcutText.Keys(strings, settings.ShortcutKeysFor(Core.Shortcuts.ShortcutAction.Dictation));
        }
    }

    private void OnGesture(GestureEvent gesture)
    {
        Log.Input.Info($"gesture fired id={gesture.Kind} a={gesture.A} b={gesture.B} flag={gesture.Flag}");
        if (calendarReminders?.HandleGesture(gesture) == true) // P7 B: Esc on the full-screen reminder (Q58)
        {
            return;
        }

        // A meeting that records owns Esc ×3; Ctrl+Alt+M and Ctrl+Alt+B are always the meeting's.
        if (meeting?.HandleGesture(gesture, strings["Live_EscKey"]) == true || dictation?.HandleGesture(gesture) == true)
        {
            return;
        }

        if (gesture.Kind == GestureKind.TranslateInPlace && inplaceTranslation is not null)
        {
            inplaceTranslation.Run();
            return;
        }

        if (gesture.Kind == GestureKind.SwapSelectionLayout)
        {
            // P8: one callback after the paste: the engine records the manual switch and the stats while it runs
            // (Q82), then vocabulary learning (Mac finishLayoutConversion, then observeManualSwitch).
            convert ??= new ConvertComposition(dispatcher, settings, strings, c =>
            {
                typingEngine?.RecordLayoutConversion(c);
                vocabularyLearning?.ObserveManualSwitch(c.Original, c.Converted);
            });
            convert.Run();
            return;
        }

        if (gesture.Kind == GestureKind.TranslateSelectedText && textTranslation is not null)
        {
            textTranslation.Run();
            return;
        }

        // P5 S4: Ctrl+Alt+H opens the clipboard history, or closes it when it is open.
        if (gesture.Kind == GestureKind.HistoryPalette && clipboardHistory is not null)
        {
            clipboardHistory.TogglePalette();
            return;
        }

        Log.Input.Info($"gesture not handled in this phase id={gesture.Kind}");
    }

    private void StartEdgeTab()
    {
        Dock? saved = DockGeometry.ParseEdge(settings.EdgePanelDockEdge) is DockEdge edge && settings.EdgePanelDockOffset is double offset
            ? new Dock(edge, offset)
            : null;
        edgeTab = new EdgeTabWindow(saved, settings.EdgePanelDockMonitor, strings["EdgeTab_Name"]);
        edgeTab.DockChanged += (dock, monitor) =>
        {
            settings.EdgePanelDockEdge = DockGeometry.EdgeName(dock.Edge);
            settings.EdgePanelDockOffset = Math.Round(dock.Offset, 1);
            settings.EdgePanelDockMonitor = monitor;
        };
        panel = new EdgePanelController(edgeTab, strings);
        panel.SignInRequested += () => ShowSection(MainSection.Account);
        panel.OpenMainWindowRequested += page =>
        {
            switch (page)
            {
                case EdgePanelPage.Recordings:
                    ShowSection(MainSection.Recordings);
                    break;

                // P5 S3: "Providers..." in the live panel's Engine menu opens Engines > Providers (S1).
                case EdgePanelPage.Providers when mainWindow?.EnginesPage is { } engines:
                    engines.ShowProviders(true);
                    ShowSection(MainSection.Models);
                    break;
                default:
                    ShowSection(MainSection.General);
                    break;
            }
        };
        panel.BatchRequested += OpenBatchComposer; // P9 batches
        panel.OpenRecordingRequested += id =>
        {
            ShowSection(MainSection.Recordings);
            mainWindow?.RecordingsPage?.OpenDetail(id);
        };
        panel.SetMeetingAudioSource(settings.MeetingAudioSource);
        settings.Changed += _ => dispatcher.TryEnqueue(() => panel?.SetMeetingAudioSource(settings.MeetingAudioSource));
        edgeTab.Show();
    }

    private IReadOnlyList<TrayMenuItem> BuildTrayMenu()
    {
        string WithHint(string text, string hintKey) => $"{text}\t{strings[hintKey]}";
        var dictationKey = DictationState switch
        {
            DictationState.Recording => "Tray_StopDictation",
            DictationState.Processing => "Tray_ProcessingDictation",
            _ => "Tray_Dictation",
        };

        // Port of: MenuBarContentView.translationTitle (Diduny/Features/MenuBar/MenuBarContentView.swift).
        var translationText = TranslationState switch
        {
            DictationState.Recording => strings["Tray_StopTranslation"],
            DictationState.Processing => strings["Tray_ProcessingTranslation"],
            _ => strings.Format("Tray_Translation", TranslationTargetLabel()),
        };

        // Port of: MenuBarContentView.meetingTitle. The hint shows the current binding; none when it was removed.
        var meetingKeys = settings.ShortcutKeysFor(Core.Shortcuts.ShortcutAction.Meeting);
        // P6 S2: one meeting at a time; the item of the kind that runs shows Stop / Processing, the other is disabled.
        var translationRuns = MeetingBusy && meeting?.Controller.Kind == Core.Meetings.MeetingKind.Translation;
        var meetingRuns = MeetingBusy && !translationRuns;
        var meetingText = strings[MeetingPresentation.TrayTitleKey(translationRuns ? MeetingTrayState.Idle : meetingState)];
        if (meetingKeys is not null)
        {
            meetingText += "\t" + ShortcutText.Keys(strings, meetingKeys);
        }

        // A mode is disabled while another one records or processes (Mac isBlocked).
        var dictationBusy = DictationState is DictationState.Recording or DictationState.Processing;
        var translationBusy = TranslationState is DictationState.Recording or DictationState.Processing;
        return
        [
            .. calendarReminders?.TrayItems() ?? [], // P7 B: timeline, next meeting, Today / Tomorrow, then a separator (spec 12 section 5.2)
            new(CmdDictation, WithHint(strings[dictationKey], "Hint_Dictation"), dictation is not null && !translationBusy && !MeetingBusy),
            new(CmdTranslation, WithHint(translationText, "Hint_Translation"), dictation is not null && !dictationBusy && !MeetingBusy),
            new(CmdMeeting, meetingText, meeting is not null && !dictationBusy && !translationBusy && !translationRuns),
            new(CmdMeetingTranslation, MeetingTranslationTrayText(translationRuns), meeting is not null && !dictationBusy && !translationBusy && !meetingRuns), // P6 S2
            .. TrayWorkAndInputItems(), // P6 S4: Working on, Input (spec 11 section 9.2)
            new(CmdOpen, strings["Tray_OpenDiduny"]),
            new(CmdRecordings, strings["Tray_Recordings"]),
            .. TrayNotesAndClipboardItems(), // P7 E
            .. TrayBatchItems(), // P9 batches
            TrayMenuItem.Separator,
            new(CmdUpdates, strings["Tray_CheckForUpdates"]),
            new(CmdSettings, strings["Tray_Settings"]),
            new(CmdExit, strings["Tray_Exit"]),
        ];
    }

    // P6 S2: Port of: MenuBarContentView.meetingTranslationTitle: "Meeting Translation EN ↔ UK", "Stop Meeting
    // Translation", "Processing Meeting Translation…", with the shortcut when one is recorded.
    private string MeetingTranslationTrayText(bool runs)
    {
        var text = runs && meetingState == MeetingTrayState.Recording
            ? strings[Core.Meetings.Translation.MeetingTranslationKeys.TrayStop]
            : runs && meetingState == MeetingTrayState.Processing
                ? strings[Core.Meetings.Translation.MeetingTranslationKeys.TrayProcessing]
                : strings.Format(Core.Meetings.Translation.MeetingTranslationKeys.TrayIdle, (settings.TranslationPair ?? settings.DefaultTranslationLanguagePair).DisplayLabel);
        return settings.ShortcutKeysFor(Core.Shortcuts.ShortcutAction.MeetingTranslation) is { } keys
            ? text + "\t" + ShortcutText.Keys(strings, keys)
            : text;
    }

    private void OnTrayCommand(uint command)
    {
        switch (command)
        {
            case CmdDictation:
                dictation?.Toggle();
                break;
            case CmdTranslation:
                dictation?.ToggleTranslation();
                break;
            case CmdMeeting:
                Log.App.Info($"tray meeting state={meetingState}");
                meeting?.Toggle();
                break;
            case CmdMeetingTranslation: // P6 S2
                Log.App.Info($"tray meeting translation state={meetingState}");
                meeting?.ToggleTranslation();
                break;
            case CmdOpen:
                ShowMainWindow();
                break;
            case CmdRecordings:
                ShowSection(MainSection.Recordings);
                break;
            case CmdSettings:
                ShowSection(MainSection.General);
                break;
            case CmdNotes: // P7 E
                ShowSection(MainSection.Notes);
                break;
            case CmdBatch: // P9 batches
                OpenBatchComposer();
                break;
            case CmdClipboardShowAll: // P7 E
                ShowClipboardPage();
                break;
            case >= CmdClipboardBase and < CmdWorkBase when command - CmdClipboardBase < trayClipboardRows.Count: // P7 E
                CopyTrayClipboardRow(trayClipboardRows[(int)(command - CmdClipboardBase)]);
                break;
            case CmdUpdates:
                _ = CheckForUpdatesAsync();
                break;
            case CmdExit:
                Exit();
                break;
            default:
                if (calendarReminders?.HandleTrayCommand(command) != true) // P7 B
                {
                    OnTrayWorkOrInputCommand(command); // P6 S4
                }

                break;
        }
    }

    // P6 S4: the tray "Working on" block and the Input submenu (spec 11 sections 9.2, 9.3).
    // Port of: StatusMenuBuilder.workItems and inputItem (Diduny/Features/MenuBar/MenuBarContentView.swift).

    /// <summary>The work rows (when the board is not empty), then the Input submenu between separators.</summary>
    private List<TrayMenuItem> TrayWorkAndInputItems()
    {
        // Dynamic text: "&" would be an access key in a Win32 menu.
        static string Plain(string text) => text.Replace("&", "&&", StringComparison.Ordinal);

        var items = new List<TrayMenuItem>();
        trayWorkIds.Clear();
        var ordered = meeting?.Board.Ordered ?? [];
        if (ordered.Count > 0)
        {
            items.Add(TrayMenuItem.Separator);
            items.Add(TrayMenuItem.Header(strings["Tray_WorkingOn"]));
            foreach (var (id, work) in ordered)
            {
                var title = dictation?.Library.Items.FirstOrDefault(r => r.Id == id)?.CustomTitle;
                var line = strings.Format(ProcessingBoard.LineKey(work), ProcessingBoard.ShortTitle(title, strings["Tray_WorkUntitled"]));
                if (ProcessingBoard.Percent(work) is { } percent)
                {
                    line += ", " + strings.Format("Tray_WorkPercent", percent);
                }

                items.Add(new(CmdWorkBase + (uint)trayWorkIds.Count, Plain(line)));
                trayWorkIds.Add(id);
            }
        }

        items.Add(TrayMenuItem.Separator);
        if (dictation is not null)
        {
            items.Add(TrayInputItem(Plain));
            items.Add(TrayMenuItem.Separator);
        }

        return items;
    }

    private TrayMenuItem TrayInputItem(Func<string, string> plain)
    {
        var mode = ProcessingModeSelection.Displayed(settings);
        IReadOnlyList<MicDevice> devices;
        string? defaultId;
        try
        {
            devices = MicCapture.ListDevices();
            defaultId = MicCapture.DefaultDeviceId();
        }
        catch (Exception ex) when (ex is MicUnavailableException or System.Runtime.InteropServices.COMException)
        {
            Log.Audio.Warning($"tray microphone list failed {Log.Error(ex)}");
            devices = [];
            defaultId = null;
        }

        trayMicIds.Clear();
        var effective = ProcessingModeSelection.EffectiveDeviceId(settings.PreferredDeviceUid, devices.Select(d => d.Id));
        var micName = devices.FirstOrDefault(d => d.Id == effective)?.Name ?? strings["Tray_SystemDefault"];
        List<TrayMenuItem> children =
        [
            TrayMenuItem.Header(strings["Tray_Processing"]),
            new(CmdProcessingCloud, strings["Tray_Cloud"]) { Checked = mode == ProcessingMode.Cloud },
            new(CmdProcessingLocal, strings["Tray_Local"]) { Checked = mode == ProcessingMode.Local },
            TrayMenuItem.Header(strings["Tray_Microphone"]),
            new(CmdMicDefault, strings["Tray_SystemDefault"]) { Checked = effective is null },
        ];
        foreach (var device in devices)
        {
            // OPEN-QUESTION Q40: the friendly name only, no transport suffix.
            var label = device.Id == defaultId ? strings.Format("Tray_DeviceDefault", device.Name) : device.Name;
            children.Add(new(CmdMicBase + (uint)trayMicIds.Count, plain(label)) { Checked = effective == device.Id });
            trayMicIds.Add(device.Id);
        }

        // Port of: inputItem title: Local whenever the modes are not all on Cloud.
        var processing = mode == ProcessingMode.Cloud ? strings["Tray_Cloud"] : strings["Tray_Local"];
        return new(0, strings.Format("Tray_Input", plain(micName), processing)) { Children = children };
    }

    private void OnTrayWorkOrInputCommand(uint command)
    {
        switch (command)
        {
            case >= CmdWorkBase and < CmdMicBase when command - CmdWorkBase < trayWorkIds.Count:
                var id = trayWorkIds[(int)(command - CmdWorkBase)];
                ShowSection(MainSection.Recordings);
                mainWindow?.RecordingsPage?.OpenDetail(id);
                break;
            case >= CmdMicBase when command - CmdMicBase < trayMicIds.Count:
                // The next recording uses it; a running recording is not changed (spec 11 section 9.3).
                settings.PreferredDeviceUid = trayMicIds[(int)(command - CmdMicBase)];
                Log.Audio.Info($"tray microphone picked");
                break;
            case CmdMicDefault:
                settings.PreferredDeviceUid = null;
                Log.Audio.Info($"tray microphone system default");
                break;
            case CmdProcessingCloud:
                if (dictation?.Account.SignedIn != true)
                {
                    panel?.ShowInfo(strings["Tray_LogInForCloud"], TimeSpan.FromSeconds(3));
                    ShowSection(MainSection.Account);
                    break;
                }

                ProcessingModeSelection.Select(settings, ProcessingMode.Cloud);
                Log.App.Info($"tray processing mode={ProcessingMode.Cloud}");
                break;
            case CmdProcessingLocal:
                // OPEN-QUESTION (spec 11 section 9.3, unverified Mac): with no Whisper model, open Engines › Local models
                // and keep the engines as they are.
                if (dictation is { } d && d.WhisperModels.Downloaded.Count == 0)
                {
                    mainWindow?.EnginesPage?.ShowProviders(false);
                    ShowSection(MainSection.Models);
                    break;
                }

                ProcessingModeSelection.Select(settings, ProcessingMode.Local);
                Log.App.Info($"tray processing mode={ProcessingMode.Local}");
                break;
        }
    }

    private void UpdateTray()
    {
        // Voice translation: the Mac state messages (spec 02 section 1.A). The Mac formats "Recording -> %@..." with "→ UK",
        // which reads "-> → UK"; Windows shows one arrow: "Recording → UK…".
        var tooltip = (DictationState, TranslationState) switch
        {
            _ when meetingState == MeetingTrayState.Recording => strings["Tooltip_Meeting"],
            _ when meetingState == MeetingTrayState.Processing => strings["Tooltip_Processing"],
            (_, DictationState.Recording) => strings.Format("Translation_StatusRecording", TranslationTargetLabel()),
            (_, DictationState.Processing) => strings["Translation_StatusProcessing"],
            (DictationState.Recording, _) => strings["Tooltip_Listening"],
            (DictationState.Processing, _) => strings["Tooltip_Processing"],
            _ => calendarReminders?.Tooltip() ?? strings["Tooltip_Idle"], // P7 B: "Diduny · title · 12m" (spec 12 section 5.3)
        };
        // Only the idle brand mark ships so far; the state icons follow (spec 05 section 2.1).
        tray?.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "tray-idle.ico"), tooltip);
    }

    /// <summary>Swift <c>translationTargetLabel</c>: the active target, else the Settings target, in capitals.</summary>
    private string TranslationTargetLabel()
    {
        var target = TranslationState is DictationState.Recording or DictationState.Processing
            ? dictation?.Translation.TranslationTargetLanguage
            : null;
        return (target ?? settings.EffectiveDictationTranslationTargetLanguage).ToUpperInvariant();
    }

    private void ShowMainWindow() => mainWindow?.ShowAndActivate();

    // P9 batches (spec 14 section 2): the tray item, the composer entry, the Ctrl+Shift+B accelerator of the main
    // window, on the real batch service, storage and YouTube runtime (P9 integration).
    private void UseBatches(DictationComposition composition)
    {
        if (mainWindow?.RecordingsPage is not { } page)
        {
            return;
        }

        batches = new BatchComposition(dispatcher, settings, strings, composition, page, () =>
        {
            mainWindow?.EnginesPage?.ShowProviders(false);
            ShowSection(MainSection.Models);
        });
        if (mainWindow.Content is UIElement root)
        {
            BatchComposition.AddAccelerator(root, () => OpenBatchComposer());
        }
    }

    // Port of: MenuBarContentView "Batch Files and URLs…" (access key B, no shortcut hint).
    private IEnumerable<TrayMenuItem> TrayBatchItems() =>
        batches is null ? [] : [new(CmdBatch, strings["Batch_TrayItem"])];

    /// <summary>Port of: AppDelegate.batchFilesAndURLs(): the main window on Recordings with the composer; adds
    /// <paramref name="files"/> (a drop, Q99).</summary>
    private void OpenBatchComposer(IReadOnlyList<string>? files = null)
    {
        if (mainWindow?.RecordingsPage is not { } page || batches is null)
        {
            return;
        }

        Log.Ui.Info($"batch composer open files={files?.Count ?? 0}");
        ShowSection(MainSection.Recordings);
        page.OpenBatchComposer(files);
    }

    private void ShowSection(MainSection section)
    {
        mainWindow?.ShowSection(section);
        ShowMainWindow();
    }

    /// <summary>A second launch or a diduny:// link. Port of: AppDelegate.application(_:open:).</summary>
    private void OnActivated(string? link)
    {
        if (link is null)
        {
            ShowMainWindow();
            return;
        }

        if (BillingSelection.Parse(link) is not { } selection)
        {
            Log.App.Info($"deep link ignored");
            return;
        }

        // Port of: AppDelegate.application(_:open:) -> appState.billingSelection: Account opens the offer in review.
        PendingBillingSelection = selection;
        Log.App.Info($"deep link route=billing product={selection.Product} interval={selection.Interval} mode={selection.PaymentMode}");
        ShowSection(MainSection.Account);
        mainWindow?.AccountPage?.ShowBilling(selection);
    }

    /// <summary>
    /// A 402 from transcription or translation (spec 07 section 2): refresh the usage and show the quota message with an
    /// Upgrade button that opens <c>diduny://billing</c> (00-plan P4 exit check). Any thread.
    /// </summary>
    private void OnQuotaReached() => dispatcher.TryEnqueue(() =>
    {
        _ = dictation?.Account.RefreshUsageAsync();
        ShowToast(strings["Quota_Toast"], (strings["Quota_Upgrade"], new Uri(BillingSelection.Scheme + "://billing")));
    });

    /// <summary>The offer a diduny://billing link selected, for the Account page (P4).</summary>
    public BillingSelection? PendingBillingSelection { get; private set; }

    private static void RegisterUrlScheme()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is not null && UrlScheme.Register(exe, takeOver: AppInfo.Channel == AppChannel.Release))
            {
                Log.App.Info($"url scheme registered");
            }
        }
        catch (Exception ex)
        {
            Log.App.Warning($"url scheme registration failed {Log.Error(ex)}");
        }
    }

    private void OnHiddenToTray()
    {
        if (settings.CloseToTrayToastShown)
        {
            return;
        }

        ShowToast(strings["Toast_CloseToTray"]);
        settings.CloseToTrayToastShown = true;
    }

    private async Task<UpdateCheckResult> CheckForUpdatesAsync()
    {
        var result = await updates.CheckAndDownloadAsync();
        switch (result)
        {
            case UpdateCheckResult.NotInstalled:
                ShowToast(strings["Update_NotInstalled"]);
                break;
            case UpdateCheckResult.UpToDate:
                ShowToast(strings["Update_None"]);
                break;
            case UpdateCheckResult.Ready:
                // As on the Mac: the update installs only when the app does not record or transcribe.
                ShowToast(strings["Update_Ready"]);
                updateWaitingForIdle = true;
                ApplyUpdateWhenIdle();
                break;
        }

        return result;
    }

    private void ApplyUpdateWhenIdle()
    {
        if (!updateWaitingForIdle || restartingForUpdate)
        {
            return;
        }

        if (DictationState != DictationState.Idle || TranslationState != DictationState.Idle || MeetingBusy)
        {
            Log.App.Info($"update waits state={DictationState} translation={TranslationState} meeting={meetingState}");
            return;
        }

        updateWaitingForIdle = false;
        restartingForUpdate = true;
        Exit(applyUpdate: true);
    }

    private void RegisterNotifications()
    {
        try
        {
            AppNotificationManager.Default.Register();
            notificationsRegistered = true;
        }
        catch (Exception ex)
        {
            Log.App.Warning($"toast registration failed {Log.Error(ex)}");
        }
    }

    private void ShowToast(string text) => ShowToast(text, null);

    private void ShowToast(string text, (string Text, Uri Link)? button)
    {
        if (!notificationsRegistered)
        {
            return;
        }

        try
        {
            var builder = new AppNotificationBuilder().AddText(text);
            if (button is { } b)
            {
                // The button opens the link through the shell, so diduny:// reaches this app as a second launch.
                builder.AddButton(new AppNotificationButton(b.Text).SetInvokeUri(b.Link));
            }

            AppNotificationManager.Default.Show(builder.BuildNotification());
        }
        catch (Exception ex)
        {
            Log.App.Warning($"toast failed {Log.Error(ex)}");
        }
    }

    private void Exit(bool applyUpdate = false)
    {
        Log.App.Info($"exit applyUpdate={applyUpdate}");
        if (mainWindow is not null)
        {
            mainWindow.IsExiting = true;
            mainWindow.Close();
        }

        Dispose();
        if (applyUpdate)
        {
            updates.ApplyAndRestart();
        }

        Application.Current.Exit();
    }

    public void Dispose()
    {
        agents?.Dispose(); // P10 CLI
        agents = null;
        foreground?.Dispose();
        Diduny.Win.Native.Input.InputInjector.ShortcutPosted -= OnShortcutPosted; // P9 integration
        typingEngine?.Dispose(); // P8 S3
        typingEngine = null;
        foreground = null;
        hook?.Dispose();
        hook = null;
        inplaceTranslation?.Dispose();
        inplaceTranslation = null;
        textTranslation?.Dispose();
        textTranslation = null;
        calendarReminders?.Dispose(); // P7 B
        batches?.Dispose(); // P9 batches
        meeting?.Dispose();
        meeting = null;
        dictation?.Dispose();
        dictation = null;
        convert?.Dispose();
        convert = null;
        notes?.Dispose(); // P7 E
        TypingHints?.Dispose(); // P8 S4
        notes = null;
        clipboardHistory?.Dispose();
        clipboardHistory = null;
        calendar?.Dispose(); // P7 A
        calendar = null;
        panelDemo?.Dispose();
        panelDemo = null;
        panel?.Dispose();
        panel = null;
        edgeTab?.Dispose();
        edgeTab = null;
        tray?.Dispose();
        tray = null;
        if (notificationsRegistered)
        {
            AppNotificationManager.Default.Unregister();
            notificationsRegistered = false;
        }

        logSink.Dispose();
    }
}
