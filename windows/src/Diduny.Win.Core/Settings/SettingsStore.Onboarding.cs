namespace Diduny.Win.Core.Settings;

// Port of: OnboardingManager's stored keys (Diduny/Features/Onboarding/OnboardingManager.swift). The legacy
// onboarding.currentStep enum is not copied (spec 05 section 4.1); Windows keeps the same idea (resume where the user
// left off) under its own key, onboarding.screen, with the Windows screen names.
public sealed partial class SettingsStore
{
    public bool OnboardingCompletedFlag
    {
        get => GetBool(Keys.OnboardingCompleted) ?? false;
        set => Set(Keys.OnboardingCompleted, value);
    }

    public int OnboardingVersion
    {
        get => GetInt(Keys.OnboardingVersion) ?? 0;
        set => Set(Keys.OnboardingVersion, value);
    }

    /// <summary>The furthest setup guide screen reached (an <c>OnboardingScreen</c> name); null before the first.</summary>
    public string? OnboardingScreenReached
    {
        get => GetString(Keys.OnboardingScreen);
        set => Set(Keys.OnboardingScreen, value);
    }

    public static partial class Keys
    {
        public const string OnboardingCompleted = "onboarding.completed";
        public const string OnboardingVersion = "onboarding.version";
        public const string OnboardingScreen = "onboarding.screen";
    }
}
