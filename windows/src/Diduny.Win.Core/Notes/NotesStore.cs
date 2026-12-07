using System.Text.Json;
using Diduny.Win.Core.Logging;

namespace Diduny.Win.Core.Notes;

// Port of: NotesStore (Diduny/Core/Notes/NotesService.swift). Spec 12 section 11.1.
/// <summary>
/// Notes in <c>notes.json</c> in the channel's app data folder. At most one note per recording. Writes are atomic
/// (temp file, then replace). An unreadable file is moved aside as <c>notes.unreadable-&lt;epoch&gt;.json</c>; when that
/// fails the store is read-only. Call on the UI thread.
/// </summary>
public sealed class NotesStore
{
    private readonly string filePath;
    private List<RecordingNote> notes = [];

    /// <summary>False when notes.json exists but could not be read or moved aside: saving would replace notes still on disk.</summary>
    private readonly bool isWritable = true;

    public NotesStore(string directory, TimeProvider? clock = null)
    {
        filePath = Path.Combine(directory, "notes.json");
        if (!File.Exists(filePath))
        {
            return;
        }

        try
        {
            notes = JsonSerializer.Deserialize<List<RecordingNote>>(File.ReadAllText(filePath), NotesJson.Options) ?? [];
            return;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException)
        {
            Log.App.Warning($"notes unreadable {Log.Error(ex)}");
        }

        // Keep an unreadable file (for example from a newer build) instead of overwriting it.
        var epoch = (clock ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();
        try
        {
            File.Move(filePath, Path.Combine(directory, $"notes.unreadable-{epoch}.json"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            isWritable = false;
            LastError = new NotesStoreError(NotesStoreErrorKind.Unreadable, null);
        }
    }

    /// <summary>A save, delete or checkbox change; any thread that changed it.</summary>
    public event Action? Changed;

    public IReadOnlyList<RecordingNote> Notes => notes;

    /// <summary>Shown under the notes when a change could not be saved.</summary>
    public NotesStoreError? LastError { get; private set; }

    public RecordingNote? NoteFor(Guid recordingId) => notes.FirstOrDefault(n => n.RecordingId == recordingId);

    /// <summary>Throws when the file could not be written; the notes in memory stay as they were.</summary>
    public void Save(RecordingNote note)
    {
        var next = notes.Where(n => n.RecordingId != note.RecordingId).ToList();
        next.Add(note);
        Commit(next);
    }

    /// <summary>Adds a block to the end of a recording's notes; nothing the model wrote changes.</summary>
    public void Append(NoteAddition addition, Guid recordingId)
    {
        var index = notes.FindIndex(n => n.RecordingId == recordingId);
        if (index < 0)
        {
            throw new NotesException(NotesErrorKind.NoTranscript);
        }

        var next = notes.ToList();
        next[index] = next[index] with { Additions = [.. next[index].Additions ?? [], addition] };
        Commit(next);
    }

    public void Delete(Guid recordingId) => Commit(notes.Where(n => n.RecordingId != recordingId).ToList());

    /// <summary>The checkbox snaps back on a failed write; <see cref="LastError"/> says why.</summary>
    public void SetDone(bool done, Guid item, Guid noteId)
    {
        var noteIndex = notes.FindIndex(n => n.Id == noteId);
        if (noteIndex < 0)
        {
            return;
        }

        var note = notes[noteIndex];
        var itemIndex = note.ActionItems.ToList().FindIndex(a => a.Id == item);
        if (itemIndex < 0)
        {
            return;
        }

        var items = note.ActionItems.ToList();
        items[itemIndex] = items[itemIndex] with { Done = done };
        var next = notes.ToList();
        next[noteIndex] = note with { ActionItems = items };
        try
        {
            Commit(next);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>Drops notes whose recording was deleted. Callers pass only a library that loaded completely.</summary>
    public void Prune(IReadOnlySet<Guid> recordingIds)
    {
        var next = notes.Where(n => recordingIds.Contains(n.RecordingId)).ToList();
        if (next.Count != notes.Count)
        {
            try
            {
                Commit(next);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Kept for the next prune.
            }
        }
    }

    /// <summary>Writes first, then updates memory, so a failed write changes nothing.</summary>
    private void Commit(List<RecordingNote> next)
    {
        if (!isWritable)
        {
            throw new UnauthorizedAccessException("notes.json is read-only");
        }

        try
        {
            Write(next);
            LastError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastError = new NotesStoreError(NotesStoreErrorKind.SaveFailed, ex.GetType().Name);
            Log.App.Warning($"notes save failed {Log.Error(ex)}");
            throw;
        }

        notes = next;
        Changed?.Invoke();
    }

    private void Write(List<RecordingNote> next)
    {
        var directory = Path.GetDirectoryName(filePath)!;
        Directory.CreateDirectory(directory);
        var tmp = filePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(next, NotesJson.Options));
        if (File.Exists(filePath))
        {
            File.Replace(tmp, filePath, null);
        }
        else
        {
            File.Move(tmp, filePath);
        }
    }
}

public enum NotesStoreErrorKind
{
    /// <summary>"Notes could not be read, so Diduny will not change them. Restart Diduny to try again."</summary>
    Unreadable,

    /// <summary>"Diduny could not save the notes: %@"</summary>
    SaveFailed,
}

/// <param name="Detail">The exception type for SaveFailed; never a path.</param>
public sealed record NotesStoreError(NotesStoreErrorKind Kind, string? Detail);
