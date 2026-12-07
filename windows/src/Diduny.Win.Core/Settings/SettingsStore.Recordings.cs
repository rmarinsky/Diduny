namespace Diduny.Win.Core.Settings;

// Port of: RecordingsPresentation (Diduny/Features/RecordingsLibrary/RecordingsLibraryView.swift). Raw values are the Mac ones.
/// <summary>Calendar is the day scale. List is the same recording rows search already shows, across days.</summary>
public enum RecordingsPresentation
{
    Calendar,
    List,
}

// Port of: SettingsStorage.recordingsPresentation (Diduny/Core/Storage/SettingsStorage.swift). Spec 12 section 7.1.
public sealed partial class SettingsStore
{
    /// <summary>OPEN-QUESTION Q64: unset reads Calendar (the Mac default), also after the update from the P4 list.</summary>
    public RecordingsPresentation RecordingsPresentation
    {
        get => GetString(Keys.RecordingsPresentation) == "list" ? RecordingsPresentation.List : RecordingsPresentation.Calendar;
        set => Set(Keys.RecordingsPresentation, value == RecordingsPresentation.List ? "list" : "calendar");
    }

    public static partial class Keys
    {
        public const string RecordingsPresentation = "recordingsPresentation";
    }
}
