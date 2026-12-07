namespace Diduny.Win.Core.Typing.Papuga;

/// <summary>
/// Windows set-1 scan codes of the keys the engine treats specially, as one <see cref="ushort"/>: an extended key
/// (KBDLLHOOKSTRUCT LLKHF_EXTENDED) carries the 0xE000 prefix, as spec 13 writes them (Forward Delete 0xE053, numpad
/// Enter 0xE01C). Replaces the Mac kVK_* virtual key codes.
/// </summary>
public static class PapugaScanCodes
{
    public const ushort Escape = 0x01;
    public const ushort Backspace = 0x0E;
    public const ushort Tab = 0x0F;
    public const ushort Enter = 0x1C;
    public const ushort Space = 0x39;
    public const ushort NumpadEnter = 0xE01C;
    public const ushort Home = 0xE047;
    public const ushort Up = 0xE048;
    public const ushort PageUp = 0xE049;
    public const ushort Left = 0xE04B;
    public const ushort Right = 0xE04D;
    public const ushort End = 0xE04F;
    public const ushort Down = 0xE050;
    public const ushort PageDown = 0xE051;
    public const ushort ForwardDelete = 0xE053;

    /// <summary>The engine's key id from the hook's scan code and extended flag.</summary>
    public static ushort From(uint scanCode, bool isExtended) => (ushort)((scanCode & 0xFF) | (isExtended ? 0xE000u : 0u));
}

// Port of: AutoFixEditingGuard (Packages/PapugaKit/Sources/PapugaKit/Core/AutoFixEditingGuard.swift). A Swift value
// type; here a class the controller owns. Key codes are PapugaScanCodes.
/// <summary>
/// Guards auto-fix against corrupting text the user is editing rather than typing fresh: after a caret move or a
/// Backspace into existing text, the next token is suppressed; its boundary re-synchronizes the buffer.
/// </summary>
public sealed class AutoFixEditingGuard
{
    public bool ShouldSuppressCurrentToken { get; private set; }

    public void Reset() => ShouldSuppressCurrentToken = false;

    /// <summary>Backspacing while the typing buffer is empty deletes into pre-existing text.</summary>
    public void NoteBackspace(bool bufferWasEmpty, bool enabled)
    {
        if (!enabled || !bufferWasEmpty)
        {
            return;
        }

        NoteEditingStarted();
    }

    /// <summary>Navigation keys (arrows, Home/End, Page Up/Down) move the caret into existing text.</summary>
    public void NoteResetKey(ushort keyCode, bool enabled)
    {
        if (!enabled || !IsNavigationKey(keyCode))
        {
            return;
        }

        NoteEditingStarted();
    }

    /// <summary>Marks that the next completed token must be skipped.</summary>
    public void NoteEditingStarted() => ShouldSuppressCurrentToken = true;

    /// <summary>A mouse click may land inside existing text, so suppress the very next word.</summary>
    public void NoteClickSuppression() => ShouldSuppressCurrentToken = true;

    /// <summary>Non-destructive check used at the word boundary.</summary>
    public bool ShouldSuppress(bool enabled) => enabled && ShouldSuppressCurrentToken;

    /// <summary>The first boundary re-synchronizes the append-only word buffer with the editor.</summary>
    public void NoteBoundary() => ShouldSuppressCurrentToken = false;

    public static bool IsNavigationKey(ushort keyCode) => keyCode is
        PapugaScanCodes.Left or PapugaScanCodes.Right or PapugaScanCodes.Up or PapugaScanCodes.Down
        or PapugaScanCodes.Home or PapugaScanCodes.End or PapugaScanCodes.PageUp or PapugaScanCodes.PageDown;
}
