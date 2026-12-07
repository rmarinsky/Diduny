using System.Diagnostics;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.PasteMark;

/// <summary>The logo next to the caret after Stop, as the dictation panel uses it (spec 10 section 14.3).</summary>
public interface IPasteMark
{
    /// <summary>Stop on a dictation that will paste: find the caret and show the logo with its waiting arc.
    /// <paramref name="onCaretMissing"/> runs when there is no caret; the panel header plays instead.</summary>
    void BeginWaiting(Action onCaretMissing);

    /// <summary>After the paste. <paramref name="completion"/>(true) when the logo plays at the caret; false means the
    /// panel header has to carry the signal.</summary>
    void Land(Action<bool> completion);

    /// <summary>Clears a logo still waiting for its paste (an error, a cancel); a landing finishes on its own.</summary>
    void ClearIfWaiting();

    /// <summary>At once, without an exit: a new recording, typing, or nothing pasted.</summary>
    void Clear();
}

/// <summary>The mark window. Called on the UI thread.</summary>
public interface IPasteMarkSurface
{
    /// <summary>Windows "Animation effects" off (spec 06 section 5.6).</summary>
    bool ReduceMotion { get; }

    /// <summary>Shows the disc at the caret, waiting (spinning arc), with its appear spring.</summary>
    void Show(CaretRect caret);

    /// <summary>The arc closes into the ring; the check badge shows.</summary>
    void Done();

    void Glide(CaretRect caret, TimeSpan duration);

    /// <summary>One landing burst.</summary>
    void Pulse();

    void FadeOut(TimeSpan duration);

    /// <summary>At once.</summary>
    void Hide();

    /// <summary>On while the logo shows: the keyboard hook reports key-downs to <see cref="PasteMarkController.OnKeyDown"/>.</summary>
    void WatchTyping(bool on);
}

// Port of: PasteMarkController (Diduny/Features/PasteMark/PasteMarkController.swift). The Mac panel and SwiftUI view
// are IPasteMarkSurface; the global key monitor is the keyboard hook (IPasteMarkSurface.WatchTyping + OnKeyDown).
/// <summary>
/// It never delays the paste: it waits at the caret while the text is finalized, then after the paste closes its
/// ring, glides to the end of the new text, pulses once and fades (about 830 ms). Typing or a new recording clears it
/// at once. Call every member on the UI thread; the caret lookups run on the thread pool.
/// </summary>
public sealed class PasteMarkController(ICaretGeometry geometry, IPasteMarkSurface surface) : IPasteMark
{
    /// <summary>The Mac AX messaging timeout (spec 10 section 14.3: total budget 250 ms).</summary>
    public static readonly TimeSpan LocateBudget = TimeSpan.FromMilliseconds(250);

    private CaretRect? start;
    private Task? locateTask;
    private CancellationTokenSource cts = new();
    private int generation;

    public PasteMarkPlan.Phase Phase { get; private set; } = PasteMarkPlan.Phase.Idle;

    public void BeginWaiting(Action onCaretMissing)
    {
        ArgumentNullException.ThrowIfNull(onCaretMissing);
        Clear();
        Phase = PasteMarkPlan.Next(Phase, PasteMarkPlan.Event.Finalizing);
        locateTask = LocateAsync(generation, onCaretMissing);
    }

    public void Land(Action<bool> completion)
    {
        ArgumentNullException.ThrowIfNull(completion);
        _ = LandAsync(generation, completion);
    }

    public void ClearIfWaiting()
    {
        if (Phase is PasteMarkPlan.Phase.Locating or PasteMarkPlan.Phase.Waiting)
        {
            Clear();
        }
    }

    public void Clear()
    {
        generation++;
        cts.Cancel();
        cts.Dispose();
        cts = new CancellationTokenSource();
        locateTask = null;
        start = null;
        Phase = PasteMarkPlan.Phase.Idle;
        surface.WatchTyping(false);
        surface.Hide();
    }

    /// <summary>A non-injected key-down that is not a modifier, from the keyboard hook.</summary>
    public void OnKeyDown(bool ctrlHeld)
    {
        if (Phase != PasteMarkPlan.Phase.Idle && PasteMarkPlan.KeyDownClears(ctrlHeld))
        {
            Clear();
        }
    }

    private async Task LocateAsync(int current, Action onCaretMissing)
    {
        var found = await CaretAsync();
        Log.Ui.Info($"paste mark caret found={found is not null}");
        if (current != generation)
        {
            return;
        }

        Phase = PasteMarkPlan.Next(Phase, found is null ? PasteMarkPlan.Event.CaretMissing : PasteMarkPlan.Event.CaretFound);
        if (found is not { } caret || Phase != PasteMarkPlan.Phase.Waiting)
        {
            onCaretMissing();
            return;
        }

        start = caret;
        surface.Show(caret);
        surface.WatchTyping(true);
    }

    private async Task LandAsync(int current, Action<bool> completion)
    {
        if (locateTask is { } locating)
        {
            await locating;
        }

        if (current != generation || Phase != PasteMarkPlan.Phase.Waiting || start is not { } from)
        {
            Clear();
            completion(false);
            return;
        }

        Phase = PasteMarkPlan.Next(Phase, PasteMarkPlan.Event.Pasted);
        completion(true);
        await PlayLandingAsync(from, current, cts.Token);
    }

    private async Task PlayLandingAsync(CaretRect from, int current, CancellationToken cancellationToken)
    {
        var reduceMotion = surface.ReduceMotion;
        var timeline = PasteMarkPlan.TimelineFor(reduceMotion);
        var began = Stopwatch.GetTimestamp();
        surface.Done();

        var end = await Task.Run(() => PasteMarkPlan.PollPastedEndAsync(geometry, from, cancellationToken: cancellationToken), CancellationToken.None);
        if (current != generation)
        {
            return;
        }

        double? found = end is null ? null : Stopwatch.GetElapsedTime(began).TotalSeconds;
        var landing = PasteMarkPlan.LandingFor(found, reduceMotion);
        if (landing.Glides && end is { } target)
        {
            surface.Glide(target, TimeSpan.FromSeconds(timeline.Glide));
        }

        if (landing.PulseAt is { } pulseAt)
        {
            if (!await SleepUntilAsync(began, pulseAt, current, cancellationToken))
            {
                return;
            }

            surface.Pulse();
        }

        if (!await SleepUntilAsync(began, landing.FadeAt, current, cancellationToken))
        {
            return;
        }

        surface.FadeOut(TimeSpan.FromSeconds(timeline.Fade));
        if (!await SleepUntilAsync(began, landing.FadeAt + timeline.Fade, current, cancellationToken))
        {
            return;
        }

        Clear();
    }

    private async Task<bool> SleepUntilAsync(long began, double seconds, int current, CancellationToken cancellationToken)
    {
        var wait = TimeSpan.FromSeconds(seconds) - Stopwatch.GetElapsedTime(began);
        if (wait > TimeSpan.Zero)
        {
            try
            {
                await Task.Delay(wait, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        return current == generation;
    }

    private async Task<CaretRect?> CaretAsync()
    {
        try
        {
            // A slow UI Automation provider keeps its worker thread; the mark does not wait for it.
            return await Task.Run(geometry.Caret).WaitAsync(LocateBudget);
        }
        catch (TimeoutException)
        {
            Log.Ui.Info($"paste mark caret lookup timed out");
            return null;
        }
    }
}
