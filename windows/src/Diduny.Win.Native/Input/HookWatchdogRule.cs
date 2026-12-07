namespace Diduny.Win.Native.Input;

/// <summary>
/// When the keyboard hook watchdog decides that Windows removed the hook (LowLevelHooksTimeout). Each key reaches the
/// low-level hook first and the raw-input window after it, so a key at the edge of a check lands in different
/// checks: the hook count in one, the raw count in the next. A single check where raw input moved and the hook did
/// not is therefore not proof. A removed hook misses every key, so the mismatch must hold for two checks in a row;
/// any key the hook still sees in the second check clears it.
/// </summary>
internal sealed class HookWatchdogRule(double cooldownSeconds)
{
    private long hookAtCheck;
    private long rawAtCheck;
    private bool suspect;
    private double lastReinstall = double.NegativeInfinity;

    /// <summary>Called once per watchdog tick with the running counts. True: re-install the hook now.</summary>
    public bool Check(long hookEvents, long rawEvents, double now)
    {
        var rawMoved = rawEvents != rawAtCheck;
        var hookMoved = hookEvents != hookAtCheck;
        hookAtCheck = hookEvents;
        rawAtCheck = rawEvents;

        if (hookMoved || !rawMoved)
        {
            // The hook saw keys, or nobody typed: any earlier mismatch was a boundary straggler.
            suspect = hookMoved ? false : suspect;
            return false;
        }

        if (!suspect)
        {
            suspect = true;
            return false;
        }

        if (now - lastReinstall < cooldownSeconds)
        {
            return false;
        }

        suspect = false;
        lastReinstall = now;
        return true;
    }
}
