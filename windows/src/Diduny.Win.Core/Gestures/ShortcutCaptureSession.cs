namespace Diduny.Win.Core.Gestures;

// Port of: ShortcutCaptureSession (Diduny/Core/Services/ShortcutCaptureMachine.swift), the flag only.
// While Settings records a new shortcut, every gesture is off; key-ups still land so no key stays stuck.
public sealed class ShortcutCaptureSession
{
    private volatile bool isActive;

    public bool IsActive => isActive;

    public void Begin() => isActive = true;

    public void End() => isActive = false;
}
