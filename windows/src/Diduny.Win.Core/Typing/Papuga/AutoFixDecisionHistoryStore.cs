using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Typing.Papuga;

// Port of: AutoFixDecisionRecording (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixDecisionHistoryStore.swift)
public interface IAutoFixDecisionRecording
{
    void Record(AutoFixDecisionObservation entry);
}

// Port of: AutoFixDecisionHistoryStore (Packages/PapugaKit/Sources/PapugaKit/Engine/AutoFixDecisionHistoryStore.swift)
/// <summary>
/// The decision log: reviewable signals go to <c>auto-fix-decisions.jsonl</c> (newest 5000 in memory; the file is
/// cut to the newest half when it passes 50 MB), every other decision only bumps a per-day count without text in
/// <c>auto-fix-decision-aggregates.json</c> (at most 3000 rows and 5 MB). Blocklist decisions are never written.
/// Retention runs on bootstrap and, as on the Mac, on a record when 6 h passed since the last prune (no timer).
/// Windows: the Mac's utility I/O queue and main-thread snapshot merging become synchronous I/O under one lock on the
/// caller's thread (the typing worker), so the in-flight snapshot bookkeeping is not needed.
/// </summary>
public sealed class AutoFixDecisionHistoryStore : IAutoFixDecisionRecording
{
    public const string DecisionsFileName = "auto-fix-decisions.jsonl";
    public const string AggregatesFileName = "auto-fix-decision-aggregates.json";

    private const int MemoryCap = 5000;
    private const long FileSizeCap = 50L * 1024 * 1024;
    private static readonly TimeSpan RetentionPruneInterval = TimeSpan.FromHours(6);
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions WriteOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly object gate = new();
    private readonly IWallClock clock;
    private readonly int aggregateMemoryCap;
    private readonly long aggregateFileSizeCap;
    private List<AutoFixDecisionObservation> entries = [];
    private List<AutoFixDecisionAggregate> aggregates = [];
    private DateTimeOffset? lastRetentionPruneAt;

    /// <param name="directory">The host passes <c>%LOCALAPPDATA%\Diduny\Typing\</c>.</param>
    public AutoFixDecisionHistoryStore(
        string directory,
        IWallClock clock,
        bool isEnabled = true,
        ReplacementHistoryRetention retention = ReplacementHistoryRetention.OneMonth)
        : this(Path.Combine(directory, DecisionsFileName), Path.Combine(directory, AggregatesFileName), clock)
    {
        IsEnabled = isEnabled;
        Retention = retention;
    }

    /// <summary>Mac <c>init(testFileURL:testAggregateFileURL:aggregateMemoryCap:aggregateFileSizeCap:)</c>.</summary>
    internal AutoFixDecisionHistoryStore(
        string decisionsFilePath,
        string? aggregatesFilePath,
        IWallClock clock,
        int aggregateMemoryCap = 3000,
        long aggregateFileSizeCap = 5L * 1024 * 1024)
    {
        FilePath = decisionsFilePath;
        AggregateFilePath = aggregatesFilePath
            ?? Path.Combine(Path.GetDirectoryName(decisionsFilePath) ?? string.Empty, "decision-aggregates.json");
        this.clock = clock;
        this.aggregateMemoryCap = aggregateMemoryCap;
        this.aggregateFileSizeCap = aggregateFileSizeCap;
    }

    public event Action? Changed;

    public string FilePath { get; }

    public string AggregateFilePath { get; }

    /// <summary>Mac setting <c>replacementHistoryEnabled</c>. Read on every <see cref="Record"/>.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>Mac setting <c>replacementHistoryRetention</c>. Read on every prune.</summary>
    public ReplacementHistoryRetention Retention { get; set; } = ReplacementHistoryRetention.OneMonth;

    /// <summary>Reviewable signals, newest first.</summary>
    public IReadOnlyList<AutoFixDecisionObservation> Entries
    {
        get
        {
            lock (gate)
            {
                return [.. entries];
            }
        }
    }

    /// <summary>Per-day counts, newest day first.</summary>
    public IReadOnlyList<AutoFixDecisionAggregate> Aggregates
    {
        get
        {
            lock (gate)
            {
                return [.. aggregates.Select(a => a with { })];
            }
        }
    }

    /// <summary>Prunes the files (retention forced) and loads them into memory.</summary>
    public void Bootstrap()
    {
        lock (gate)
        {
            LoadPrunedLocked();
            Log.Typing.Info($"decision history bootstrapped entries={entries.Count}");
        }

        Changed?.Invoke();
    }

    public void Record(AutoFixDecisionObservation entry)
    {
        lock (gate)
        {
            if (!IsEnabled || entry.Reason == AutoFixSkipReason.Blocklist.RawValue())
            {
                return;
            }

            if (!entry.IsReviewableSignal)
            {
                RecordAggregateLocked(AutoFixDecisionAggregate.From(entry));
            }
            else
            {
                InsertIntoMemory(entry);
                AppendToDisk(entry);
            }
        }

        Changed?.Invoke();
    }

    public void ClearAll()
    {
        lock (gate)
        {
            entries = [];
            aggregates = [];
            TryDelete(FilePath);
            TryDelete(AggregateFilePath);
            Log.Typing.Info($"decision history cleared");
        }

        Changed?.Invoke();
    }

    public void Clear(Func<AutoFixDecisionObservation, bool> shouldRemove, Func<AutoFixDecisionAggregate, bool>? shouldRemoveAggregate = null)
    {
        lock (gate)
        {
            entries = [.. entries.Where(e => !shouldRemove(e))];
            if (shouldRemoveAggregate is not null)
            {
                aggregates.RemoveAll(a => shouldRemoveAggregate(a));
            }

            RewriteDisk([.. LoadAllEntries().Where(e => !shouldRemove(e))]);
            if (shouldRemoveAggregate is not null)
            {
                RewriteAggregates([.. LoadAggregates().Where(a => !shouldRemoveAggregate(a))]);
            }
        }

        Changed?.Invoke();
    }

    /// <summary>Mac <c>pruneByRetentionAsync</c>, synchronous.</summary>
    public void PruneByRetention()
    {
        lock (gate)
        {
            LoadPrunedLocked();
        }

        Changed?.Invoke();
    }

    /// <summary>Every stored signal straight from disk, newest first.</summary>
    public IReadOnlyList<AutoFixDecisionObservation> LoadEntriesSync()
    {
        lock (gate)
        {
            return LoadAllEntries();
        }
    }

    internal static List<AutoFixDecisionObservation> ReadEntries(string path)
    {
        string text;
        try
        {
            if (!File.Exists(path))
            {
                return [];
            }

            text = File.ReadAllText(path, Utf8);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        var result = new List<AutoFixDecisionObservation>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                if (AutoFixDecisionObservation.FromJson(JsonNode.Parse(line)) is { } entry)
                {
                    result.Add(entry);
                }
            }
            catch (JsonException)
            {
                // Mac: `try? decode` skips a bad line.
            }
        }

        return [.. result.OrderByDescending(e => e.Timestamp)];
    }

    internal static string EncodeLine(AutoFixDecisionObservation entry) => entry.ToJson().ToJsonString(WriteOptions);

    private List<AutoFixDecisionObservation> LoadAllEntries() => ReadEntries(FilePath);

    private void LoadPrunedLocked()
    {
        var pruned = PruneDisk(forceRetention: true);
        entries = pruned?.Entries ?? LoadAllEntries();
        EnforceMemoryCap();
        aggregates = BoundedAggregates(pruned?.Aggregates ?? LoadAggregates());
    }

    private void InsertIntoMemory(AutoFixDecisionObservation entry)
    {
        var index = entries.FindIndex(e => e.Timestamp <= entry.Timestamp);
        entries.Insert(index < 0 ? entries.Count : index, entry);
        EnforceMemoryCap();
    }

    private void EnforceMemoryCap()
    {
        if (entries.Count > MemoryCap)
        {
            entries.RemoveRange(MemoryCap, entries.Count - MemoryCap);
        }
    }

    private void RecordAggregateLocked(AutoFixDecisionAggregate aggregate)
    {
        aggregates = BoundedAggregates(Merge(aggregates, aggregate));
        RewriteAggregates(Merge(LoadAggregates(), aggregate));
    }

    private static List<AutoFixDecisionAggregate> Merge(List<AutoFixDecisionAggregate> list, AutoFixDecisionAggregate aggregate)
    {
        var index = list.FindIndex(a => a.Id == aggregate.Id);
        if (index >= 0)
        {
            list[index] = list[index] with { Count = list[index].Count + aggregate.Count };
        }
        else
        {
            list.Add(aggregate with { });
        }

        return list;
    }

    private void AppendToDisk(AutoFixDecisionObservation entry)
    {
        try
        {
            CreateDirectoryFor(FilePath);
            File.AppendAllText(FilePath, EncodeLine(entry) + "\n", Utf8);
            if (PruneDisk(forceRetention: false) is { } retained)
            {
                entries = retained.Entries;
                EnforceMemoryCap();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Typing.Warning($"decision history append failed error={Log.Error(exception)}");
        }
    }

    /// <summary>Writes the entries oldest first; an empty list deletes the file.</summary>
    private void RewriteDisk(List<AutoFixDecisionObservation> newestFirst)
    {
        try
        {
            if (newestFirst.Count == 0)
            {
                TryDelete(FilePath);
                return;
            }

            var builder = new StringBuilder();
            for (var i = newestFirst.Count - 1; i >= 0; i--)
            {
                builder.Append(EncodeLine(newestFirst[i])).Append('\n');
            }

            WriteAtomically(FilePath, builder.ToString());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Typing.Warning($"decision history rewrite failed error={Log.Error(exception)}");
        }
    }

    private List<AutoFixDecisionAggregate> LoadAggregates()
    {
        try
        {
            if (!File.Exists(AggregateFilePath) || JsonNode.Parse(File.ReadAllText(AggregateFilePath, Utf8)) is not JsonArray array)
            {
                return [];
            }

            var result = new List<AutoFixDecisionAggregate>(array.Count);
            foreach (var node in array)
            {
                // Mac: one bad row fails the whole decode, which reads as [].
                if (AutoFixDecisionAggregate.FromJson(node) is not { } aggregate)
                {
                    return [];
                }

                result.Add(aggregate);
            }

            return result;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private void RewriteAggregates(List<AutoFixDecisionAggregate> list)
    {
        try
        {
            var bounded = BoundedAggregates(list);
            if (bounded.Count == 0)
            {
                TryDelete(AggregateFilePath);
                return;
            }

            WriteAtomically(AggregateFilePath, EncodeAggregates(bounded));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Typing.Warning($"decision aggregate rewrite failed error={Log.Error(exception)}");
        }
    }

    private static string EncodeAggregates(IEnumerable<AutoFixDecisionAggregate> list) =>
        new JsonArray([.. list.Select(a => (JsonNode)a.ToJson())]).ToJsonString(WriteOptions);

    private static int ByteCount(IEnumerable<AutoFixDecisionAggregate> list) => Utf8.GetByteCount(EncodeAggregates(list));

    /// <summary>Newest day first (then id), at most the row cap, then as many as fit the byte cap.</summary>
    private List<AutoFixDecisionAggregate> BoundedAggregates(List<AutoFixDecisionAggregate> list, long? targetBytes = null)
    {
        var countBounded = list
            .OrderByDescending(a => a.Day)
            .ThenBy(a => a.Id, StringComparer.Ordinal)
            .Take(aggregateMemoryCap)
            .ToList();
        var maximumBytes = targetBytes ?? aggregateFileSizeCap;
        if (ByteCount(countBounded) <= maximumBytes)
        {
            return countBounded;
        }

        var lowerBound = 0;
        var upperBound = countBounded.Count;
        while (lowerBound < upperBound)
        {
            var candidateCount = (lowerBound + upperBound + 1) / 2;
            if (ByteCount(countBounded.Take(candidateCount)) <= maximumBytes)
            {
                lowerBound = candidateCount;
            }
            else
            {
                upperBound = candidateCount - 1;
            }
        }

        return [.. countBounded.Take(lowerBound)];
    }

    private sealed record PruneResult(List<AutoFixDecisionObservation> Entries, List<AutoFixDecisionAggregate> Aggregates);

    private PruneResult? PruneDisk(bool forceRetention)
    {
        if (!File.Exists(FilePath) && !File.Exists(AggregateFilePath))
        {
            return null;
        }

        var now = clock.UtcNow;
        var cutoff = Retention.TimeInterval() is { } interval ? now - interval : (DateTimeOffset?)null;
        var retentionIsDue = cutoff is not null
            && (forceRetention || lastRetentionPruneAt is not { } last || now - last >= RetentionPruneInterval);
        var decisionFileSize = FileSize(FilePath);
        var aggregateFileSize = FileSize(AggregateFilePath);
        var fileCapExceeded = decisionFileSize > FileSizeCap;
        var aggregateFileCapExceeded = aggregateFileSize > aggregateFileSizeCap;
        var aggregateCountCapExceeded = LoadAggregates().Count > aggregateMemoryCap;
        if (!(retentionIsDue || fileCapExceeded || aggregateFileCapExceeded || aggregateCountCapExceeded || (forceRetention && cutoff is null)))
        {
            return null;
        }

        var allEntries = LoadAllEntries();
        var kept = cutoff is { } date ? allEntries.Where(e => e.Timestamp >= date).ToList() : [.. allEntries];
        if (fileCapExceeded)
        {
            var targetBytes = FileSizeCap / 2;
            long retainedBytes = 0;
            kept = [.. kept.TakeWhile(entry =>
            {
                var nextSize = Utf8.GetByteCount(EncodeLine(entry)) + 1;
                if (retainedBytes + nextSize > targetBytes)
                {
                    return false;
                }

                retainedBytes += nextSize;
                return true;
            })];
        }

        var allAggregates = LoadAggregates();
        var retentionBoundedAggregates = cutoff is { } cut
            ? allAggregates.Where(a => a.Day >= StartOfLocalDay(cut)).ToList()
            : allAggregates;
        var keptAggregates = BoundedAggregates(retentionBoundedAggregates, aggregateFileCapExceeded ? aggregateFileSizeCap / 2 : null);
        if (kept.Count != allEntries.Count || fileCapExceeded)
        {
            RewriteDisk(kept);
        }

        if (!keptAggregates.SequenceEqual(allAggregates) || aggregateFileCapExceeded || aggregateCountCapExceeded)
        {
            RewriteAggregates(keptAggregates);
        }

        lastRetentionPruneAt = now;
        Log.Typing.Info($"decision history pruned kept={kept.Count} aggregates={keptAggregates.Count}");
        return new PruneResult(kept, keptAggregates);
    }

    private static DateTimeOffset StartOfLocalDay(DateTimeOffset date)
    {
        var local = TimeZoneInfo.ConvertTime(date, TimeZoneInfo.Local);
        var start = new DateTime(local.Year, local.Month, local.Day, 0, 0, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(start, TimeZoneInfo.Local.GetUtcOffset(start));
    }

    private static long FileSize(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    private static void CreateDirectoryFor(string path)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
        }
    }

    private static void WriteAtomically(string path, string content)
    {
        CreateDirectoryFor(path);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content, Utf8);
        File.Move(tmp, path, overwrite: true);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Typing.Warning($"decision history delete failed error={Log.Error(exception)}");
        }
    }
}
