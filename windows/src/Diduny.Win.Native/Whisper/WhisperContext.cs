using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Native.Whisper;

public enum WhisperErrorKind
{
    ModelLoadFailed,
    TranscriptionFailed,
}

public sealed class WhisperException(WhisperErrorKind kind) : Exception(kind.ToString())
{
    public WhisperErrorKind Kind { get; } = kind;
}

/// <summary>Whisper's text and its segments (times in seconds).</summary>
public sealed record WhisperResult(string Text, IReadOnlyList<EngineSegment> Segments);

// Port of: WhisperContext (Diduny/Core/Whisper/WhisperContext.swift)
/// <summary>
/// One loaded model. One run at a time (the Swift actor); cancelling the token stops whisper.cpp between compute
/// steps and throws <see cref="OperationCanceledException"/>. Greedy sampling, threads <c>max(1, min(8, cores - 2))</c>.
/// </summary>
public sealed class WhisperContext : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private nint context;

    private WhisperContext(nint context) => this.context = context;

    /// <summary>Loads a model file. GPU first (a backend that fails to load falls back to the CPU inside ggml),
    /// then CPU only.</summary>
    public static WhisperContext Load(string modelPath)
    {
        var handle = WhisperNative.Init(modelPath, useGpu: 1);
        if (handle == 0)
        {
            handle = WhisperNative.Init(modelPath, useGpu: 0);
        }

        if (handle == 0)
        {
            Log.Transcription.Error($"Whisper model failed to load");
            throw new WhisperException(WhisperErrorKind.ModelLoadFailed);
        }

        Log.Transcription.Info($"Whisper model loaded");
        return new WhisperContext(handle);
    }

    public static int ThreadCount => Math.Max(1, Math.Min(8, Environment.ProcessorCount - 2));

    // Port of: WhisperContext.milliseconds(fromTimestamp:): whisper.cpp times are in 10 ms units.
    public static double Seconds(long timestamp) => timestamp * 10 / 1000.0;

    /// <param name="language">A Whisper language code, or null for "auto".</param>
    /// <param name="progress">0...100 from whisper.cpp's worker thread.</param>
    public async Task<WhisperResult> TranscribeAsync(
        float[] samples,
        string? language,
        string? initialPrompt,
        bool translate,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(samples);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(context == 0, this);
            cancellationToken.ThrowIfCancellationRequested();
            return await Task.Factory.StartNew(
                () => Run(samples, language, initialPrompt, translate, progress, cancellationToken),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private unsafe WhisperResult Run(float[] samples, string? language, string? prompt, bool translate, IProgress<int>? progress, CancellationToken token)
    {
        var state = new RunState(progress, token);
        var handle = GCHandle.Alloc(state);
        try
        {
            var lang = Utf8Z(language ?? "auto");
            var promptBytes = string.IsNullOrEmpty(prompt) ? null : Utf8Z(prompt);
            Log.Transcription.Info($"Whisper run: samples={samples.Length} threads={ThreadCount} language={Log.Public(language ?? "auto")} translate={translate}");
            int result;
            fixed (float* samplesPtr = samples)
            fixed (byte* langPtr = lang)
            fixed (byte* promptPtr = promptBytes)
            {
                result = WhisperNative.Transcribe(
                    context, samplesPtr, samples.Length, langPtr, translate ? 1 : 0, promptPtr, ThreadCount,
                    &OnProgress, &OnAbort, GCHandle.ToIntPtr(handle));
            }

            if (token.IsCancellationRequested)
            {
                Log.Transcription.Info($"Whisper run stopped: cancelled");
                throw new OperationCanceledException(token);
            }

            if (result != 0)
            {
                Log.Transcription.Error($"Whisper run failed code={result}");
                throw new WhisperException(WhisperErrorKind.TranscriptionFailed);
            }

            var count = WhisperNative.SegmentCount(context);
            var text = new StringBuilder();
            var segments = new List<EngineSegment>(count);
            for (var i = 0; i < count; i++)
            {
                var segmentText = Marshal.PtrToStringUTF8(WhisperNative.SegmentText(context, i)) ?? string.Empty;
                text.Append(segmentText);
                var trimmed = segmentText.Trim();
                if (trimmed.Length > 0)
                {
                    segments.Add(new EngineSegment(trimmed, Seconds(WhisperNative.SegmentT0(context, i)), Seconds(WhisperNative.SegmentT1(context, i))));
                }
            }

            Log.Transcription.Info($"Whisper run done: segments={segments.Count}");
            return new WhisperResult(text.ToString().Trim(), segments);
        }
        finally
        {
            handle.Free();
        }
    }

    private static byte[] Utf8Z(string value)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(value) + 1];
        Encoding.UTF8.GetBytes(value, bytes);
        return bytes;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnProgress(int value, nint user)
    {
        if (GCHandle.FromIntPtr(user).Target is RunState state)
        {
            state.Progress?.Report(value);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnAbort(nint user) =>
        GCHandle.FromIntPtr(user).Target is RunState state && state.Token.IsCancellationRequested ? 1 : 0;

    public void Dispose()
    {
        gate.Wait();
        try
        {
            if (context != 0)
            {
                WhisperNative.Free(context);
                context = 0;
            }
        }
        finally
        {
            gate.Release();
        }

        gate.Dispose();
    }

    private sealed record RunState(IProgress<int>? Progress, CancellationToken Token);
}
