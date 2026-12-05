namespace Diduny.Win.Core.Gestures;

/// <summary>Modifier families without a side (Mac <c>ModifierFamilies</c>; Windows has Ctrl, Alt, Shift, Win).</summary>
[Flags]
public enum ModifierFamilies
{
    None = 0,
    Ctrl = 1 << 0,
    Alt = 1 << 1,
    Shift = 1 << 2,
    Win = 1 << 3,
}

/// <summary>A side-specific modifier key. Settings store the camelCase name (spec 08 section 9: <c>rightAlt</c>).</summary>
public enum ModifierKey
{
    None,
    LeftShift,
    RightShift,
    LeftCtrl,
    RightCtrl,
    LeftAlt,
    RightAlt,
    LeftWin,
    RightWin,
}

public static class ModifierKeyExtensions
{
    public static ModifierFamilies Family(this ModifierKey key) => key switch
    {
        ModifierKey.LeftShift or ModifierKey.RightShift => ModifierFamilies.Shift,
        ModifierKey.LeftCtrl or ModifierKey.RightCtrl => ModifierFamilies.Ctrl,
        ModifierKey.LeftAlt or ModifierKey.RightAlt => ModifierFamilies.Alt,
        ModifierKey.LeftWin or ModifierKey.RightWin => ModifierFamilies.Win,
        _ => ModifierFamilies.None,
    };

    public static string SettingsName(this ModifierKey key) => key switch
    {
        ModifierKey.None => "none",
        _ => char.ToLowerInvariant(key.ToString()[0]) + key.ToString()[1..],
    };

    public static ModifierKey ParseSettingsName(string? value) =>
        Enum.TryParse<ModifierKey>(value, ignoreCase: true, out var key) ? key : ModifierKey.None;
}
