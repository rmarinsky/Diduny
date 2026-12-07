using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Clipboard;

// Port of: HistoryPaletteModel (Diduny/Features/HistoryPalette/HistoryPaletteModel.swift). Spec 10 section 16.1.
/// <summary>The clipboard history window: search, the selected row and what a pick does. Call on the UI thread.</summary>
public sealed class HistoryPaletteModel(ClipboardHistoryService service, SettingsStore settings, ClipboardRowText rows)
{
    private string query = string.Empty;
    private Guid? selectedId;

    /// <summary>Called after a picked entry is on the clipboard: the window closes and pastes.</summary>
    public Action Picked { get; set; } = () => { };

    /// <summary>A new search starts from the first row.</summary>
    public string Query
    {
        get => query;
        set
        {
            query = value;
            selectedId = null;
        }
    }

    /// <summary>"Keep the clipboard for" is "Never": nothing new is kept.</summary>
    public bool IsOff => settings.ClipboardRetention == ClipboardRetention.Never;

    /// <summary>Rows in sight at once; the rest scrolls.</summary>
    public int VisibleRows => Math.Max(1, settings.ClipboardMenuVisibleRows);

    /// <summary>Newest first; the search reads the text and the source line.</summary>
    public IReadOnlyList<ClipboardEntry> Entries
    {
        get
        {
            var needle = query.Trim().ToLowerInvariant();
            var all = service.Store.Entries;
            return needle.Length == 0 ? all : all.Where(e => rows.SearchText(e).Contains(needle, StringComparison.Ordinal)).ToList();
        }
    }

    /// <summary>The selected row; the first one until Up or Down moves it.</summary>
    public ClipboardEntry? Selected
    {
        get
        {
            var entries = Entries;
            return entries.FirstOrDefault(e => e.Id == selectedId) ?? (entries.Count > 0 ? entries[0] : null);
        }
    }

    public string? ThumbnailPath(ClipboardEntry entry) => service.Store.ThumbnailPath(entry);

    /// <summary>Down is +1, Up is -1; stops at both ends.</summary>
    public void MoveSelection(int delta)
    {
        var entries = Entries;
        if (entries.Count == 0)
        {
            return;
        }

        var index = Math.Max(0, entries.ToList().FindIndex(e => e.Id == selectedId));
        selectedId = entries[Math.Clamp(index + delta, 0, entries.Count - 1)].Id;
    }

    /// <summary>Enter: the selected row.</summary>
    public void PickSelected()
    {
        if (Selected is { } selected)
        {
            Pick(selected);
        }
    }

    /// <summary>Puts the entry on the clipboard, adding no entry. Files that are all gone: nothing happens.</summary>
    public void Pick(ClipboardEntry entry)
    {
        if (service.CopyToClipboard(entry))
        {
            Picked();
        }
    }
}
