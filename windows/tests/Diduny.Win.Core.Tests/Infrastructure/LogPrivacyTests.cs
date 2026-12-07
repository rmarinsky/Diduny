using System.IO.Compression;
using Diduny.Win.Core.Diagnostics;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Session;
using Diduny.Win.Core.Tests.TestSupport;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Detection;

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

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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

    /// <summary>CLAUDE.md privacy: the email, the code, the Telegram username and the t.me URL never reach a log.</summary>
    [Fact]
    public async Task P6_account_extras_never_log_the_email_code_username_or_url()
    {
        var network = new MemorySink("network");
        Log.AddSink(network);
        try
        {
            var proxy = new FakeProxy(
                request => (request.Method.Method, request.Path) switch
                {
                    ("POST", "/api/v1/auth/email/link/send") => FakeProxyHandler.Json("""{"error":"email_taken"}""", 409),
                    ("POST", "/api/v1/auth/email/link/verify") => FakeProxyHandler.Json("""{"error":"bad"}""", 422),
                    ("POST", "/api/v1/telegram/link-code") => FakeProxyHandler.Json("""{"url":"http://t.me/secret_bot_zq?start=lnk_secret_zq"}"""),
                    ("DELETE", _) => FakeProxyHandler.Json("{}", 500),
                    _ => FakeProxyHandler.Json("""{"linked":true,"username":"secret_user_zq"}"""),
                },
                FakeProxy.SignedIn(4102444800000));

            await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.SendEmailLinkCodeAsync("secret.mail.zq@example.com", Ct));
            await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.VerifyEmailLinkAsync("secret.mail.zq@example.com", "918273", Ct));
            await proxy.Auth.RefreshTelegramLinkAsync(Ct);
            await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.CreateTelegramLinkCodeAsync(Ct));
            await Assert.ThrowsAsync<AuthException>(() => proxy.Auth.UnlinkTelegramAsync(Ct));
        }
        finally
        {
            network.Closed = true;
        }

        var lines = network.Lines;
        Assert.Contains(lines, l => l.Contains("HTTP 409", StringComparison.Ordinal));
        foreach (var secret in new[] { "secret.mail.zq", "918273", "secret_user_zq", "secret_bot_zq", "lnk_secret_zq", "t.me" })
        {
            Assert.DoesNotContain(lines, l => l.Contains(secret, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>P6 S3 (spec 11 section 7.6): the call detector reads window titles and process paths in memory only.
    /// After a join, an end, a prompt and an offer, neither the log nor the diagnostics export holds them.</summary>
    [Fact]
    public async Task Call_detection_logs_no_window_title_or_process_path()
    {
        const string title = "Salary review with Olena Petrenko | Meeting | Microsoft Teams";
        const string path = @"C:\Users\olena\AppData\Local\Microsoft\WindowsApps\ms-teams.exe";
        var dir = Path.Combine(Path.GetTempPath(), "diduny-calllog-" + Guid.NewGuid().ToString("N"));
        var logs = Path.Combine(dir, "Logs");
        var lines = new List<string>();
        var file = new FileLogSink(logs);
        var capture = new ForwardingSink((time, category, level, message) =>
        {
            lock (lines)
            {
                lines.Add(message);
            }

            file.Write(time, category, level, message);
        });
        Log.AddSink(capture);
        try
        {
            logger.Info($"window={title} process={path}");
            var snapshot = new CallSnapshot(
                [new CallAudioProcess(Path.GetFileName(path), true, true)],
                [new CallWindow(Path.GetFileName(path), title, IsForeground: true)]);
            var clock = 0.0;
            var monitor = new MeetingJoinMonitor(
                _ => Task.FromResult(CallSignals.From(snapshot)),
                () => true,
                () => clock++,
                (_, _) => clock < 3 ? Task.CompletedTask : throw new OperationCanceledException());
            var events = new List<DetectedCallEvent>();
            monitor.Detected += events.Add;
            monitor.Start();
            monitor.Stop();
            var joined = Assert.Single(events);
            Assert.Equal(CallEventKind.Joined, joined.Kind);
            var again = new MeetingJoinMonitor(_ => Task.FromResult<IReadOnlyList<AppSignal>>([]), () => true);
            var signals = CallSignals.From(snapshot);
            again.Ingest(signals, 0);
            again.Ingest(signals, 1);
            Assert.Equal(CallEventKind.Ended, again.Ingest([], 40)?.Kind);
            await Task.Yield();
        }
        finally
        {
            capture.Closed = true;
            file.Dispose();
        }

        lock (lines)
        {
            Assert.Contains(lines, l => l.Contains("Meeting teams: candidate -> prompted", StringComparison.Ordinal));
            Assert.All(lines, l =>
            {
                Assert.DoesNotContain("Olena", l, StringComparison.Ordinal);
                Assert.DoesNotContain("Salary", l, StringComparison.Ordinal);
                Assert.DoesNotContain("WindowsApps", l, StringComparison.Ordinal);
                Assert.DoesNotContain("ms-teams.exe", l, StringComparison.Ordinal);
            });
        }

        File.WriteAllText(Path.Combine(dir, "settings.json"), "{}");
        using var buffer = new MemoryStream();
        DiagnosticsExport.Write(buffer, new Dictionary<string, object?>(), Path.Combine(dir, "settings.json"), logs);
        buffer.Position = 0;
        using var zip = new ZipArchive(buffer, ZipArchiveMode.Read);
        var all = string.Join('\n', zip.Entries.Select(e => new StreamReader(e.Open()).ReadToEnd()));
        Assert.Contains("candidate -> prompted", all, StringComparison.Ordinal);
        foreach (var secret in new[] { "Olena", "Salary", "WindowsApps", "ms-teams.exe", @"C:\Users" })
        {
            Assert.DoesNotContain(secret, all, StringComparison.OrdinalIgnoreCase);
        }

        Directory.Delete(dir, recursive: true);
    }

    private sealed class ForwardingSink(Action<DateTimeOffset, string, LogLevel, string> write) : ILogSink
    {
        public bool Closed { get; set; }

        public void Write(DateTimeOffset time, string category, LogLevel level, string message)
        {
            if (!Closed)
            {
                write(time, category, level, message);
            }
        }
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
