using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Native.Input.Typing;

// Port of: AutoFixEventTap → AutoFixController.processEvent hop (Packages/PapugaKit/Sources/PapugaKit/Engine/
// AutoFixController.swift), the Windows form (spec 13 sections 2.1, 6, 9): the typing worker hands each translated key
// to the ported TypingController (S2) through this adapter. Every member runs on the worker.
/// <summary>
/// Adapts S3's <see cref="ITypingInputSink"/> to S2's <see cref="TypingController"/> entry points and keeps the
/// foreground app (image name and built-in rule) the controller asks for. Never logs text or app names.
/// </summary>
public sealed class TypingControllerSink : ITypingInputSink
{
    private readonly Func<TypingController?> controller;
    private readonly TypingWorker worker;
    private string? appId;
    private WindowsAppRule rule = WindowsAppRule.None;
    private volatile bool elevatedInFront;

    /// <param name="controller">The controller, or null while the engine is not built (keys pass untouched).</param>
    public TypingControllerSink(Func<TypingController?> controller, TypingWorker worker)
    {
        this.controller = controller ?? throw new ArgumentNullException(nameof(controller));
        this.worker = worker ?? throw new ArgumentNullException(nameof(worker));
    }

    /// <summary>The window in front runs above Diduny's integrity level, so fixes are off there (spec 13 section 6.9).
    /// Any thread.</summary>
    public bool ElevatedAppInFront => elevatedInFront;

    /// <summary>Raised on the worker when <see cref="ElevatedAppInFront"/> changed.</summary>
    public event Action? ElevatedChanged;

    /// <summary>The image name of the window the last key went to (the controller's app id). Worker only.</summary>
    public string? ForegroundAppId() => appId;

    /// <summary>S3's built-in table as the Mac <see cref="AutoFixAppPolicy"/> (Q74): <c>suggestOnly</c> and
    /// <c>disabled</c>; null when the table has no rule, so the user list and the Mac default decide.</summary>
    public AutoFixAppPolicy? BuiltInPolicy(string imageName)
    {
        var current = string.Equals(imageName, appId, StringComparison.OrdinalIgnoreCase)
            ? rule
            : WindowsAppPolicy.For(imageName, elevated: false, isSelf: false);
        return Map(current.Policy);
    }

    public static AutoFixAppPolicy? Map(WindowsBuiltInPolicy policy) => policy switch
    {
        WindowsBuiltInPolicy.SuggestOnly => AutoFixAppPolicy.SuggestOnly,
        WindowsBuiltInPolicy.Disabled => AutoFixAppPolicy.Disabled,
        _ => null,
    };

    /// <summary>S3's hook modifiers as the controller's: AltGr and Caps Lock are not modifiers there (AltGr must never
    /// read as Ctrl).</summary>
    public static TypingModifiers Map(HookModifiers modifiers)
    {
        var result = TypingModifiers.None;
        if ((modifiers & HookModifiers.Ctrl) != 0)
        {
            result |= TypingModifiers.Ctrl;
        }

        if ((modifiers & HookModifiers.Alt) != 0)
        {
            result |= TypingModifiers.Alt;
        }

        if ((modifiers & HookModifiers.Shift) != 0)
        {
            result |= TypingModifiers.Shift;
        }

        if ((modifiers & HookModifiers.Win) != 0)
        {
            result |= TypingModifiers.Win;
        }

        return result;
    }

    public void OnKeyDown(TypedKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        appId = key.ImageName;
        rule = key.AppRule;
        SetElevated(false);
        if (controller() is not { } c)
        {
            return;
        }

        var typingKey = new TypingKey(key.ScanCode, AutoFixKeyEventText.Sanitized(key.Text), Map(key.Modifiers), key.Time, key.LayoutId);
        c.Process(typingKey);

        // Windows: Alt (not AltGr) with a key is a menu accelerator, not text. The controller resets only for Ctrl or
        // Win (Mac Command), so an Alt chord drops the word here, after the undo shortcut had its chance.
        if (key.Role == TypingKeyRole.Chord && !typingKey.IsChord)
        {
            c.NoteExternalEdit();
        }
    }

    public void OnMouseDown(int x, int y) => controller()?.ProcessMouseDown(worker.Now);

    public void OnProposalKey(TypingProposalKey key) => controller()?.ProcessProposalKey(key);

    public void OnContextChanged(TypingContextChange change)
    {
        switch (change)
        {
            case TypingContextChange.ForegroundChanged:
                SetElevated(false);
                controller()?.NoteForegroundChanged(appId);
                break;
            case TypingContextChange.Idle:
                rule = worker.CurrentRule;
                SetElevated(rule.Reason == WindowsPolicyReason.Elevated);
                controller()?.NoteExternalEdit();
                break;
            default:
                controller()?.NoteExternalEdit();
                break;
        }
    }

    private void SetElevated(bool value)
    {
        if (elevatedInFront == value)
        {
            return;
        }

        elevatedInFront = value;
        ElevatedChanged?.Invoke();
    }
}
