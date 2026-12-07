using Diduny.Win.Core.Gestures;
using Diduny.Win.Core.Onboarding;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Shortcuts;

namespace Diduny.Win.Core.Tests.Onboarding;

// Port of: OnboardingManagerTests (DidunyTests/OnboardingManagerTests.swift), the parts Windows keeps.
// Not ported: legacy step raw values, prepareForLaunch, showFromSettings, update highlights, the local provider switch,
// and the voice pipeline save helpers (see OnboardingManager). Added: the Windows step sequence (spec 05 section 4.2)
// and the Ready shortcut list (00-plan P4 exit check).
public sealed class OnboardingTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "OnboardingTests." + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private SettingsStore Settings() => SettingsStore.Load(Path.Combine(directory, "settings.json"));

    [Fact]
    public void Plans_come_after_the_first_dictation_only_when_signed_in_with_billing()
    {
        Assert.Equal(OnboardingScreen.CapturePanel, OnboardingFlow.Next(OnboardingScreen.SignIn, false, true));
        Assert.Equal(OnboardingScreen.Plans, OnboardingFlow.Next(OnboardingScreen.Practice, signedIn: true, billingAvailable: true));
        Assert.Equal(OnboardingScreen.Ready, OnboardingFlow.Next(OnboardingScreen.Practice, signedIn: false, billingAvailable: true));
        Assert.Equal(OnboardingScreen.Ready, OnboardingFlow.Next(OnboardingScreen.Practice, signedIn: true, billingAvailable: false));
        Assert.Equal(OnboardingScreen.Ready, OnboardingFlow.Next(OnboardingScreen.Plans, true, true));
    }

    [Fact]
    public void Windows_steps_have_microphone_and_tray_pin_and_no_accessibility()
    {
        Assert.Equal(
            [OnboardingScreen.Welcome, OnboardingScreen.SignIn, OnboardingScreen.CapturePanel, OnboardingScreen.Microphone,
             OnboardingScreen.PinTray, OnboardingScreen.Practice, OnboardingScreen.Plans, OnboardingScreen.Ready],
            OnboardingFlow.Screens(billingAvailable: true));
        Assert.Equal(7, OnboardingFlow.Screens(billingAvailable: false).Count);
        Assert.DoesNotContain(OnboardingScreen.Plans, OnboardingFlow.Screens(billingAvailable: false));
        Assert.Equal(7, OnboardingFlow.StepNumber(OnboardingScreen.Ready, billingAvailable: false));
        Assert.Equal(8, OnboardingFlow.StepNumber(OnboardingScreen.Ready, billingAvailable: true));
        Assert.Equal(5, OnboardingFlow.StepNumber(OnboardingScreen.PinTray, billingAvailable: false));
    }

    [Fact]
    public void Back_goes_to_the_previous_shown_screen()
    {
        Assert.Equal(OnboardingScreen.Welcome, OnboardingFlow.Back(OnboardingScreen.Welcome, false));
        Assert.Equal(OnboardingScreen.Microphone, OnboardingFlow.Back(OnboardingScreen.PinTray, false));
        Assert.Equal(OnboardingScreen.Practice, OnboardingFlow.Back(OnboardingScreen.Ready, billingAvailable: false));
        Assert.Equal(OnboardingScreen.Plans, OnboardingFlow.Back(OnboardingScreen.Ready, billingAvailable: true));
        Assert.False(OnboardingFlow.ShowsBack(OnboardingScreen.Welcome));
        Assert.False(OnboardingFlow.ShowsBack(OnboardingScreen.Ready));
        Assert.True(OnboardingFlow.ShowsBack(OnboardingScreen.SignIn));
        Assert.False(OnboardingFlow.ShowsSetUpLater(OnboardingScreen.Ready));
        Assert.True(OnboardingFlow.ShowsSetUpLater(OnboardingScreen.PinTray));
    }

    [Fact]
    public void Continue_rules_follow_the_windows_steps()
    {
        var signedOut = new OnboardingConditions(SignedIn: false, MicrophoneAllowed: true, DictationIdle: true);
        Assert.False(OnboardingFlow.CanContinue(OnboardingScreen.SignIn, signedOut));
        Assert.True(OnboardingFlow.CanContinue(OnboardingScreen.SignIn, signedOut with { SignedIn = true }));
        Assert.True(OnboardingFlow.CanContinue(OnboardingScreen.Welcome, signedOut));
        // The tray pin cannot be checked for sure: always allowed.
        Assert.True(OnboardingFlow.CanContinue(OnboardingScreen.PinTray, signedOut));

        Assert.False(OnboardingFlow.CanContinue(OnboardingScreen.Microphone, signedOut with { MicrophoneAllowed = false }));
        Assert.True(OnboardingFlow.CanContinue(OnboardingScreen.Microphone, signedOut with { MicrophoneAllowed = null }));
        Assert.False(OnboardingFlow.CanContinue(OnboardingScreen.Practice, signedOut with { MicrophoneAllowed = false }));
        Assert.False(OnboardingFlow.CanContinue(OnboardingScreen.Practice, signedOut with { DictationIdle = false }));
        Assert.True(OnboardingFlow.CanContinue(OnboardingScreen.Practice, signedOut));
    }

    [Fact]
    public void Hiding_setup_guide_is_session_only_and_never_completes_onboarding()
    {
        var settings = Settings();
        var manager = new OnboardingManager(settings);

        Assert.True(manager.ShouldShowSetupGuide);
        manager.HideSetupGuideForSession();

        Assert.False(manager.ShouldShowSetupGuide);
        Assert.False(manager.HasCompletedOnboarding);
        Assert.Null(settings.GetBool(SettingsStore.Keys.OnboardingCompleted));

        // The next launch shows it again.
        Assert.True(new OnboardingManager(Settings()).ShouldShowSetupGuide);
    }

    [Fact]
    public void Only_saved_nonempty_dictation_completes_setup()
    {
        var settings = Settings();
        var manager = new OnboardingManager(settings);

        Assert.False(manager.DidSaveSuccessfulDictation(recordingSaved: false, "Unsaved result", requiredPermissionsGranted: true));
        Assert.False(manager.DidSaveSuccessfulDictation(recordingSaved: true, " \n ", requiredPermissionsGranted: true));
        Assert.False(manager.DidSaveSuccessfulDictation(recordingSaved: true, "Missing permissions", requiredPermissionsGranted: false));
        Assert.True(manager.DidSaveSuccessfulDictation(recordingSaved: true, "First dictation", requiredPermissionsGranted: true));
        Assert.True(manager.HasCompletedOnboarding);
        Assert.Equal(1, settings.OnboardingVersion);
        Assert.False(manager.DidSaveSuccessfulDictation(recordingSaved: true, "Second", requiredPermissionsGranted: true));

        // The next launch does not show the guide.
        Assert.False(new OnboardingManager(Settings()).ShouldShowSetupGuide);
    }

    [Fact]
    public void Completed_flag_from_an_older_version_shows_the_guide_again()
    {
        var settings = Settings();
        settings.OnboardingCompletedFlag = true;
        settings.OnboardingVersion = 0;
        Assert.False(new OnboardingManager(settings).HasCompletedOnboarding);
    }

    [Fact]
    public void Practice_shows_ready_only_after_confirmed_setup_completion()
    {
        var manager = new OnboardingManager(Settings());
        Assert.False(manager.ShouldShowReadyAfterPractice(dictationSucceeded: true));

        manager.HasCompletedOnboarding = true;
        Assert.False(manager.ShouldShowReadyAfterPractice(dictationSucceeded: false));
        Assert.True(manager.ShouldShowReadyAfterPractice(dictationSucceeded: true));
    }

    [Fact]
    public void Successful_saved_dictation_keeps_the_guide_visible_until_done()
    {
        var manager = new OnboardingManager(Settings());
        Assert.True(manager.DidSaveSuccessfulDictation(true, "First cloud dictation", true));
        Assert.True(manager.ShouldShowSetupGuide);

        manager.HideSetupGuideForSession();
        Assert.False(manager.ShouldShowSetupGuide);
    }

    [Fact]
    public void Resume_opens_the_furthest_screen_and_skips_welcome_and_sign_in_when_signed_in()
    {
        // Nothing stored: Welcome, or Capture panel for a signed-in user.
        Assert.Equal(OnboardingScreen.Welcome, OnboardingFlow.ResumeScreen(null, signedIn: false));
        Assert.Equal(OnboardingScreen.CapturePanel, OnboardingFlow.ResumeScreen(null, signedIn: true));
        Assert.Equal(OnboardingScreen.SignIn, OnboardingFlow.ResumeScreen(OnboardingScreen.SignIn, signedIn: false));
        Assert.Equal(OnboardingScreen.CapturePanel, OnboardingFlow.ResumeScreen(OnboardingScreen.SignIn, signedIn: true));
        Assert.Equal(OnboardingScreen.CapturePanel, OnboardingFlow.ResumeScreen(OnboardingScreen.Welcome, signedIn: true));
        // A later screen stays, signed in or not.
        Assert.Equal(OnboardingScreen.Microphone, OnboardingFlow.ResumeScreen(OnboardingScreen.Microphone, signedIn: true));
        Assert.Equal(OnboardingScreen.PinTray, OnboardingFlow.ResumeScreen(OnboardingScreen.PinTray, signedIn: false));
        Assert.Equal(OnboardingScreen.Practice, OnboardingFlow.ResumeScreen(OnboardingScreen.Practice, signedIn: true));
        // Plans and Ready follow the dictation that completes the guide: unfinished, it goes back to Practice.
        Assert.Equal(OnboardingScreen.Practice, OnboardingFlow.ResumeScreen(OnboardingScreen.Plans, signedIn: true));
        Assert.Equal(OnboardingScreen.Practice, OnboardingFlow.ResumeScreen(OnboardingScreen.Ready, signedIn: false));
    }

    [Fact]
    public void Furthest_screen_is_stored_and_back_or_set_up_later_keep_it()
    {
        var settings = Settings();
        var manager = new OnboardingManager(settings);
        Assert.Null(manager.ReachedScreen);
        Assert.Equal(OnboardingScreen.Welcome, manager.StartScreen(signedIn: false));

        manager.DidShowScreen(OnboardingScreen.Welcome);
        manager.DidShowScreen(OnboardingScreen.SignIn);
        manager.DidShowScreen(OnboardingScreen.CapturePanel);
        manager.DidShowScreen(OnboardingScreen.Microphone);
        manager.DidShowScreen(OnboardingScreen.CapturePanel); // Back
        manager.HideSetupGuideForSession(); // Set up later
        Assert.Equal(OnboardingScreen.Microphone, manager.ReachedScreen);
        Assert.Equal("Microphone", settings.OnboardingScreenReached);

        // The next launch opens there, not on Welcome.
        var next = new OnboardingManager(Settings());
        Assert.True(next.ShouldShowSetupGuide);
        Assert.Equal(OnboardingScreen.Microphone, next.StartScreen(signedIn: false));
        Assert.Equal(OnboardingScreen.Microphone, next.StartScreen(signedIn: true));
    }

    [Fact]
    public void Unknown_stored_screen_reads_as_nothing_stored()
    {
        var settings = Settings();
        settings.OnboardingScreenReached = "permissions";
        var manager = new OnboardingManager(settings);
        Assert.Null(manager.ReachedScreen);
        Assert.Equal(OnboardingScreen.CapturePanel, manager.StartScreen(signedIn: true));
        settings.OnboardingScreenReached = "42";
        Assert.Null(manager.ReachedScreen);
    }

    [Fact]
    public void Edge_tab_stays_on_screen_from_capture_panel_on()
    {
        Assert.False(OnboardingFlow.KeepsEdgeTabVisible(OnboardingScreen.Welcome));
        Assert.False(OnboardingFlow.KeepsEdgeTabVisible(OnboardingScreen.SignIn));
        Assert.True(OnboardingFlow.KeepsEdgeTabVisible(OnboardingScreen.CapturePanel));
        Assert.True(OnboardingFlow.KeepsEdgeTabVisible(OnboardingScreen.Practice));
        Assert.True(OnboardingFlow.KeepsEdgeTabVisible(OnboardingScreen.Ready));
    }

    [Fact]
    public void Ready_lists_every_v4_default_shortcut()
    {
        var rows = OnboardingShortcuts.Rows(Settings());

        Assert.Equal(OnboardingShortcuts.Actions, rows.Select(r => r.Action));
        Assert.Equal(new OnboardingShortcut(ShortcutAction.Dictation, new ShortcutKeys.Modifier(ModifierKey.RightAlt), OnboardingGesture.HoldOrTap, 2), rows[0]);
        Assert.Equal(new OnboardingShortcut(ShortcutAction.VoiceTranslation, new ShortcutKeys.Modifier(ModifierKey.RightShift), OnboardingGesture.Tap, 2), rows[1]);
        Assert.Equal((OnboardingGesture.Tap, 2), (rows[2].Gesture, rows[2].Count));
        Assert.Equal(new ShortcutKeys.Pair(ModifierFamilies.Ctrl | ModifierFamilies.Alt), rows[2].Keys);
        Assert.Equal(new ShortcutKeys.Pair(ModifierFamilies.Ctrl | ModifierFamilies.Shift), rows[3].Keys);
        Assert.Equal((OnboardingGesture.Tap, 3), (rows[4].Gesture, rows[4].Count));
        Assert.Equal(ShortcutRules.Escape, rows[4].Keys);
        Assert.Equal(OnboardingGesture.Press, rows[5].Gesture);
        Assert.Equal(ShortcutRules.Default(ShortcutAction.Meeting), rows[5].Keys);
        Assert.Equal(ShortcutRules.Default(ShortcutAction.TranslateSelectedText), rows[6].Keys);
    }

    [Fact]
    public void Ready_follows_the_users_bindings_and_skips_actions_that_are_off()
    {
        var settings = Settings();
        settings.PushToTalkKey = ModifierKey.RightCtrl;
        settings.PushToTalkHoldEnabled = false;
        settings.SetShortcutEnabled(ShortcutAction.Meeting, false);

        var rows = OnboardingShortcuts.Rows(settings);

        Assert.Equal(new OnboardingShortcut(ShortcutAction.Dictation, new ShortcutKeys.Modifier(ModifierKey.RightCtrl), OnboardingGesture.Tap, 2), rows[0]);
        Assert.DoesNotContain(rows, r => r.Action == ShortcutAction.Meeting);
    }
}
