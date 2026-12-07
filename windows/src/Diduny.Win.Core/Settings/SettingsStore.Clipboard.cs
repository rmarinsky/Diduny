using Diduny.Win.Core.Clipboard;

namespace Diduny.Win.Core.Settings;

// Port of: SettingsStorage+Clipboard (Diduny/Core/Storage/SettingsStorage+Clipboard.swift). Spec 10 section 15.3.
/// <summary>The clipboard history. Every key starts with <c>clipboard.</c>.</summary>
public sealed partial class SettingsStore
{
    /// <summary>"Keep the clipboard for". Default one week (Q27: on after an upgrade, as on the Mac).</summary>
    // OPEN-QUESTION Q27: history starts on upgrade with the Mac default (one week); mention it in the 1.1 What's new.
    public ClipboardRetention ClipboardRetention
    {
        get => ClipboardRetentionExtensions.Parse(GetString(Keys.ClipboardRetention));
        set => Set(Keys.ClipboardRetention, value.RawValue());
    }

    public bool ClipboardKeepScreenshots
    {
        get => GetBool(Keys.ClipboardKeepScreenshots) ?? true;
        set => Set(Keys.ClipboardKeepScreenshots, value);
    }

    /// <summary>Dictated and translated text that Diduny delivered.</summary>
    public bool ClipboardKeepDidunyPastes
    {
        get => GetBool(Keys.ClipboardKeepDidunyPastes) ?? true;
        set => Set(Keys.ClipboardKeepDidunyPastes, value);
    }

    public bool ClipboardSkipPasswordManagers
    {
        get => GetBool(Keys.ClipboardSkipPasswordManagers) ?? true;
        set => Set(Keys.ClipboardSkipPasswordManagers, value);
    }

    /// <summary>Rows of the clipboard list in sight at once. No UI in P5 (Q25); the palette height uses it.</summary>
    // OPEN-QUESTION Q25: "Items shown in the menu bar list" belongs to the tray list (P7); not shown in P5.
    public int ClipboardMenuVisibleRows
    {
        get => GetInt(Keys.ClipboardMenuVisibleRows) ?? 10;
        set => Set(Keys.ClipboardMenuVisibleRows, value);
    }

    public static partial class Keys
    {
        public const string ClipboardRetention = "clipboard.retention";
        public const string ClipboardKeepScreenshots = "clipboard.keepScreenshots";
        public const string ClipboardKeepDidunyPastes = "clipboard.keepDidunyPastes";
        public const string ClipboardSkipPasswordManagers = "clipboard.skipPasswordManagers";
        public const string ClipboardMenuVisibleRows = "clipboard.menuVisibleRows";
    }
}
