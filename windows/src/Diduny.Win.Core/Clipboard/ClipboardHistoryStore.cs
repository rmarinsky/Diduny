using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Clipboard;

// Port of: ClipboardHistoryStore (Diduny/Features/Clipboard/ClipboardHistoryStore.swift). Spec 10 section 15.2.
// Windows: the platform encodes images (PNG and JPEG thumbnail, WIC) before they reach the store, so the store only
// writes the given bytes; "data that is not an image" is the platform's check.
/// <summary>
/// The clipboard history on disk, in <c>&lt;app data&gt;\Clipboard</c>: <c>index.jsonl</c> (one JSON entry per line,
/// oldest first) and <c>Images\&lt;id&gt;.png</c> with <c>Images\&lt;id&gt;.thumb.jpg</c>. A new entry is appended; a
/// delete or a prune rewrites the index. Thread-safe. Entry text is never logged.
/// </summary>
public sealed class ClipboardHistoryStore
{
    /// <summary>Longest text kept for one entry, in characters; a longer copy is cut to this.</summary>
    public const int TextCharacterCap = 100_000;

    /// <summary>All image files together; over it, the oldest images go first.</summary>
    public const long DefaultImageBytesCap = 1_000_000_000;

    /// <summary>Safety cap on the number of entries; over it, the oldest go first.</summary>
    public const int EntryCap = 20000;

    /// <summary>Longest side of a thumbnail in pixels.</summary>
    public const int ThumbnailPixelSize = 320;

    private readonly object gate = new();
    private readonly long imageBytesCap;
    private volatile ClipboardEntry[] entries;

    public ClipboardHistoryStore(string directory, long imageBytesCap = DefaultImageBytesCap)
    {
        Directory = directory;
        this.imageBytesCap = imageBytesCap;
        entries = ReadIndex(IndexPath);
    }

    /// <summary>Any add, delete, prune or clear.</summary>
    public event Action? Changed;

    public string Directory { get; }

    /// <summary>Newest first. A snapshot: safe to read on any thread.</summary>
    public IReadOnlyList<ClipboardEntry> Entries => entries;

    private string IndexPath => Path.Combine(Directory, "index.jsonl");

    private string ImagesPath => Path.Combine(Directory, "Images");

    /// <summary>A text copied in an app. Null when it repeats the newest text entry.</summary>
    public ClipboardEntry? AddCopiedText(string rawText, ClipboardSourceApp app, DateTimeOffset date)
    {
        var text = Cap(rawText);
        var signature = Signature(Encoding.UTF8.GetBytes(text));
        lock (gate)
        {
            return RepeatsNewest(ClipboardEntryKind.Text, signature)
                ? null
                : Append(new ClipboardEntry
                {
                    Id = Guid.NewGuid(),
                    Date = date,
                    Kind = ClipboardEntryKind.Text,
                    AppName = app.Name,
                    BundleId = app.BundleId,
                    Text = text,
                    Signature = signature,
                });
        }
    }

    /// <summary>Files copied in an app: their paths only. Null when it repeats the newest files entry.</summary>
    public ClipboardEntry? AddFiles(IReadOnlyList<string> paths, ClipboardSourceApp app, DateTimeOffset date)
    {
        var signature = Signature(Encoding.UTF8.GetBytes(string.Join("\n", paths)));
        lock (gate)
        {
            return paths.Count == 0 || RepeatsNewest(ClipboardEntryKind.Files, signature)
                ? null
                : Append(new ClipboardEntry
                {
                    Id = Guid.NewGuid(),
                    Date = date,
                    Kind = ClipboardEntryKind.Files,
                    AppName = app.Name,
                    BundleId = app.BundleId,
                    FilePaths = [.. paths],
                    Signature = signature,
                });
        }
    }

    /// <summary>Text that Diduny delivered. Every delivery is its own entry.</summary>
    public ClipboardEntry? AddDidunyText(string rawText, ClipboardEntryOrigin origin, ClipboardSourceApp app, DateTimeOffset date)
    {
        var text = Cap(rawText);
        lock (gate)
        {
            return Append(new ClipboardEntry
            {
                Id = Guid.NewGuid(),
                Date = date,
                Kind = ClipboardEntryKind.Diduny,
                Origin = origin,
                AppName = app.Name,
                BundleId = app.BundleId,
                Text = text,
                Signature = Signature(Encoding.UTF8.GetBytes(text)),
            });
        }
    }

    /// <summary>A copied image. Writes one PNG and one thumbnail. Null when a file cannot be written or it repeats the
    /// newest image entry.</summary>
    public ClipboardEntry? AddImage(ClipboardImage image, ClipboardSourceApp app, DateTimeOffset date)
    {
        var signature = Signature(image.Png);
        lock (gate)
        {
            if (RepeatsNewest(ClipboardEntryKind.Image, signature))
            {
                return null;
            }

            var id = Guid.NewGuid();
            var name = id.ToString("D").ToUpperInvariant();
            var imageFile = name + ".png";
            var thumbnailFile = name + ".thumb.jpg";
            try
            {
                System.IO.Directory.CreateDirectory(ImagesPath);
                File.WriteAllBytes(Path.Combine(ImagesPath, imageFile), image.Png);
                if (image.ThumbnailJpeg is { } thumbnail)
                {
                    File.WriteAllBytes(Path.Combine(ImagesPath, thumbnailFile), thumbnail);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Clipboard.Error($"could not write an image {Log.Error(ex)}");
                RemoveFiles(new ClipboardEntry { Id = id, Date = date, Kind = ClipboardEntryKind.Image, Signature = signature, ImageFile = imageFile, ThumbnailFile = thumbnailFile });
                return null;
            }

            return Append(new ClipboardEntry
            {
                Id = id,
                Date = date,
                Kind = ClipboardEntryKind.Image,
                AppName = app.Name,
                BundleId = app.BundleId,
                ImageFile = imageFile,
                ThumbnailFile = image.ThumbnailJpeg is null ? null : thumbnailFile,
                PixelWidth = image.PixelWidth,
                PixelHeight = image.PixelHeight,
                ImageBytes = image.Png.LongLength,
                Signature = signature,
            });
        }
    }

    /// <summary>The full image of an entry; read only when the entry is copied back.</summary>
    public byte[]? ImageData(ClipboardEntry entry)
    {
        try
        {
            return entry.ImageFile is { } file ? File.ReadAllBytes(Path.Combine(ImagesPath, file)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public string? ThumbnailPath(ClipboardEntry entry) => entry.ThumbnailFile is { } file ? Path.Combine(ImagesPath, file) : null;

    public void Delete(Guid id)
    {
        lock (gate)
        {
            var list = entries.ToList();
            var index = list.FindIndex(e => e.Id == id);
            if (index < 0)
            {
                return;
            }

            RemoveFiles(list[index]);
            list.RemoveAt(index);
            entries = [.. list];
            RewriteIndex();
        }

        Changed?.Invoke();
    }

    /// <summary>Deletes every entry and the whole folder.</summary>
    public void Clear()
    {
        lock (gate)
        {
            entries = [];
            try
            {
                if (System.IO.Directory.Exists(Directory))
                {
                    System.IO.Directory.Delete(Directory, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Clipboard.Warning($"clear failed {Log.Error(ex)}");
            }
        }

        Log.Clipboard.Info($"history cleared");
        Changed?.Invoke();
    }

    /// <summary>Removes entries older than the retention, then the oldest images over the size cap, then the oldest
    /// entries over the entry cap. "Never" keeps what is there: nothing is deleted silently.</summary>
    public void Prune(ClipboardRetention retention, DateTimeOffset now)
    {
        if (retention == ClipboardRetention.Never)
        {
            return;
        }

        int removedCount;
        lock (gate)
        {
            var kept = entries.ToList();
            var removed = new List<ClipboardEntry>();
            if (retention.Interval() is { } interval)
            {
                var cutoff = now - interval;
                removed.AddRange(kept.Where(e => e.Date < cutoff));
                kept.RemoveAll(e => e.Date < cutoff);
            }

            var imageBytes = kept.Sum(e => e.ImageBytes ?? 0);
            while (imageBytes > imageBytesCap && kept.FindLastIndex(e => e.Kind == ClipboardEntryKind.Image) is var index and >= 0)
            {
                imageBytes -= kept[index].ImageBytes ?? 0;
                removed.Add(kept[index]);
                kept.RemoveAt(index);
            }

            if (kept.Count > EntryCap)
            {
                removed.AddRange(kept.Skip(EntryCap));
                kept.RemoveRange(EntryCap, kept.Count - EntryCap);
            }

            if (removed.Count == 0)
            {
                return;
            }

            entries = [.. kept];
            removed.ForEach(RemoveFiles);
            RewriteIndex();
            removedCount = removed.Count;
        }

        Log.Clipboard.Info($"pruned {removedCount} entries");
        Changed?.Invoke();
    }

    /// <summary>Hex SHA-256, lowercase (Swift <c>String(format: "%02x")</c>).</summary>
    public static string Signature(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    /// <summary>Swift <c>prefix(textCharacterCap)</c> counts characters (grapheme clusters).</summary>
    private static string Cap(string text)
    {
        if (text.Length <= TextCharacterCap)
        {
            return text;
        }

        var info = new StringInfo(text);
        return info.LengthInTextElements <= TextCharacterCap ? text : info.SubstringByTextElements(0, TextCharacterCap);
    }

    private bool RepeatsNewest(ClipboardEntryKind kind, string signature) =>
        entries.Length > 0 && entries[0].Kind == kind && entries[0].Signature == signature;

    private ClipboardEntry? Append(ClipboardEntry entry)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            File.AppendAllText(IndexPath, entry.ToJsonLine() + "\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Clipboard.Error($"could not write the index {Log.Error(ex)}");
            RemoveFiles(entry);
            return null;
        }

        entries = [entry, .. entries];
        Changed?.Invoke();
        return entry;
    }

    private void RewriteIndex()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            var tmp = IndexPath + ".tmp";
            File.WriteAllText(tmp, string.Concat(entries.Reverse().Select(e => e.ToJsonLine() + "\n")));
            File.Move(tmp, IndexPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Clipboard.Error($"could not rewrite the index {Log.Error(ex)}");
        }
    }

    private void RemoveFiles(ClipboardEntry entry)
    {
        foreach (var file in new[] { entry.ImageFile, entry.ThumbnailFile })
        {
            if (file is null)
            {
                continue;
            }

            try
            {
                File.Delete(Path.Combine(ImagesPath, file));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Clipboard.Warning($"could not delete an image file {Log.Error(ex)}");
            }
        }
    }

    /// <summary>A line that does not decode is skipped; the rest of the history stays.</summary>
    private static ClipboardEntry[] ReadIndex(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return [];
            }

            return File.ReadAllLines(path)
                .Where(l => l.Length > 0)
                .Select(ClipboardEntry.FromJsonLine)
                .OfType<ClipboardEntry>()
                .Reverse()
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Clipboard.Error($"could not read the index {Log.Error(ex)}");
            return [];
        }
    }
}
