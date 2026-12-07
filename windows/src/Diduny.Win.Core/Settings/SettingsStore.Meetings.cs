namespace Diduny.Win.Core.Settings;

// Port of: MeetingAudioSource (Diduny/Core/Models/MeetingAudioSource.swift). Raw values are the Mac ones.
public enum MeetingAudioSource
{
    SystemOnly,
    SystemPlusMicrophone,
}

// Port of: the meeting keys of SettingsStorage (Diduny/Core/Storage/SettingsStorage.swift).
public sealed partial class SettingsStore
{
    public const double MeetingSilenceAutoStopMinSeconds = 10;
    public const double MeetingSilenceAutoStopMaxSeconds = 300;

    public MeetingAudioSource MeetingAudioSource
    {
        get => GetString(Keys.MeetingAudioSource) == "systemOnly" ? MeetingAudioSource.SystemOnly : MeetingAudioSource.SystemPlusMicrophone;
        set => Set(Keys.MeetingAudioSource, value == MeetingAudioSource.SystemOnly ? "systemOnly" : "systemPlusMicrophone");
    }

    public double MeetingMicGain
    {
        get => SanitizedGain(GetDouble(Keys.MeetingMicGain), 1.0);
        set => Set(Keys.MeetingMicGain, SanitizedGain(value, 1.0));
    }

    public double MeetingSystemGain
    {
        get => SanitizedGain(GetDouble(Keys.MeetingSystemGain), 0.3);
        set => Set(Keys.MeetingSystemGain, SanitizedGain(value, 0.3));
    }

    // OPEN-QUESTION Q36: unset reads true again (Mac default; spec 11 section 8); an active call holds the stop.
    public bool MeetingSilenceAutoStopEnabled
    {
        get => GetBool(Keys.MeetingSilenceAutoStopEnabled) ?? true;
        set => Set(Keys.MeetingSilenceAutoStopEnabled, value);
    }

    public double MeetingSilenceAutoStopSeconds
    {
        get => Math.Clamp(GetDouble(Keys.MeetingSilenceAutoStopSeconds) ?? 60, MeetingSilenceAutoStopMinSeconds, MeetingSilenceAutoStopMaxSeconds);
        set => Set(Keys.MeetingSilenceAutoStopSeconds, Math.Clamp(value, MeetingSilenceAutoStopMinSeconds, MeetingSilenceAutoStopMaxSeconds));
    }

    private static double SanitizedGain(double? value, double fallback) =>
        value is { } v && double.IsFinite(v) ? Math.Clamp(v, 0, 2) : fallback;

    public static partial class Keys
    {
        public const string MeetingAudioSource = "meetingAudioSource";
        public const string MeetingMicGain = "meetingMicGain";
        public const string MeetingSystemGain = "meetingSystemGain";
        public const string MeetingSilenceAutoStopEnabled = "meetingSilenceAutoStopEnabled";
        public const string MeetingSilenceAutoStopSeconds = "meetingSilenceAutoStopSeconds";
    }
}
