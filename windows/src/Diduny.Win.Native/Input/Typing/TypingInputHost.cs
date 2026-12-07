using Diduny.Win.Core.Typing.Papuga;

namespace Diduny.Win.Native.Input.Typing;

/// <summary>
/// The Windows input side of the typing engine in one place (spec 13 sections 2.1, 6): the hook source, the mouse hook,
/// the worker (also the controller's clock), the focused field, the writer and the layouts. The app creates it with the
/// running <see cref="KeyboardHook"/>, builds the controller over <see cref="Field"/>, <see cref="Writer"/>,
/// <see cref="Layouts"/> and <see cref="Clock"/>, and calls <see cref="Start"/> once. Dispose stops it; a new host starts
/// it again.
/// </summary>
public sealed class TypingInputHost : IDisposable
{
    private readonly KeyboardHook hook;
    private readonly MouseHook mouse;
    private bool started;

    public TypingInputHost(KeyboardHook hook, Func<IReadOnlyList<string>>? layoutOrder = null, Func<IReadOnlyCollection<string>>? disabledLayouts = null)
    {
        this.hook = hook;
        Source = new TypingKeySource(new TypingInputRing()) { RunOnHookThread = hook.Invoke };
        mouse = new MouseHook(Source);
        Worker = new TypingWorker(Source, new WindowsTypingContext(), KeyText.ForInstalledLayouts(), hook.HookLatency);
        Field = new FocusedField();
        Writer = new TextWriter(Source, Field);
        Layouts = new WindowsLayouts(layoutOrder, disabledLayouts);
    }

    public TypingKeySource Source { get; }

    public TypingWorker Worker { get; }

    public IClock Clock => Worker;

    /// <summary>Call on the worker only (UI Automation needs its MTA thread).</summary>
    public IFocusedField Field { get; }

    public ITextWriter Writer { get; }

    public ILayouts Layouts { get; }

    public void Start(ITypingInputSink sink)
    {
        if (started)
        {
            return;
        }

        started = true;
        hook.TypingKeys = Source;
        hook.Invoke(mouse.Install);
        Worker.Start(sink);
    }

    public void Dispose()
    {
        Source.Enabled = false;
        if (started)
        {
            hook.Invoke(mouse.Uninstall);
        }

        Worker.Dispose();
        hook.TypingKeys = null;
    }
}
