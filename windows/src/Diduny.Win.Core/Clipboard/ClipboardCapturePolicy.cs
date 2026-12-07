using System.Collections.Frozen;

namespace Diduny.Win.Core.Clipboard;

/// <summary>
/// The marks on a clipboard copy that keep it out of every clipboard history (spec 10 section 15.1):
/// <c>ExcludeClipboardContentFromMonitorProcessing</c> present, <c>CanIncludeInClipboardHistory</c> = DWORD 0, and
/// <c>Clipboard Viewer Ignore</c> present (KeePass and Ditto convention). <c>CanUploadToCloudClipboard</c> alone is no mark.
/// </summary>
public sealed record ClipboardMarkers(bool ExcludeFromMonitor, bool HistoryDisallowed, bool ViewerIgnore)
{
    public static readonly ClipboardMarkers None = new(false, false, false);
}

// Port of: ClipboardHistoryService.skippedTypes and passwordManagerBundleIDs
// (Diduny/Features/Clipboard/ClipboardHistoryService.swift). Windows: the nspasteboard.org types become the Windows
// exclusion formats; the bundle ids become process image names.
public static class ClipboardCapturePolicy
{
    /// <summary>"Skip password managers": nothing is kept while one of these processes owns the window in front.</summary>
    // OPEN-QUESTION Q26: the process names are unverified; Roman or testers confirm them.
    public static readonly FrozenSet<string> PasswordManagerProcesses = new[]
    {
        "1Password.exe",
        "KeePass.exe",
        "KeePassXC.exe",
        "Bitwarden.exe",
        "NordPass.exe",
        "Enpass.exe",
        "Dashlane.exe",
        "Keeper Password Manager.exe",
        "Proton Pass.exe",
        "LastPass.exe",
        "CredentialUIBroker.exe",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>A marked copy is never kept, whatever the settings say.</summary>
    public static bool IsMarked(ClipboardMarkers markers) =>
        markers.ExcludeFromMonitor || markers.HistoryDisallowed || markers.ViewerIgnore;

    public static bool IsPasswordManager(string? processName) =>
        processName is not null && PasswordManagerProcesses.Contains(processName);
}
