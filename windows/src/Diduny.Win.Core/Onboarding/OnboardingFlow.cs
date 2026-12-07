namespace Diduny.Win.Core.Onboarding;

/// <summary>The setup guide screens on Windows (spec 05 section 4.2), in order.</summary>
public enum OnboardingScreen
{
    Welcome,
    SignIn,
    CapturePanel,

    /// <summary>Windows: the microphone privacy switch and the input device (the Mac asks Microphone + Accessibility).</summary>
    Microphone,

    /// <summary>Windows only: turn the tray icon on under "Other system tray icons".</summary>
    PinTray,
    Practice,

    /// <summary>After the first dictation, only when signed in and billing is available.</summary>
    Plans,
    Ready,
}

/// <summary>What the footer's primary button may do now.</summary>
public readonly record struct OnboardingConditions(bool SignedIn, bool? MicrophoneAllowed, bool DictationIdle);

/// <summary>
/// Port of: OnboardingScreen and the navigation of OnboardingFlowView (Diduny/Features/Onboarding/OnboardingWindow.swift),
/// with the Windows steps of spec 05 section 4.2: Permissions becomes Microphone, Pin the tray icon is added, Plans is
/// left out when billing is not available.
/// </summary>
public static class OnboardingFlow
{
    /// <summary>The screens the progress bar counts: 8, or 7 without Plans.</summary>
    public static IReadOnlyList<OnboardingScreen> Screens(bool billingAvailable) =>
        billingAvailable
            ? Enum.GetValues<OnboardingScreen>()
            : [.. Enum.GetValues<OnboardingScreen>().Where(s => s != OnboardingScreen.Plans)];

    /// <summary>1-based step for "Step %d of %d".</summary>
    public static int StepNumber(OnboardingScreen screen, bool billingAvailable)
    {
        var screens = Screens(billingAvailable);
        var index = screens.ToList().IndexOf(screen);
        return (index < 0 ? screens.ToList().IndexOf(OnboardingScreen.Ready) : index) + 1;
    }

    /// <summary>Swift <c>OnboardingScreen.next</c>: after Practice comes Plans only for a signed-in user with billing.</summary>
    public static OnboardingScreen Next(OnboardingScreen screen, bool signedIn, bool billingAvailable) => screen switch
    {
        OnboardingScreen.Welcome => OnboardingScreen.SignIn,
        OnboardingScreen.SignIn => OnboardingScreen.CapturePanel,
        OnboardingScreen.CapturePanel => OnboardingScreen.Microphone,
        OnboardingScreen.Microphone => OnboardingScreen.PinTray,
        OnboardingScreen.PinTray => OnboardingScreen.Practice,
        OnboardingScreen.Practice => signedIn && billingAvailable ? OnboardingScreen.Plans : OnboardingScreen.Ready,
        _ => OnboardingScreen.Ready,
    };

    /// <summary>"Back": the screen before, skipping Plans when it is not shown.</summary>
    public static OnboardingScreen Back(OnboardingScreen screen, bool billingAvailable)
    {
        var screens = Screens(billingAvailable).ToList();
        var index = screens.IndexOf(screen);
        return index <= 0 ? OnboardingScreen.Welcome : screens[index - 1];
    }

    /// <summary>
    /// Where the guide opens when it was not finished (port of the idea of Swift <c>OnboardingManager.currentStep</c>):
    /// the furthest screen reached. A signed-in user never lands on Welcome or Sign in; Plans and Ready come only after
    /// the first dictation, which completes the guide, so an unfinished guide goes back to Practice.
    /// </summary>
    public static OnboardingScreen ResumeScreen(OnboardingScreen? reached, bool signedIn)
    {
        var screen = reached ?? OnboardingScreen.Welcome;
        if (screen is OnboardingScreen.Plans or OnboardingScreen.Ready)
        {
            return OnboardingScreen.Practice;
        }

        return signedIn && screen < OnboardingScreen.CapturePanel ? OnboardingScreen.CapturePanel : screen;
    }

    /// <summary>The screen to store after <paramref name="current"/> shows: the further of the two (Back keeps the
    /// furthest).</summary>
    public static OnboardingScreen Furthest(OnboardingScreen? reached, OnboardingScreen current) =>
        reached is { } r && r > current ? r : current;

    /// <summary>From Capture panel on, the real edge tab stays on screen (no auto-hide) so the user can open the panel.</summary>
    public static bool KeepsEdgeTabVisible(OnboardingScreen screen) => screen >= OnboardingScreen.CapturePanel;

    /// <summary>"Set up later" shows on every screen but Ready.</summary>
    public static bool ShowsSetUpLater(OnboardingScreen screen) => screen != OnboardingScreen.Ready;

    /// <summary>"Back" shows on every screen but Welcome and Ready.</summary>
    public static bool ShowsBack(OnboardingScreen screen) => screen is not (OnboardingScreen.Welcome or OnboardingScreen.Ready);

    /// <summary>
    /// Swift <c>canContinue</c>, Windows steps: Sign in needs a session (no local models in v1, OPEN-QUESTIONS Q3, so
    /// there is no "without an account" link); Microphone and Practice need access that is not denied (an unknown
    /// switch reads as the Windows default, allowed); Practice also needs the dictation idle or failed.
    /// </summary>
    public static bool CanContinue(OnboardingScreen screen, OnboardingConditions conditions) => screen switch
    {
        OnboardingScreen.SignIn or OnboardingScreen.Plans => conditions.SignedIn,
        OnboardingScreen.Microphone => conditions.MicrophoneAllowed != false,
        OnboardingScreen.Practice => conditions.MicrophoneAllowed != false && conditions.DictationIdle,
        _ => true,
    };
}
