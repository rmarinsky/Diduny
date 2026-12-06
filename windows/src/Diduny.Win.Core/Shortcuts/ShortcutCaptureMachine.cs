using Diduny.Win.Core.Gestures;

namespace Diduny.Win.Core.Shortcuts;

/// <summary>One key event the hook gives the recorder. <see cref="Modifier"/> is None for a key that is not a modifier.</summary>
public readonly record struct CaptureKey(ModifierKey Modifier, uint ScanCode, bool Extended, uint VirtualKey);

public enum CaptureRejection
{
    /// <summary>A bare key, or one with only Shift (chord and single-key rows).</summary>
    NeedsModifier,

    /// <summary>A key that is not a modifier on a modifier row.</summary>
    ModifiersOnly,
}

public abstract record CaptureOutput
{
    public static readonly CaptureOutput Pending = new PendingOutput();

    /// <summary>Keep the old value.</summary>
    public static readonly CaptureOutput Abort = new AbortOutput();

    public sealed record PendingOutput : CaptureOutput;

    public sealed record AbortOutput : CaptureOutput;

    public sealed record Commit(ShortcutKeys Keys) : CaptureOutput;

    /// <summary>Capture goes on.</summary>
    public sealed record Reject(CaptureRejection Reason) : CaptureOutput;
}

// Port of: ShortcutCaptureMachine (Diduny/Core/Services/ShortcutCaptureMachine.swift), with Windows keys and two more
// modes: the Mac picks the push-to-talk key from a menu, Windows records it; Translate selected text uses the
// KeyboardShortcuts recorder on the Mac, the same chord rules here. Pure, fed by the hook thread.
public sealed class ShortcutCaptureMachine
{
    private readonly HashSet<ModifierKey> down = [];
    private readonly HashSet<ModifierKey> peak = [];
    private bool sawKeyDown;

    public ShortcutCaptureMachine(ShortcutKind mode) => Mode = mode;

    public ShortcutKind Mode { get; }

    public bool IsFinished { get; private set; }

    /// <summary>Click outside the field or the field lost focus.</summary>
    public CaptureOutput Abort() => IsFinished ? CaptureOutput.Pending : Finish(CaptureOutput.Abort);

    public CaptureOutput Handle(CaptureKey key, bool isDown, bool isRepeat)
    {
        if (IsFinished || (isDown && isRepeat))
        {
            return CaptureOutput.Pending;
        }

        return key.Modifier != ModifierKey.None ? HandleModifier(key.Modifier, isDown) : isDown ? HandleKeyDown(key) : CaptureOutput.Pending;
    }

    private CaptureOutput HandleModifier(ModifierKey modifier, bool isDown)
    {
        if (isDown)
        {
            down.Add(modifier);
            peak.Add(modifier);
            return CaptureOutput.Pending;
        }

        down.Remove(modifier);
        if (down.Count > 0)
        {
            return CaptureOutput.Pending;
        }

        // Full release: modifiers with no key in between are the value of a modifier row.
        var pressed = peak.ToList();
        var clean = !sawKeyDown;
        peak.Clear();
        sawKeyDown = false;
        if (!clean)
        {
            return CaptureOutput.Pending;
        }

        var families = pressed.Aggregate(ModifierFamilies.None, (f, k) => f | k.Family());
        return Mode switch
        {
            ShortcutKind.ModifierKey when pressed.Count == 1 => Finish(new CaptureOutput.Commit(new ShortcutKeys.Modifier(pressed[0]))),
            ShortcutKind.ModifierPair when ShortcutKeys.CountFamilies(families) >= 2 => Finish(new CaptureOutput.Commit(new ShortcutKeys.Pair(families))),
            _ => CaptureOutput.Pending,
        };
    }

    private CaptureOutput HandleKeyDown(CaptureKey key)
    {
        sawKeyDown = true;
        var families = down.Aggregate(ModifierFamilies.None, (f, k) => f | k.Family());
        var bare = families == ModifierFamilies.None;
        var isEscape = key.ScanCode == ShortcutRules.EscapeScanCode && !key.Extended;

        if (Mode is ShortcutKind.ModifierKey or ShortcutKind.ModifierPair)
        {
            return isEscape && bare ? Finish(CaptureOutput.Abort) : new CaptureOutput.Reject(CaptureRejection.ModifiersOnly);
        }

        if (Mode == ShortcutKind.SingleKey)
        {
            if (key.ScanCode == ShortcutRules.TabScanCode && (families & ~ModifierFamilies.Shift) == ModifierFamilies.None)
            {
                return Finish(CaptureOutput.Abort);
            }

            if (key.ScanCode == ShortcutRules.BackspaceScanCode && bare)
            {
                return Finish(new CaptureOutput.Commit(ShortcutRules.Escape));
            }
        }
        else if (isEscape && bare)
        {
            return Finish(CaptureOutput.Abort);
        }

        if (!IsAccepted(key, families) || (Mode == ShortcutKind.KeyChord && isEscape))
        {
            return new CaptureOutput.Reject(CaptureRejection.NeedsModifier);
        }

        return Finish(new CaptureOutput.Commit(new ShortcutKeys.Chord(families, key.ScanCode, key.Extended, key.VirtualKey)));
    }

    /// <summary>Esc and F1-F24 bare, or any key with Ctrl, Alt or Win (Shift alone does not count).</summary>
    private static bool IsAccepted(CaptureKey key, ModifierFamilies families)
    {
        if ((families & ~ModifierFamilies.Shift) != ModifierFamilies.None)
        {
            return true;
        }

        var bareAllowed = (key.ScanCode == ShortcutRules.EscapeScanCode && !key.Extended) || key.VirtualKey is >= 0x70 and <= 0x87;
        return bareAllowed && families == ModifierFamilies.None;
    }

    private CaptureOutput Finish(CaptureOutput output)
    {
        IsFinished = true;
        return output;
    }
}
