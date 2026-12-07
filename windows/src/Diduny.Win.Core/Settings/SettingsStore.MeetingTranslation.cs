namespace Diduny.Win.Core.Settings;

// Port of: the Translate meeting keys of SettingsStorage (Diduny/Core/Storage/SettingsStorage+ModeDefaults.swift),
// spec 11 sections 4.6 and 11.1. The engine is sttJobDefault.meetingTranslation (ProviderDefaultsStore, Diduny Cloud).
public sealed partial class SettingsStore
{
    /// <summary>Unset reads <see cref="MeetingSilenceAutoStopEnabled"/>.</summary>
    public bool MeetingTranslationSilenceAutoStopEnabled
    {
        get => GetBool(Keys.MeetingTranslationSilenceAutoStopEnabled) ?? MeetingSilenceAutoStopEnabled;
        set => Set(Keys.MeetingTranslationSilenceAutoStopEnabled, value);
    }

    /// <summary>Unset reads <see cref="MeetingSilenceAutoStopSeconds"/>; clamped to 10...300.</summary>
    public double MeetingTranslationSilenceAutoStopSeconds
    {
        get => GetDouble(Keys.MeetingTranslationSilenceAutoStopSeconds) is { } stored
            ? Math.Clamp(stored, MeetingSilenceAutoStopMinSeconds, MeetingSilenceAutoStopMaxSeconds)
            : MeetingSilenceAutoStopSeconds;
        set => Set(Keys.MeetingTranslationSilenceAutoStopSeconds, Math.Clamp(value, MeetingSilenceAutoStopMinSeconds, MeetingSilenceAutoStopMaxSeconds));
    }

    /// <summary>The panel's "Show original text" link; default off.</summary>
    public bool MeetingTranslationShowOriginal
    {
        get => GetBool(Keys.MeetingTranslationShowOriginal) ?? false;
        set => Set(Keys.MeetingTranslationShowOriginal, value);
    }

    public static partial class Keys
    {
        public const string MeetingTranslationSilenceAutoStopEnabled = "meetingTranslationSilenceAutoStopEnabled";
        public const string MeetingTranslationSilenceAutoStopSeconds = "meetingTranslationSilenceAutoStopSeconds";
        public const string MeetingTranslationShowOriginal = "meetingTranslationShowOriginal";
    }
}
