using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Shortcuts;

namespace Diduny.Win.Core.Onboarding;

/// <summary>How the keys of one setup guide row are used.</summary>
public enum OnboardingGesture
{
    /// <summary>Hold to talk, or tap Count times (dictation with both modes on).</summary>
    HoldOrTap,
    Hold,

    /// <summary>Tap (or press) the keys Count times.</summary>
    Tap,

    /// <summary>Press the chord once.</summary>
    Press,
}

/// <summary>One shortcut badge on Ready: the action, its current keys and how they are used.</summary>
public sealed record OnboardingShortcut(ShortcutAction Action, ShortcutKeys Keys, OnboardingGesture Gesture, int Count);

/// <summary>
/// The shortcuts the Ready screen lists (00-plan P4 exit check): every v4 default action, from the user's current
/// bindings. An action that is off or has no key is left out. The Mac lists two hard-coded badges; Windows lists all.
/// </summary>
public static class OnboardingShortcuts
{
    /// <summary>The P4 exit-check order: dictation, voice translation, translate in place, swap layout, cancel, meeting, translate selected text.</summary>
    public static IReadOnlyList<ShortcutAction> Actions { get; } =
    [
        ShortcutAction.Dictation,
        ShortcutAction.VoiceTranslation,
        ShortcutAction.TranslateInPlace,
        ShortcutAction.SwapSelectionLayout,
        ShortcutAction.Cancel,
        ShortcutAction.Meeting,
        ShortcutAction.TranslateSelectedText,
    ];

    public static IReadOnlyList<OnboardingShortcut> Rows(SettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var rows = new List<OnboardingShortcut>();
        foreach (var action in Actions)
        {
            if (!settings.IsShortcutEnabled(action) || settings.ShortcutKeysFor(action) is not { } keys)
            {
                continue;
            }

            var count = settings.ShortcutPressCount(action);
            var gesture = action switch
            {
                ShortcutAction.Dictation => (settings.PushToTalkHoldEnabled && ShortcutRules.HoldAllowed(settings.PushToTalkKey), settings.PushToTalkToggleEnabled) switch
                {
                    (true, true) => OnboardingGesture.HoldOrTap,
                    (true, false) => OnboardingGesture.Hold,
                    _ => OnboardingGesture.Tap,
                },
                _ => count > 1 ? OnboardingGesture.Tap : OnboardingGesture.Press,
            };
            rows.Add(new OnboardingShortcut(action, keys, gesture, count));
        }

        return rows;
    }
}
