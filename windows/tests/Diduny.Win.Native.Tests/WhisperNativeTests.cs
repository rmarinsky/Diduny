using System.Diagnostics;
using Diduny.Win.Core.Engines.Whisper;
using Diduny.Win.Native.Whisper;

namespace Diduny.Win.Native.Tests;

/// <summary>Spec 10 §19.2 step 3: whisper.cpp through the diduny_whisper shim, on the real dlls.</summary>
public sealed class WhisperNativeTests(ITestOutputHelper output)
{
    private static string Asset(string name) => Path.Combine(AppContext.BaseDirectory, "Assets", name);

    [Fact]
    public async Task Tiny_model_transcribes_the_hello_wav()
    {
        var model = Path.Combine(WhisperModelCatalog.DefaultModelsDirectory, "ggml-tiny.bin");
        Assert.SkipWhen(!File.Exists(model), "ggml-tiny is not downloaded in %LOCALAPPDATA%\\Diduny\\models");

        using var context = WhisperContext.Load(model);
        var samples = WhisperAudio.ReadWav(Asset("hello-en.wav"));
        var progress = new List<int>();
        var watch = Stopwatch.StartNew();
        var result = await context.TranscribeAsync(samples, "en", null, translate: false, new SyncProgress(progress), TestContext.Current.CancellationToken);
        watch.Stop();
        output.WriteLine($"{watch.ElapsedMilliseconds} ms for {samples.Length / 16_000.0:0.0} s: {result.Text}");

        Assert.Contains("hello", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(result.Segments);
        Assert.True(result.Segments[^1].EndSeconds > result.Segments[0].StartSeconds);
    }

    [Fact]
    public async Task A_cancelled_token_stops_the_run()
    {
        var model = Path.Combine(WhisperModelCatalog.DefaultModelsDirectory, "ggml-tiny.bin");
        Assert.SkipWhen(!File.Exists(model), "ggml-tiny is not downloaded");

        using var context = WhisperContext.Load(model);
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            context.TranscribeAsync(WhisperAudio.ReadWav(Asset("hello-en.wav")), null, null, false, null, cancel.Token));
    }

    [Fact]
    public void A_missing_model_fails_to_load() =>
        Assert.Equal(WhisperErrorKind.ModelLoadFailed, Assert.Throws<WhisperException>(() => WhisperContext.Load(Asset("missing.bin"))).Kind);

    [Fact]
    public void Silero_vad_gives_probabilities_and_hears_speech()
    {
        using var vad = SileroVad.TryLoad(Asset(SileroVad.ModelFileName));
        Assert.NotNull(vad);
        var samples = WhisperAudio.ReadWav(Asset("hello-en.wav"));
        var probs = new List<float>();
        for (var i = 0; i + SileroVad.FrameSize <= samples.Length; i += SileroVad.FrameSize)
        {
            probs.AddRange(vad.Detect(samples.AsSpan(i, SileroVad.FrameSize)));
        }

        Assert.NotEmpty(probs);
        Assert.Contains(probs, p => p > 0.5f);
    }

    [Fact]
    public void A_missing_vad_model_gives_null() => Assert.Null(SileroVad.TryLoad(Asset("missing-vad.bin")));

    // Regression: whisper.cpp never cleared the LSTM state of a new VAD context, so a VAD made after another
    // whisper/VAD context was freed started from stale heap memory and gave one constant probability (~0.35).
    // One test, so the order does not depend on xUnit.
    [Fact]
    public async Task Vad_hears_speech_after_cancelled_runs_and_freed_contexts()
    {
        var model = Path.Combine(WhisperModelCatalog.DefaultModelsDirectory, "ggml-tiny.bin");
        Assert.SkipWhen(!File.Exists(model), "ggml-tiny is not downloaded");
        var hello = WhisperAudio.ReadWav(Asset("hello-en.wav"));

        AssertVadHearsSpeech("first", hello);

        using (var context = WhisperContext.Load(model))
        {
            using (var cancelled = new CancellationTokenSource())
            {
                await cancelled.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    context.TranscribeAsync(hello, null, null, false, null, cancelled.Token));
            }

            AssertVadHearsSpeech("after a pre-cancelled run", hello);

            // A real cancel inside whisper_full: a long input, cancelled at its first progress report.
            var longInput = Enumerable.Repeat(hello, 20).SelectMany(s => s).ToArray();
            using (var midRun = new CancellationTokenSource())
            {
                var progress = new CancelOnProgress(midRun);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    context.TranscribeAsync(longInput, "en", null, false, progress, midRun.Token));
            }

            AssertVadHearsSpeech("after a mid-run cancel", hello);

            // The context still transcribes after the abort.
            var result = await context.TranscribeAsync(hello, "en", null, translate: false, null, TestContext.Current.CancellationToken);
            Assert.Contains("hello", result.Text, StringComparison.OrdinalIgnoreCase);
        }

        for (var i = 0; i < 3; i++)
        {
            AssertVadHearsSpeech($"new context {i} after a freed one", hello);
        }
    }

    private void AssertVadHearsSpeech(string step, float[] samples)
    {
        using var vad = SileroVad.TryLoad(Asset(SileroVad.ModelFileName));
        Assert.NotNull(vad);
        var probs = new List<float>();
        for (var i = 0; i + SileroVad.FrameSize <= samples.Length; i += SileroVad.FrameSize)
        {
            probs.AddRange(vad.Detect(samples.AsSpan(i, SileroVad.FrameSize)));
        }

        output.WriteLine($"{step}: min={probs.DefaultIfEmpty().Min():0.000} max={probs.DefaultIfEmpty().Max():0.000}");
        Assert.NotEmpty(probs);
        Assert.True(probs.Exists(p => p > 0.5f), $"VAD heard no speech {step}");
        Assert.True(probs.Exists(p => p < 0.2f), $"VAD heard no silence {step}");
    }

    private sealed class CancelOnProgress(CancellationTokenSource source) : IProgress<int>
    {
        public void Report(int value) => source.Cancel();
    }

    private sealed class SyncProgress(List<int> values) : IProgress<int>
    {
        public void Report(int value)
        {
            lock (values)
            {
                values.Add(value);
            }
        }
    }
}
