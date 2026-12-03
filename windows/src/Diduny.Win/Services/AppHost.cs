using Diduny.Win.Core.Billing;
using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Settings;
using Diduny.Win.Native.Input;
using Diduny.Win.Native.Overlay;
using Diduny.Win.Native.Shell;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace Diduny.Win.Services;

/// <summary>
/// Connects the shell (main window, tray, edge tab, toasts, updates) to Core and Native. No business logic.
/// P0: gestures only log and drive a fake recording state, so the P0 checks (Esc x3 during a recording,
/// Ctrl+Alt+B only during a meeting) can run before P1 adds real dictation.
/// </summary>
public sealed class AppHost : IDisposable
{
    private const uint CmdDictation = 1;
    private const uint CmdTranslation = 2;
    private const uint CmdMeeting = 3;
    private const uint CmdOpen = 10;
    private const uint CmdRecordings = 11;
    private const uint CmdUpdates = 20;
    private const uint CmdSettings = 21;
    private const uint CmdExit = 22;

    private readonly SingleInstance instance;
    private readonly bool startInBackground;
    private readonly bool checkUpdatesOnStart;
    private readonly string? launchLink;
    private readonly DispatcherQueue dispatcher;
    private readonly AppPaths paths;
    private readonly FileLogSink logSink;
    private readonly SettingsStore settings;
    private readonly Localizer strings;
    private readonly ShortcutCaptureSession captureSession = new();
    private readonly UpdateService updates;
    private MainWindow? mainWindow;
    private TrayIcon? tray;
    private EdgeTabWindow? edgeTab;
    private KeyboardHook? hook;
    private bool notificationsRegistered;

    // P0 fake state (P1 replaces it with the recording state machine).
    private FakeMode mode = FakeMode.Idle;

    public AppHost(SingleInstance instance, string[] args)
    {
        this.instance = instance;
        startInBackground = args.Contains("--background");
        // Dev and test builds only: the P0 update check runs without the tray menu (windows/docs/p0-checklist.md).
        checkUpdatesOnStart = AppInfo.Channel.AllowsEndpointOverride() && args.Contains("--check-for-updates");
        launchLink = DeepLink.Find(args);
        dispatcher = DispatcherQueue.GetForCurrentThread();
        paths = AppPaths.ForChannel(AppInfo.Channel);
        logSink = new FileLogSink(paths.LogsDirectory);
        Log.AddSink(logSink);
        settings = SettingsStore.Load(paths.SettingsFile);
        strings = new Localizer(settings.AppLanguage);
        updates = new UpdateService(AppInfo.Channel);
    }

    private enum FakeMode
    {
        Idle,
        Dictation,
        Translation,
        Meeting,
    }

    public void Start()
    {
        Log.App.Info($"start version={Log.Public(AppInfo.Version)} channel={AppInfo.Channel} language={Log.Public(strings.Language)} os={Log.Public(Environment.OSVersion.Version)}");

        RegisterNotifications();

        mainWindow = new MainWindow(strings);
        mainWindow.HiddenToTray += OnHiddenToTray;
        if (!startInBackground)
        {
            mainWindow.ShowAndActivate();
        }

        tray = new TrayIcon(AppInfo.TrayIconId) { BuildMenu = BuildTrayMenu };
        // OPEN-QUESTION Q11: Q11 says a flyout, but no spec describes it; spec 05 section 2.2 opens the main window.
        tray.Selected += ShowMainWindow;
        tray.Command += OnTrayCommand;
        UpdateTray();

        StartEdgeTab();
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

    private void StartKeyboardHook()
    {
        var config = new GestureEngineConfig
        {
            Dictation = PushToTalkConfigurator.Dictation(settings),
            VoiceTranslation = PushToTalkConfigurator.Translation(settings),
            TranslateInPlaceEnabled = settings.InplaceTranslationEnabled,
            LayoutToggleIsCtrlShift = LayoutToggle.IsCtrlShift(),
            EscapeCancelEnabled = settings.EscapeCancelEnabled,
            EscapeCancelPressCount = settings.EscapeCancelPressCount,
            EscapeCancelSaveAudio = settings.EscapeCancelSaveAudio,
            ForceSubmitEnabled = settings.ForceSubmitEnabled,
        };
        Log.Input.Info($"layout toggle is Ctrl+Shift: {config.LayoutToggleIsCtrlShift}");

        hook = new KeyboardHook(
            gesture => dispatcher.TryEnqueue(() => OnGesture(gesture)),
            output => new KeyboardGestureEngine((Core.Time.IDelayScheduler)output, captureSession, output));
        hook.Start();
        hook.Invoke(() => hook.Engine.Configure(config));
    }

    private void OnGesture(GestureEvent gesture)
    {
        Log.Input.Info($"gesture fired id={gesture.Kind} a={gesture.A} b={gesture.B} flag={gesture.Flag}");
        switch (gesture.Kind)
        {
            case GestureKind.DictationHoldStart:
                SetMode(FakeMode.Dictation);
                break;
            case GestureKind.DictationHoldStop:
            case GestureKind.DictationHoldAbort:
                SetMode(FakeMode.Idle);
                break;
            case GestureKind.DictationToggle:
                SetMode(mode == FakeMode.Dictation ? FakeMode.Idle : FakeMode.Dictation);
                break;
            case GestureKind.VoiceTranslationToggle:
                SetMode(mode == FakeMode.Translation ? FakeMode.Idle : FakeMode.Translation);
                break;
            case GestureKind.Meeting:
                SetMode(mode == FakeMode.Meeting ? FakeMode.Idle : FakeMode.Meeting);
                break;
            case GestureKind.Cancel:
                SetMode(FakeMode.Idle);
                hook?.Invoke(() => hook.Engine.ResetHandsFreeMode());
                break;
        }
    }

    private void SetMode(FakeMode next)
    {
        if (mode == next)
        {
            return;
        }

        mode = next;
        var recording = next is FakeMode.Dictation or FakeMode.Translation;
        var meeting = next == FakeMode.Meeting;
        hook?.Invoke(() =>
        {
            hook.Engine.SetRecording(recording);
            hook.Engine.SetMeetingRecording(meeting);
        });
        if (edgeTab is not null)
        {
            edgeTab.Live = next != FakeMode.Idle;
        }

        Log.App.Info($"fake recording state={next}");
        UpdateTray();
    }

    private void StartEdgeTab()
    {
        Dock? saved = DockGeometry.ParseEdge(settings.EdgePanelDockEdge) is DockEdge edge && settings.EdgePanelDockOffset is double offset
            ? new Dock(edge, offset)
            : null;
        edgeTab = new EdgeTabWindow(saved, settings.EdgePanelDockMonitor, strings["EdgeTab_Name"]);
        edgeTab.HoverEntered += () => Log.Ui.Info($"edge tab hover (P1 opens home)");
        edgeTab.Clicked += () => Log.Ui.Info($"edge tab click (P1 opens home)");
        edgeTab.DockChanged += (dock, monitor) =>
        {
            settings.EdgePanelDockEdge = DockGeometry.EdgeName(dock.Edge);
            settings.EdgePanelDockOffset = Math.Round(dock.Offset, 1);
            settings.EdgePanelDockMonitor = monitor;
        };
        edgeTab.Show();
    }

    private IReadOnlyList<TrayMenuItem> BuildTrayMenu()
    {
        string WithHint(string text, string hintKey) => $"{text}\t{strings[hintKey]}";
        var busy = mode != FakeMode.Idle;
        return
        [
            new(CmdDictation, WithHint(strings[mode == FakeMode.Dictation ? "Tray_StopDictation" : "Tray_Dictation"], "Hint_Dictation"), !busy || mode == FakeMode.Dictation),
            new(CmdTranslation, WithHint(mode == FakeMode.Translation ? strings["Tray_StopTranslation"] : strings.Format("Tray_Translation", VoiceTranslationTarget()), "Hint_Translation"), !busy || mode == FakeMode.Translation),
            new(CmdMeeting, WithHint(strings[mode == FakeMode.Meeting ? "Tray_StopMeeting" : "Tray_Meeting"], "Hint_Meeting"), !busy || mode == FakeMode.Meeting),
            TrayMenuItem.Separator,
            new(CmdOpen, strings["Tray_OpenDiduny"]),
            new(CmdRecordings, strings["Tray_Recordings"]),
            TrayMenuItem.Separator,
            new(CmdUpdates, strings["Tray_CheckForUpdates"]),
            new(CmdSettings, strings["Tray_Settings"]),
            new(CmdExit, strings["Tray_Exit"]),
        ];
    }

    /// <summary>Spec 08 section 9: voiceTranslationTargetLanguage, default the first target ("uk" for the uk-en pair).</summary>
    private string VoiceTranslationTarget() => (settings.GetString("voiceTranslationTargetLanguage") ?? "uk").ToUpperInvariant();

    private void OnTrayCommand(uint command)
    {
        switch (command)
        {
            case CmdDictation:
                OnGesture(new GestureEvent(GestureKind.DictationToggle));
                break;
            case CmdTranslation:
                OnGesture(new GestureEvent(GestureKind.VoiceTranslationToggle));
                break;
            case CmdMeeting:
                OnGesture(new GestureEvent(GestureKind.Meeting));
                break;
            case CmdOpen:
            case CmdRecordings:
            case CmdSettings:
                ShowMainWindow();
                break;
            case CmdUpdates:
                _ = CheckForUpdatesAsync();
                break;
            case CmdExit:
                Exit();
                break;
        }
    }

    private void UpdateTray()
    {
        var tooltip = mode switch
        {
            FakeMode.Dictation => strings["Tooltip_Listening"],
            FakeMode.Translation => strings["Tooltip_Translating"],
            FakeMode.Meeting => strings["Tooltip_Meeting"],
            _ => strings["Tooltip_Idle"],
        };
        // P0 ships only the idle brand mark; the state icons are P1 (spec 05 section 2.1).
        tray?.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "tray-idle.ico"), tooltip);
    }

    private void ShowMainWindow() => mainWindow?.ShowAndActivate();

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

        // P4 (billing) selects this offer on Account; until then the link only opens the main window.
        PendingBillingSelection = selection;
        Log.App.Info($"deep link route=billing product={selection.Product} interval={selection.Interval} mode={selection.PaymentMode}");
        ShowMainWindow();
    }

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

    private async Task CheckForUpdatesAsync()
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
                ShowToast(strings["Update_Ready"]);
                Exit(applyUpdate: true);
                break;
        }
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

    private void ShowToast(string text)
    {
        if (!notificationsRegistered)
        {
            return;
        }

        try
        {
            AppNotificationManager.Default.Show(new AppNotificationBuilder().AddText(text).BuildNotification());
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
        hook?.Dispose();
        hook = null;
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
