namespace Diduny.Win.Native.Input;

/// <summary>One event of the low-level keyboard hook (KBDLLHOOKSTRUCT), with the time in seconds.</summary>
public readonly record struct RawKeyEvent(
    uint VirtualKey,
    uint ScanCode,
    bool IsDown,
    bool IsExtended,
    bool IsInjected,
    nuint ExtraInfo,
    double Time);

public static class VirtualKeys
{
    public const uint Return = 0x0D;
    public const uint Shift = 0x10;
    public const uint Control = 0x11;
    public const uint Menu = 0x12;
    public const uint Escape = 0x1B;
    public const uint LeftWin = 0x5B;
    public const uint RightWin = 0x5C;
    public const uint LeftShift = 0xA0;
    public const uint RightShift = 0xA1;
    public const uint LeftControl = 0xA2;
    public const uint RightControl = 0xA3;
    public const uint LeftMenu = 0xA4;
    public const uint RightMenu = 0xA5;
    public const uint C = 0x43;
    public const uint V = 0x56;

    /// <summary>An unassigned virtual key. A press of it while Alt is down keeps the lone Alt release from
    /// opening menus or KeyTips (spec 01 section 3.2, AutoHotkey #MenuMaskKey).</summary>
    public const uint MenuMask = 0xE8;
}

/// <summary>Physical scancodes of the chord letters (set 1). Matching by scancode keeps the Mac
/// position-based keycodes (kVK_ANSI_*), shortcuts.json rule "match keys by physical scancode".</summary>
public static class ScanCodes
{
    public const uint T = 0x14;
    public const uint H = 0x23;
    public const uint B = 0x30;
    public const uint M = 0x32;
    public const uint LeftControl = 0x1D;

    /// <summary>The synthetic Left Ctrl that AltGr sends: 0x1D with the 0x200 bit.</summary>
    public const uint AltGrSyntheticControl = 0x21D;
}

/// <summary>The marker on every SendInput Diduny makes ("DIDUNY"). Port of ClipboardService.syntheticEventMarker.</summary>
public static class SyntheticMarker
{
    public const ulong Value = 0x4449_4455_4E59;

    /// <summary>The marker as dwExtraInfo. Diduny ships only 64-bit builds (x64, arm64).</summary>
    public static nuint Extra => unchecked((nuint)Value);
}
