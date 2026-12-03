using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Tests.Infrastructure;

/// <summary>Privacy rules for logs (CLAUDE.md, AGENTS.md "Privacy and logs"): text, file names, device names, URLs and
/// exception messages never reach a log; IDs and codes do only when marked public.</summary>
public sealed class LogPrivacyTests : IDisposable
{
    // Sinks are process-wide and other tests log in parallel: each test logs and reads its own category.
    private readonly Logger logger = new("privacy-" + Guid.NewGuid().ToString("N"));
    private readonly MemorySink sink;

    public LogPrivacyTests()
    {
        sink = new MemorySink(logger.Category);
        Log.AddSink(sink);
    }

    public void Dispose() => sink.Closed = true;

    [Fact]
    public void Strings_and_objects_are_private_by_default()
    {
        var transcript = "Привіт, це секретний текст";
        var file = @"C:\Users\roman\Recordings\meeting.flac";
        var url = new Uri("https://example.com/secret?token=abc");
        var device = "MacBook Pro Microphone";
        logger.Info($"text={transcript} file={file} url={url} device={device}");

        var line = Assert.Single(sink.Lines);
        Assert.DoesNotContain("секрет", line, StringComparison.Ordinal);
        Assert.DoesNotContain("meeting", line, StringComparison.Ordinal);
        Assert.DoesNotContain("example.com", line, StringComparison.Ordinal);
        Assert.DoesNotContain("MacBook", line, StringComparison.Ordinal);
        Assert.Equal("text=<private> file=<private> url=<private> device=<private>", line);
    }

    [Fact]
    public void Numbers_booleans_enums_and_public_values_are_written()
    {
        logger.Info($"status={404} ok={true} level={LogLevel.Warning} engine={Log.Public("cloud")} ms={12.5:0.0}");
        Assert.Equal("status=404 ok=true level=Warning engine=cloud ms=12.5", Assert.Single(sink.Lines));
    }

    [Fact]
    public void Exceptions_write_type_and_code_only()
    {
        var ex = new IOException(@"Could not open C:\Users\roman\secret.wav");
        logger.Error($"failed {Log.Error(ex)} raw={ex.Message}");
        var line = Assert.Single(sink.Lines);
        Assert.StartsWith("failed IOException(0x", line, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", line, StringComparison.Ordinal);
        Assert.EndsWith("raw=<private>", line, StringComparison.Ordinal);
    }

    [Fact]
    public void File_sink_writes_the_redacted_line()
    {
        var dir = Path.Combine(Path.GetTempPath(), "diduny-log-" + Guid.NewGuid().ToString("N"));
        using (var file = new FileLogSink(dir))
        {
            file.Write(DateTimeOffset.Now, logger.Category, LogLevel.Info, CaptureLine());
        }

        var text = File.ReadAllText(Directory.GetFiles(dir).Single());
        Assert.Contains(": pasted <private> into Notepad", text, StringComparison.Ordinal);
        Assert.DoesNotContain("привіт", text, StringComparison.Ordinal);
        Directory.Delete(dir, recursive: true);
    }

    private string CaptureLine()
    {
        logger.Info($"pasted {"привіт"} into {Log.Public("Notepad")}");
        return sink.Lines.Last();
    }

    private sealed class MemorySink(string category) : ILogSink
    {
        private readonly List<string> lines = [];

        public bool Closed { get; set; }

        public List<string> Lines
        {
            get
            {
                lock (lines)
                {
                    return [.. lines];
                }
            }
        }

        public void Write(DateTimeOffset time, string category1, LogLevel level, string message)
        {
            if (Closed || category1 != category)
            {
                return;
            }

            lock (lines)
            {
                lines.Add(message);
            }
        }
    }
}
