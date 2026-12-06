using Diduny.Win.Core.Shortcuts;
using Diduny.Win.Native.Input;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.Main;

/// <summary>Records new keys through the keyboard hook (settings-shortcut-recorder).</summary>
public interface IShortcutRecorder
{
    /// <summary>Starts recording keys of <paramref name="kind"/>. <paramref name="onOutput"/> runs on the UI thread.</summary>
    void Begin(ShortcutKind kind, Action<CaptureOutput> onOutput);

    /// <summary>Stops recording and keeps the old keys.</summary>
    void Cancel();
}

/// <summary>The recorder of the running hook. The engine is touched only on the hook thread (KeyboardHook.Invoke).</summary>
public sealed class HookShortcutRecorder(Func<KeyboardHook?> hook, DispatcherQueue dispatcher) : IShortcutRecorder
{
    public void Begin(ShortcutKind kind, Action<CaptureOutput> onOutput)
    {
        if (hook() is not { } h)
        {
            onOutput(CaptureOutput.Abort);
            return;
        }

        h.Invoke(() => h.Engine.BeginCapture(kind, output => dispatcher.TryEnqueue(() => onOutput(output))));
    }

    public void Cancel()
    {
        if (hook() is { } h)
        {
            h.Invoke(h.Engine.CancelCapture);
        }
    }
}

/// <summary>No hook (the --main-demo harness): recording ends at once.</summary>
public sealed class NoShortcutRecorder : IShortcutRecorder
{
    public void Begin(ShortcutKind kind, Action<CaptureOutput> onOutput) => onOutput(CaptureOutput.Abort);

    public void Cancel()
    {
    }
}
