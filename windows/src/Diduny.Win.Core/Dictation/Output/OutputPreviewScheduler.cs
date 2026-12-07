using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Dictation.Output;

// Port of: DictationOverlayController.scheduleOutputPreview / cancelOutputPreview
// (Diduny/Features/DictationOverlay/DictationOverlayController.swift)
/// <summary>
/// Text-translates the spoken words so the panel previews the selected output. 600 ms debounce, one request in flight,
/// no delay after a pick or a command change, 3 s back-off after a failure. The pasted result is made again at Stop from
/// the final text. Call it on the store's thread.
/// </summary>
/// <param name="translate">(text, target language, token) → translation, source "auto".</param>
/// <param name="delay">The debounce and back-off timer.</param>
/// <param name="changed">The store got a new preview.</param>
public sealed class OutputPreviewScheduler(
    DictationOutputStore store,
    Func<string, string, CancellationToken, Task<string>> translate,
    Func<TimeSpan, CancellationToken, Task> delay,
    Action changed)
{
    public static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(600);

    public static readonly TimeSpan FailureBackOff = TimeSpan.FromSeconds(3);

    private CancellationTokenSource? running;

    public bool IsRunning => running is not null;

    /// <summary>After new words: a request after <see cref="Debounce"/>, unless one is in flight.</summary>
    public void Schedule() => Schedule(Debounce);

    /// <summary>After a pick or a command change: cancel, then ask at once.</summary>
    public void Restart()
    {
        Cancel();
        Schedule(TimeSpan.Zero);
    }

    public void Cancel()
    {
        running?.Cancel();
        running = null;
    }

    private void Schedule(TimeSpan wait)
    {
        if (running is not null || !store.NeedsOutputPreview)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        running = cts;
        _ = RunAsync(wait, cts);
    }

    private async Task RunAsync(TimeSpan wait, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            if (wait > TimeSpan.Zero)
            {
                await delay(wait, token);
            }

            var output = store.SelectedOutput;
            if (token.IsCancellationRequested || !store.NeedsOutputPreview || output.TargetLanguage is not { } target || store.OutputSourceText is not { } source)
            {
                Finish(cts);
                return;
            }

            string text;
            try
            {
                text = await translate(source, target, token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Network.Warning($"output preview failed {Log.Error(ex)}");

                // Back off so a failing endpoint is not hit on every token batch.
                await delay(FailureBackOff, token);
                Finish(cts);
                return;
            }

            if (token.IsCancellationRequested)
            {
                return;
            }

            Finish(cts);
            store.ConvertedPreview = new ConvertedPreview(output, source, text);
            changed();

            // Catch up with words spoken while the request was in flight.
            Schedule();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Finish(CancellationTokenSource cts)
    {
        if (running == cts)
        {
            running = null;
        }
    }
}
