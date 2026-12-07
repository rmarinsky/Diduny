using Diduny.Win.Core.Dictation;

namespace Diduny.Win.Core.Settings;

/// <summary>P5 S2: Windows-only dictation settings (spec 10 section 3.2).</summary>
public sealed partial class SettingsStore
{
    /// <summary>
    /// Apps that get Ctrl+Enter, not Enter, from "Stop, paste and send" (OPEN-QUESTIONS Q1, Q24). Process file names,
    /// lowercase; Outlook and Word are refused. No UI in P5. Never logged.
    /// </summary>
    public IReadOnlyList<string> ForceSubmitCtrlEnterApps
    {
        get => ForceSubmitAllowList.Normalized(GetStringArray(Keys.ForceSubmitCtrlEnterApps) ?? []);
        set => SetStringArray(Keys.ForceSubmitCtrlEnterApps, ForceSubmitAllowList.Normalized(value));
    }

    public static partial class Keys
    {
        public const string ForceSubmitCtrlEnterApps = "forceSubmitCtrlEnterApps";
    }
}
