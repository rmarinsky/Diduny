using System.Collections.Frozen;

namespace Diduny.Win.Core.Typing.Papuga;

/// <summary>What the Windows built-in table says about an app. <see cref="None"/>: no built-in rule; the user list and
/// the Mac <c>AutoFixAppPolicy</c> decide (default <c>autoMutate</c>).</summary>
public enum WindowsBuiltInPolicy
{
    None,

    /// <summary>Maps to <c>AutoFixAppPolicy.suggestOnly</c>: a proposal, never an automatic change.</summary>
    SuggestOnly,

    /// <summary>Maps to <c>AutoFixAppPolicy.disabled</c>: the engine is off for that window.</summary>
    Disabled,
}

/// <summary>Why a built-in rule applies. Counts and reasons may be logged; the app name may not.</summary>
public enum WindowsPolicyReason
{
    None,

    /// <summary>Remote desktop or VM console: the keys go to another machine.</summary>
    RemoteConsole,

    /// <summary>A password manager (the same names as spec 10 Q26).</summary>
    PasswordManager,

    /// <summary>The window's process runs at a higher integrity level than Diduny (UIPI, spec 13 section 6.9).</summary>
    Elevated,

    /// <summary>Diduny itself.</summary>
    Self,

    /// <summary>A terminal: no readback, and a wrong blind fix runs a command.</summary>
    Terminal,
}

public readonly record struct WindowsAppRule(WindowsBuiltInPolicy Policy, WindowsPolicyReason Reason)
{
    public static readonly WindowsAppRule None = new(WindowsBuiltInPolicy.None, WindowsPolicyReason.None);
}

// OPEN-QUESTION Q74: the Mac has no built-in deny list; this Windows-only table is the proposed default.
/// <summary>
/// The Windows-only built-in app policy (spec 13 section 9), not user-visible. App id = the process image file name,
/// lowercase. Elevated windows and Diduny itself are <c>disabled</c> whatever their name. The user's
/// <c>typing.disabledApps</c> list is applied by the controller on top of this.
/// </summary>
public static class WindowsAppPolicy
{
    private static readonly FrozenDictionary<string, WindowsAppRule> Table = new Dictionary<string, WindowsAppRule>(StringComparer.OrdinalIgnoreCase)
    {
        ["mstsc.exe"] = new(WindowsBuiltInPolicy.Disabled, WindowsPolicyReason.RemoteConsole),
        ["msrdc.exe"] = new(WindowsBuiltInPolicy.Disabled, WindowsPolicyReason.RemoteConsole),
        ["vmconnect.exe"] = new(WindowsBuiltInPolicy.Disabled, WindowsPolicyReason.RemoteConsole),
        ["keepass.exe"] = new(WindowsBuiltInPolicy.Disabled, WindowsPolicyReason.PasswordManager),
        ["keepassxc.exe"] = new(WindowsBuiltInPolicy.Disabled, WindowsPolicyReason.PasswordManager),
        ["1password.exe"] = new(WindowsBuiltInPolicy.Disabled, WindowsPolicyReason.PasswordManager),
        ["bitwarden.exe"] = new(WindowsBuiltInPolicy.Disabled, WindowsPolicyReason.PasswordManager),
        ["windowsterminal.exe"] = new(WindowsBuiltInPolicy.SuggestOnly, WindowsPolicyReason.Terminal),
        ["conhost.exe"] = new(WindowsBuiltInPolicy.SuggestOnly, WindowsPolicyReason.Terminal),
        ["openconsole.exe"] = new(WindowsBuiltInPolicy.SuggestOnly, WindowsPolicyReason.Terminal),
        ["wezterm-gui.exe"] = new(WindowsBuiltInPolicy.SuggestOnly, WindowsPolicyReason.Terminal),
        ["alacritty.exe"] = new(WindowsBuiltInPolicy.SuggestOnly, WindowsPolicyReason.Terminal),
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>The image names in the table (for tests and the PR).</summary>
    public static IReadOnlyCollection<string> KnownImages => Table.Keys;

    /// <param name="imageName">Process image file name ("code.exe"); null when unknown.</param>
    /// <param name="elevated">The process runs above Diduny's integrity level, or its level could not be read.</param>
    /// <param name="isSelf">The process is Diduny.</param>
    public static WindowsAppRule For(string? imageName, bool elevated, bool isSelf)
    {
        if (isSelf)
        {
            return new(WindowsBuiltInPolicy.Disabled, WindowsPolicyReason.Self);
        }

        if (elevated)
        {
            return new(WindowsBuiltInPolicy.Disabled, WindowsPolicyReason.Elevated);
        }

        return imageName is not null && Table.TryGetValue(imageName, out var rule) ? rule : WindowsAppRule.None;
    }
}
