using System.Runtime.InteropServices;
using Diduny.Win.Core.Logging;
using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Diduny.Win.Native.Input;

/// <summary>SendInput with Diduny's marker on every event (spec 01 section 3.2).</summary>
public static unsafe class InputInjector
{
    /// <summary>Port of ClipboardService.shortcutKeyHoldMicroseconds (12 ms).</summary>
    public static readonly TimeSpan ShortcutKeyHold = TimeSpan.FromMilliseconds(12);

    /// <summary>
    /// Port of: ClipboardService.onShortcutPosted. Raised after every shortcut Diduny posts (paste, copy, submit), once
    /// its key-down is sent, on the sending thread; the typing engine drops the word it was following
    /// (<c>TypingEngineHost.noteExternalEdit</c>, spec 13 section 8). Handlers must be quick and must not throw.
    /// </summary>
    public static event Action? ShortcutPosted;

    /// <summary>One key-down and key-up of the unassigned VK 0xE8.</summary>
    public static bool SendMenuMask()
    {
        INPUT[] inputs = [Key(VirtualKeys.MenuMask, 0, up: false, extended: false), Key(VirtualKeys.MenuMask, 0, up: true, extended: false)];
        return Send(inputs) == inputs.Length;
    }

    /// <summary>Inject events the hook held back, in order, with the marker.</summary>
    public static bool Replay(IReadOnlyList<RawKeyEvent> keys)
    {
        var inputs = keys.Select(k => Key(k.VirtualKey, k.ScanCode & 0xFF, !k.IsDown, k.IsExtended)).ToArray();
        return Send(inputs) == inputs.Length;
    }

    /// <summary>
    /// Ctrl down, V down, wait 12 ms, V up, Ctrl up (port of ClipboardService.paste). The key-ups are sent on
    /// every path, so Ctrl never stays down. Returns false when SendInput accepted fewer events than sent.
    /// </summary>
    public static bool SendCtrlV() => SendCtrlChord(VirtualKeys.V);

    /// <summary>Ctrl+C for the selection capture (port of ClipboardService.captureSelectedText), with the same hold and
    /// key-up rules as <see cref="SendCtrlV"/>.</summary>
    public static bool SendCtrlC() => SendCtrlChord(VirtualKeys.C);

    /// <summary>P5: Force submit into an allow-listed app (OPEN-QUESTIONS Q1), with the same hold and key-up rules.</summary>
    public static bool SendCtrlEnter() => SendCtrlChord(VirtualKeys.Return);

    private static bool SendCtrlChord(uint letter)
    {
        var ctrlScan = PInvoke.MapVirtualKey(VirtualKeys.LeftControl, MAP_VIRTUAL_KEY_TYPE.MAPVK_VK_TO_VSC);
        var letterScan = PInvoke.MapVirtualKey(letter, MAP_VIRTUAL_KEY_TYPE.MAPVK_VK_TO_VSC);
        uint sent = 0;
        try
        {
            sent += Send([Key(VirtualKeys.LeftControl, ctrlScan, up: false, extended: false), Key(letter, letterScan, up: false, extended: false)]);
            NotifyShortcutPosted();
            Thread.Sleep(ShortcutKeyHold);
        }
        finally
        {
            sent += Send([Key(letter, letterScan, up: true, extended: false), Key(VirtualKeys.LeftControl, ctrlScan, up: true, extended: false)]);
        }

        if (sent < 4)
        {
            Log.Clipboard.Warning($"SendInput accepted {sent} of 4 events");
            return false;
        }

        return true;
    }

    /// <summary>
    /// Force submit (DECISIONS v4, OPEN-QUESTION Q1): Enter down, 12 ms, Enter up, with the marker. Port of
    /// ClipboardService.sendShortcut for ⌘↩, which on Windows sends Enter (Ctrl+Enter only for allow-listed apps).
    /// </summary>
    public static bool SendEnter()
    {
        var scan = PInvoke.MapVirtualKey(VirtualKeys.Return, MAP_VIRTUAL_KEY_TYPE.MAPVK_VK_TO_VSC);
        uint sent = 0;
        try
        {
            sent += Send([Key(VirtualKeys.Return, scan, up: false, extended: false)]);
            NotifyShortcutPosted();
            Thread.Sleep(ShortcutKeyHold);
        }
        finally
        {
            sent += Send([Key(VirtualKeys.Return, scan, up: true, extended: false)]);
        }

        return sent == 2;
    }

    /// <summary>Raises <see cref="ShortcutPosted"/>; internal for the test (no input is sent).</summary>
    internal static void NotifyShortcutPosted() => ShortcutPosted?.Invoke();

    internal static INPUT Key(uint vk, uint scan, bool up, bool extended)
    {
        var flags = up ? KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP : 0;
        if (extended)
        {
            flags |= KEYBD_EVENT_FLAGS.KEYEVENTF_EXTENDEDKEY;
        }

        return new INPUT
        {
            type = INPUT_TYPE.INPUT_KEYBOARD,
            Anonymous = new INPUT._Anonymous_e__Union
            {
                ki = new KEYBDINPUT
                {
                    wVk = (VIRTUAL_KEY)vk,
                    wScan = (ushort)scan,
                    dwFlags = flags,
                    dwExtraInfo = SyntheticMarker.Extra,
                },
            },
        };
    }

    private static uint Send(INPUT[] inputs)
    {
        var sent = PInvoke.SendInput(inputs, sizeof(INPUT));
        if (sent != inputs.Length)
        {
            Log.Input.Warning($"SendInput sent {sent} of {inputs.Length} (error {Marshal.GetLastPInvokeError()})");
        }

        return sent;
    }
}
