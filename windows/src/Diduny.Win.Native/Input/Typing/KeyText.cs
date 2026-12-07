using System.Text;
using Diduny.Win.Core.Typing;

namespace Diduny.Win.Native.Input.Typing;

// Port of: AutoFixKeyEventText (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixKeyEventText.swift) and the
// keyboardGetUnicodeString read of AutoFixController.readTypedString. Spec 13 section 6.1.
/// <summary>
/// Turns a hook record into the text it typed, on the typing worker, with the cached <see cref="KeyboardLayoutMap"/> of
/// the record's HKL: scan code + Shift + AltGr (+ Caps Lock for letters); a dead key and the next key give the
/// composition. Not thread-safe: one instance per worker.
/// </summary>
public sealed class KeyText
{
    /// <summary>Mac readTypedString reads at most 8 UTF-16 units.</summary>
    public const int MaxLength = 8;

    private const ushort SpaceScan = 0x39;
    private const ushort TabScan = 0x0F;
    private const ushort EnterScan = 0x1C;
    private const ushort BackspaceScan = 0x0E;

    private readonly Func<nint, KeyboardLayoutMap?> mapFor;
    private nint lastLayout;
    private KeyboardLayoutMap? lastMap;
    private KeyStroke? pendingDead;
    private nint pendingLayout;

    /// <param name="mapFor">The map of an HKL (production: <see cref="KeyboardLayouts.Map"/>); null when unknown.</param>
    public KeyText(Func<nint, KeyboardLayoutMap?> mapFor)
    {
        this.mapFor = mapFor;
    }

    /// <summary>Production: maps from ToUnicodeEx, cached per HKL.</summary>
    public static KeyText ForInstalledLayouts() => new(hkl =>
    {
        try
        {
            return KeyboardLayouts.Map(KeyboardLayouts.Id(hkl));
        }
        catch (ArgumentException)
        {
            return null;
        }
    });

    /// <summary>Forget a pending dead key (a reset, a click, another window).</summary>
    public void Reset() => pendingDead = null;

    /// <summary>The text and role of one key-down.</summary>
    public (string Text, TypingKeyRole Role) Translate(in TypingKeyEvent e)
    {
        var mods = e.Modifiers;
        var role = RoleOf(e);
        if (role == TypingKeyRole.Boundary && e.BaseScanCode == SpaceScan && pendingDead is { } accent && pendingLayout == e.Layout)
        {
            // A dead key before Space types its spacing accent (ToUnicodeEx behaviour): text, not a boundary.
            pendingDead = null;
            var spacing = Sanitized(MapFor(e.Layout)?.Compose(accent, new KeyStroke(SpaceScan)) ?? string.Empty);
            return (spacing, spacing.Length > 0 ? TypingKeyRole.Text : TypingKeyRole.Other);
        }

        if (role != TypingKeyRole.Text)
        {
            if (role is not TypingKeyRole.Other)
            {
                pendingDead = null;
            }

            return (role switch
            {
                TypingKeyRole.Boundary => BoundaryText(e.BaseScanCode),
                _ => string.Empty,
            }, role);
        }

        var map = e.IsExtended ? null : MapFor(e.Layout);
        if (map is null)
        {
            pendingDead = null;
            var keypad = Sanitized(NumpadText(e.VirtualKey));
            return (keypad, keypad.Length > 0 ? TypingKeyRole.Text : TypingKeyRole.Other);
        }

        var stroke = new KeyStroke(e.BaseScanCode, (mods & TypingModifiers.Shift) != 0, (mods & TypingModifiers.AltGr) != 0);
        stroke = ApplyCapsLock(map, stroke, (mods & TypingModifiers.CapsLock) != 0);
        var output = map.Output(stroke);

        if (pendingDead is { } dead && pendingLayout == e.Layout)
        {
            pendingDead = null;
            if (output is null)
            {
                return (Sanitized(map.Output(dead)?.Text ?? string.Empty), TypingKeyRole.Text);
            }

            var composed = Sanitized(map.Compose(dead, stroke));
            return (composed, composed.Length > 0 ? TypingKeyRole.Text : TypingKeyRole.Other);
        }

        pendingDead = null;
        switch (output)
        {
            case { IsDead: true }:
                pendingDead = stroke;
                pendingLayout = e.Layout;
                return (string.Empty, TypingKeyRole.DeadKey);
            case { } o:
                var text = Sanitized(o.Text);
                return (text, text.Length > 0 ? TypingKeyRole.Text : TypingKeyRole.Other);
            default:
                var numpad = Sanitized(NumpadText(e.VirtualKey));
                return (numpad, numpad.Length > 0 ? TypingKeyRole.Text : TypingKeyRole.Other);
        }
    }

    /// <summary>The role from the key alone (the Mac checks keyCode before the text).</summary>
    public static TypingKeyRole RoleOf(in TypingKeyEvent e)
    {
        var mods = e.Modifiers;
        if ((mods & (TypingModifiers.Ctrl | TypingModifiers.Win | TypingModifiers.Alt)) != 0)
        {
            return TypingKeyRole.Chord;
        }

        switch (e.VirtualKey)
        {
            case 0x25 or 0x26 or 0x27 or 0x28: // arrows
            case 0x1B: // Esc
            case 0x24 or 0x23 or 0x21 or 0x22: // Home, End, PgUp, PgDn
                return TypingKeyRole.Reset;
            case 0x2E:
                return TypingKeyRole.ForwardDelete;
        }

        return e.BaseScanCode switch
        {
            BackspaceScan when !e.IsExtended => TypingKeyRole.Backspace,
            SpaceScan or TabScan or EnterScan => TypingKeyRole.Boundary,
            _ => TypingKeyRole.Text,
        };
    }

    /// <summary>Mac AutoFixKeyEventText.sanitized: drop control characters except Tab, LF, CR; at most 8 units.</summary>
    public static string Sanitized(string text)
    {
        if (text.Length == 0)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (!Rune.IsControl(rune) || rune.Value is 9 or 10 or 13)
            {
                builder.Append(rune.ToString());
            }
        }

        return builder.Length <= MaxLength ? builder.ToString() : builder.ToString(0, MaxLength);
    }

    private static string BoundaryText(ushort scan) => scan switch
    {
        SpaceScan => " ",
        TabScan => "\t",
        _ => "\r",
    };

    /// <summary>Caps Lock inverts Shift for a key whose two shift states are the two cases of one letter.</summary>
    private static KeyStroke ApplyCapsLock(KeyboardLayoutMap map, KeyStroke stroke, bool capsLock)
    {
        if (!capsLock)
        {
            return stroke;
        }

        var lower = map.Output(stroke with { Shift = false });
        var upper = map.Output(stroke with { Shift = true });
        if (lower is { IsDead: false } l && upper is { IsDead: false } u
            && l.Text.Length > 0 && char.IsLetter(l.Text[0])
            && !string.Equals(l.Text, u.Text, StringComparison.Ordinal)
            && string.Equals(l.Text.ToUpperInvariant(), u.Text, StringComparison.Ordinal))
        {
            return stroke with { Shift = !stroke.Shift };
        }

        return stroke;
    }

    /// <summary>The numeric keypad (not in the layout maps): the digits and operators by virtual key.</summary>
    private static string NumpadText(ushort vk) => vk switch
    {
        >= 0x60 and <= 0x69 => ((char)('0' + (vk - 0x60))).ToString(),
        0x6A => "*",
        0x6B => "+",
        0x6D => "-",
        0x6E => ".",
        0x6F => "/",
        _ => string.Empty,
    };

    private KeyboardLayoutMap? MapFor(nint layout)
    {
        if (layout != lastLayout || lastMap is null)
        {
            lastLayout = layout;
            lastMap = layout == 0 ? null : mapFor(layout);
        }

        return lastMap;
    }
}
