using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Gestures;

// Port of: PushToTalkService (Diduny/Core/Services/PushToTalkService.swift), logic only.
// The Mac key source (NSEvent flagsChanged) is replaced by the keyboard hook, which calls HandleKey and
// OtherKeyDown on the hook thread. The scheduler runs its work on the same thread.
//
// Windows rules on top of the Mac logic (DECISIONS "Shortcuts v4", spec 01 section 1.1):
// - The gesture fires only when the key goes down and up with no other key in between. Another key-down
//   while the key is down cancels the pending hold start and the tap count (AltGr+letter still types).
// - So the last tap of a toggle fires on its key-up, not on its key-down as on the Mac. The tap window
//   is still measured key-down to key-down.
// - If another key arrives after a hold already started (AltGr held over the hold delay before the
//   letter), OnHoldAborted fires: the caller cancels that dictation, discards its audio and pastes nothing.

public sealed class PushToTalkGesture
{
    /// <summary>Events in the first 0.5 s after <see cref="Start"/> are ignored (shortcuts.json startCooldownMs).</summary>
    public const double StartCooldown = 0.5;

    /// <summary>Tap window, key-down to key-down, strict (shortcuts.json tapWindowMs 300).</summary>
    public const double ToggleTapThreshold = 0.3;

    private readonly IDelayScheduler scheduler;
    private readonly ShortcutCaptureSession captureSession;
    private readonly string logName;

    private bool isKeyPressed;
    private bool isReady;
    private IScheduledWork? readyWork;
    private IScheduledWork? pendingHoldStart;
    private bool hasStartedAfterHold;
    private double sanitizedHoldStartDelaySeconds = 1.0;

    private double? lastToggleTapTime;
    private int consecutiveToggleTapCount;

    /// <summary>The current press already gave its tap back to Convert.</summary>
    private bool pressTakenByConvert;

    /// <summary>Windows: the last tap reached the tap count on key-down; it fires on a clean key-up.</summary>
    private bool toggleArmed;

    public PushToTalkGesture(IDelayScheduler scheduler, ShortcutCaptureSession captureSession, string logName = "pushToTalk")
    {
        this.scheduler = scheduler;
        this.captureSession = captureSession;
        this.logName = logName;
    }

    public ModifierKey SelectedKey { get; set; } = ModifierKey.None;

    public bool HoldModeEnabled { get; set; } = true;

    public bool ToggleModeEnabled { get; set; }

    public int ToggleTapCount { get; set; } = 3;

    public double HoldStartDelaySeconds
    {
        get => sanitizedHoldStartDelaySeconds;
        set => sanitizedHoldStartDelaySeconds = SanitizedHoldStartDelaySeconds(value);
    }

    public bool IsHandsFreeMode { get; private set; }

    /// <summary>True while the hook should feed this gesture (Mac: the key source is active).</summary>
    public bool IsMonitoring { get; private set; }

    /// <summary>True while a hold-to-record key is held down and its recording has started.</summary>
    public bool IsHoldingToRecord => isKeyPressed && hasStartedAfterHold;

    public Action? OnKeyDown { get; set; }

    public Action? OnKeyUp { get; set; }

    /// <summary>Called when recording should toggle (hands-free mode).</summary>
    public Action? OnToggle { get; set; }

    /// <summary>Windows only: another key arrived after the hold started. Cancel, discard the audio, paste nothing.</summary>
    public Action? OnHoldAborted { get; set; }

    /// <summary>The Convert pair while Convert listens for it. A press of this key together with the other key of
    /// the pair is Convert, not a tap and not a hold.</summary>
    public Func<ModifierFamilies?> ConvertPair { get; set; } = () => null;

    public void Start()
    {
        Stop();

        if (SelectedKey == ModifierKey.None || !(HoldModeEnabled || ToggleModeEnabled))
        {
            return;
        }

        isReady = false;
        IsHandsFreeMode = false;
        lastToggleTapTime = null;
        consecutiveToggleTapCount = 0;
        IsMonitoring = true;

        readyWork = scheduler.Schedule(StartCooldown, () =>
        {
            isReady = true;
            readyWork = null;
            Log.App.Info($"{Log.Public(logName)} ready");
        });
    }

    public void Stop()
    {
        IsMonitoring = false;
        readyWork?.Cancel();
        readyWork = null;
        isKeyPressed = false;
        isReady = false;
        CancelPendingHoldStart();
        hasStartedAfterHold = false;
        IsHandsFreeMode = false;
        lastToggleTapTime = null;
        consecutiveToggleTapCount = 0;
        toggleArmed = false;
    }

    /// <summary>Reset hands-free mode (call when recording is cancelled externally).</summary>
    public void ResetHandsFreeMode()
    {
        if (!hasStartedAfterHold)
        {
            CancelPendingHoldStart();
        }

        if (!isKeyPressed)
        {
            hasStartedAfterHold = false;
        }

        IsHandsFreeMode = false;
        lastToggleTapTime = null;
        consecutiveToggleTapCount = 0;
        toggleArmed = false;
    }

    /// <summary>
    /// A modifier key changed. <paramref name="familiesDown"/> are the modifier families that are down after this event.
    /// </summary>
    public void HandleKey(ModifierKey key, bool isDown, double eventTime, ModifierFamilies familiesDown)
    {
        if (!IsMonitoring || !isReady)
        {
            return;
        }

        if (IsPartOfConvertPair(familiesDown))
        {
            if (key == SelectedKey)
            {
                // Own key goes down while the other key of the pair is already down.
                if (!isKeyPressed && isDown)
                {
                    return;
                }
            }
            else if (isKeyPressed && !hasStartedAfterHold && !pressTakenByConvert)
            {
                // The other key joins while own key is down: take back the tap and the hold.
                pressTakenByConvert = true;
                toggleArmed = false;
                CancelPendingHoldStart();
                consecutiveToggleTapCount = Math.Max(0, consecutiveToggleTapCount - 1);
                return;
            }
        }

        if (key != SelectedKey)
        {
            return;
        }

        // While a chord with this key is being recorded, presses are ignored but a release still lands,
        // so a key held when the capture began does not stay stuck down.
        if (captureSession.IsActive)
        {
            if (isDown)
            {
                return;
            }

            toggleArmed = false;
            ProcessModifierKeyEvent(isPressed: false, eventTime);
            return;
        }

        ProcessModifierKeyEvent(isDown, eventTime);
    }

    /// <summary>Windows rule: a key that is not this gesture's key went down.</summary>
    public void OtherKeyDown()
    {
        if (!IsMonitoring)
        {
            return;
        }

        lastToggleTapTime = null;
        consecutiveToggleTapCount = 0;
        toggleArmed = false;

        if (!isKeyPressed)
        {
            return;
        }

        CancelPendingHoldStart();
        if (hasStartedAfterHold)
        {
            hasStartedAfterHold = false;
            Log.App.Info($"{Log.Public(logName)} another key after the hold started - aborting");
            OnHoldAborted?.Invoke();
        }
    }

    public void ProcessModifierKeyEvent(bool isPressed, double eventTime)
    {
        if (isPressed == isKeyPressed)
        {
            return;
        }

        if (isPressed)
        {
            isKeyPressed = true;
            hasStartedAfterHold = false;
            pressTakenByConvert = false;

            var reachedTapCount = ToggleModeEnabled && HandleToggleTap(eventTime);
            if (reachedTapCount)
            {
                // Windows: fire on this press's clean release.
                toggleArmed = true;
            }

            if (!HoldModeEnabled || reachedTapCount || IsHandsFreeMode)
            {
                return;
            }

            ScheduleHoldStart();
        }
        else
        {
            isKeyPressed = false;
            CancelPendingHoldStart();

            if (toggleArmed)
            {
                toggleArmed = false;
                FireToggle();
                return;
            }

            if (!HoldModeEnabled)
            {
                return;
            }

            if (!hasStartedAfterHold)
            {
                Log.App.Debug($"{Log.Public(logName)} released before hold threshold - ignoring");
                return;
            }

            hasStartedAfterHold = false;
            Log.App.Info($"{Log.Public(logName)} released - stopping recording");
            OnKeyUp?.Invoke();
        }
    }

    private bool IsPartOfConvertPair(ModifierFamilies familiesDown)
    {
        var pair = ConvertPair();
        var own = SelectedKey.Family();
        if (pair is not ModifierFamilies p || own == ModifierFamilies.None || !p.HasFlag(own))
        {
            return false;
        }

        var others = p & ~own;
        return (familiesDown & others) == others;
    }

    private void ScheduleHoldStart()
    {
        CancelPendingHoldStart();

        if (!HoldModeEnabled || IsHandsFreeMode)
        {
            return;
        }

        var delay = HoldStartDelaySeconds;
        pendingHoldStart = scheduler.Schedule(delay, () =>
        {
            if (!isKeyPressed || captureSession.IsActive || hasStartedAfterHold || !HoldModeEnabled || IsHandsFreeMode)
            {
                return;
            }

            hasStartedAfterHold = true;
            pendingHoldStart = null;
            Log.App.Info($"{Log.Public(logName)} held for {delay:0.0}s - starting recording");
            OnKeyDown?.Invoke();
        });
    }

    private void CancelPendingHoldStart()
    {
        pendingHoldStart?.Cancel();
        pendingHoldStart = null;
    }

    /// <summary>Counts the tap. Returns true when this press reaches the tap count.</summary>
    private bool HandleToggleTap(double eventTime)
    {
        if (lastToggleTapTime is double last && eventTime - last < ToggleTapThreshold)
        {
            consecutiveToggleTapCount += 1;
        }
        else
        {
            consecutiveToggleTapCount = 1;
        }

        lastToggleTapTime = eventTime;

        if (consecutiveToggleTapCount < SanitizedToggleTapCount)
        {
            return false;
        }

        consecutiveToggleTapCount = 0;
        lastToggleTapTime = null;
        return true;
    }

    private void FireToggle()
    {
        IsHandsFreeMode = !IsHandsFreeMode;
        Log.App.Info($"{Log.Public(logName)} {SanitizedToggleTapCount}x tap - toggle {(IsHandsFreeMode ? Log.Public("on") : Log.Public("off"))}");
        OnToggle?.Invoke();
    }

    private int SanitizedToggleTapCount => Math.Clamp(ToggleTapCount, 2, 3);

    public static double SanitizedHoldStartDelaySeconds(double value)
    {
        if (!double.IsFinite(value))
        {
            return 1.0;
        }

        var clamped = Math.Clamp(value, 0.5, 2.0);
        return Math.Round(clamped * 10, MidpointRounding.AwayFromZero) / 10;
    }
}
