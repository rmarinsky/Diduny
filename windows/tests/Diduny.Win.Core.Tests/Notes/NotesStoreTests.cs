using Diduny.Win.Core.Notes;

namespace Diduny.Win.Core.Tests.Notes;

// Port of: NotesStoreTests (DidunyTests/NotesStoreTests.swift), 4 tests.
public sealed class NotesStoreTests
{
    [Fact]
    public void Failed_save_throws_and_keeps_notes()
    {
        using var dir = new NotesFolder();
        var store = new NotesStore(dir.Path);
        store.Save(NotesFixtures.Note());
        // A folder where the file should be makes the write fail.
        var file = Path.Combine(dir.Path, "notes.json");
        File.Delete(file);
        Directory.CreateDirectory(file);
        Assert.ThrowsAny<Exception>(() => store.Save(NotesFixtures.Note()));
        Assert.Single(store.Notes);
        Assert.Equal(NotesStoreErrorKind.SaveFailed, store.LastError?.Kind);
    }

    [Fact]
    public void Unreadable_file_is_moved_aside_not_overwritten()
    {
        using var dir = new NotesFolder();
        File.WriteAllText(Path.Combine(dir.Path, "notes.json"), "not json");
        var store = new NotesStore(dir.Path);
        Assert.Empty(store.Notes);
        Assert.Contains(Directory.GetFiles(dir.Path), f => Path.GetFileName(f).StartsWith("notes.unreadable-", StringComparison.Ordinal));
    }

    [Fact]
    public void Prune_keeps_notes_of_listed_recordings()
    {
        using var dir = new NotesFolder();
        var store = new NotesStore(dir.Path);
        var kept = Guid.NewGuid();
        store.Save(NotesFixtures.Note(kept));
        store.Save(NotesFixtures.Note());
        store.Prune(new HashSet<Guid> { kept });
        Assert.Equal([kept], store.Notes.Select(n => n.RecordingId));
    }

    [Fact]
    public void Toml_string_escapes_quotes() =>
        Assert.Equal("\"a\\\"b\\\\c\"", NotesCli.TomlString("a\"b\\c"));

    // Windows additions.
    [Fact]
    public void Notes_round_trip_in_the_Mac_json_format()
    {
        using var dir = new NotesFolder();
        var store = new NotesStore(dir.Path);
        var note = NotesFixtures.Note() with
        {
            CreatedAt = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
            ActionItems = [new NoteActionItem { Task = "Ship", Done = true }],
            Additions = [new NoteAddition { Text = "x", AddedAt = DateTimeOffset.UnixEpoch, Author = "Claude" }],
        };
        store.Save(note);
        var json = File.ReadAllText(Path.Combine(dir.Path, "notes.json"));
        Assert.Contains("\"createdAt\":\"2026-01-02T03:04:05Z\"", json, StringComparison.Ordinal);
        Assert.Contains("\"recordingID\":\"" + note.RecordingId.ToString().ToUpperInvariant() + "\"", json, StringComparison.Ordinal);
        Assert.Contains("\"template\":\"meeting\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("transcriptProcessedAt", json, StringComparison.Ordinal);
        var reloaded = new NotesStore(dir.Path).NoteFor(note.RecordingId)!;
        Assert.Equal(note, reloaded);
        Assert.True(reloaded.ActionItems[0].Done);
        Assert.Equal("Claude", reloaded.Additions![0].Author);
    }

    [Fact]
    public void Set_done_and_delete_are_saved()
    {
        using var dir = new NotesFolder();
        var store = new NotesStore(dir.Path);
        var note = NotesFixtures.Note() with { ActionItems = [new NoteActionItem { Task = "Ship" }] };
        store.Save(note);
        store.SetDone(true, note.ActionItems[0].Id, note.Id);
        Assert.True(new NotesStore(dir.Path).NoteFor(note.RecordingId)!.ActionItems[0].Done);
        store.Delete(note.RecordingId);
        Assert.Empty(new NotesStore(dir.Path).Notes);
    }
}
