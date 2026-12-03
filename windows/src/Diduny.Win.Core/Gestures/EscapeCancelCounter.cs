using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Gestures;

// Port of: EscapeCancelService (Diduny/Core/Services/EscapeCancelService.swift), logic only.
// Esc is observed, never swallowed: the hook passes every Esc to the app in front and only counts it here.
// The sound and the hint are the caller's job (OnProgress).
public sealed class EscapeCancelCounter
{
    /// <summary>Each press must come within 1.5 s of the previous one, inclusive (shortcuts.json cancel tapWindowMs 1500).</summary>
    public const double PressThreshold = 1.5;

    private readonly IDelayScheduler scheduler;
    private readonly ShortcutCaptureSession captureSession;
    private double? lastPressTime;
    private int consecutivePressCount;
    private IScheduledWork? timeoutWork;

    public EscapeCancelCounter(IDelayScheduler scheduler, ShortcutCaptureSession captureSession)
    {
        this.scheduler = scheduler;
        this.captureSession = captureSession;
    }

    /// <summary>Settings: <c>escapeCancelEnabled</c>.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Settings: <c>escapeCancelPressCount</c> (1...3).</summary>
    public int RequiredPressCount { get; set; } = 3;

    /// <summary>Settings: <c>escapeCancelSaveAudio</c>, read at the moment of the cancel.</summary>
    public bool SaveAudio { get; set; } = true;

    public bool IsActive { get; private set; }

    /// <summary>Called when the recording should be cancelled, with "keep the audio".</summary>
    public Action<bool>? OnCancel { get; set; }

    /// <summary>Called on intermediate presses: (pressed, required).</summary>
    public Action<int, int>? OnProgress { get; set; }

    /// <summary>Call when a recording starts.</summary>
    public void Activate()
    {
        if (IsActive)
        {
            return;
        }

        IsActive = true;
        ResetPressState();
    }

    /// <summary>Call when the recording stops or is cancelled.</summary>
    public void Deactivate()
    {
        IsActive = false;
        ResetPressState();
    }

    /// <summary>The hook saw an Esc key-down (not a repeat).</summary>
    public void HandleEscape(double now)
    {
        if (!IsActive || captureSession.IsActive)
        {
            return;
        }

        if (!Enabled)
        {
            ResetPressState();
            return;
        }

        ProcessEscapePress(now);
    }

    public void ProcessEscapePress(double now)
    {
        var required = Math.Clamp(RequiredPressCount, 1, 3);

        if (lastPressTime is double last && now - last <= PressThreshold)
        {
            consecutivePressCount += 1;
        }
        else
        {
            consecutivePressCount = 1;
        }

        lastPressTime = now;

        if (consecutivePressCount >= required)
        {
            Log.App.Info($"{required}x cancel key detected - cancelling recording");
            ResetPressState();
            OnCancel?.Invoke(SaveAudio);
        }
        else
        {
            OnProgress?.Invoke(consecutivePressCount, required);
            timeoutWork?.Cancel();
            timeoutWork = scheduler.Schedule(PressThreshold, ResetPressState);
        }
    }

    private void ResetPressState()
    {
        lastPressTime = null;
        consecutivePressCount = 0;
        timeoutWork?.Cancel();
        timeoutWork = null;
    }
}
