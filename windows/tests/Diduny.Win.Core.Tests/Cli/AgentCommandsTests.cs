using Diduny.Win.Cli;
using Diduny.Win.Core.Agents;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Library.Search;
using Diduny.Win.Core.Notes;
using Diduny.Win.Core.Tests.Library;
using Diduny.Win.Core.Vocabulary;

namespace Diduny.Win.Core.Tests.Cli;

// Port of: AgentCommandsTests (DidunyTests/AgentCommandsTests.swift), 13 tests. Changes `diduny` asks for,
// applied by the app; project, tags and people on recordings.
public sealed class AgentCommandsTests : LibraryTestBase
{
    private RecordingsLibraryStorage Storage { get; }

    private NotesStore NotesStore { get; }

    private Guid Id { get; }

    public AgentCommandsTests()
    {
        Storage = MakeStorage();
        NotesStore = new NotesStore(Root);
        Id = Storage.SaveRecording("RIFF....WAVEfmt "u8.ToArray(), new NewRecording { Type = RecordingType.Meeting, DurationSeconds = 42 }, forceSave: true)
            ?? throw new InvalidOperationException("not saved");
    }

    private static RecordingNote Note(Guid recordingId) => new()
    {
        Id = Guid.NewGuid(),
        RecordingId = recordingId,
        CreatedAt = DateTimeOffset.UtcNow,
        Writer = "test",
        Template = NotesTemplate.Meeting,
        Summary = "We agreed.",
        Decisions = [],
        ActionItems = [],
        OpenQuestions = [],
    };

    private AgentCommandCenter Center(
        Func<Guid, string?, bool>? retranscribed = null,
        bool modelReady = true,
        Func<string, VocabularyAcceptResult>? acceptWord = null) => new(new AgentCommandDependencies
        {
            Directory = Root,
            Recordings = () => Storage.Recordings,
            UpdateOrganization = (id, change) => Task.FromResult(Storage.UpdateOrganization(id, change)),
            NoteFor = NotesStore.NoteFor,
            AppendNote = NotesStore.Append,
            HasPlayableAudio = r => r.HasAttachedAudio,
            Retranscribe = retranscribed ?? ((_, _) => true),
            WhisperModelReady = _ => modelReady,
            AcceptWord = acceptWord ?? (_ => VocabularyAcceptResult.Empty),
            Now = () => DateTimeOffset.FromUnixTimeSeconds(100),
        });

    private Recording Row() => Storage.Recordings.Single(r => r.Id == Id);

    private static string FileName(Guid id) => id.ToString("D").ToUpperInvariant() + ".json";

    [Fact]
    public async Task Adding_to_notes_appends_a_block_marked_as_claudes_and_keeps_the_rest()
    {
        NotesStore.Save(Note(Id));
        var result = await Center().ApplyAsync(new AgentCommand { Action = AgentAction.AddToNotes, RecordingId = Id, Values = ["Follow up with Olena."] });
        Assert.True(result.Ok);
        var saved = NotesStore.NoteFor(Id)!;
        Assert.Equal("We agreed.", saved.Summary);
        Assert.Equal(["Follow up with Olena."], saved.Additions!.Select(a => a.Text));
        Assert.Equal("Claude", saved.Additions![0].Author);
        Assert.Contains("Follow up with Olena.", saved.Markdown(k => k, d => d.ToString("O")), StringComparison.Ordinal);
        // Kept on disk for the next launch.
        Assert.Single(new NotesStore(Root).NoteFor(Id)!.Additions!);
    }

    [Fact]
    public async Task Adding_to_notes_of_a_recording_without_notes_is_refused()
    {
        var result = await Center().ApplyAsync(new AgentCommand { Action = AgentAction.AddToNotes, RecordingId = Id, Values = ["text"] });
        Assert.False(result.Ok);
        Assert.Null(NotesStore.NoteFor(Id));
    }

    [Fact]
    public async Task Unknown_recording_is_refused() =>
        Assert.False((await Center().ApplyAsync(new AgentCommand { Action = AgentAction.AddTags, RecordingId = Guid.NewGuid(), Values = ["x"] })).Ok);

    [Fact]
    public async Task Tags_project_and_people_are_cleaned_and_saved()
    {
        var center = Center();
        Assert.True((await center.ApplyAsync(new AgentCommand { Action = AgentAction.AddTags, RecordingId = Id, Values = ["hiring", " Hiring ", "q4"] })).Ok);
        Assert.True((await center.ApplyAsync(new AgentCommand { Action = AgentAction.RemoveTags, RecordingId = Id, Values = ["Q4"] })).Ok);
        Assert.True((await center.ApplyAsync(new AgentCommand { Action = AgentAction.SetProject, RecordingId = Id, Values = ["Diduny"] })).Ok);
        Assert.True((await center.ApplyAsync(new AgentCommand { Action = AgentAction.AddPeople, RecordingId = Id, Values = ["Olena Petrenko"] })).Ok);

        var recording = MakeStorage().Recordings.Single(r => r.Id == Id);
        Assert.Equal(["hiring"], recording.Tags);
        Assert.Equal("Diduny", recording.Project);
        Assert.Equal(["Olena Petrenko"], recording.People);
        Assert.True(RecordingFacts.Involves(recording, "olena"));
        Assert.True(RecordingsSearch.MatchesSearch(recording, "diduny", "Meeting"));

        Assert.True((await center.ApplyAsync(new AgentCommand { Action = AgentAction.SetProject, RecordingId = Id, Values = [] })).Ok);
        Assert.Null(Row().Project);
    }

    [Fact]
    public async Task Retranscribe_goes_to_whisper_with_the_model_asked()
    {
        (Guid Id, string? Model)? asked = null;
        // The fixture's audio file is attached, so the audio check passes.
        var result = await Center(retranscribed: (id, model) =>
        {
            asked = (id, model);
            return true;
        }).ApplyAsync(new AgentCommand { Action = AgentAction.Retranscribe, RecordingId = Id, Model = "large-v3-turbo" });
        Assert.True(result.Ok);
        Assert.Equal(Id, asked?.Id);
        Assert.Equal("large-v3-turbo", asked?.Model);
    }

    [Fact]
    public async Task Inbox_command_is_applied_answered_and_removed()
    {
        var center = Center();
        center.CreateFolders();
        var command = new AgentCommand { Action = AgentAction.AddTags, RecordingId = Id, Values = ["design"] };
        var file = Path.Combine(center.InboxPath, FileName(command.Id));
        File.WriteAllBytes(file, AgentCommandProtocol.Encode(command));
        var partial = Path.Combine(center.InboxPath, Guid.NewGuid().ToString("D").ToUpperInvariant() + ".json.tmp");
        File.WriteAllText(partial, "{");

        await center.ProcessInboxAsync();

        Assert.False(File.Exists(file));
        Assert.True(File.Exists(partial), "a file still being written is left alone");
        var answer = AgentCommandProtocol.Decode<AgentResult>(File.ReadAllBytes(Path.Combine(center.ResultsPath, FileName(command.Id))))!;
        Assert.True(answer.Ok);
        Assert.Equal(command.Id, answer.CommandId);
        Assert.Equal(["design"], Row().Tags);
    }

    [Fact]
    public void Speaker_names_and_people_make_up_the_recordings_people()
    {
        Assert.True(Storage.UpdateOrganization(Id, r => r with
        {
            People = ["Taras"],
            SpeakerNames = new Dictionary<string, string> { ["Speaker 1"] = "Olena", ["Speaker 2"] = " " },
        }));
        var recording = Row();
        Assert.Equal(new Dictionary<string, string> { ["Speaker 1"] = "Olena" }, recording.SpeakerNames);
        Assert.Equal(["Taras", "Olena"], RecordingFacts.AllPeople(recording));
        Assert.True(RecordingFacts.Involves(recording, "olena"));
        Assert.False(RecordingFacts.Involves(recording, "Ivan"));
    }

    /// <summary>The hand-written rebuilds in the storage keep the new fields.</summary>
    [Fact]
    public void Interrupted_capture_reset_keeps_project_and_people()
    {
        var recording = Row(Guid.NewGuid(), ProcessingStatus.Recording, "a.m4a") with
        {
            DurationSeconds = 10,
            FileSizeBytes = 1,
            Project = "Diduny",
            Tags = ["hiring"],
            People = ["Olena"],
            SpeakerNames = new Dictionary<string, string> { ["Speaker 1"] = "Olena" },
        };
        var rows = new List<Recording> { recording };
        Assert.True(RecordingsLibraryStorage.ResetInterruptedProcessingStates(rows, Now));
        Assert.NotEqual(ProcessingStatus.Recording, rows[0].Status);
        Assert.Equal("Diduny", rows[0].Project);
        Assert.Equal(["hiring"], rows[0].Tags);
        Assert.Equal(["Olena"], rows[0].People);
        Assert.Equal("Olena", rows[0].SpeakerNames!["Speaker 1"]);
    }

    [Fact]
    public async Task The_same_command_adds_to_notes_once()
    {
        NotesStore.Save(Note(Id));
        var command = new AgentCommand { Action = AgentAction.AddToNotes, RecordingId = Id, Values = ["Once."] };
        Assert.True((await Center().ApplyAsync(command)).Ok);
        Assert.True((await Center().ApplyAsync(command)).Ok);
        Assert.Single(NotesStore.NoteFor(Id)!.Additions!);
    }

    [Fact]
    public async Task Retranscribe_with_a_missing_model_leaves_the_recording_alone()
    {
        Assert.True(Storage.CompleteTranscription(Id, ProcessingStatus.Transcribed, "done", null, TranscriptVersion.VersionKind.Cloud));
        var queued = false;
        var result = await Center(retranscribed: (_, _) => queued = true, modelReady: false)
            .ApplyAsync(new AgentCommand { Action = AgentAction.Retranscribe, RecordingId = Id, Model = "large-v9" });
        Assert.False(result.Ok);
        Assert.False(queued);
        Assert.Equal(ProcessingStatus.Transcribed, Row().Status);
    }

    /// <summary>A command stays in the inbox until its answer is saved; one with an answer is not applied again.</summary>
    [Fact]
    public async Task Answered_command_is_not_applied_again()
    {
        var center = Center();
        center.CreateFolders();
        var command = new AgentCommand { Action = AgentAction.AddTags, RecordingId = Id, Values = ["once"] };
        var file = Path.Combine(center.InboxPath, FileName(command.Id));
        File.WriteAllBytes(file, AgentCommandProtocol.Encode(command));
        File.WriteAllBytes(Path.Combine(center.ResultsPath, FileName(command.Id)), AgentCommandProtocol.Encode(new AgentResult(command.Id, true, "done")));

        await center.ProcessInboxAsync();

        Assert.False(File.Exists(file));
        Assert.Null(Row().Tags);
    }

    /// <summary><c>tag</c> then <c>untag</c> sent within one second while Diduny was closed: the tag ends up removed.</summary>
    [Fact]
    public async Task Commands_within_one_second_keep_their_order()
    {
        var center = Center();
        center.CreateFolders();
        var second = DateTimeOffset.FromUnixTimeSeconds(2_000_000_000);
        var tag = new AgentCommand { Action = AgentAction.AddTags, RecordingId = Id, Values = ["x"], CreatedAt = second, Order = 2_000_000_000.1 };
        var untag = new AgentCommand { Action = AgentAction.RemoveTags, RecordingId = Id, Values = ["x"], CreatedAt = second, Order = 2_000_000_000.2 };
        // Written in reverse so file order cannot decide.
        foreach (var command in new[] { untag, tag })
        {
            File.WriteAllBytes(Path.Combine(center.InboxPath, FileName(command.Id)), AgentCommandProtocol.Encode(command));
        }

        await center.ProcessInboxAsync();
        Assert.Null(Row().Tags);
    }

    [Fact]
    public async Task A_vocabulary_word_does_not_need_a_recording()
    {
        var words = new List<string>();
        var result = await Center(acceptWord: word =>
        {
            words.Add(word);
            return VocabularyAcceptResult.Added;
        }).ApplyAsync(new AgentCommand { Action = AgentAction.AddVocabularyWord, Values = ["Diduny"] });
        Assert.True(result.Ok);
        Assert.Equal(["Diduny"], words);
        Assert.Equal("Added \"Diduny\" to the vocabulary.", result.Message);
    }

    // Windows additions (spec 15 section 4).

    [Fact]
    public async Task An_unreadable_command_file_is_removed_without_an_answer()
    {
        var center = Center();
        center.CreateFolders();
        var file = Path.Combine(center.InboxPath, FileName(Guid.NewGuid()));
        File.WriteAllText(file, "not json");
        await center.ProcessInboxAsync();
        Assert.False(File.Exists(file));
        Assert.Empty(Directory.GetFiles(center.ResultsPath));
    }

    [Fact]
    public void Status_is_written_only_when_it_changed()
    {
        var center = Center();
        AgentStatusItem[] working = [new() { RecordingId = Id, Title = "Meeting", Kind = "transcription", Lane = "onThisPC", Percent = 40 }];
        Assert.True(center.WriteStatus(working, 1, 0));
        Assert.False(center.WriteStatus(working, 1, 0));
        var status = AgentCommandProtocol.Decode<AgentStatus>(File.ReadAllBytes(center.StatusPath))!;
        Assert.Equal(1, status.QueuedRecordings);
        Assert.Equal("onThisPC", status.Working.Single().Lane);
        Assert.True(center.WriteStatus([], 0, 0));
    }
}
