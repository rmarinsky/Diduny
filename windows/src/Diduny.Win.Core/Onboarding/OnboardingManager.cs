using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Onboarding;

/// <summary>
/// Port of: OnboardingManager (Diduny/Features/Onboarding/OnboardingManager.swift), the parts Windows uses: the
/// completion rule (onboarding.completed and onboarding.version = 1), "Set up later" for this launch, the first saved
/// non-empty dictation that completes setup, and currentStep as the furthest Windows screen reached (onboarding.screen,
/// see <see cref="OnboardingFlow.ResumeScreen"/>). Not ported: the legacy step enum, prepareForLaunch (SettingsStore.Load
/// already writes the first-run values), showFromSettings, update highlights and the local-engine provider switch
/// (no local engines in v1, OPEN-QUESTIONS Q3).
/// </summary>
public sealed class OnboardingManager(SettingsStore settings)
{
    public const int CurrentVersion = 1;

    /// <summary>"Set up later" or the window closed: hidden until the next launch.</summary>
    public bool SetupGuideHiddenForSession { get; private set; }

    /// <summary>The first dictation completed setup in this launch: the guide stays until the user leaves Ready.</summary>
    public bool DidCompleteSetupThisSession { get; private set; }

    public bool HasCompletedOnboarding
    {
        get => settings.OnboardingCompletedFlag && settings.OnboardingVersion >= CurrentVersion;
        set
        {
            settings.OnboardingCompletedFlag = value;
            if (value)
            {
                settings.OnboardingVersion = CurrentVersion;
            }
        }
    }

    public bool ShouldShowSetupGuide => DidCompleteSetupThisSession || (!HasCompletedOnboarding && !SetupGuideHiddenForSession);

    /// <summary>The furthest screen stored; null before the guide first showed (or an unknown name).</summary>
    public OnboardingScreen? ReachedScreen =>
        Enum.TryParse<OnboardingScreen>(settings.OnboardingScreenReached, ignoreCase: false, out var screen)
        && Enum.IsDefined(screen)
            ? screen
            : null;

    /// <summary>A screen showed: store it when it is further than the stored one. "Set up later" keeps it.</summary>
    public void DidShowScreen(OnboardingScreen screen)
    {
        var furthest = OnboardingFlow.Furthest(ReachedScreen, screen);
        if (furthest != ReachedScreen)
        {
            settings.OnboardingScreenReached = furthest.ToString();
        }
    }

    /// <summary>Where the guide opens at launch (Swift currentStep): the furthest screen, never Welcome or Sign in when
    /// signed in.</summary>
    public OnboardingScreen StartScreen(bool signedIn) => OnboardingFlow.ResumeScreen(ReachedScreen, signedIn);

    public void HideSetupGuideForSession()
    {
        SetupGuideHiddenForSession = true;
        DidCompleteSetupThisSession = false;
    }

    /// <summary>Practice moves on only after the completion was stored.</summary>
    public bool ShouldShowReadyAfterPractice(bool dictationSucceeded) => dictationSucceeded && HasCompletedOnboarding;

    /// <summary>Called after the library confirmed a saved dictation. True when this call completed setup.</summary>
    public bool DidSaveSuccessfulDictation(bool recordingSaved, string? text, bool requiredPermissionsGranted)
    {
        if (!recordingSaved || HasCompletedOnboarding || !requiredPermissionsGranted || string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        HasCompletedOnboarding = true;
        DidCompleteSetupThisSession = true;
        return true;
    }
}
