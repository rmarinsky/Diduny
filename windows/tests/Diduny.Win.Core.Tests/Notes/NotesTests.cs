using System.Net;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Notes;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Tests.Notes;

// Port of: NotesTests (DidunyTests/NotesTests.swift), 10 tests. The CLI parsing cases stay as pure tests (Q61).
public sealed class NotesTests
{
    private const string Answer = """{"summary":"We agreed to ship.","points":[],"decisions":[{"text":"Ship on Friday","time":"01:10"}],"actionItems":[{"owner":"","task":"Write release notes","deadline":"","time":"02:00"}],"openQuestions":["Who tests?"]}""";

    [Fact]
    public void Decodes_answer_wrapped_in_code_fence()
    {
        var draft = NotesDraft.Decode("```json\n" + Answer + "\n```");
        Assert.Equal("We agreed to ship.", draft.Summary);
        Assert.Equal("01:10", draft.Decisions?[0].Time);
        Assert.Equal(string.Empty, draft.ActionItems?[0].Owner);
    }

    [Fact]
    public void Rejects_prose()
    {
        var error = Assert.Throws<NotesException>(() => NotesDraft.Decode("Here are your notes: none"));
        Assert.Equal(NotesErrorKind.UnreadableAnswer, error.Kind);
    }

    [Fact]
    public void Reads_claude_array_output_and_structured_output()
    {
        var stdout = """[{"type":"system"},{"type":"result","is_error":false,"result":"","structured_output":""" + Answer + "}]";
        var draft = NotesDraft.Decode(NotesCli.ParseClaude(new CliRunResult(0, stdout, string.Empty)));
        Assert.Equal(["Who tests?"], draft.OpenQuestions);
    }

    [Fact]
    public void Surfaces_claude_error()
    {
        const string stdout = """{"type":"result","is_error":true,"result":"Not logged in"}""";
        var error = Assert.Throws<NotesException>(() => NotesCli.ParseClaude(new CliRunResult(1, stdout, string.Empty)));
        Assert.Equal("Not logged in", error.Detail);
    }

    [Fact]
    public void Splits_at_line_breaks_within_limit()
    {
        var text = string.Join("\n", Enumerable.Range(1, 10).Select(i => $"[00:{i:00}] line {i}"));
        var parts = NotesService.Split(text, 40);
        Assert.True(parts.Count > 1);
        Assert.All(parts, p => Assert.True(p.Length <= 40));
        Assert.Equal(text, string.Join("\n", parts));
        Assert.Equal([text], NotesService.Split(text, null));
    }

    [Fact]
    public void Cleans_typographic_characters() =>
        Assert.Equal("Ship, \"now\"", NotesService.Clean("Ship — “now”"));

    [Fact]
    public void Schema_requires_every_field()
    {
        var required = NotesDraft.Schema()["required"]!.AsArray().Select(n => n!.GetValue<string>());
        Assert.Equal(["actionItems", "decisions", "openQuestions", "points", "summary", "topics"], required);
    }

    [Fact]
    public void Markdown_lists_open_items_without_owner()
    {
        var note = NotesFixtures.Note() with { ActionItems = [new NoteActionItem { Task = "Do it" }] };
        Assert.Contains("[ ] No owner: Do it", note.Markdown(NotesFixtures.Text, _ => "d"), StringComparison.Ordinal);
    }

    [Fact]
    public void Reads_gemini_response_and_error()
    {
        const string ok = """{"session_id":"x","response":"{\"supported\":[1,3]}"}""";
        var answer = NotesCli.ParseGemini(new CliRunResult(0, ok, string.Empty));
        Assert.Equal([1, 3], NotesJsonSchema.Decode<NotesCheckResult>(answer).Supported);
        const string failed = """{"error":{"message":"Sign in first"}}""";
        Assert.Throws<NotesException>(() => NotesCli.ParseGemini(new CliRunResult(1, failed, string.Empty)));
    }

    [Fact]
    public void Reads_transcript_times()
    {
        Assert.Equal(760, NotesTranscript.Seconds("12:40"));
        Assert.Equal(3725, NotesTranscript.Seconds("[1:02:05]"));
        Assert.Null(NotesTranscript.Seconds("soon"));
    }

    // Windows additions: Markdown fixture, transcript lines, writers over a fake HTTP handler, the queue.

    [Fact]
    public void Markdown_equals_the_Mac_layout()
    {
        var note = NotesFixtures.Note() with
        {
            Summary = "We agreed to ship.",
            Topics = ["Release"],
            Decisions = [new NoteItem { Text = "Ship on Friday", Time = "01:10" }],
            ActionItems = [new NoteActionItem { Owner = "Olena", Task = "Write notes", Deadline = "Friday", Time = "02:00", Done = true }],
            OpenQuestions = ["Who tests?"],
            Additions = [new NoteAddition { Text = "Extra", AddedAt = DateTimeOffset.UnixEpoch, Author = "Claude" }],
        };
        const string expected = "## Summary\nWe agreed to ship.\n\n## Topics\n- Release\n\n## Decisions\n- Ship on Friday [01:10]\n\n"
            + "## Action items\n- [x] Olena: Write notes, Friday [02:00]\n\n## Open questions\n- Who tests?\n\n## Added by Claude, 1 Jan\nExtra";
        Assert.Equal(expected, note.Markdown(NotesFixtures.Text, _ => "1 Jan"));
    }

    [Fact]
    public void Transcript_lines_group_about_30_seconds_with_speakers()
    {
        var recording = NotesFixtures.Recording(segments:
        [
            new TimedTranscriptSegment { StartMilliseconds = 0, EndMilliseconds = 10_000, Speaker = "1", Text = "Hi" },
            new TimedTranscriptSegment { StartMilliseconds = 10_000, EndMilliseconds = 31_000, Speaker = "Others", Text = "Hello" },
            new TimedTranscriptSegment { StartMilliseconds = 62_000, EndMilliseconds = 64_000, Text = "Bye" },
        ]);
        Assert.Equal("[00:00] Speaker 1: Hi Others: Hello\n[01:02] Bye", NotesTranscript.Text(recording));
    }

    [Fact]
    public async Task Ollama_writer_posts_the_chat_call_and_reads_models()
    {
        var handler = new FakeHttpHandler();
        handler.Replies.Enqueue((HttpStatusCode.OK, """{"message":{"content":"{\"summary\":\"S\"}"}}"""));
        handler.Replies.Enqueue((HttpStatusCode.OK, """{"models":[{"name":"qwen3:8b","size":5000000000},{"name":"nomic-embed-text"}]}"""));
        var http = new NotesHttp(new HttpClient(handler));
        var writer = new LocalServerWriter(NotesWriterKind.Ollama, "http://127.0.0.1:11434", "qwen3:8b", http, "Ollama");

        Assert.Equal("""{"summary":"S"}""", await writer.CompleteAsync("p", NotesDraft.Schema(), CancellationToken.None));
        var (method, uri, _, body) = handler.Sent[0];
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal("http://127.0.0.1:11434/api/chat", uri.ToString());
        Assert.False(body!["stream"]!.GetValue<bool>());
        Assert.Equal(16384, body["options"]!["num_ctx"]!.GetValue<int>());
        Assert.Equal("object", body["format"]!["type"]!.GetValue<string>());
        Assert.Equal("Ollama, qwen3:8b", writer.DisplayName);

        var models = await LocalServerWriter.ModelsAsync(http, NotesWriterKind.Ollama, "http://127.0.0.1:11434", CancellationToken.None);
        Assert.Equal([new LocalServerWriter.Model("qwen3:8b", 5_000_000_000)], models);
    }

    [Fact]
    public async Task Lm_studio_writer_uses_a_strict_json_schema()
    {
        var handler = new FakeHttpHandler();
        handler.Replies.Enqueue((HttpStatusCode.OK, """{"choices":[{"message":{"content":"{}"}}]}"""));
        var writer = new LocalServerWriter(NotesWriterKind.LmStudio, "http://127.0.0.1:1234", "m", new NotesHttp(new HttpClient(handler)), "LM Studio");
        await writer.CompleteAsync("p", NotesDraft.Schema(), CancellationToken.None);
        var (_, uri, headers, body) = handler.Sent[0];
        Assert.Equal("http://127.0.0.1:1234/v1/chat/completions", uri.ToString());
        Assert.True(body!["response_format"]!["json_schema"]!["strict"]!.GetValue<bool>());
        Assert.False(headers.ContainsKey("Authorization"));
    }

    [Fact]
    public async Task Anthropic_key_writer_sends_the_key_and_reads_the_text_block()
    {
        var handler = new FakeHttpHandler();
        handler.Replies.Enqueue((HttpStatusCode.OK, """{"stop_reason":"end_turn","content":[{"type":"text","text":"{\"summary\":\"S\"}"}]}"""));
        handler.Replies.Enqueue((HttpStatusCode.OK, """{"stop_reason":"refusal","content":[]}"""));
        var writer = new ApiKeyWriter(NotesApiProvider.Anthropic, "sk-test", "claude-sonnet-5-5", string.Empty, new NotesHttp(new HttpClient(handler)), "Anthropic");

        Assert.Equal("""{"summary":"S"}""", await writer.CompleteAsync("p", NotesDraft.Schema(), CancellationToken.None));
        var (_, uri, headers, body) = handler.Sent[0];
        Assert.Equal(ApiKeyWriter.AnthropicUrl, uri.ToString());
        Assert.Equal("sk-test", headers["x-api-key"]);
        Assert.Equal("2023-06-01", headers["anthropic-version"]);
        Assert.Equal(16000, body!["max_tokens"]!.GetValue<int>());
        Assert.Equal("json_schema", body["output_config"]!["format"]!["type"]!.GetValue<string>());

        var refusal = await Assert.ThrowsAsync<NotesException>(() => writer.CompleteAsync("p", NotesDraft.Schema(), CancellationToken.None));
        Assert.Equal(NotesErrorKind.Declined, refusal.Kind);
    }

    [Fact]
    public async Task OpenAI_key_writer_sends_a_bearer_key_and_server_errors_surface()
    {
        var handler = new FakeHttpHandler();
        handler.Replies.Enqueue((HttpStatusCode.Unauthorized, """{"error":{"message":"Incorrect API key"}}"""));
        handler.Replies.Enqueue((HttpStatusCode.InternalServerError, "oops"));
        var writer = new ApiKeyWriter(NotesApiProvider.OpenAI, "sk-o", "gpt", string.Empty, new NotesHttp(new HttpClient(handler)), "OpenAI");

        var first = await Assert.ThrowsAsync<NotesException>(() => writer.CompleteAsync("p", NotesDraft.Schema(), CancellationToken.None));
        Assert.Equal((NotesErrorKind.Server, "Incorrect API key"), (first.Kind, first.Detail));
        Assert.Equal("Bearer sk-o", handler.Sent[0].Headers["Authorization"]);
        Assert.Equal("https://api.openai.com/v1/chat/completions", handler.Sent[0].Uri.ToString());
        var second = await Assert.ThrowsAsync<NotesException>(() => writer.CompleteAsync("p", NotesDraft.Schema(), CancellationToken.None));
        Assert.Equal((NotesErrorKind.ServerStatus, "500"), (second.Kind, second.Detail));
        var none = await Assert.ThrowsAsync<NotesException>(() => writer.CompleteAsync("p", NotesDraft.Schema(), CancellationToken.None));
        Assert.Equal(NotesErrorKind.NoAnswer, none.Kind);
    }

    [Fact]
    public async Task Long_transcript_is_written_in_parts_with_a_merge_call_and_the_check_pass()
    {
        using var dir = new NotesFolder();
        dir.Settings.NotesCheckAgainstTranscript = true;
        var service = new NotesService(new FakeLibrary(), new NotesStore(dir.Path), dir.Settings, new NotesApiKey(new MemorySecrets()), new NotesHttp(new HttpClient(new FakeHttpHandler())));
        var text = string.Join("\n", Enumerable.Range(0, 20).Select(i => "line " + i));
        var writer = new FakeWriter(
            60,
            [.. Enumerable.Range(0, NotesService.Split(text, 60).Count).Select(i => $$"""{"summary":"part {{i}}","decisions":[{"text":"D{{i}}","time":""}],"actionItems":[]}"""),
                """{"summary":"Whole"}""",
                """{"supported":[1]}""",
                """{"supported":[]}""",
                """{"supported":[]}""",
                """{"supported":[]}""",
                """{"supported":[]}"""]);
        var parts = NotesService.Split(text, 60).Count;
        var note = await service.WriteAsync(NotesFixtures.Recording(text: text), writer, null, CancellationToken.None);

        Assert.Equal("Whole", note.Summary);
        Assert.Equal(["D0"], note.Decisions.Select(d => d.Text));
        Assert.Equal(parts - 1, note.RemovedItems!.Count);
        Assert.Contains("This is part 1 of", writer.Prompts[0], StringComparison.Ordinal);
        Assert.Contains(NotesService.DataNotice, writer.Prompts[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Automatic_meeting_note_is_written_after_the_transcript_and_not_for_older_ones()
    {
        using var dir = new NotesFolder();
        dir.Settings.NotesGroup = NotesWriterGroup.Local;
        var library = new FakeLibrary();
        var store = new NotesStore(dir.Path);
        var capturing = false;
        var service = new NotesService(library, store, dir.Settings, new NotesApiKey(new MemorySecrets()), new NotesHttp(new HttpClient(new FakeHttpHandler())),
            new NotesEnvironment { IsCapturing = () => capturing, After = (_, _) => { } })
        {
            WriterOverride = _ => new FakeWriter(null, """{"summary":"S"}"""),
        };
        dir.Settings.NotesMeetingAutoSince = DateTimeOffset.UtcNow.AddMinutes(-1);
        var old = NotesFixtures.Recording(processedAt: DateTimeOffset.UtcNow.AddDays(-1));
        var fresh = NotesFixtures.Recording(processedAt: DateTimeOffset.UtcNow);
        library.Items.AddRange([old, fresh]);

        capturing = true;
        service.QueueAutomaticNotes();
        Assert.IsType<NotesJobState.Waiting>(service.StateFor(fresh.Id));
        Assert.Equal(NotesWaitReason.Recording, ((NotesJobState.Waiting)service.StateFor(fresh.Id)!).Reason);

        capturing = false;
        service.QueueAutomaticNotes();
        service.Write(Guid.NewGuid()); // nudges the queue like the 30 s retry
        Assert.NotNull(store.NoteFor(fresh.Id));
        Assert.Null(store.NoteFor(old.Id));
        Assert.Equal("Fake, model", dir.Settings.GetNotesLastRun(NotesWriterKind.Ollama)?.Writer);
    }

    [Fact]
    public void Cli_writer_is_not_available_on_Windows_and_api_key_needs_a_key()
    {
        using var dir = new NotesFolder();
        var service = new NotesService(new FakeLibrary(), new NotesStore(dir.Path), dir.Settings, new NotesApiKey(new MemorySecrets()), new NotesHttp(new HttpClient(new FakeHttpHandler())));
        Assert.Equal(NotesErrorKind.NotAvailableOnWindows, Assert.Throws<NotesException>(() => service.MakeWriter(NotesWriterKind.ClaudeCode)).Kind);
        Assert.Equal(NotesErrorKind.EnterApiKey, Assert.Throws<NotesException>(() => service.MakeWriter(NotesWriterKind.ApiKey)).Kind);
        Assert.Equal(NotesErrorKind.NoWriter, Assert.Throws<NotesException>(() => service.MakeWriter(NotesWriterKind.Off)).Kind);
    }
}
