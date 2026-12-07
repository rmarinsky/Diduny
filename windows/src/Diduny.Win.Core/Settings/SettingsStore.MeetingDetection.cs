namespace Diduny.Win.Core.Settings;

// Port of: SettingsStorage.meetingSuggestionsEnabled (Diduny/Core/Storage/SettingsStorage.swift). P6 S3.
public sealed partial class SettingsStore
{
    /// <summary>Suggest recording when a call starts (spec 11 section 7). Unset reads true (Mac default).
    /// OPEN-QUESTION Q43: on by default, no extra consent step; window titles stay in memory.</summary>
    public bool MeetingSuggestionsEnabled
    {
        get => GetBool(Keys.MeetingSuggestionsEnabled) ?? true;
        set => Set(Keys.MeetingSuggestionsEnabled, value);
    }

    public static partial class Keys
    {
        public const string MeetingSuggestionsEnabled = "meetingSuggestionsEnabled";
    }
}
