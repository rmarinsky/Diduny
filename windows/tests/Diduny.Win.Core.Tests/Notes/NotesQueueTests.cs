using System.Text.Json;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Notes;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Tests.Notes;

/// <summary>A clock the test moves.</summary>
internal sealed class ManualClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

// Port of: NotesQueueTests (DidunyTests/NotesQueueTests.swift), 10 tests: when notes may start, when they are redone, and
// how failed automatic notes are retried. The CLIWriter.displayName line of the Claude Code test is dropped (Q61).
public sealed class NotesQueueTests
{
    [Fact]
    public void Requested_job_runs_past_a_waiting_automatic_job()
    {
        var automatic = NotesService.Blocker(automatic: true, waitsForIdle: true, isCapturing: false, waitForPower: true, isOnPower: false, idleSeconds: 0);
        var requested = NotesService.Blocker(automatic: false, waitsForIdle: false, isCapturing: false, waitForPower: true, isOnPower: false, idleSeconds: 0);
        Assert.NotNull(automatic);
        Assert.Null(requested);
        Assert.Equal(1, NotesService.FirstRunnable([automatic, requested]));
        Assert.Null(NotesService.FirstRunnable([automatic, automatic]));
    }

    [Fact]
    public void Automatic_notes_cover_a_recording_transcribed_after_they_were_turned_on()
    {
        var turnedOn = DateTimeOffset.FromUnixTimeSeconds(5000);
        var earlier = NotesFixtures.Recording(processedAt: turnedOn.AddSeconds(-60), createdAt: turnedOn.AddSeconds(-3600));
        Assert.False(NotesService.IsCoveredByAutomaticNotes(earlier, turnedOn));

        var transcribedAgain = earlier with { ProcessedAt = turnedOn.AddSeconds(60) };
        Assert.True(NotesService.IsCoveredByAutomaticNotes(transcribedAgain, turnedOn));

        var fresh = NotesFixtures.Recording(createdAt: turnedOn.AddSeconds(60)) with { ProcessedAt = null };
        Assert.True(NotesService.IsCoveredByAutomaticNotes(fresh, turnedOn));
        Assert.False(NotesService.IsCoveredByAutomaticNotes(fresh, null));
    }

    [Fact]
    public void Meeting_notes_are_written_right_after_the_recording_unless_the_user_chose_otherwise()
    {
        using var dir = new NotesFolder();
        var settings = dir.Settings;
        Assert.Equal(NotesMeetingTiming.AfterRecording, settings.NotesMeetingTiming);
        settings.StartDefaultMeetingNotes();
        Assert.NotNull(settings.NotesMeetingAutoSince);

        settings.NotesMeetingTiming = NotesMeetingTiming.OnRequest;
        settings.StartDefaultMeetingNotes();
        Assert.Equal(NotesMeetingTiming.OnRequest, settings.NotesMeetingTiming);
        Assert.Null(settings.NotesMeetingAutoSince);
    }

    [Fact]
    public void Claude_code_uses_the_chosen_model_and_falls_back_to_the_earlier_tier()
    {
        using var dir = new NotesFolder();
        var settings = dir.Settings;
        Assert.Equal("sonnet", settings.NotesClaudeModel);
        settings.SetNotesTier(NotesModelTier.Capable, NotesWriterKind.ClaudeCode);
        Assert.Equal("opus", settings.NotesClaudeModel);
        settings.SetNotesModel("fable", NotesWriterKind.ClaudeCode);
        Assert.Equal("fable", settings.NotesClaudeModel);
        settings.SetNotesModel("claude-opus-5-5", NotesWriterKind.ClaudeCode);
        Assert.Equal("claude-opus-5-5", settings.NotesClaudeModel);
    }

    [Fact]
    public void Claude_code_model_list_is_read_from_its_initialize_answer()
    {
        const string output = """
            {"type":"system","subtype":"hook_started"}
            {"type":"control_response","response":{"subtype":"success","request_id":"models","response":{"commands":[],"models":[{"value":"default","displayName":"Default (recommended)"},{"value":"fable","displayName":"Fable 5.2"},{"value":"claude-opus-4-8"},{"displayName":"No value"}]}}}
            """;
        Assert.Equal(
            [new ClaudeModel("default", "Default (recommended)"), new ClaudeModel("fable", "Fable 5.2"), new ClaudeModel("claude-opus-4-8", "claude-opus-4-8")],
            NotesCli.ParseClaudeModels(output));
        Assert.Null(NotesCli.ParseClaudeModels("""{"type":"result","is_error":true}"""));
        Assert.Null(NotesCli.ParseClaudeModels("not json"));
    }

    [Fact]
    public void Live_capture_blocks_every_job_and_nothing_else_blocks_requested_ones()
    {
        Assert.NotNull(NotesService.Blocker(automatic: false, waitsForIdle: false, isCapturing: true, waitForPower: false, isOnPower: true, idleSeconds: 999));
        Assert.Null(NotesService.Blocker(automatic: true, waitsForIdle: true, isCapturing: false, waitForPower: true, isOnPower: true, idleSeconds: 999));
    }

    [Fact]
    public void Transcript_changed_when_redone_edited_or_no_longer_ready()
    {
        var written = NotesFixtures.Recording();
        var same = written with { ProcessedAt = written.ProcessedAt!.Value.AddSeconds(0.4) };
        Assert.False(RecordingNote.TranscriptChanged(written, same));

        var redone = written with { ProcessedAt = written.ProcessedAt!.Value.AddSeconds(60) };
        Assert.True(RecordingNote.TranscriptChanged(written, redone));

        var edited = written with { TranscriptionText = "We did not agree." };
        Assert.True(RecordingNote.TranscriptChanged(written, edited));

        var processing = written with { Status = ProcessingStatus.Processing };
        Assert.True(RecordingNote.TranscriptChanged(written, processing));
        Assert.True(RecordingNote.TranscriptChanged(written, null));
    }

    [Fact]
    public void Note_remembers_its_transcript_and_knows_when_it_is_stale()
    {
        using var dir = new NotesFolder();
        var service = new NotesService(new FakeLibrary(), new NotesStore(dir.Path), dir.Settings, new NotesApiKey(new MemorySecrets()), new NotesHttp(new HttpClient(new FakeHttpHandler())));
        var source = NotesFixtures.Recording();
        var note = service.NoteFrom(new NotesDraft { Summary = "S" }, source, NotesTemplate.Meeting, "test", withTimes: false);
        Assert.Equal(source.ProcessedAt, note.TranscriptProcessedAt);
        Assert.False(note.IsStale(source));
        var redone = source with { ProcessedAt = source.ProcessedAt!.Value.AddSeconds(120) };
        Assert.True(note.IsStale(redone));
    }

    [Fact]
    public void Note_without_transcript_date_decodes_and_is_never_stale()
    {
        var json = $$"""{"id":"{{Guid.NewGuid()}}","recordingID":"{{Guid.NewGuid()}}","createdAt":"2026-01-01T00:00:00Z","writer":"w","template":"meeting","summary":"","decisions":[],"actionItems":[],"openQuestions":[],"points":[]}""";
        var note = JsonSerializer.Deserialize<RecordingNote>(json, NotesJson.Options)!;
        Assert.Null(note.TranscriptProcessedAt);
        Assert.False(note.IsStale(NotesFixtures.Recording()));
    }

    [Fact]
    public void Failed_automatic_notes_back_off_and_stop()
    {
        using var dir = new NotesFolder();
        var clock = new ManualClock(DateTimeOffset.FromUnixTimeSeconds(10000));
        var failures = new AutomaticNotesFailures(dir.Settings, clock);
        var id = Guid.NewGuid();

        Assert.True(failures.IsRetryDue(id));
        failures.Record(id);
        Assert.False(failures.IsRetryDue(id));
        clock.Now += TimeSpan.FromSeconds(299);
        Assert.False(failures.IsRetryDue(id));
        clock.Now += TimeSpan.FromSeconds(1);
        Assert.True(failures.IsRetryDue(id));

        failures.Record(id);
        clock.Now += TimeSpan.FromSeconds(300);
        Assert.False(failures.IsRetryDue(id)); // second pause is 10 minutes
        clock.Now += TimeSpan.FromSeconds(300);
        Assert.True(failures.IsRetryDue(id));

        failures.Record(id);
        failures.Record(id);
        clock.Now += TimeSpan.FromSeconds(100_000);
        Assert.False(failures.IsRetryDue(id)); // stops after MaxAttempts

        // Kept across launches.
        Assert.False(new AutomaticNotesFailures(dir.Settings, clock).IsRetryDue(id));
        failures.Clear(id);
        Assert.True(failures.IsRetryDue(id));
    }
}
