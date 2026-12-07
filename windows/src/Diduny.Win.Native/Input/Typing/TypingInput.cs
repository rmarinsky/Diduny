using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Native.Input.Typing;

/// <summary>The modifier keys the hook tracks for the typing engine (spec 13 section 2.1). <see cref="Ctrl"/> is a real
/// Ctrl, never the synthetic Left Ctrl of AltGr (0x21D); <see cref="Alt"/> is an Alt that is not AltGr.</summary>
[Flags]
public enum TypingModifiers : byte
{
    None = 0,
    Shift = 1,
    Ctrl = 2,
    Alt = 4,
    AltGr = 8,
    Win = 16,
    CapsLock = 32,
}

/// <summary>What one hook-side record is.</summary>
public enum TypingInputKind : byte
{
    KeyDown,
    MouseDown,
    ProposalKey,
}

/// <summary>
/// One hook-thread record, copied into <see cref="TypingInputRing"/> with no allocation: the scan code (0xE000 added for
/// an extended key), the virtual key, the modifier state, the foreground window and its thread's HKL, the time on the
/// hook clock, and for a mouse button the point. No text: the worker makes it (spec 13 section 6.1).
/// </summary>
public readonly record struct TypingKeyEvent(
    TypingInputKind Kind,
    ushort ScanCode,
    ushort VirtualKey,
    TypingModifiers Modifiers,
    nint Layout,
    nint Window,
    double Time,
    int X = 0,
    int Y = 0)
{
    /// <summary>The scan code without the extended prefix.</summary>
    public ushort BaseScanCode => (ushort)(ScanCode & 0xFF);

    public bool IsExtended => (ScanCode & 0xE000) == 0xE000;
}

/// <summary>How the controller treats a key (port of the branches of AutoFixController.processEvent).</summary>
public enum TypingKeyRole
{
    /// <summary>Printable text (<see cref="TypedKey.Text"/> is not empty).</summary>
    Text,

    /// <summary>Space, Enter or Tab: a word boundary (by key, spec 13 section 5.4).</summary>
    Boundary,

    /// <summary>Backspace.</summary>
    Backspace,

    /// <summary>Delete (Mac kVK_ForwardDelete): handled as Backspace on the Mac.</summary>
    ForwardDelete,

    /// <summary>Arrows, Esc, Home, End, PgUp, PgDn: full reset and an editing-guard note.</summary>
    Reset,

    /// <summary>Ctrl, Win or Alt (not AltGr) held: full reset (Mac: Command held).</summary>
    Chord,

    /// <summary>A dead key waiting for the next key; types nothing yet.</summary>
    DeadKey,

    /// <summary>Anything else that types nothing (function keys, media keys).</summary>
    Other,
}

/// <summary>
/// A key-down as the controller gets it on the typing worker: the hook record plus the text it typed in the layout of the
/// window it went to (Mac <c>typedString</c>, sanitized, at most 8 UTF-16 units) and its role.
/// </summary>
/// <param name="ScanCode">Physical scan code, 0xE000 added for an extended key (Mac <c>keyCode</c>).</param>
/// <param name="LayoutId">The HKL of the foreground thread as 16 hex digits (<see cref="KeyboardLayouts.Id"/>).</param>
/// <param name="Window">The foreground window the key went to.</param>
/// <param name="ProcessId">Its process (Mac <c>targetPID</c>).</param>
/// <param name="ImageName">Its process image file name, lowercase; null when unknown. Never logged.</param>
/// <param name="AppRule">The Windows built-in app rule for that window (spec 13 section 9).</param>
public sealed record TypedKey(
    ushort ScanCode,
    ushort VirtualKey,
    TypingModifiers Modifiers,
    string Text,
    TypingKeyRole Role,
    double Time,
    string LayoutId,
    nint Window,
    uint ProcessId,
    string? ImageName,
    WindowsAppRule AppRule);

/// <summary>Why the worker tells the controller to drop its state.</summary>
public enum TypingContextChange
{
    /// <summary>Another window is in front (spec 13 section 6.2, Windows rule): full reset.</summary>
    ForegroundChanged,

    /// <summary>The window in front is off for the engine: built-in rule <c>disabled</c>, elevated (6.9) or an IME (6.8).
    /// Full reset; no key reaches the controller until the context changes.</summary>
    Idle,

    /// <summary>The ring overflowed and keys were lost: full reset.</summary>
    Overflow,
}

/// <summary>
/// The controller side of the typing worker. Every member runs on the worker thread. At integration the ported
/// TypingController (S2) is adapted to this; until then a stub echoes words (spec 13 section 18.4).
/// </summary>
public interface ITypingInputSink
{
    void OnKeyDown(TypedKey key);

    /// <summary>A mouse button went down at <paramref name="x"/>, <paramref name="y"/> (physical pixels, spec 13 section 6.5).</summary>
    void OnMouseDown(int x, int y);

    /// <summary>A key the proposal gate swallowed (spec 13 section 6.3).</summary>
    void OnProposalKey(TypingProposalKey key);

    void OnContextChanged(TypingContextChange change);
}
