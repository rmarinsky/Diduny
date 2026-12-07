namespace Diduny.Win.Core.Dictation;

// Windows addition to ForceSubmitPolicy (Diduny/Core/Services/ForceSubmitService.swift): the Mac sends Command-Return to
// every app; Windows sends Enter, and Ctrl+Enter only to the apps of an allow-list (DECISIONS v4, OPEN-QUESTIONS Q1).
// OPEN-QUESTION Q1: Enter after the paste; Ctrl+Enter only for listed apps (empty by default).
// OPEN-QUESTION Q24: the list is the settings key forceSubmitCtrlEnterApps, no UI in P5.
/// <summary>Which submit key "Stop, paste and send" presses in the target app.</summary>
public static class ForceSubmitAllowList
{
    /// <summary>Outlook sends the mail and Word inserts a page break on Ctrl+Enter: never sent, even when listed.</summary>
    public static IReadOnlySet<string> Refused { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "outlook.exe",
        "olk.exe",
        "winword.exe",
    };

    /// <summary>Lowercase file names ("slack.exe"), without the refused apps, without duplicates.</summary>
    public static IReadOnlyList<string> Normalized(IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return [.. names
            .Select(n => Path.GetFileName(n.Trim()).ToLowerInvariant())
            .Where(n => n.Length > 0 && !Refused.Contains(n))
            .Distinct(StringComparer.Ordinal)];
    }

    /// <summary>True: send Ctrl+Enter to <paramref name="processImageName"/> (a path or a file name); false: Enter.</summary>
    public static bool SendsCtrlEnter(string? processImageName, IReadOnlyList<string> allowList)
    {
        ArgumentNullException.ThrowIfNull(allowList);
        if (string.IsNullOrWhiteSpace(processImageName))
        {
            return false;
        }

        var name = Path.GetFileName(processImageName.Trim());
        return !Refused.Contains(name) && allowList.Contains(name, StringComparer.OrdinalIgnoreCase);
    }
}
