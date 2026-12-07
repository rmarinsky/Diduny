namespace Diduny.Win.Main;

/// <summary>Port of: MainSection (Diduny/Features/Main/MainSection.swift). Sidebar order: main group, then settings.</summary>
public enum MainSection
{
    Overview,
    Recordings,
    Notes,
    Clipboard,
    Vocabulary,
    General,
    Modes,
    Languages,
    Typing,
    Meetings,
    Models,
    Account,
    About,
}

/// <summary>Where a section shows in the Windows sidebar (spec 05 section 1.3).</summary>
public enum SectionAvailability
{
    /// <summary>Not in v1 (P5-P9): no sidebar row, no empty page.</summary>
    Hidden,

    /// <summary>In v1 but built in a later phase (P2-P4): the row shows, disabled.</summary>
    Later,

    /// <summary>A P1 page: the row works.</summary>
    Ready,
}

public sealed record SectionInfo(MainSection Section, string LabelKey, string Glyph, bool IsSettings, string Phase, SectionAvailability Availability);

public static class MainSections
{
    // Glyphs: Segoe Fluent Icons (Windows 11; Segoe MDL2 Assets shares the code points on Windows 10).
    // OPEN-QUESTION: spec 06 section 6 asks for the Fluent System Icons font; it is not bundled yet, so the sidebar
    // uses the system icon font with the nearest glyph.
    public static IReadOnlyList<SectionInfo> All { get; } =
    [
        // OPEN-QUESTION Q10: Overview comes in P5/P7; spec 05 section 1.3 lists it in the v1 sidebar. The row shows,
        // disabled, until the page exists. The Mac permissions card lives in General > Permissions on Windows (spec 05 section 5).
        new(MainSection.Overview, "Section_Overview", "", false, "P5", SectionAvailability.Later),
        new(MainSection.Recordings, "Section_Recordings", "", false, "P1", SectionAvailability.Ready),
        new(MainSection.Notes, "Section_Notes", "", false, "P7", SectionAvailability.Ready), // P7 E
        new(MainSection.Clipboard, "Section_Clipboard", "", false, "P7", SectionAvailability.Ready), // P7 E
        new(MainSection.Vocabulary, "Section_Vocabulary", "", false, "P5", SectionAvailability.Ready),
        new(MainSection.General, "Section_General", "", true, "P1", SectionAvailability.Ready),
        new(MainSection.Modes, "Section_Modes", "", true, "P2", SectionAvailability.Ready),
        new(MainSection.Languages, "Section_Languages", "", true, "P2", SectionAvailability.Ready),
        new(MainSection.Typing, "Section_Typing", "", true, "P8", SectionAvailability.Hidden),
        new(MainSection.Meetings, "Section_Meetings", "", true, "P3", SectionAvailability.Ready),
        new(MainSection.Models, "Section_Models", "", true, "P5", SectionAvailability.Ready),
        new(MainSection.Account, "Section_Account", "", true, "P1", SectionAvailability.Ready),
        new(MainSection.About, "Section_About", "", true, "P4", SectionAvailability.Ready),
    ];

    public static SectionInfo Info(MainSection section) => All.First(s => s.Section == section);

    /// <summary>Spec 05 section 1.3: Overview when it ships, otherwise Recordings.</summary>
    public static MainSection Default =>
        Info(MainSection.Overview).Availability == SectionAvailability.Ready ? MainSection.Overview : MainSection.Recordings;
}
