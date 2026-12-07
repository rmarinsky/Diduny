using Diduny.Win.Core.Dictation;

namespace Diduny.Win.Onboarding;

/// <summary>What the setup guide needs of the dictation: its state, its changes and the toggle (Practice).</summary>
public interface IOnboardingDictation
{
    event Action<DictationState>? StateChanged;

    DictationState State { get; }

    void Toggle();
}

/// <summary>The app's dictation controller and its toggle.</summary>
public sealed class ControllerOnboardingDictation(DictationController controller, Action toggle) : IOnboardingDictation
{
    public event Action<DictationState>? StateChanged
    {
        add => controller.StateChanged += value;
        remove => controller.StateChanged -= value;
    }

    public DictationState State => controller.State;

    public void Toggle() => toggle();
}
