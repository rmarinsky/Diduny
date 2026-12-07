using Diduny.Win.Core.Gestures;

namespace Diduny.Win.Core.Settings;

// Port of: PushToTalkConfigurator (Diduny/Core/Services/PushToTalkService.swift)
/// <summary>Applies stored push-to-talk settings to a gesture; one place for dictation and translation.</summary>
public static class PushToTalkConfigurator
{
    public readonly record struct Config(ModifierKey Key, bool Hold, bool Toggle, int TapCount, double HoldDelay)
    {
        public bool ShouldMonitor => Key != ModifierKey.None && (Hold || Toggle);
    }

    public static Config Dictation(SettingsStore settings) => new(
        settings.PushToTalkKey,
        settings.PushToTalkHoldEnabled,
        settings.PushToTalkToggleEnabled,
        settings.PushToTalkToggleTapCount,
        settings.PushToTalkHoldStartDelaySeconds);

    public static Config Translation(SettingsStore settings) => new(
        settings.TranslationPushToTalkKey,
        settings.TranslationPushToTalkHoldEnabled,
        settings.TranslationPushToTalkToggleEnabled,
        settings.TranslationPushToTalkToggleTapCount,
        1.0);

    /// <summary>Stops the gesture, sets every field, and starts it again when a key and a mode are on.</summary>
    public static void Apply(Config config, PushToTalkGesture gesture)
    {
        gesture.Stop();
        gesture.SelectedKey = config.Key;
        gesture.HoldModeEnabled = config.Hold;
        gesture.ToggleModeEnabled = config.Toggle;
        gesture.ToggleTapCount = config.TapCount;
        gesture.HoldStartDelaySeconds = config.HoldDelay;
        if (config.ShouldMonitor)
        {
            gesture.Start();
        }
    }
}
