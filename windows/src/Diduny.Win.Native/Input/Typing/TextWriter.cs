using System.Runtime.InteropServices;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Typing.Papuga;
using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Diduny.Win.Native.Input.Typing;

// Port of: AutoFixTargetValidator.replaceAnchoredText, postUnicodeReplacement, postKeyboardFallback
// (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixTargetValidator.swift). Spec 13 section 6.7.
/// <summary>
/// Writes a replacement at the caret with one SendInput call: Backspace by key, then the text as KEYEVENTF_UNICODE (one
/// down/up per UTF-16 unit), CR/LF as VK_RETURN and Tab as VK_TAB, every event with Diduny's marker. The in-flight gate
/// of <see cref="TypingKeySource"/> holds the user's keys from the start of <see cref="Write"/> until
/// <see cref="ReleaseHeldKeys"/> (or its 64-event / 300 ms cap). Typing worker only.
/// </summary>
public sealed unsafe class TextWriter : ITextWriter
{
    /// <summary>Spec 13 section 6.7: read back up to 10 times …</summary>
    public const int ReadbackAttempts = 10;

    /// <summary>… 5 ms apart.</summary>
    public static readonly TimeSpan ReadbackInterval = TimeSpan.FromMilliseconds(5);

    private const ushort BackspaceScan = 0x0E;
    private const ushort EnterScan = 0x1C;
    private const ushort TabScan = 0x0F;

    private readonly TypingKeySource source;
    private readonly IFocusedField field;
    private readonly Func<INPUT[], uint> send;

    public TextWriter(TypingKeySource source, IFocusedField field)
        : this(source, field, Send)
    {
    }

    /// <summary>Tests: <paramref name="send"/> replaces SendInput.</summary>
    internal TextWriter(TypingKeySource source, IFocusedField field, Func<INPUT[], uint> send)
    {
        this.source = source;
        this.field = field;
        this.send = send;
    }

    public TextWriteOutcome Write(TextWrite write)
    {
        ArgumentNullException.ThrowIfNull(write);
        source.ArmInFlightGate();

        // A key that reached the app before the gate closed and that the worker has not seen yet: the text before the
        // caret is no longer "source + boundary", and the Backspaces would eat the user's new text.
        if (source.Ring.Count > 0)
        {
            Log.Input.Info($"typing write skipped: input pending count={source.Ring.Count}");
            return TextWriteOutcome.Failed;
        }

        var inputs = Inputs(write.Backspaces, write.Text);
        var sent = send(inputs);
        if (sent != inputs.Length)
        {
            Log.Input.Warning($"typing write SendInput sent {sent} of {inputs.Length}");
            return TextWriteOutcome.Failed;
        }

        if (write.ExpectedSuffix is not { } expected)
        {
            return TextWriteOutcome.Sent;
        }

        var wanted = NormalizeLineEnds(expected);
        for (var i = 0; i < ReadbackAttempts; i++)
        {
            Thread.Sleep(ReadbackInterval);
            if (field.TextBeforeCaret(expected.Length + 2) is { } text && NormalizeLineEnds(text).EndsWith(wanted, StringComparison.Ordinal))
            {
                return TextWriteOutcome.Committed;
            }
        }

        Log.Input.Info($"typing write not confirmed after {ReadbackAttempts} reads");
        return TextWriteOutcome.NotConfirmed;
    }

    public void ReleaseHeldKeys() => source.ReleaseHeldKeys();

    /// <summary>The events of one write (internal for the tests).</summary>
    internal static INPUT[] Inputs(int backspaces, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var inputs = new List<INPUT>((backspaces * 2) + (text.Length * 2));
        for (var i = 0; i < backspaces; i++)
        {
            inputs.Add(VirtualKey(0x08, BackspaceScan, up: false));
            inputs.Add(VirtualKey(0x08, BackspaceScan, up: true));
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            switch (c)
            {
                case '\r' or '\n':
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        i++;
                    }

                    inputs.Add(VirtualKey(VirtualKeys.Return, EnterScan, up: false));
                    inputs.Add(VirtualKey(VirtualKeys.Return, EnterScan, up: true));
                    break;
                case '\t':
                    inputs.Add(VirtualKey(0x09, TabScan, up: false));
                    inputs.Add(VirtualKey(0x09, TabScan, up: true));
                    break;
                default:
                    // One down/up per UTF-16 unit, surrogates included (spec 13 section 6.7).
                    inputs.Add(Unicode(c, up: false));
                    inputs.Add(Unicode(c, up: true));
                    break;
            }
        }

        return [.. inputs];
    }

    internal static uint Send(INPUT[] inputs)
    {
        if (inputs.Length == 0)
        {
            return 0;
        }

        var sent = PInvoke.SendInput(inputs, sizeof(INPUT));
        if (sent != inputs.Length)
        {
            Log.Input.Warning($"typing SendInput sent {sent} of {inputs.Length} (error {Marshal.GetLastPInvokeError()})");
        }

        return sent;
    }

    private static string NormalizeLineEnds(string text) =>
        text.Contains('\r', StringComparison.Ordinal) ? text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n') : text;

    private static INPUT VirtualKey(uint vk, ushort scan, bool up) => new()
    {
        type = INPUT_TYPE.INPUT_KEYBOARD,
        Anonymous = new INPUT._Anonymous_e__Union
        {
            ki = new KEYBDINPUT
            {
                wVk = (VIRTUAL_KEY)vk,
                wScan = scan,
                dwFlags = up ? KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP : 0,
                dwExtraInfo = SyntheticMarker.Extra,
            },
        },
    };

    private static INPUT Unicode(char c, bool up) => new()
    {
        type = INPUT_TYPE.INPUT_KEYBOARD,
        Anonymous = new INPUT._Anonymous_e__Union
        {
            ki = new KEYBDINPUT
            {
                wScan = c,
                dwFlags = KEYBD_EVENT_FLAGS.KEYEVENTF_UNICODE | (up ? KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP : 0),
                dwExtraInfo = SyntheticMarker.Extra,
            },
        },
    };
}
