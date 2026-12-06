using System.IO.Compression;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Diagnostics;

namespace Diduny.Win.Core.Tests.Infrastructure;

/// <summary>
/// AGENTS.md "Diagnostics exports obey the same rule. A test makes sure of it." 00-plan P4 exit check: the export holds
/// no transcript text and no file names. A sample full of transcript text, paths, emails and URLs gives none of them.
/// </summary>
public sealed class DiagnosticsExportTests : IDisposable
{
    private static readonly string[] Secrets =
    [
        "Привіт", "секретний", "my secret transcript", "meeting.flac", "Recordings", @"C:\Users", "roman",
        "example.com", "https://", "token-abc", "MacBook", "code.exe", "Hello there",
    ];

    private readonly string folder = Path.Combine(Path.GetTempPath(), "diduny-diag-" + Guid.NewGuid().ToString("N"));

    public DiagnosticsExportTests() => Directory.CreateDirectory(Path.Combine(folder, "Logs"));

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private string SettingsFile => Path.Combine(folder, "settings.json");

    private string LogsDirectory => Path.Combine(folder, "Logs");

    [Fact]
    public void Export_of_a_leaky_sample_holds_no_text_paths_emails_or_urls()
    {
        File.WriteAllText(SettingsFile, """
            {
              "appLanguage": "uk",
              "pushToTalkKey": "rightAlt",
              "pushToTalkHoldStartDelaySeconds": 1.0,
              "autoPaste": true,
              "lastSavedFolder": "C:\\Users\\roman\\Recordings",
              "proxyBaseUrlOverride": "https://example.com/proxy",
              "accessToken": "token-abc",
              "userEmail": "roman@example.com",
              "preferredDeviceName": "MacBook Pro Microphone",
              "vocabulary": ["Привіт", "Kubernetes"],
              "shortcutPassThroughApps": ["code.exe"],
              "draft": "Hello there, my secret transcript",
              "yourLanguages": ["uk", "en"]
            }
            """);
        File.WriteAllText(Path.Combine(LogsDirectory, "diduny-20261207.log"), string.Join('\n',
        [
            "2026-12-07 10:00:00.000 [Info] app: start version=1.0.0 channel=Dev os=10.0.26100",
            "2026-12-07 10:00:01.000 [Info] transcription: text=Привіт, це секретний текст done ms=12.5",
            @"2026-12-07 10:00:02.000 [Warning] app: saved C:\Users\roman\Recordings\meeting.flac and \\server\share\x.wav",
            "2026-12-07 10:00:03.000 [Error] network: GET https://example.com/secret?token=token-abc for roman@example.com",
            "2026-12-07 10:00:04.000 [Info] ui: device \"MacBook Pro Microphone\" picked, app code.exe",
            "Hello there, my secret transcript",
            "   at Diduny.Win.Core.Foo() in C:\\Users\\roman\\src\\Foo.cs:line 12",
        ]));

        var summary = new Dictionary<string, object?> { ["appVersion"] = "1.0.0", ["os"] = "10.0.26100", ["channel"] = "dev" };
        using var buffer = new MemoryStream();
        DiagnosticsExport.Write(buffer, summary, SettingsFile, LogsDirectory);

        buffer.Position = 0;
        using var zip = new ZipArchive(buffer, ZipArchiveMode.Read);
        Assert.Equal(["logs/diduny-20261207.log", "settings.json", "summary.json"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        var all = string.Join('\n', zip.Entries.Select(e => new StreamReader(e.Open()).ReadToEnd()));
        foreach (var secret in Secrets)
        {
            Assert.DoesNotContain(secret, all, StringComparison.OrdinalIgnoreCase);
        }

        // The useful parts stay: versions, enum values, numbers, booleans, the log lines themselves.
        Assert.Contains("version=1.0.0 channel=Dev os=10.0.26100", all, StringComparison.Ordinal);
        Assert.Contains("ms=12.5", all, StringComparison.Ordinal);
        var settings = JsonNode.Parse(new StreamReader(zip.GetEntry("settings.json")!.Open()).ReadToEnd())!;
        Assert.Equal("rightAlt", (string?)settings["pushToTalkKey"]);
        Assert.Equal(1.0, (double?)settings["pushToTalkHoldStartDelaySeconds"]);
        Assert.True((bool?)settings["autoPaste"]);
        Assert.Equal("en", (string?)settings["yourLanguages"]![1]);
        Assert.Equal(DiagnosticsSanitizer.Redacted, (string?)settings["accessToken"]);
        Assert.Equal(5, all.Split('\n').Count(l => l.StartsWith("2026-12-07", StringComparison.Ordinal)));
    }

    [Fact]
    public void Only_the_newest_logs_go_in_and_missing_files_are_skipped()
    {
        for (var day = 1; day <= 5; day++)
        {
            File.WriteAllText(Path.Combine(LogsDirectory, $"diduny-2026120{day}.log"), "2026-12-01 10:00:00.000 [Info] app: x\n");
        }

        using var buffer = new MemoryStream();
        DiagnosticsExport.Write(buffer, new Dictionary<string, object?>(), SettingsFile, LogsDirectory);

        buffer.Position = 0;
        using var zip = new ZipArchive(buffer, ZipArchiveMode.Read);
        Assert.Equal(
            ["logs/diduny-20261203.log", "logs/diduny-20261204.log", "logs/diduny-20261205.log", "summary.json"],
            zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Default_file_name_has_the_date()
    {
        Assert.Equal("Diduny-diagnostics-20261207-0905.zip", DiagnosticsExport.DefaultFileName(new DateTimeOffset(2026, 12, 7, 9, 5, 0, TimeSpan.Zero)));
    }
}
