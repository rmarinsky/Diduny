namespace Diduny.Win.Core.Engines.Whisper;

// Port of: LocalWhisperStreamingService (Diduny/Core/Services/WhisperTranscriptionService.swift)
/// <summary>
/// Whisper's live preview (spec 10 §9.6): a sliding window run every step when the newest step holds speech;
/// results are merged into one growing text by word overlap (at least 2 words). One run at a time.
/// The preview is never pasted; the after-Stop run is.
/// </summary>
public sealed class LocalWhisperStreamingService
{
    public sealed record Configuration(int SampleRate, double WindowDuration, double StepDuration, float RmsThreshold, float PeakThreshold)
    {
        public static readonly Configuration CompactPreview = new(16_000, 10, 3, 0.0025f, 0.015f);
    }

    private readonly Configuration configuration;
    private readonly Func<float[], CancellationToken, Task<string>> transcribe;
    private readonly Func<string, Task> onText;
    private readonly Func<Exception, Task> onError;
    private readonly object gate = new();
    private readonly CancellationTokenSource stopSource = new();
    private readonly List<float> samples = [];
    private int samplesSinceLastRun;
    private Task? inference;
    private bool isStopped;
    private string cumulativeText = string.Empty;

    public LocalWhisperStreamingService(
        Func<float[], CancellationToken, Task<string>> transcribe,
        Func<string, Task> onText,
        Func<Exception, Task>? onError = null,
        Configuration? configuration = null)
    {
        this.transcribe = transcribe;
        this.onText = onText;
        this.onError = onError ?? (_ => Task.CompletedTask);
        this.configuration = configuration ?? Configuration.CompactPreview;
    }

    /// <summary>The merged preview text so far.</summary>
    public string Text
    {
        get
        {
            lock (gate)
            {
                return cumulativeText;
            }
        }
    }

    public void AppendPcm16(ReadOnlySpan<byte> pcm16)
    {
        var newSamples = WhisperAudio.Pcm16ToFloat(pcm16);
        lock (gate)
        {
            if (isStopped)
            {
                return;
            }

            samples.AddRange(newSamples);
            samplesSinceLastRun += newSamples.Length;
            var maximum = (int)(configuration.WindowDuration * configuration.SampleRate);
            if (samples.Count > maximum)
            {
                samples.RemoveRange(0, samples.Count - maximum);
            }

            ScheduleInferenceIfNeeded();
        }
    }

    public async Task WaitUntilIdleAsync()
    {
        while (true)
        {
            Task? running;
            lock (gate)
            {
                running = inference;
            }

            if (running is null)
            {
                return;
            }

            await running.ConfigureAwait(false);
        }
    }

    /// <summary>Stops scheduling; a running window is cancelled.</summary>
    public async Task StopAsync()
    {
        lock (gate)
        {
            isStopped = true;
        }

        await stopSource.CancelAsync().ConfigureAwait(false);
        await WaitUntilIdleAsync().ConfigureAwait(false);
        lock (gate)
        {
            samples.Clear();
        }
    }

    // Called under the lock.
    private void ScheduleInferenceIfNeeded()
    {
        var step = (int)(configuration.StepDuration * configuration.SampleRate);
        if (inference is not null || samplesSinceLastRun < step)
        {
            return;
        }

        samplesSinceLastRun = 0;
        var recentStart = Math.Max(0, samples.Count - step);
        if (!ContainsSpeech(samples, recentStart))
        {
            return;
        }

        var window = samples.ToArray();
        inference = Task.Run(() => RunAsync(window));
    }

    private async Task RunAsync(float[] window)
    {
        string? text = null;
        Exception? error = null;
        try
        {
            text = await transcribe(window, stopSource.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            error = ex;
        }

        string? merged = null;
        lock (gate)
        {
            if (text?.Trim() is { Length: > 0 } trimmed)
            {
                merged = MergeWithCumulativeText(trimmed);
            }
        }

        if (merged is not null)
        {
            await onText(merged).ConfigureAwait(false);
        }
        else if (error is not null and not OperationCanceledException)
        {
            await onError(error).ConfigureAwait(false);
        }

        lock (gate)
        {
            inference = null;
            if (!isStopped)
            {
                ScheduleInferenceIfNeeded();
            }
        }
    }

    private bool ContainsSpeech(List<float> all, int start)
    {
        var count = all.Count - start;
        if (count <= 0)
        {
            return false;
        }

        float peak = 0;
        double meanSquare = 0;
        for (var i = start; i < all.Count; i++)
        {
            var v = all[i];
            peak = Math.Max(peak, Math.Abs(v));
            meanSquare += v * v;
        }

        return peak >= configuration.PeakThreshold && Math.Sqrt(meanSquare / count) >= configuration.RmsThreshold;
    }

    private string? MergeWithCumulativeText(string incomingText)
    {
        var incomingWords = Words(incomingText);
        if (incomingWords.Length == 0)
        {
            return null;
        }

        var existingWords = Words(cumulativeText);
        if (existingWords.Length == 0)
        {
            cumulativeText = incomingText;
            return cumulativeText;
        }

        var existingKeys = existingWords.Select(ComparisonKey).ToArray();
        var incomingKeys = incomingWords.Select(ComparisonKey).ToArray();
        if (incomingKeys.Length <= existingKeys.Length && existingKeys.AsSpan(existingKeys.Length - incomingKeys.Length).SequenceEqual(incomingKeys))
        {
            return null;
        }

        var overlap = Math.Min(existingKeys.Length, incomingKeys.Length);
        while (overlap >= 2 && !existingKeys.AsSpan(existingKeys.Length - overlap).SequenceEqual(incomingKeys.AsSpan(0, overlap)))
        {
            overlap--;
        }

        if (overlap < 2)
        {
            overlap = 0;
        }

        cumulativeText += " " + string.Join(' ', incomingWords.Skip(overlap));
        return cumulativeText;
    }

    private static string[] Words(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static string ComparisonKey(string word) => word.Trim(PunctuationOf(word)).ToLowerInvariant();

    private static char[] PunctuationOf(string word) => word.Where(char.IsPunctuation).Distinct().ToArray();
}
