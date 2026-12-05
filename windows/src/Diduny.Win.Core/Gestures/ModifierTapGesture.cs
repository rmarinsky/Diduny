namespace Diduny.Win.Core.Gestures;

// Port of: InplaceTranslationGesture (Diduny/Core/Services/InplaceTranslationGesture.swift)
// Also serves Convert, as on the Mac (TypingConvertMonitor uses InplaceTranslationGesture with threshold 0.4).

/// <summary>
/// Pure state machine for a modifier chord tapped 2x or 3x (translate in place: Left Ctrl + Left Alt;
/// Convert: Ctrl + Shift). Fed with modifier-state changes and non-modifier key-downs; returns true when
/// the last tap has been released. A tap is every chord key down, then all up. Partial states are the
/// normal ramp up/down of a tap and are ignored. Each press must start less than <see cref="Threshold"/>
/// after the previous press started.
/// </summary>
public struct ModifierTapGesture
{
    [Flags]
    public enum Modifiers
    {
        None = 0,
        Alt = 1 << 0,
        Win = 1 << 1,

        /// <summary>A modifier outside the chord, or a key push-to-talk owns: cancels the gesture.</summary>
        Other = 1 << 2,
        Ctrl = 1 << 3,
        Shift = 1 << 4,

        CtrlAlt = Ctrl | Alt,
        CtrlShift = Ctrl | Shift,
    }

    /// <summary>Translate in place (shortcuts.json translateInPlace tapWindowMs 350).</summary>
    public const double DefaultThreshold = 0.35;

    /// <summary>Convert (shortcuts.json swapSelectionLayout tapWindowMs 400; Papuga doublePressInterval).</summary>
    public const double ConvertThreshold = 0.4;

    private enum Phase
    {
        Idle,
        Down,
        Up,
    }

    private Phase phase;
    private int count;
    private double pressedAt;

    /// <summary>A struct's parameterless constructor would skip the defaults; route it to them.</summary>
    public ModifierTapGesture()
        : this(DefaultThreshold)
    {
    }

    public ModifierTapGesture(double threshold = DefaultThreshold, Modifiers chord = Modifiers.CtrlAlt, int pressCount = 2)
    {
        Threshold = threshold;
        Chord = chord;
        // 2 or 3: 1x on a modifier chord would fire on any lone press (ADR-0012 D8), so 1 reads as 2.
        PressCount = Math.Clamp(pressCount, 2, 3);
        phase = Phase.Idle;
    }

    public double Threshold { get; }

    public Modifiers Chord { get; }

    public int PressCount { get; }

    /// <summary>Windows: the chord is down as press number N of a running gesture (0 when not down).</summary>
    public readonly int ChordDownPress => phase == Phase.Down ? count : 0;

    public void Reset() => phase = Phase.Idle;

    public bool KeyDown()
    {
        phase = Phase.Idle;
        return false;
    }

    /// <summary>Returns true exactly when the last tap completes.</summary>
    public bool ModifiersChanged(Modifiers modifiers, double time)
    {
        if (modifiers.HasFlag(Modifiers.Other) || (modifiers & ~Chord) != 0)
        {
            phase = Phase.Idle;
            return false;
        }

        var chordDown = modifiers == Chord;
        var allUp = modifiers == Modifiers.None;

        switch (phase)
        {
            case Phase.Idle:
                if (chordDown)
                {
                    Begin(1, time);
                }

                break;
            case Phase.Down:
                if (!allUp)
                {
                    break;
                }

                if (count >= PressCount)
                {
                    phase = Phase.Idle;
                    return true;
                }

                phase = Phase.Up;
                break;
            case Phase.Up:
                if (time - pressedAt >= Threshold)
                {
                    // Too slow: this press starts a new gesture instead.
                    if (chordDown)
                    {
                        Begin(1, time);
                    }
                    else
                    {
                        phase = Phase.Idle;
                    }
                }
                else if (chordDown)
                {
                    Begin(count + 1, time);
                }

                break;
        }

        return false;
    }

    private void Begin(int press, double time)
    {
        phase = Phase.Down;
        count = press;
        pressedAt = time;
    }
}
