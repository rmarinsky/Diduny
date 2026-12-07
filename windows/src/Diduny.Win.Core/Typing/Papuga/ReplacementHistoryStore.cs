using System.Text;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Typing.Papuga;

// Port of: ReplacementHistoryStore (Packages/PapugaKit/Sources/PapugaKit/Engine/ReplacementHistoryStore.swift)
/// <summary>
/// <c>replacement-history.jsonl</c> in <paramref name="directory"/> (the host passes <c>%LOCALAPPDATA%\Diduny\Typing\</c>).
/// Newest first in memory, at most 5000; the file is pruned by retention, and over 50 MB it is cut to the newest
/// 25 MB. Windows: the Mac's utility I/O queue and main-thread hops become synchronous I/O under one lock on the
/// caller's thread (the typing worker); <see cref="Changed"/> is raised after every change of <see cref="Entries"/>.
/// The Mac pushes every change to <c>PersonalLayoutModel.shared</c>; here to the optional <paramref name="personalModel"/>.
/// </summary>
public sealed class ReplacementHistoryStore(
    string directory,
    IWallClock clock,
    PersonalLayoutModel? personalModel = null,
    bool isEnabled = true,
    ReplacementHistoryRetention retention = ReplacementHistoryRetention.OneMonth)
{
    public const string FileName = "replacement-history.jsonl";

    private const int MemoryCap = 5000;

    private readonly object gate = new();
    private IReadOnlyList<ReplacementHistoryEntry> entries = [];

    public event Action? Changed;

    public string FilePath { get; } = Path.Combine(directory, FileName);

    /// <summary>Mac setting <c>replacementHistoryEnabled</c>. Read on every <see cref="Record"/>.</summary>
    public bool IsEnabled { get; set; } = isEnabled;

    /// <summary>Mac setting <c>replacementHistoryRetention</c>. Read on every prune.</summary>
    public ReplacementHistoryRetention Retention { get; set; } = retention;

    /// <summary>50 MB; internal so a test can make it small.</summary>
    internal long FileSizeCap { get; set; } = 50L * 1024 * 1024;

    public IReadOnlyList<ReplacementHistoryEntry> Entries
    {
        get
        {
            lock (gate)
            {
                return entries;
            }
        }
    }

    /// <summary>Loads the newest 5000 entries, then prunes the file.</summary>
    public void Bootstrap()
    {
        lock (gate)
        {
            var loaded = LoadEntriesFromDisk(MemoryCap);
            SetEntries(loaded);
            Log.Typing.Info($"replacement history bootstrapped entries={loaded.Count}");
            PruneLocked();
        }

        RaiseChanged();
    }

    public void Record(ReplacementHistoryEntry entry)
    {
        lock (gate)
        {
            if (!IsEnabled)
            {
                return;
            }

            var updated = new List<ReplacementHistoryEntry>(entries.Count + 1) { entry };
            updated.AddRange(entries.Take(MemoryCap - 1));
            SetEntries(updated);
            AppendToDisk(entry);
        }

        RaiseChanged();
    }

    public void ClearAll()
    {
        lock (gate)
        {
            SetEntries([]);
            TryDelete();
            Log.Typing.Info($"replacement history cleared");
        }

        RaiseChanged();
    }

    public void Clear(Func<ReplacementHistoryEntry, bool> shouldRemove)
    {
        lock (gate)
        {
            var remaining = entries.Where(e => !shouldRemove(e)).ToList();
            if (remaining.Count == entries.Count)
            {
                return;
            }

            SetEntries(remaining);
            RewriteDisk(remaining);
        }

        RaiseChanged();
    }

    /// <summary>Mac <c>pruneByRetentionAsync</c>, synchronous.</summary>
    public void PruneByRetention()
    {
        lock (gate)
        {
            PruneLocked();
        }

        RaiseChanged();
    }

    /// <summary>Every entry straight from disk, newest first, bypassing the in-memory cache.</summary>
    public IReadOnlyList<ReplacementHistoryEntry> LoadEntriesSync()
    {
        lock (gate)
        {
            return LoadEntriesFromDisk(null);
        }
    }

    /// <summary>Mac <c>entries(filter:since:)</c>.</summary>
    public IReadOnlyList<ReplacementHistoryEntry> EntriesWhere(ReplacementHistoryKind? kind = null, DateTimeOffset? since = null) =>
        [.. Entries.Where(e => (kind is null || e.Kind == kind) && (since is null || e.Timestamp >= since))];

    private void SetEntries(IReadOnlyList<ReplacementHistoryEntry> value)
    {
        entries = value;
        personalModel?.ReplaceHistory(value);
    }

    private void RaiseChanged() => Changed?.Invoke();

    private void AppendToDisk(ReplacementHistoryEntry entry)
    {
        try
        {
            Directory.CreateDirectory(directory);
            File.AppendAllText(FilePath, entry.ToJsonLine() + "\n", Utf8);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Typing.Warning($"replacement history append failed error={Log.Error(exception)}");
        }
    }

    private void RewriteDisk(List<ReplacementHistoryEntry> remaining)
    {
        try
        {
            if (remaining.Count == 0)
            {
                TryDelete();
                return;
            }

            var builder = new StringBuilder();
            foreach (var entry in remaining)
            {
                builder.Append(entry.ToJsonLine()).Append('\n');
            }

            WriteAtomically(builder.ToString());
            Log.Typing.Info($"replacement history rewritten entries={remaining.Count}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Typing.Warning($"replacement history rewrite failed error={Log.Error(exception)}");
        }
    }

    private List<ReplacementHistoryEntry> LoadEntriesFromDisk(int? limit)
    {
        if (ReadLines() is not { } lines)
        {
            return [];
        }

        var result = lines.Select(ReplacementHistoryEntry.FromJsonLine).OfType<ReplacementHistoryEntry>()
            .OrderByDescending(e => e.Timestamp)
            .ToList();
        if (limit is { } cap && result.Count > cap)
        {
            result = result.Take(Math.Max(0, cap)).ToList();
        }

        return result;
    }

    private void PruneLocked()
    {
        if (!File.Exists(FilePath))
        {
            return;
        }

        var cutoff = Retention.TimeInterval() is { } interval ? clock.UtcNow - interval : (DateTimeOffset?)null;
        long size;
        try
        {
            size = new FileInfo(FilePath).Length;
        }
        catch (IOException)
        {
            size = 0;
        }

        if (cutoff is null && size < FileSizeCap)
        {
            return;
        }

        if (ReadLines() is not { } lines)
        {
            return;
        }

        var kept = new List<(string Line, ReplacementHistoryEntry Entry)>();
        foreach (var line in lines)
        {
            if (ReplacementHistoryEntry.FromJsonLine(line) is not { } entry)
            {
                continue;
            }

            if (cutoff is { } date && entry.Timestamp < date)
            {
                continue;
            }

            kept.Add((line, entry));
        }

        if (size > FileSizeCap)
        {
            var target = FileSizeCap / 2;
            long totalBytes = 0;
            var trimmed = new List<(string Line, ReplacementHistoryEntry Entry)>();
            for (var i = kept.Count - 1; i >= 0; i--)
            {
                totalBytes += Utf8.GetByteCount(kept[i].Line) + 1;
                if (totalBytes > target)
                {
                    break;
                }

                trimmed.Add(kept[i]);
            }

            trimmed.Reverse();
            kept = trimmed;
        }

        var content = kept.Count == 0 ? string.Empty : string.Join("\n", kept.Select(k => k.Line)) + "\n";
        try
        {
            WriteAtomically(content);
            SetEntries([.. kept.Select(k => k.Entry).OrderByDescending(e => e.Timestamp)]);
            Log.Typing.Info($"replacement history pruned kept={kept.Count}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Typing.Warning($"replacement history prune failed error={Log.Error(exception)}");
        }
    }

    private string[]? ReadLines()
    {
        try
        {
            return File.Exists(FilePath)
                ? File.ReadAllText(FilePath, Utf8).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void WriteAtomically(string content)
    {
        Directory.CreateDirectory(directory);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, content, Utf8);
        File.Move(tmp, FilePath, overwrite: true);
    }

    private void TryDelete()
    {
        try
        {
            File.Delete(FilePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Typing.Warning($"replacement history delete failed error={Log.Error(exception)}");
        }
    }

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
}
