using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Typing;

/// <summary>The selection Ctrl+C copied: its text (untrimmed) and the process of the window in front.</summary>
public sealed record CapturedSelection(string Text, uint ProcessId);

/// <summary>The platform pieces of Convert (spec 02 section 1.C). The app writes the adapters; tests use fakes.</summary>
public interface IConvertSelectionPorts
{
    /// <summary>The lock for every clipboard round trip (spec 02 section 3.7). Dispose to release.</summary>
    Task<IDisposable> AcquireClipboardAsync(CancellationToken cancellationToken);

    /// <summary>Ctrl+C, 10 polls 40 ms apart; the user's clipboard is restored on every path. Null = nothing copied.</summary>
    Task<CapturedSelection?> CaptureSelectionAsync(CancellationToken cancellationToken);

    /// <summary>Paste over the selection, wait 500 ms, restore the clipboard. False on any paste error.</summary>
    Task<bool> ReplaceSelectionAsync(string text, uint processId, CancellationToken cancellationToken);

    /// <summary>The installed layouts in the system order.</summary>
    IReadOnlyList<string> OrderedLayouts();

    /// <summary>The layout of the window in front.</summary>
    string CurrentLayout();

    KeyboardLayoutMap? Map(string layoutId);

    /// <summary>Ask the window in front to switch to this layout (Windows: WM_INPUTLANGCHANGEREQUEST).</summary>
    void RequestLayout(string layoutId);

    /// <summary>The "Swapped" hint is on (Mac <c>autoFixToastEnabled</c>, from <c>typing.undoHintEnabled</c>).</summary>
    bool HintsEnabled { get; }

    void ShowSwapped();

    void ShowLayoutNotSwitched();
}

// Port of: TypingEngineHost.convertSelection (Diduny/Core/Typing/TypingEngineHost.swift) with
// TypingEngine.layoutConversion / finishLayoutConversion (PapugaKit). Spec 02 sections 1.C and 2.3, DECISIONS v4.
/// <summary>
/// Retypes the selection in the other keyboard layout: copy, find the source layout, map to the next layout, paste,
/// restore the clipboard, switch the layout of the window in front, hint. One run at a time. Never logs text.
/// </summary>
/// <remarks>
/// Not ported: the "manual switch" entry in the typing replacement history (spec 02 section 4, [unverified] for
/// Windows v1; it belongs to the P8 Papuga engine) and <c>VocabularyStore.observeManualSwitch</c> (P5 vocabulary).
/// The clipboard-history pause is not needed: Windows v1 has no clipboard history capture, and the paste is transient.
/// </remarks>
public sealed class ConvertSelectionFlow(IConvertSelectionPorts ports, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    /// <summary>DECISIONS v4: read the layout back 150 ms after the request.</summary>
    public static readonly TimeSpan LayoutCheckDelay = TimeSpan.FromMilliseconds(150);

    private readonly Func<TimeSpan, CancellationToken, Task> delay = delay ?? Task.Delay;
    private int running;
    private int layoutNotSwitchedCount;

    public bool IsRunning => Volatile.Read(ref running) != 0;

    /// <summary>P8 S5: the selection was pasted in the other layout (Mac <c>VocabularyStore.observeManualSwitch</c> after
    /// <c>finishLayoutConversion</c>). Called on the flow's task; set before the first run.</summary>
    public Action<LayoutConversionResult>? Converted { get; set; }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref running, 1, 0) != 0)
        {
            Log.Input.Info($"convert: already running, ignored");
            return;
        }

        try
        {
            await RunOnceAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Log.Input.Info($"convert: cancelled");
        }
        catch (Exception ex)
        {
            Log.Input.Error($"convert failed {Log.Error(ex)}");
        }
        finally
        {
            Volatile.Write(ref running, 0);
        }
    }

    private async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        LayoutConversionResult conversion;
        using (await ports.AcquireClipboardAsync(cancellationToken).ConfigureAwait(false))
        {
            var selection = await ports.CaptureSelectionAsync(cancellationToken).ConfigureAwait(false);
            if (selection is null || selection.Text.Length == 0)
            {
                Log.Input.Info($"convert: nothing selected");
                return;
            }

            var layouts = ports.OrderedLayouts();
            if (LayoutConversion.Convert(selection.Text, layouts, ports.CurrentLayout(), ports.Map) is not { } result)
            {
                Log.Input.Info($"convert: no other layout, layouts {layouts.Count}");
                return;
            }

            conversion = result;
            if (!await ports.ReplaceSelectionAsync(conversion.Converted, selection.ProcessId, cancellationToken).ConfigureAwait(false))
            {
                Log.Input.Info($"convert: paste failed");
                return;
            }
        }

        Log.Input.Info($"convert: pasted, chars {conversion.Converted.Length}");
        Converted?.Invoke(conversion); // P8 S5
        if (await SwitchLayoutAsync(conversion.TargetLayoutId, cancellationToken).ConfigureAwait(false))
        {
            if (ports.HintsEnabled)
            {
                ports.ShowSwapped();
            }

            return;
        }

        var count = Interlocked.Increment(ref layoutNotSwitchedCount);
        Log.Input.Warning($"convert: layout not switched, count {count}");

        // OPEN-QUESTION: DECISIONS v4 names this hint without a setting; it shows even when the Swapped hint is off,
        // and replaces "Swapped" (the text was swapped, the layout was not).
        ports.ShowLayoutNotSwitched();
    }

    /// <summary>DECISIONS v4: request, read back after 150 ms, retry once.</summary>
    private async Task<bool> SwitchLayoutAsync(string targetId, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            ports.RequestLayout(targetId);
            await delay(LayoutCheckDelay, cancellationToken).ConfigureAwait(false);
            if (ports.CurrentLayout() == targetId)
            {
                return true;
            }
        }

        return false;
    }
}
