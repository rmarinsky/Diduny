using Windows.Win32;
using Windows.Win32.System.Power;

namespace Diduny.Win.Native.Shell;

/// <summary>
/// Spec 01 section 2.1 step 6: <c>SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED)</c> while a dictation
/// runs (Mac <c>beginActivity(.idleSystemSleepDisabled)</c>). The state belongs to the calling thread: call both
/// methods on the same thread (the UI thread).
/// </summary>
public static class KeepAwake
{
    public static bool Begin() =>
        PInvoke.SetThreadExecutionState(EXECUTION_STATE.ES_CONTINUOUS | EXECUTION_STATE.ES_SYSTEM_REQUIRED) != 0;

    public static void End() => PInvoke.SetThreadExecutionState(EXECUTION_STATE.ES_CONTINUOUS);
}
