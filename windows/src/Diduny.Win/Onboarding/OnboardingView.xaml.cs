using Diduny.Win.Core.Dictation;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Onboarding;
using Diduny.Win.Core.Shortcuts;
using Diduny.Win.EdgePanel;
using Diduny.Win.Main;
using Diduny.Win.Main.Controls;
using Diduny.Win.Main.Pages;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace Diduny.Win.Onboarding;

/// <summary>
/// The setup guide (spec 05 section 4.2, Mac OnboardingFlowView): Welcome, Sign in, Capture panel, Microphone, Pin the
/// tray icon, Practice, Plans (only with billing), Ready. The step sequence and the rules live in Core
/// (<see cref="OnboardingFlow"/>, <see cref="OnboardingManager"/>); this view only shows them.
/// </summary>
public sealed partial class OnboardingView : UserControl
{
    private readonly MainWindowServices services;
    private readonly OnboardingManager manager;
    private readonly IOnboardingDictation dictation;
    private readonly Func<bool?> trayPromoted;
    private readonly bool billingAvailable;
    private readonly DispatcherQueue dispatcher;
    private readonly SignInView signIn;
    private readonly OnboardingPanelReveal panelReveal;
    private OnboardingScreen screen = OnboardingScreen.Welcome;
    private bool loadingInputs;

    public OnboardingView(
        MainWindowServices services,
        OnboardingManager manager,
        IOnboardingDictation dictation,
        Func<bool?> trayPromoted,
        Func<EdgePanelView?> panelPreview,
        bool billingAvailable,
        OnboardingScreen start = OnboardingScreen.Welcome)
    {
        this.services = services;
        this.manager = manager;
        this.dictation = dictation;
        this.trayPromoted = trayPromoted;
        this.billingAvailable = billingAvailable;
        dispatcher = DispatcherQueue.GetForCurrentThread();
        InitializeComponent();
        var s = services.Strings;

        WindowTitle.Text = s["Onboarding_WindowTitle"];
        WelcomeTitle.Text = s["Onboarding_WelcomeTitle"];
        WelcomeSubtitle.Text = s["Onboarding_WelcomeSubtitle"];
        FeatureDictate.Text = s["Onboarding_FeatureDictate"];
        FeatureTranslate.Text = s["Onboarding_FeatureTranslate"];
        FeatureMeetings.Text = s["Onboarding_FeatureMeetings"];

        SignInTitle.Text = s["Onboarding_SignInTitle"];
        SignInSubtitle.Text = s["Onboarding_SignInSubtitle"];
        // The same sign-in rows as the Account page (Mac AccountSignInView in both places).
        signIn = new SignInView(services);
        SignInHost.Content = signIn;

        CaptureTitle.Text = s["Onboarding_PanelTitle"];
        CaptureSubtitle.Text = s["Onboarding_PanelSubtitle"];
        panelReveal = new OnboardingPanelReveal(panelPreview(), s["Onboarding_EdgeControlName"]);
        // Mac: any action in the preview moves on to the next screen (move(to: .permissions)).
        panelReveal.ActionInvoked += () =>
        {
            if (screen == OnboardingScreen.CapturePanel)
            {
                Move(OnboardingFlow.Next(screen, services.Account.SignedIn, billingAvailable));
            }
        };
        PanelRevealHost.Content = panelReveal;

        MicTitle.Text = s["Onboarding_MicTitle"];
        MicSubtitle.Text = s["Onboarding_MicSubtitle"];
        MicAccessRow.Title = s["General_MicAccess"];
        MicAllowedText.Text = s["General_MicAllowed"];
        MicSettingsButton.Content = s["General_OpenWindowsSettings"];
        InputRow.Title = s["General_Input"];
        AutomationProperties.SetName(InputPicker, s["General_Input"]);

        PinTitle.Text = s["Onboarding_PinTitle"];
        PinSubtitle.Text = s["Onboarding_PinSubtitle"];
        PinPathRow.Title = s["Onboarding_PinPath"];
        PinSettingsButton.Content = s["Onboarding_PinOpenSettings"];
        PinPictureName.Text = s["AppName"];
        PinDoneText.Text = s["Onboarding_PinDone"];

        CaptureCardTitle.Text = s["AppName"];
        CaptureCardSubtitle.Text = s["Onboarding_CaptureQuestion"];
        PracticeErrorText.Text = s["Onboarding_PracticeFailed"];

        ReadyTitle.Text = s["Onboarding_ReadyTitle"];
        ReadySubtitle.Text = s["Onboarding_ReadySubtitle"];
        CloudOffText.Text = s["Onboarding_CloudOff"];
        CloudOffSignIn.Content = s["Onboarding_SignInTitle"];

        SetUpLaterButton.Content = s["Onboarding_SetUpLater"];
        AutomationProperties.SetHelpText(SetUpLaterButton, s["Onboarding_SetUpLaterHint"]);
        BackButton.Content = s["Onboarding_Back"];
        AutomationProperties.SetName(Progress, s["Onboarding_ProgressName"]);

        screen = start;
        BuildProgress();
        services.Account.Changed += OnAccountChanged;
        services.Microphones.Changed += OnMicrophonesChanged;
        services.Settings.Changed += OnSettingsChanged;
        dictation.StateChanged += OnDictationStateChanged;
        ActualThemeChanged += (_, _) => Render();
        LoadInputs();
        RenderShortcuts();
        Render();
        // The primary button takes the first focus, without a focus rectangle (the Mac shows none).
        Loaded += (_, _) =>
        {
            PrimaryButton.Focus(FocusState.Pointer);
            DidShow();
        };
    }

    /// <summary>A screen showed (the first one, then each move): the host stores the furthest one and shows the edge tab.</summary>
    public event Action<OnboardingScreen>? ScreenShown;

    /// <summary>The screen shown now.</summary>
    public OnboardingScreen Screen => screen;

    /// <summary>The title bar strip: the window makes it the drag region.</summary>
    public UIElement DragRegion => TitleBarDragRegion;

    /// <summary>"Set up later" (or Close): hidden for this launch. "Open Diduny": done. The host then shows the main window.</summary>
    public event Action? Finished;

    /// <summary>The window got focus: read the microphone switch and the tray pin again (spec 05 section 4.2).</summary>
    public void Refresh() => Render();

    /// <summary>The window closed: stop listening to the app.</summary>
    public void Detach()
    {
        services.Account.Changed -= OnAccountChanged;
        services.Microphones.Changed -= OnMicrophonesChanged;
        services.Settings.Changed -= OnSettingsChanged;
        dictation.StateChanged -= OnDictationStateChanged;
        panelReveal.Stop();
    }

    private void OnAccountChanged(object? sender, EventArgs e) => dispatcher.TryEnqueue(Render);

    private void OnMicrophonesChanged(object? sender, EventArgs e) => dispatcher.TryEnqueue(LoadInputs);

    private void OnSettingsChanged(string key) => dispatcher.TryEnqueue(RenderShortcuts);

    private void OnDictationStateChanged(DictationState state) => dispatcher.TryEnqueue(() => OnDictationState(state));

    private int StepCount => OnboardingFlow.Screens(billingAvailable).Count;

    private void BuildProgress()
    {
        for (var i = 0; i < StepCount; i++)
        {
            Progress.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var capsule = new Rectangle { Height = 3, RadiusX = 1.5, RadiusY = 1.5 };
            Grid.SetColumn(capsule, i);
            AutomationProperties.SetAccessibilityView(capsule, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            Progress.Children.Add(capsule);
        }
    }

    private void Render()
    {
        var s = services.Strings;
        var signedIn = services.Account.SignedIn;
        var microphone = services.MicrophonePermission.IsAllowed();
        var step = OnboardingFlow.StepNumber(screen, billingAvailable);

        for (var i = 0; i < Progress.Children.Count; i++)
        {
            ((Rectangle)Progress.Children[i]).Fill = ThemeBrushes.Get(this, i < step ? "AccentBrush" : "LineBrush");
        }

        AutomationProperties.SetItemStatus(Progress, s.Format("Onboarding_Progress", step, StepCount));

        WelcomeScreen.Visibility = Show(OnboardingScreen.Welcome);
        SignInScreen.Visibility = Show(OnboardingScreen.SignIn);
        CaptureScreen.Visibility = Show(OnboardingScreen.CapturePanel);
        MicrophoneScreen.Visibility = Show(OnboardingScreen.Microphone);
        PinScreen.Visibility = Show(OnboardingScreen.PinTray);
        PracticeScreen.Visibility = Show(OnboardingScreen.Practice);
        // OPEN-QUESTION Q10: billing is wired (Account page), but this view has no Plans screen yet, so the host passes
        // billingAvailable: false and the step is left out (OnboardingFlow.Screens). Its content goes here when it is built.
        ReadyScreen.Visibility = Show(OnboardingScreen.Ready);

        MicAllowed.Visibility = microphone == true ? Visibility.Visible : Visibility.Collapsed;
        MicSettingsButton.Visibility = microphone == true ? Visibility.Collapsed : Visibility.Visible;
        MicAccessRow.Caption = s[microphone == false ? "General_MicAccessDeniedCaption" : "General_MicAccessAllowedCaption"];

        PinDone.Visibility = screen == OnboardingScreen.PinTray && trayPromoted() == true ? Visibility.Visible : Visibility.Collapsed;

        CloudOffNotice.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;
        RenderPractice();

        SetUpLaterButton.Visibility = OnboardingFlow.ShowsSetUpLater(screen) ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Visibility = OnboardingFlow.ShowsBack(screen) ? Visibility.Visible : Visibility.Collapsed;
        PrimaryButton.Content = s[screen switch
        {
            OnboardingScreen.Welcome => "Onboarding_GetStarted",
            OnboardingScreen.Practice => "Onboarding_TryDictation",
            OnboardingScreen.Ready => "Onboarding_OpenDiduny",
            _ => "Onboarding_Continue",
        }];
        PrimaryButton.IsEnabled = OnboardingFlow.CanContinue(
            screen,
            new OnboardingConditions(signedIn, microphone, dictation.State is DictationState.Idle or DictationState.Error));
    }

    private Visibility Show(OnboardingScreen target) => screen == target ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Mac practiceTitle and the Transcribe tile follow the dictation state.</summary>
    private void RenderPractice()
    {
        var s = services.Strings;
        var state = dictation.State;
        PracticeTitle.Text = s[state switch
        {
            DictationState.Recording => "Onboarding_PracticeRecording",
            DictationState.Processing => "Onboarding_PracticeProcessing",
            DictationState.Success => "Onboarding_PracticeSuccess",
            DictationState.Error => "Onboarding_PracticeError",
            _ => "Onboarding_PracticeIdle",
        }];
        TranscribeTitle.Text = s[state switch
        {
            DictationState.Recording => "Onboarding_StopAndTranscribe",
            DictationState.Processing => "Onboarding_PracticeProcessing",
            DictationState.Success => "Onboarding_Transcribed",
            DictationState.Error => "Onboarding_TryAgain",
            _ => "Onboarding_Transcribe",
        }];
        TranscribeSubtitle.Text = s[state == DictationState.Recording ? "Onboarding_Listening" : "Onboarding_VoiceToText"];
        TranscribeIcon.Glyph = state == DictationState.Recording ? "" : "";
        TranscribeButton.IsEnabled = state != DictationState.Processing;
        PracticeError.Visibility = state == DictationState.Error ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The shortcut badges from the user's current bindings: Dictation and Translation on Capture panel, all on Ready.</summary>
    private void RenderShortcuts()
    {
        var rows = OnboardingShortcuts.Rows(services.Settings);
        Fill(CaptureBadges, rows.Where(r => r.Action is ShortcutAction.Dictation or ShortcutAction.VoiceTranslation).ToList());
        Fill(ReadyBadges, rows);

        var dictationRow = rows.FirstOrDefault(r => r.Action == ShortcutAction.Dictation);
        PracticeSubtitle.Text = services.Strings.Format(
            "Onboarding_PracticeSubtitle",
            dictationRow is null ? services.Strings["Shortcut_NotSet"] : KeycapText(dictationRow));
    }

    private void Fill(Grid grid, IReadOnlyList<OnboardingShortcut> rows)
    {
        grid.Children.Clear();
        grid.RowDefinitions.Clear();
        grid.ColumnDefinitions.Clear();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < rows.Count; i++)
        {
            if (i % 2 == 0)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }

            var badge = Badge(rows[i]);
            Grid.SetRow(badge, i / 2);
            Grid.SetColumn(badge, i % 2);
            grid.Children.Add(badge);
        }
    }

    /// <summary>Port of: OnboardingShortcutBadge: keycap, action title, how to use it.</summary>
    private Border Badge(OnboardingShortcut row)
    {
        var s = services.Strings;
        var keycap = KeycapText(row);
        var title = ShortcutText.Action(s, row.Action);
        var how = row.Gesture switch
        {
            OnboardingGesture.HoldOrTap => s.Format("Onboarding_GestureHoldOrTap", row.Count),
            OnboardingGesture.Hold => s["Onboarding_GestureHold"],
            OnboardingGesture.Tap => s.Format("Onboarding_GestureTap", row.Count),
            _ => s["Onboarding_GesturePress"],
        };

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new Border
        {
            Style = (Style)Resources["KeycapStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = keycap,
                FontSize = (double)Application.Current.Resources["ContentFontSize"],
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
        });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        text.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = (double)Application.Current.Resources["MetaFontSize"],
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        });
        text.Children.Add(new TextBlock { Text = how, Style = (Style)Application.Current.Resources["MetaTextStyle"] });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var badge = new Border { Style = (Style)Resources["BadgeStyle"], Child = grid };
        AutomationProperties.SetName(badge, $"{title}, {keycap}, {how}");
        return badge;
    }

    private string KeycapText(OnboardingShortcut row)
    {
        var keys = ShortcutText.Keys(services.Strings, row.Keys);
        return row.Gesture == OnboardingGesture.Tap || (row.Gesture == OnboardingGesture.HoldOrTap && row.Count > 1)
            ? services.Strings.Format("Onboarding_KeyTimes", keys, row.Count)
            : keys;
    }

    private void LoadInputs()
    {
        loadingInputs = true;
        try
        {
            var devices = services.Microphones.Devices;
            InputPicker.Items.Clear();
            InputPicker.Items.Add(services.Strings["General_SystemDefault"]);
            foreach (var device in devices)
            {
                InputPicker.Items.Add(device.Name);
            }

            var preferred = services.Settings.PreferredDeviceUid;
            var index = preferred is null ? 0 : devices.ToList().FindIndex(d => d.Id == preferred) + 1;
            InputPicker.SelectedIndex = Math.Max(0, index);
        }
        finally
        {
            loadingInputs = false;
        }
    }

    private void Move(OnboardingScreen destination)
    {
        Log.Ui.Info($"onboarding screen={destination}");
        screen = destination;
        Render();
        DidShow();
    }

    private void DidShow()
    {
        // Onboarding GIF: when the panel GIF ships, it starts here with the Capture panel screen (no GIF yet).
        if (screen == OnboardingScreen.CapturePanel)
        {
            panelReveal.Play();
        }
        else
        {
            panelReveal.Stop();
        }

        ScreenShown?.Invoke(screen);
    }

    private void OnDictationState(DictationState state)
    {
        // The host stored the completion first (its handler runs before this queued one).
        if (screen == OnboardingScreen.Practice && manager.ShouldShowReadyAfterPractice(state == DictationState.Success))
        {
            Move(OnboardingFlow.Next(screen, services.Account.SignedIn, billingAvailable));
            return;
        }

        Render();
    }

    private void OnPrimary(object sender, RoutedEventArgs e)
    {
        switch (screen)
        {
            case OnboardingScreen.Practice:
                dictation.Toggle();
                break;
            case OnboardingScreen.Ready:
                Finished?.Invoke();
                break;
            default:
                Move(OnboardingFlow.Next(screen, services.Account.SignedIn, billingAvailable));
                break;
        }
    }

    private void OnScrollerSizeChanged(object sender, SizeChangedEventArgs e) => Column.Width = Math.Min(692, e.NewSize.Width);

    private void OnBack(object sender, RoutedEventArgs e) => Move(OnboardingFlow.Back(screen, billingAvailable));

    private void OnSetUpLater(object sender, RoutedEventArgs e) => Finished?.Invoke();

    private void OnTranscribe(object sender, RoutedEventArgs e) => dictation.Toggle();

    private void OnCloudOffSignIn(object sender, RoutedEventArgs e) => Move(OnboardingScreen.SignIn);

    private void OnOpenMicSettings(object sender, RoutedEventArgs e) => services.MicrophonePermission.OpenSettings();

    private void OnOpenTaskbarSettings(object sender, RoutedEventArgs e) =>
        _ = Windows.System.Launcher.LaunchUriAsync(new Uri(Native.Shell.TrayIconPin.SettingsUri));

    private void OnInputChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loadingInputs || InputPicker.SelectedIndex < 0)
        {
            return;
        }

        var devices = services.Microphones.Devices;
        var index = InputPicker.SelectedIndex;
        services.Settings.PreferredDeviceUid = index == 0 || index > devices.Count ? null : devices[index - 1].Id;
    }
}
