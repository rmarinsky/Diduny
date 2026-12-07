namespace Diduny.Win.Native.Clipboard;

/// <summary>
/// Spec 02 section 3.7 (Windows rule): one async lock for every clipboard round trip (Translate in place, Convert, the
/// Translate window capture). Hold it from the save of the clipboard to its restore, so two flows never interleave
/// their writes. Each flow still ignores a second run of itself (<c>isRunning</c>) before it waits here.
/// </summary>
public static class ClipboardRoundTrip
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Waits for the lock. Dispose the result to release it.</summary>
    public static async Task<IDisposable> AcquireAsync(CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Releaser();
    }

    private sealed class Releaser : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0)
            {
                Gate.Release();
            }
        }
    }
}
