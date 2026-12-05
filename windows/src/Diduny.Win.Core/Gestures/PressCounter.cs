namespace Diduny.Win.Core.Gestures;

// Port of: PressCounter (Diduny/Core/Services/ShortcutPressTracker.swift)

/// <summary>
/// Counts repeated presses of one shortcut. A press joins the sequence when it comes less than
/// <c>window</c> after the previous press (strict). Shared by every chord row.
/// </summary>
public struct PressCounter
{
    /// <summary>Press-to-press window of every multi-press chord (shared/shortcuts.json pressWindowMs 350).</summary>
    public const double HotkeyWindow = 0.35;

    public double? LastPressAt { get; private set; }

    public int Count { get; private set; }

    /// <summary>Returns true when this press completes <paramref name="required"/> presses; the sequence then starts over.</summary>
    public bool Register(double time, int required, double window = HotkeyWindow)
    {
        if (required <= 1)
        {
            Reset();
            return true;
        }

        if (LastPressAt is double last && time - last < window)
        {
            Count += 1;
        }
        else
        {
            Count = 1;
        }

        LastPressAt = time;

        if (Count < required)
        {
            return false;
        }

        Reset();
        return true;
    }

    public void Reset()
    {
        LastPressAt = null;
        Count = 0;
    }
}
