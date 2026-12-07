using Diduny.Win.Core.Engines.Whisper;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Native.Whisper;

// Port of: SharedLoadRegistry (Diduny/Core/Whisper/SharedLoadRegistry.swift) and the unload timer of
// WhisperTranscriptionService (Diduny/Core/Services/WhisperTranscriptionService.swift).
/// <summary>
/// One loaded model per path, shared by every caller (a second caller joins the load). The model unloads after
/// <c>whisperModelUnloadPolicy</c> idle; never while a run is in flight.
/// </summary>
public sealed class WhisperRuntime(Func<TimeSpan?> unloadAfter) : IWhisperRuntime, IDisposable
{
    private readonly object gate = new();
    private readonly Dictionary<string, Lazy<Task<WhisperContext>>> loaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Timer> unloadTimers = new(StringComparer.OrdinalIgnoreCase);
    private int running;

    public void Preload(string modelPath)
    {
        var load = Load(modelPath);
        _ = load.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        ScheduleUnload(modelPath);
    }

    public async Task<WhisperResult> TranscribeAsync(
        string modelPath,
        float[] samples,
        string? language,
        string? prompt,
        bool translate,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        lock (gate)
        {
            running++;
            CancelUnload(modelPath);
        }

        try
        {
            WhisperContext context;
            try
            {
                context = await Load(modelPath).ConfigureAwait(false);
            }
            catch (WhisperException)
            {
                throw new WhisperRunException(WhisperRunError.ModelLoadFailed);
            }

            try
            {
                return await context.TranscribeAsync(samples, language, prompt, translate, progress, cancellationToken).ConfigureAwait(false);
            }
            catch (WhisperException)
            {
                throw new WhisperRunException(WhisperRunError.TranscriptionFailed);
            }
            catch (ObjectDisposedException)
            {
                // Unloaded between the lookup and the run: never while running, so only on Dispose.
                throw new OperationCanceledException(cancellationToken);
            }
        }
        finally
        {
            lock (gate)
            {
                running--;
            }

            ScheduleUnload(modelPath);
        }
    }

    private Task<WhisperContext> Load(string modelPath)
    {
        Lazy<Task<WhisperContext>> lazy;
        lock (gate)
        {
            if (!loaded.TryGetValue(modelPath, out lazy!))
            {
                lazy = new Lazy<Task<WhisperContext>>(() => Task.Run(() => WhisperContext.Load(modelPath)));
                loaded[modelPath] = lazy;
            }
        }

        var task = lazy.Value;
        _ = task.ContinueWith(
            _ =>
            {
                lock (gate)
                {
                    if (loaded.TryGetValue(modelPath, out var current) && current == lazy)
                    {
                        loaded.Remove(modelPath);
                    }
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
        return task;
    }

    private void ScheduleUnload(string modelPath)
    {
        if (unloadAfter() is not { } delay)
        {
            return;
        }

        lock (gate)
        {
            CancelUnload(modelPath);
            unloadTimers[modelPath] = new Timer(_ => Unload(modelPath), null, delay, Timeout.InfiniteTimeSpan);
        }
    }

    // Under the lock.
    private void CancelUnload(string modelPath)
    {
        if (unloadTimers.Remove(modelPath, out var timer))
        {
            timer.Dispose();
        }
    }

    private void Unload(string modelPath)
    {
        Lazy<Task<WhisperContext>>? lazy;
        lock (gate)
        {
            if (running > 0 || !loaded.Remove(modelPath, out lazy))
            {
                return;
            }

            CancelUnload(modelPath);
        }

        if (lazy.IsValueCreated && lazy.Value.IsCompletedSuccessfully)
        {
            lazy.Value.Result.Dispose();
            Log.Transcription.Info($"Whisper model unloaded after idle");
        }
    }

    public void Dispose()
    {
        List<Lazy<Task<WhisperContext>>> all;
        lock (gate)
        {
            all = [.. loaded.Values];
            loaded.Clear();
            foreach (var timer in unloadTimers.Values)
            {
                timer.Dispose();
            }

            unloadTimers.Clear();
        }

        foreach (var lazy in all.Where(l => l.IsValueCreated && l.Value.IsCompletedSuccessfully))
        {
            lazy.Value.Result.Dispose();
        }
    }
}
