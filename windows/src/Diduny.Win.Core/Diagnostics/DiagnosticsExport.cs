using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Diduny.Win.Core.Diagnostics;

/// <summary>
/// Port of: DiagnosticsExporter (Diduny/Core/Services/Diagnostics/DiagnosticsExporter.swift). A zip the user sends to
/// support: summary.json (versions and counts, an allowlist the host builds), settings.json and the recent logs, both
/// through <see cref="DiagnosticsSanitizer"/>. No audio, transcripts, file names, emails, keys or tokens.
/// </summary>
public static class DiagnosticsExport
{
    /// <summary>How many daily log files go in (the newest).</summary>
    public const int LogFiles = 3;

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static string DefaultFileName(DateTimeOffset now) =>
        $"Diduny-diagnostics-{now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture)}.zip";

    /// <summary>Writes the zip to <paramref name="output"/>. A missing settings file or log folder is skipped.</summary>
    public static void Write(Stream output, IReadOnlyDictionary<string, object?> summary, string settingsFile, string logsDirectory)
    {
        ArgumentNullException.ThrowIfNull(summary);
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        Add(zip, "summary.json", JsonSerializer.Serialize(summary, Indented));

        if (File.Exists(settingsFile))
        {
            JsonNode? settings;
            try
            {
                settings = JsonNode.Parse(ReadShared(settingsFile));
            }
            catch (JsonException)
            {
                settings = null;
            }

            Add(zip, "settings.json", DiagnosticsSanitizer.SanitizeSettings(settings)?.ToJsonString(Indented) ?? "{}");
        }

        if (Directory.Exists(logsDirectory))
        {
            var logs = new DirectoryInfo(logsDirectory).GetFiles("diduny-*.log")
                .OrderByDescending(f => f.Name, StringComparer.Ordinal)
                .Take(LogFiles);
            foreach (var log in logs)
            {
                // The log names are dates (diduny-yyyyMMdd.log), no user data.
                Add(zip, "logs/" + log.Name, DiagnosticsSanitizer.SanitizeLog(ReadShared(log.FullName)));
            }
        }
    }

    private static void Add(ZipArchive zip, string name, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    /// <summary>The log sink keeps today's file open for writing.</summary>
    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
