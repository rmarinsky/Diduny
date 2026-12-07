using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.Clipboard;

// Port of: ClipboardPasteboard (Diduny/Features/Clipboard/ClipboardHistoryService.swift)
/// <summary>What the clipboard watcher needs from the clipboard; tests pass a fake, never the real one.</summary>
public interface IClipboardSource
{
    /// <summary><c>GetClipboardSequenceNumber</c> (the Mac <c>changeCount</c>).</summary>
    uint SequenceNumber { get; }

    ClipboardMarkers Markers();

    /// <summary>The paths of a <c>CF_HDROP</c> copy; empty when there is none.</summary>
    IReadOnlyList<string> FilePaths();

    /// <summary><c>CF_UNICODETEXT</c>, or null.</summary>
    string? Text();

    /// <summary>The image on the clipboard encoded as PNG with its thumbnail; null when there is none or it does not decode.</summary>
    ClipboardImage? Image();

    bool WriteText(string text);

    bool WritePng(byte[] png);

    bool WriteFiles(IReadOnlyList<string> paths);
}

// Port of: ClipboardHistoryService (Diduny/Features/Clipboard/ClipboardHistoryService.swift). Spec 10 section 15.1.
// Windows: no 0.35 s poll. The listener calls Poll after WM_CLIPBOARDUPDATE (coalesced for 100 ms) and every 60 s (prune).
// Poll runs off the UI thread, so the content is read outside the lock and kept only when the sequence number did not
// change and no suspension began meanwhile.
/// <summary>
/// Keeps what was copied (plain text, images and file paths) in <see cref="ClipboardHistoryStore"/>. Nothing leaves the
/// PC and entry text is never logged. Thread-safe.
/// </summary>
public sealed class ClipboardHistoryService
{
    public static readonly TimeSpan PruneInterval = TimeSpan.FromSeconds(60);

    private readonly object gate = new();
    private readonly IClipboardSource clipboard;
    private readonly SettingsStore settings;
    private readonly Func<ClipboardSourceApp> foregroundApp;
    private readonly IWallClock clock;
    private readonly Func<string, bool> fileExists;
    private uint lastSequence;
    private int suspendCount;
    private DateTimeOffset lastPrune = DateTimeOffset.MinValue;

    public ClipboardHistoryService(
        ClipboardHistoryStore store,
        IClipboardSource clipboard,
        SettingsStore settings,
        Func<ClipboardSourceApp> foregroundApp,
        IWallClock? clock = null,
        bool isActive = false,
        Func<string, bool>? fileExists = null)
    {
        Store = store;
        this.clipboard = clipboard;
        this.settings = settings;
        this.foregroundApp = foregroundApp;
        this.clock = clock ?? SystemWallClock.Instance;
        this.fileExists = fileExists ?? File.Exists;
        IsActive = isActive;
        lastSequence = clipboard.SequenceNumber;
    }

    public ClipboardHistoryStore Store { get; }

    /// <summary>False until <see cref="Start"/>: a service that was not started records nothing.</summary>
    public bool IsActive { get; private set; }

    /// <summary>Prunes and starts recording, unless "Keep the clipboard for" is "Never".</summary>
    public void Start()
    {
        IsActive = true;
        RetentionChanged();
    }

    public void Stop() => IsActive = false;

    /// <summary>Follows "Keep the clipboard for": what is on the clipboard at that moment is not recorded.</summary>
    public void RetentionChanged()
    {
        if (!IsActive || settings.ClipboardRetention == ClipboardRetention.Never)
        {
            return;
        }

        Prune();
        lock (gate)
        {
            lastSequence = clipboard.SequenceNumber;
        }
    }

    /// <summary>One check: records a new copy unless Diduny is writing the clipboard itself.</summary>
    public void Poll()
    {
        uint sequence;
        lock (gate)
        {
            sequence = clipboard.SequenceNumber;
            if (settings.ClipboardRetention == ClipboardRetention.Never)
            {
                lastSequence = sequence;
                return;
            }

            if (sequence == lastSequence)
            {
                if (clock.UtcNow - lastPrune >= PruneInterval)
                {
                    Prune();
                }

                return;
            }

            lastSequence = sequence;
            if (!IsActive || suspendCount > 0)
            {
                return;
            }
        }

        Capture(sequence);
    }

    private void Capture(uint sequence)
    {
        if (ClipboardCapturePolicy.IsMarked(clipboard.Markers()))
        {
            Log.Clipboard.Debug($"capture skipped: marked");
            return;
        }

        var app = foregroundApp();
        if (settings.ClipboardSkipPasswordManagers && ClipboardCapturePolicy.IsPasswordManager(app.BundleId))
        {
            Log.Clipboard.Debug($"capture skipped: password manager");
            return;
        }

        // Kind order: files, else text that is not blank, else an image (Keep screenshots).
        var paths = clipboard.FilePaths();
        string? text = null;
        ClipboardImage? image = null;
        if (paths.Count == 0)
        {
            text = clipboard.Text();
            if (string.IsNullOrWhiteSpace(text))
            {
                text = null;
                if (!settings.ClipboardKeepScreenshots || (image = clipboard.Image()) is null)
                {
                    return;
                }
            }
        }

        ClipboardEntry? added;
        lock (gate)
        {
            // Diduny wrote the clipboard (or the user copied again) while it was read: that read is not this copy.
            if (suspendCount > 0 || clipboard.SequenceNumber != sequence)
            {
                return;
            }

            var now = clock.UtcNow;
            added = paths.Count > 0 ? Store.AddFiles(paths, app, now)
                : text is not null ? Store.AddCopiedText(text, app, now)
                : Store.AddImage(image!, app, now);
        }

        if (added is not null)
        {
            Log.Clipboard.Info($"captured kind={added.Kind}");
            Prune();
        }
    }

    public void Prune()
    {
        var now = clock.UtcNow;
        lock (gate)
        {
            lastPrune = now;
        }

        Store.Prune(settings.ClipboardRetention, now);
    }

    /// <summary>Diduny is about to write the clipboard itself; nothing is recorded until the matching <see cref="Resume"/>.</summary>
    public void Suspend()
    {
        lock (gate)
        {
            suspendCount++;
        }
    }

    /// <summary>Takes the clipboard as it is now for seen, so the write made under suspension is never recorded.</summary>
    public void Resume()
    {
        lock (gate)
        {
            suspendCount = Math.Max(0, suspendCount - 1);
            lastSequence = clipboard.SequenceNumber;
        }
    }

    /// <summary>Runs a clipboard write of Diduny's own, which the watcher must not record as a copy.</summary>
    public T WithoutCapture<T>(Func<T> write)
    {
        Suspend();
        try
        {
            return write();
        }
        finally
        {
            Resume();
        }
    }

    /// <summary>One entry for text Diduny delivered ("Dictated into &lt;app&gt;"). <paramref name="pasted"/> false: the
    /// text was only copied, so no app is named.</summary>
    public void RecordDelivery(string text, ClipboardEntryOrigin origin, bool pasted)
    {
        if (!IsActive || settings.ClipboardRetention == ClipboardRetention.Never || !settings.ClipboardKeepDidunyPastes || text.Length == 0)
        {
            return;
        }

        Store.AddDidunyText(text, origin, pasted ? foregroundApp() : ClipboardSourceApp.Unknown, clock.UtcNow);
        Log.Clipboard.Info($"delivery recorded origin={origin} pasted={pasted}");
        Prune();
    }

    /// <summary>Puts an entry back on the clipboard: the full text, the full image or the files that still exist. Adds
    /// no entry and no exclusion formats (the user chose it).</summary>
    public bool CopyToClipboard(ClipboardEntry entry) => WithoutCapture(() =>
    {
        switch (entry.Kind)
        {
            case ClipboardEntryKind.Files:
                var paths = (entry.FilePaths ?? []).Where(fileExists).ToList();
                return paths.Count > 0 && clipboard.WriteFiles(paths);
            case ClipboardEntryKind.Image:
                return Store.ImageData(entry) is { } png && clipboard.WritePng(png);
            default:
                return entry.Text is { } text && clipboard.WriteText(text);
        }
    });
}
