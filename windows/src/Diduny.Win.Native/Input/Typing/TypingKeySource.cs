using Diduny.Win.Core.Typing.Papuga;
using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Diduny.Win.Native.Input.Typing;

// Port of: AutoFixController.handleEvent, handleProposalShortcutSynchronously (the tap side) and AutoFixEventTap
// (Packages/PapugaKit/Sources/PapugaKit/Engine/). Spec 13 sections 2.1, 6.3, 6.4, 6.7.
/// <summary>
/// The typing engine's part of the keyboard hook callback. On the hook thread it only copies the key into
/// <see cref="TypingInputRing"/> (scan code, vk, modifiers, foreground window and HKL, time) and makes two swallow
/// decisions from in-memory flags: the proposal gate (Enter, numpad Enter, Esc while a proposal shows) and the in-flight
/// gate (the user's keys while <see cref="TextWriter"/> writes; held and re-sent in order afterwards). No ToUnicodeEx, no
/// UI Automation, no lock and no allocation per key.
/// </summary>
public sealed class TypingKeySource
{
    /// <summary>Spec 13 section 6.7, Q77: the in-flight gate holds at most this many events …</summary>
    public const int HoldCap = 64;

    /// <summary>… or for this long, then the held keys are re-sent and the gate opens.</summary>
    public const double HoldCapSeconds = 0.3;

    private const ushort EnterScan = 0x1C;
    private const ushort NumpadEnterScan = 0xE01C;
    private const ushort EscScan = 0x01;
    private const int ReplayCapacity = 256;

    private readonly TypingInputRing ring;
    private readonly RawKeyEvent[] held = new RawKeyEvent[HoldCap * 2];
    private readonly int[] expectedReplay = new int[ReplayCapacity];
    private readonly bool[] proposalSwallowed = new bool[0x200];
    private readonly Action flushAction;

    private volatile bool enabled;
    private volatile bool holdAfterBoundary = true;
    private volatile AutoResetEvent? wake;
    private volatile Action<Action>? runOnHookThread;
    private int holding;
    private long armedAtMs;
    private int heldCount;
    private bool flushRequested;
    private int replayHead;
    private int replayCount;
    private long replayStampMs;

    // Hook-thread key state.
    private bool leftShift;
    private bool rightShift;
    private bool leftCtrl;
    private bool rightCtrl;
    private bool leftAlt;
    private bool rightAlt;
    private bool altGrCtrl;
    private bool leftWin;
    private bool rightWin;

    private long dropped;
    private long heldTotal;

    public TypingKeySource(TypingInputRing ring)
    {
        this.ring = ring;
        flushAction = FlushHeld;
    }

    public TypingInputRing Ring => ring;

    /// <summary>Tests: replaces SendInput for the re-sent keys.</summary>
    internal Func<INPUT[], uint> SendInputs { get; set; } = TextWriter.Send;

    /// <summary>While false the source forwards nothing; the gates still work so no held key is lost.</summary>
    public bool Enabled
    {
        get => enabled;
        set => enabled = value;
    }

    /// <summary>Set by the worker: signalled after every write into the ring.</summary>
    public AutoResetEvent? Wake
    {
        get => wake;
        set => wake = value;
    }

    /// <summary>Runs work on the hook thread after the callback (KeyboardHook.Invoke). Null: run at once (tests).</summary>
    public Action<Action>? RunOnHookThread
    {
        get => runOnHookThread;
        set => runOnHookThread = value;
    }

    /// <summary>Items the full ring dropped. The worker resets the controller when it moves.</summary>
    public long Dropped => Interlocked.Read(ref dropped);

    /// <summary>Events the in-flight gate held, in total.</summary>
    public long HeldTotal => Interlocked.Read(ref heldTotal);

    /// <summary>The in-flight gate is closed (keys are held).</summary>
    public bool IsHolding => Volatile.Read(ref holding) == 1;

    /// <summary>
    /// Hook thread, once per keyboard event, after the gesture engine. <paramref name="swallowed"/>: the gesture engine
    /// already swallowed it (then it is neither held nor re-sent). Returns whether the hook swallows the event.
    /// </summary>
    public bool OnKey(in RawKeyEvent e, bool swallowed)
    {
        if (e.IsInjected && e.ExtraInfo == SyntheticMarker.Extra && !TakeExpectedReplay(e))
        {
            // Diduny's own SendInput (the write, a paste, a gesture replay): never typing (spec 13 section 6.4).
            return swallowed;
        }

        if (e.VirtualKey == VirtualKeys.LeftControl && (e.ScanCode & 0x200) != 0)
        {
            altGrCtrl = e.IsDown;
            return swallowed;
        }

        TrackModifier(e);
        var scan = (ushort)((e.ScanCode & 0xFFu) | (e.IsExtended ? 0xE000u : 0u));

        if (!swallowed && ProposalGate(e, scan))
        {
            return true;
        }

        if (!swallowed && Volatile.Read(ref holding) == 1 && Hold(e))
        {
            return true;
        }

        if (!e.IsDown || !enabled || IsModifier(e.VirtualKey))
        {
            return swallowed;
        }

        var mods = Modifiers();
        if (holdAfterBoundary && !swallowed && IsBoundary(scan)
            && (mods & (TypingModifiers.Ctrl | TypingModifiers.Alt | TypingModifiers.Win)) == 0)
        {
            // The boundary itself goes to the app; the keys after it wait until the worker judged the word (it
            // releases them after every boundary), so a fix never races the next word (spec 13 section 6.7). Armed
            // before the enqueue, so the worker always sees the gate closed when it reads this boundary.
            ArmInFlightGate();
        }

        Enqueue(new TypingKeyEvent(TypingInputKind.KeyDown, scan, (ushort)e.VirtualKey, mods, ForegroundLayout(out var window), window, e.Time));
        return swallowed;
    }

    /// <summary>
    /// Hold the user's keys from each word boundary (Space, Enter, Tab) until the worker has handed it to the controller
    /// (<see cref="TypingWorker"/> then calls <see cref="ReleaseHeldKeys"/>). On by default; the 64-event / 300 ms cap
    /// still applies.
    /// </summary>
    public bool HoldAfterBoundary
    {
        get => holdAfterBoundary;
        set => holdAfterBoundary = value;
    }

    internal static bool IsBoundary(ushort scan) => scan is 0x39 or 0x1C or 0xE01C or 0x0F;

    /// <summary>Hook thread (the mouse hook): a button went down.</summary>
    public void OnMouseDown(int x, int y, double time)
    {
        if (enabled)
        {
            Enqueue(new TypingKeyEvent(TypingInputKind.MouseDown, 0, 0, TypingModifiers.None, 0, 0, time, x, y));
        }
    }

    /// <summary>Worker (<see cref="TextWriter.Write"/>): from now on the user's keys are held.</summary>
    public void ArmInFlightGate()
    {
        Volatile.Write(ref armedAtMs, Environment.TickCount64);
        Volatile.Write(ref holding, 1);
    }

    /// <summary>Any thread: re-send the held keys by scan code on the hook thread and open the gate.</summary>
    public void ReleaseHeldKeys()
    {
        if (runOnHookThread is { } run)
        {
            run(flushAction);
        }
        else
        {
            FlushHeld();
        }
    }

    private bool ProposalGate(in RawKeyEvent e, ushort scan)
    {
        var index = scan & 0x1FF;
        if (!e.IsDown)
        {
            if (proposalSwallowed[index])
            {
                proposalSwallowed[index] = false;
                return true;
            }

            return false;
        }

        if (!TypingProposalKeyGate.IsArmed || (scan != EnterScan && scan != NumpadEnterScan && scan != EscScan))
        {
            return false;
        }

        var mods = Modifiers();
        if ((mods & (TypingModifiers.Ctrl | TypingModifiers.Alt | TypingModifiers.AltGr | TypingModifiers.Win)) != 0)
        {
            return false;
        }

        proposalSwallowed[index] = true;
        var key = scan == EscScan ? TypingProposalKey.Dismiss : TypingProposalKey.Accept;
        Enqueue(new TypingKeyEvent(TypingInputKind.ProposalKey, scan, (ushort)key, mods, 0, 0, e.Time));
        return true;
    }

    private bool Hold(in RawKeyEvent e)
    {
        if (heldCount >= held.Length)
        {
            return false;
        }

        held[heldCount++] = e;
        Interlocked.Increment(ref heldTotal);
        if (!flushRequested
            && (heldCount >= HoldCap || Environment.TickCount64 - Volatile.Read(ref armedAtMs) >= HoldCapSeconds * 1000))
        {
            flushRequested = true;
            ReleaseHeldKeys();
        }

        return true;
    }

    /// <summary>Hook thread. The gate opens before the keys go out, so they pass when they come back.</summary>
    private void FlushHeld()
    {
        var count = heldCount;
        heldCount = 0;
        flushRequested = false;
        Volatile.Write(ref holding, 0);
        if (count == 0)
        {
            return;
        }

        var inputs = new List<INPUT>(count);
        for (var i = 0; i < count; i++)
        {
            var k = held[i];
            if ((k.ScanCode & 0x200) != 0)
            {
                continue; // AltGr's synthetic Ctrl: Windows makes it again for the Right Alt.
            }

            inputs.Add(ScanCodeInput(k));
            ExpectReplay(k);
        }

        if (inputs.Count > 0)
        {
            SendInputs([.. inputs]);
        }
    }

    internal static INPUT ScanCodeInput(in RawKeyEvent k)
    {
        var flags = KEYBD_EVENT_FLAGS.KEYEVENTF_SCANCODE;
        if (!k.IsDown)
        {
            flags |= KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP;
        }

        if (k.IsExtended)
        {
            flags |= KEYBD_EVENT_FLAGS.KEYEVENTF_EXTENDEDKEY;
        }

        return new INPUT
        {
            type = INPUT_TYPE.INPUT_KEYBOARD,
            Anonymous = new INPUT._Anonymous_e__Union
            {
                ki = new KEYBDINPUT { wScan = (ushort)(k.ScanCode & 0xFF), dwFlags = flags, dwExtraInfo = SyntheticMarker.Extra },
            },
        };
    }

    private static int ReplayKey(in RawKeyEvent k) => (int)(k.ScanCode & 0xFF) | (k.IsExtended ? 0x100 : 0) | (k.IsDown ? 0 : 0x200);

    private void ExpectReplay(in RawKeyEvent k)
    {
        if (replayCount == ReplayCapacity)
        {
            return;
        }

        expectedReplay[(replayHead + replayCount) % ReplayCapacity] = ReplayKey(k);
        replayCount++;
        replayStampMs = Environment.TickCount64;
    }

    /// <summary>A re-sent held key carries Diduny's marker (so the gesture engine, which saw the original, skips it);
    /// it is the user's text again for typing. Matched in order against what <see cref="FlushHeld"/> sent.</summary>
    private bool TakeExpectedReplay(in RawKeyEvent e)
    {
        if (replayCount == 0)
        {
            return false;
        }

        if (Environment.TickCount64 - replayStampMs > 1000)
        {
            replayCount = 0; // lost on the way: forget
            return false;
        }

        if (expectedReplay[replayHead] != ReplayKey(e))
        {
            return false;
        }

        replayHead = (replayHead + 1) % ReplayCapacity;
        replayCount--;
        return true;
    }

    private void Enqueue(in TypingKeyEvent item)
    {
        if (!ring.TryWrite(item))
        {
            Interlocked.Increment(ref dropped);
        }

        wake?.Set();
    }

    private void TrackModifier(in RawKeyEvent e)
    {
        var down = e.IsDown;
        switch (e.VirtualKey)
        {
            case VirtualKeys.LeftShift:
                leftShift = down;
                break;
            case VirtualKeys.RightShift:
                rightShift = down;
                break;
            case VirtualKeys.Shift:
                leftShift = rightShift = down;
                break;
            case VirtualKeys.LeftControl:
                leftCtrl = down;
                break;
            case VirtualKeys.RightControl:
                rightCtrl = down;
                break;
            case VirtualKeys.Control:
                leftCtrl = rightCtrl = down;
                break;
            case VirtualKeys.LeftMenu:
                leftAlt = down;
                break;
            case VirtualKeys.RightMenu:
                rightAlt = down;
                if (!down)
                {
                    altGrCtrl = false;
                }

                break;
            case VirtualKeys.Menu:
                leftAlt = rightAlt = down;
                break;
            case VirtualKeys.LeftWin:
                leftWin = down;
                break;
            case VirtualKeys.RightWin:
                rightWin = down;
                break;
        }
    }

    private TypingModifiers Modifiers()
    {
        var m = TypingModifiers.None;
        if (leftShift || rightShift)
        {
            m |= TypingModifiers.Shift;
        }

        if (leftCtrl || rightCtrl)
        {
            m |= TypingModifiers.Ctrl;
        }

        var altGr = rightAlt && altGrCtrl;
        if (altGr)
        {
            m |= TypingModifiers.AltGr;
        }

        if (leftAlt || (rightAlt && !altGr))
        {
            m |= TypingModifiers.Alt;
        }

        if (leftWin || rightWin)
        {
            m |= TypingModifiers.Win;
        }

        if ((PInvoke.GetKeyState(0x14) & 1) != 0)
        {
            m |= TypingModifiers.CapsLock;
        }

        return m;
    }

    internal static bool IsModifier(uint vk) => vk is VirtualKeys.Shift or VirtualKeys.LeftShift or VirtualKeys.RightShift
        or VirtualKeys.Control or VirtualKeys.LeftControl or VirtualKeys.RightControl
        or VirtualKeys.Menu or VirtualKeys.LeftMenu or VirtualKeys.RightMenu
        or VirtualKeys.LeftWin or VirtualKeys.RightWin or 0x14 /* Caps Lock */ or 0x90 /* Num Lock */ or 0x91 /* Scroll */;

    /// <summary>GetKeyboardLayout of the foreground window's thread: three cheap user32 calls (spec 13 section 2.1).</summary>
    private static unsafe nint ForegroundLayout(out nint window)
    {
        var hwnd = PInvoke.GetForegroundWindow();
        window = (nint)hwnd.Value;
        var thread = PInvoke.GetWindowThreadProcessId(hwnd, null);
        return (nint)PInvoke.GetKeyboardLayout(thread).Value;
    }
}
