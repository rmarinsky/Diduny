namespace Diduny.Win.Core.Typing.Papuga;

/// <summary>The modifiers a key event and a recorded shortcut are compared by (Mac: Command, Shift, Option, Control).</summary>
[Flags]
public enum TypingModifiers
{
    None = 0,
    Ctrl = 1,
    Alt = 2,
    Shift = 4,
    Win = 8,
}

/// <summary>
/// One key-down as the typing worker hands it to <see cref="TypingController.Process(TypingKey)"/> (Mac: the CGEvent the
/// tap hopped to the main actor).
/// </summary>
/// <param name="ScanCode">Windows scan code, 0xE000 added for an extended key (<see cref="PapugaScanCodes"/>).</param>
/// <param name="Text">The text the key types in <paramref name="LayoutId"/>, already translated and sanitized with
/// <see cref="AutoFixKeyEventText.Sanitized(string)"/>; "" for keys that type nothing.</param>
/// <param name="Modifiers">The modifiers held. AltGr must not be reported as Ctrl.</param>
/// <param name="Time">Monotonic seconds (<see cref="Time.IMonotonicClock.Now"/>).</param>
/// <param name="LayoutId">The layout of the foreground thread when the key was pressed; "" when unknown.</param>
public sealed record TypingKey(ushort ScanCode, string Text, TypingModifiers Modifiers, double Time, string LayoutId)
{
    /// <summary>Ctrl or Win held: a shortcut, never text (Mac: Command held).</summary>
    public bool IsChord => (Modifiers & (TypingModifiers.Ctrl | TypingModifiers.Win)) != 0;
}

// Port of: AutoFixUndoShortcut (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixHostSeams.swift)
/// <summary>The host's "undo the last fix" shortcut by scan code and modifiers; the provider returns null when none is
/// set.</summary>
public sealed record AutoFixUndoShortcut(ushort ScanCode, TypingModifiers Modifiers)
{
    private const TypingModifiers Compared = TypingModifiers.Ctrl | TypingModifiers.Alt | TypingModifiers.Shift | TypingModifiers.Win;

    // Port of: AutoFixController.matchesShortcut (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixController.swift)
    /// <summary>
    /// Whether this key event is the configured shortcut. Only the four modifiers are compared: anything else a
    /// caller might fold into the flags (lock keys) is never part of a recorded shortcut.
    /// </summary>
    public static bool MatchesShortcut(ushort scanCode, TypingModifiers pressed, int? shortcutScanCode, TypingModifiers modifiers) =>
        shortcutScanCode is { } code
        && scanCode == code
        && (pressed & Compared) == (modifiers & Compared);
}
