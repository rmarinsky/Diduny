namespace Diduny.Win.Native.Shell;

/// <summary>
/// One Suspending per sleep and one Resumed per wake, although the power callback and <c>WM_POWERBROADCAST</c> both
/// report it (spec 03 section 3.6: "handle both, make the flush idempotent"). A second suspend report waits until the
/// first handler is done, so neither path lets Windows sleep before the flush ends.
/// </summary>
internal sealed class SuspendResumeGate
{
    private readonly Lock gate = new();
    private bool suspended;

    /// <summary>Runs <paramref name="handler"/> unless this sleep was already reported; true when it ran.</summary>
    public bool Suspend(Action handler)
    {
        lock (gate)
        {
            if (suspended)
            {
                return false;
            }

            suspended = true;
            handler();
            return true;
        }
    }

    /// <summary>Runs <paramref name="handler"/> once after a reported sleep; true when it ran.</summary>
    public bool Resume(Action handler)
    {
        lock (gate)
        {
            if (!suspended)
            {
                // OPEN-QUESTION: a wake with no reported sleep (both reports missed) is not raised; the Resumed
                // handler ends a meeting only after a sleep that the Suspending handler saw.
                return false;
            }

            suspended = false;
            handler();
            return true;
        }
    }
}
