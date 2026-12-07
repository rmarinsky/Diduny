using Diduny.Win.Core.Gestures;

namespace Diduny.Win.Core.Shortcuts;

/// <summary>
/// The v4 default keys (shared/shortcuts.json, "windows.keys") and the two rules a new key must pass:
/// no system shortcut (DECISIONS 9) and no other Diduny shortcut.
/// </summary>
public static class ShortcutRules
{
    /// <summary>Set-1 scancodes of the letters (physical position, so the default matches the json on any layout).</summary>
    private static readonly Dictionary<char, uint> LetterScanCodes = new()
    {
        ['Q'] = 0x10,
        ['W'] = 0x11,
        ['E'] = 0x12,
        ['R'] = 0x13,
        ['T'] = 0x14,
        ['Y'] = 0x15,
        ['U'] = 0x16,
        ['I'] = 0x17,
        ['O'] = 0x18,
        ['P'] = 0x19,
        ['A'] = 0x1E,
        ['S'] = 0x1F,
        ['D'] = 0x20,
        ['F'] = 0x21,
        ['G'] = 0x22,
        ['H'] = 0x23,
        ['J'] = 0x24,
        ['K'] = 0x25,
        ['L'] = 0x26,
        ['Z'] = 0x2C,
        ['X'] = 0x2D,
        ['C'] = 0x2E,
        ['V'] = 0x2F,
        ['B'] = 0x30,
        ['N'] = 0x31,
        ['M'] = 0x32,
    };

    public const uint EscapeScanCode = 0x01;
    public const uint EscapeVirtualKey = 0x1B;
    public const uint TabScanCode = 0x0F;
    public const uint BackspaceScanCode = 0x0E;
    public const uint DeleteScanCode = 0x53;
    public const uint SpaceScanCode = 0x39;
    public const uint EnterScanCode = 0x1C;
    public const uint EnterVirtualKey = 0x0D;

    public static ShortcutKeys.Chord Escape { get; } = new(ModifierFamilies.None, EscapeScanCode, false, EscapeVirtualKey);

    /// <summary>The default keys of <paramref name="action"/> from shared/shortcuts.json. Only for an action that
    /// <see cref="ShortcutActions.HasDefault"/>.</summary>
    public static ShortcutKeys Default(ShortcutAction action)
    {
        var keys = ShortcutDefaults.Shared.Keys(action.Id());
        var families = ModifierFamilies.None;
        ModifierKey single = ModifierKey.None;
        ShortcutKeys.Chord? key = null;
        foreach (var name in keys)
        {
            switch (name)
            {
                case "Escape":
                    key = Escape;
                    break;
                case "Enter":
                    key = new(ModifierFamilies.None, EnterScanCode, false, EnterVirtualKey);
                    break;
                case "Ctrl" or "Alt" or "Shift" or "Win":
                    families |= Enum.Parse<ModifierFamilies>(name);
                    break;
                case { Length: 1 } letter when LetterScanCodes.TryGetValue(letter[0], out var scan):
                    key = new(ModifierFamilies.None, scan, false, letter[0]);
                    break;
                default:
                    single = Enum.Parse<ModifierKey>(name);
                    families |= single.Family();
                    break;
            }
        }

        if (key is not null)
        {
            return key with { Modifiers = families };
        }

        return action.Kind() == ShortcutKind.ModifierKey ? new ShortcutKeys.Modifier(single) : new ShortcutKeys.Pair(families);
    }

    /// <summary>
    /// DECISIONS 9: Win+* (also Win+Space, Win+H and the Game Bar Win+Alt chords), Alt+Tab, Ctrl+Alt+Del and the
    /// language-switch pair (Alt+Shift; Ctrl+Shift switches only when Windows is set so, and the swap gesture
    /// handles that case itself).
    /// </summary>
    // OPEN-QUESTION: the list follows DECISIONS 9 only; Alt+Shift is refused as a pair, Ctrl+Shift is allowed
    // (it is the default swap pair).
    public static bool IsSystemShortcut(ShortcutKeys keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Families.HasFlag(ModifierFamilies.Win))
        {
            return true;
        }

        return keys switch
        {
            ShortcutKeys.Pair p => p.Modifiers == (ModifierFamilies.Alt | ModifierFamilies.Shift),
            ShortcutKeys.Chord c => (c.ScanCode == TabScanCode && c.Modifiers.HasFlag(ModifierFamilies.Alt))
                || (c.ScanCode == DeleteScanCode && c.Modifiers.HasFlag(ModifierFamilies.Ctrl | ModifierFamilies.Alt)),
            _ => false,
        };
    }

    /// <summary>The other action that already has these keys, or null. An action that is off keeps its keys, so it
    /// still counts.</summary>
    public static ShortcutAction? DuplicateOf(ShortcutAction action, ShortcutKeys keys, IReadOnlyDictionary<ShortcutAction, ShortcutKeys?> all)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(all);
        foreach (var (other, otherKeys) in all)
        {
            if (other != action && otherKeys is not null && otherKeys.SameKeys(keys))
            {
                return other;
            }
        }

        return null;
    }

    /// <summary>Windows: a held Shift opens the Filter Keys prompt after 8 s (DECISIONS v4), so a Shift key never holds.</summary>
    // OPEN-QUESTION: Shift never holds (hold on Shift fights typing capitals); the UI disables Hold for Shift.
    public static bool HoldAllowed(ModifierKey key) => key.Family() != ModifierFamilies.Shift;

    /// <summary>A modifier-only gesture needs 2 or 3 taps: 1x would fire on any lone press (ADR-0012 D8).</summary>
    public static IReadOnlyList<int> PressCounts(ShortcutAction action) => action.Kind() == ShortcutKind.ModifierPair ? [2, 3] : [1, 2, 3];
}
