using System.Net;
using System.Security.Cryptography;
using Diduny.Win.Core.Engines.Whisper;

namespace Diduny.Win.Core.Tests.Engines;

// Port of: LocalWhisperStreamingServiceTests (DidunyTests/LocalWhisperStreamingServiceTests.swift): silence, quiet
// speech, overlapping windows. Skipped: testLocalMeetingModeCreatesLiveTranscriptPipeline (AppDelegate meeting wiring,
// P6); testWhisperSegmentTimestampsConvertToMilliseconds is WhisperContext.Seconds in the Native tests' assembly and is
// covered there by the hello transcription.
public sealed class LocalWhisperStreamingServiceTests
{
    private static readonly LocalWhisperStreamingService.Configuration Tiny = new(4, 2, 1, 0.01f, 0.02f);

    private static byte[] Pcm(params short[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    [Fact]
    public async Task Silence_does_not_run_Whisper()
    {
        var calls = 0;
        var service = new LocalWhisperStreamingService((_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult("unexpected");
        }, _ => Task.CompletedTask, configuration: Tiny);

        service.AppendPcm16(Pcm(0, 0, 0, 0));
        await service.WaitUntilIdleAsync();

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Quiet_speech_runs_Whisper()
    {
        var calls = 0;
        var service = new LocalWhisperStreamingService((_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult("quiet speech");
        }, _ => Task.CompletedTask);
        var samples = Enumerable.Repeat((short)80, 48_000).ToArray();
        for (var i = 0; i < samples.Length; i += 32)
        {
            samples[i] = (short)(i % 64 == 0 ? 670 : -670);
        }

        service.AppendPcm16(Pcm(samples));
        await service.WaitUntilIdleAsync();

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Overlapping_windows_emit_deduplicated_cumulative_text()
    {
        var responses = new Queue<string>(["hello brave world", "brave world from Diduny", "brave world from Diduny"]);
        var texts = new List<string>();
        var service = new LocalWhisperStreamingService(
            (_, _) => Task.FromResult(responses.Dequeue()),
            text =>
            {
                texts.Add(text);
                return Task.CompletedTask;
            },
            configuration: Tiny);

        for (var i = 0; i < 3; i++)
        {
            service.AppendPcm16(Pcm(10_000, 10_000, 10_000, 10_000));
            await service.WaitUntilIdleAsync();
        }

        Assert.Equal(["hello brave world", "hello brave world from Diduny"], texts);
        Assert.Equal("hello brave world from Diduny", service.Text);
    }
}

public sealed class WhisperAudioTests
{
    private static byte[] Wav(int sampleRate, short channels, short bits, short[] samples)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var data = samples.Length * 2;
        writer.Write("RIFF"u8);
        writer.Write(36 + data);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * channels * bits / 8);
        writer.Write((short)(channels * bits / 8));
        writer.Write(bits);
        writer.Write("data"u8);
        writer.Write(data);
        foreach (var sample in samples)
        {
            writer.Write(sample);
        }

        writer.Flush();
        return stream.ToArray();
    }

    [Fact]
    public void Reads_16_kHz_mono_16_bit_as_floats()
    {
        var samples = WhisperAudio.ReadWav(Wav(16_000, 1, 16, [0, 16_384, -32_768]));
        Assert.Equal([0f, 0.5f, -1f], samples);
    }

    [Fact]
    public void Other_formats_are_refused()
    {
        Assert.Throws<UnsupportedAudioFormatException>(() => WhisperAudio.ReadWav(Wav(44_100, 1, 16, [0])));
        Assert.Throws<UnsupportedAudioFormatException>(() => WhisperAudio.ReadWav(Wav(16_000, 2, 16, [0, 0])));
    }
}

// Port of: ModelTableModelTests catalog checks (test_everyModelIsPinnedToACommitWithAKnownHash) and the download rules of
// spec 10 section 9.4 against a fake HTTP handler.
public sealed class WhisperModelManagerTests : EngineTestBase
{
    private static readonly WhisperModel Tiny = WhisperModelCatalog.Find("ggml-tiny")!;
    private static readonly byte[] Body = [.. Enumerable.Range(0, 4096).Select(i => (byte)i)];

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests += 1;
            return respond(request, cancellationToken);
        }
    }

    private static HttpResponseMessage Ok(Stream body, long? length = null)
    {
        var content = new StreamContent(body);
        content.Headers.ContentLength = length ?? body.Length;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private WhisperModelManager Manager(Handler handler, string? sha = null, long? free = null) =>
        new(Settings, new HttpClient(handler), Path.Combine(Root, "models"), _ => free)
        {
            ExpectedSha256 = _ => sha ?? Convert.ToHexStringLower(SHA256.HashData(Body)),
        };

    private string ModelsDir => Path.Combine(Root, "models");

    [Fact]
    public void Catalog_has_12_models_each_pinned_with_a_SHA_256()
    {
        Assert.Equal(12, WhisperModelCatalog.All.Count);
        Assert.All(WhisperModelCatalog.All, m =>
        {
            Assert.Matches("^[0-9a-f]{64}$", m.Sha256);
            Assert.Contains(WhisperModelCatalog.PinnedCommit, m.DownloadUrl.AbsoluteUri, StringComparison.Ordinal);
        });
        Assert.Equal(WhisperModelCatalog.All.Count, WhisperModelCatalog.All.Select(m => m.Name).Distinct().Count());
        Assert.Equal(1_500_000_000, WhisperModelCatalog.Find(WhisperModelCatalog.RecommendedName)!.SizeBytes);
    }

    [Fact]
    public async Task Download_with_a_matching_hash_keeps_the_file_and_selects_it()
    {
        var manager = Manager(new Handler((_, _) => Task.FromResult(Ok(new MemoryStream(Body)))));

        await manager.DownloadAsync(Tiny);

        Assert.True(manager.IsDownloaded(Tiny));
        Assert.Equal(Body, await File.ReadAllBytesAsync(manager.ModelPath(Tiny), TestContext.Current.CancellationToken));
        Assert.Equal("ggml-tiny", Settings.SelectedWhisperModel);
        Assert.Equal(ModelDownloadKind.Downloaded, manager.StateOf(Tiny).Kind);
        Assert.Empty(Directory.GetFiles(ModelsDir, "*.partial"));
    }

    [Fact]
    public async Task Hash_mismatch_deletes_the_file_and_reports_damaged()
    {
        var manager = Manager(new Handler((_, _) => Task.FromResult(Ok(new MemoryStream(Body)))), sha: new string('0', 64));

        await manager.DownloadAsync(Tiny);

        Assert.False(manager.IsDownloaded(Tiny));
        Assert.Equal(WhisperDownloadError.Damaged, manager.Error(Tiny));
        Assert.Empty(Directory.GetFiles(ModelsDir));
        Assert.Equal(string.Empty, Settings.SelectedWhisperModel);
    }

    [Fact]
    public async Task Cancel_leaves_no_partial_file_and_no_error()
    {
        var started = new TaskCompletionSource();
        var manager = Manager(new Handler((_, token) =>
        {
            started.TrySetResult();
            return Task.FromResult(Ok(new SlowStream(Body, token), Body.Length));
        }));

        var download = manager.DownloadAsync(Tiny);
        await started.Task;
        Assert.True(manager.IsDownloading(Tiny));
        manager.Cancel(Tiny);
        await download;

        Assert.False(manager.IsDownloaded(Tiny));
        Assert.Null(manager.Error(Tiny));
        Assert.Empty(Directory.GetFiles(ModelsDir));
    }

    [Fact]
    public async Task Network_cut_fails_and_leaves_nothing()
    {
        var manager = Manager(new Handler((_, _) => Task.FromResult(Ok(new MemoryStream(Body[..100]), Body.Length))));

        await manager.DownloadAsync(Tiny);

        Assert.Equal(WhisperDownloadError.Failed, manager.Error(Tiny));
        Assert.Equal(ModelDownloadKind.Failed, manager.StateOf(Tiny).Kind);
        Assert.Empty(Directory.GetFiles(ModelsDir));
    }

    [Fact]
    public async Task Too_little_disk_space_refuses_before_any_request()
    {
        var handler = new Handler((_, _) => Task.FromResult(Ok(new MemoryStream(Body))));
        var manager = Manager(handler, free: 1_000);

        await manager.DownloadAsync(Tiny);

        Assert.Equal(WhisperDownloadError.DiskSpace, manager.Error(Tiny));
        Assert.Equal(0, handler.Requests);
    }

    [Fact]
    public async Task Delete_removes_the_file_and_clears_the_selection()
    {
        var manager = Manager(new Handler((_, _) => Task.FromResult(Ok(new MemoryStream(Body)))));
        await manager.DownloadAsync(Tiny);

        manager.Delete(Tiny);

        Assert.False(File.Exists(manager.ModelPath(Tiny)));
        Assert.Equal(string.Empty, Settings.SelectedWhisperModel);
        Assert.Null(manager.SelectedModel());
    }

    [Fact]
    public void Refresh_finds_catalog_files_only()
    {
        Directory.CreateDirectory(ModelsDir);
        File.WriteAllBytes(Path.Combine(ModelsDir, "ggml-base.bin"), [1]);
        File.WriteAllBytes(Path.Combine(ModelsDir, "ggml-tiny.bin.partial"), [1]);
        File.WriteAllBytes(Path.Combine(ModelsDir, "other.bin"), [1]);

        var manager = Manager(new Handler((_, _) => throw new InvalidOperationException()));

        Assert.Equal(["ggml-base"], manager.Downloaded);
    }

    /// <summary>Yields one small chunk, then waits until cancelled.</summary>
    private sealed class SlowStream(byte[] data, CancellationToken requestToken) : Stream
    {
        private bool sent;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => data.Length;

        public override long Position { get; set; }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!sent)
            {
                sent = true;
                data.AsSpan(0, 16).CopyTo(buffer.Span);
                return 16;
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, requestToken);
            await Task.Delay(Timeout.Infinite, linked.Token);
            return 0;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
