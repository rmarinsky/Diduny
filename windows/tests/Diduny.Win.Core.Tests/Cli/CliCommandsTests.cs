using System.Text.Json.Nodes;
using Diduny.Win.Cli;
using Diduny.Win.Core.Agents;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Notes;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Tests.Library;

namespace Diduny.Win.Core.Tests.Cli;

/// <summary>The <c>diduny</c> commands against a temp library (spec 15 section 8). Nothing outside the temp folder is read or written.</summary>
public sealed class CliCommandsTests : LibraryTestBase
{
    private readonly RecordingsLibraryStorage storage;
    private readonly Guid olderMeeting;
    private readonly Guid newerMeeting;
    private readonly Guid voice;
    private bool appRunning;

    public CliCommandsTests()
    {
        storage = MakeStorage();
        olderMeeting = Save(RecordingType.Meeting, "We talked about the budget for next year.", Now.AddDays(-3));
        newerMeeting = Save(RecordingType.Meeting, "Hiring plan and the budget review.", Now.AddHours(-2));
        voice = Save(RecordingType.Voice, "Buy milk.", Now.AddHours(-1));
        Directory.CreateDirectory(Home);
    }

    private string Home => Path.Combine(Root, "home");

    private Guid Save(RecordingType type, string text, DateTimeOffset createdAt) =>
        storage.SaveRecording([1, 2, 3], new NewRecording { Type = type, DurationSeconds = 90, TranscriptionText = text, CreatedAt = createdAt }, forceSave: true)
            ?? throw new InvalidOperationException("not saved");

    private CliEnvironment Environment(string? library = null) => new()
    {
        CommandName = "diduny",
        Version = "1.2.3",
        Channel = AppChannel.Dev,
        AppLibraryDirectory = library ?? Root,
        HomeDirectory = Home,
        IsAppRunning = () => appRunning,
        SendTimeout = TimeSpan.FromSeconds(10),
        PollInterval = TimeSpan.FromMilliseconds(10),
        Zone = TimeZoneInfo.Utc,
        Now = () => Now,
    };

    private (int Code, string Out, string Error) Run(params string[] args) => RunIn(Environment(), args);

    private static (int Code, string Out, string Error) RunIn(CliEnvironment environment, params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = CliApp.Run(args, environment, stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private JsonNode Json(params string[] args)
    {
        var (code, output, error) = Run([.. args, "--json"]);
        Assert.True(code == 0, error);
        return JsonNode.Parse(output)!;
    }

    private static string Upper(Guid id) => id.ToString("D").ToUpperInvariant();

    private AgentCommandCenter Center() => new(new AgentCommandDependencies
    {
        Directory = Root,
        Recordings = () => storage.Recordings,
        UpdateOrganization = (id, change) => Task.FromResult(storage.UpdateOrganization(id, change)),
        NoteFor = _ => null,
        AppendNote = (_, _) => throw new IOException("no notes"),
        HasPlayableAudio = r => r.HasAttachedAudio,
    });

    [Fact]
    public void Guide_and_help_print_and_an_unknown_command_fails()
    {
        var guide = Run("guide");
        Assert.Equal(0, guide.Code);
        Assert.Contains("diduny meetings list", guide.Out, StringComparison.Ordinal);
        Assert.Contains("Usage: diduny <command>", Run().Out, StringComparison.Ordinal);
        var unknown = Run("dance");
        Assert.Equal(1, unknown.Code);
        Assert.StartsWith("diduny: Unknown command dance.", unknown.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_missing_library_says_so()
    {
        var (code, _, error) = RunIn(Environment(Path.Combine(Root, "nothing")), "meetings", "list");
        Assert.Equal(1, code);
        Assert.Contains("No Diduny library at", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Meetings_list_shows_meetings_newest_first_and_types_on_request()
    {
        var rows = Json("meetings", "list").AsArray();
        Assert.Equal([Upper(newerMeeting), Upper(olderMeeting)], rows.Select(r => r!["id"]!.GetValue<string>()));
        Assert.Equal(3, Json("meetings", "list", "--type", "all").AsArray().Count);
        Assert.Single(Json("meetings", "list", "--since", "1d").AsArray());
        Assert.Single(Json("meetings", "list", "--limit", "1").AsArray());
        Assert.Contains(newerMeeting.ToString("D")[..8], Run("meetings", "list").Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Meetings_show_latest_json_has_the_mac_shape()
    {
        var row = Json("meetings", "show", "latest").AsObject();
        Assert.Equal(Upper(newerMeeting), row["id"]!.GetValue<string>());
        foreach (var key in new[] { "id", "shortId", "title", "type", "start", "durationSeconds", "status", "hasTranscript", "people", "audioPath" })
        {
            Assert.True(row.ContainsKey(key), key);
        }

        Assert.Equal("meeting", row["type"]!.GetValue<string>());
        // Keys are sorted, as the Mac's JSONSerialization .sortedKeys writes them.
        var keys = row.Select(p => p.Key).ToList();
        Assert.Equal(keys.Order(StringComparer.Ordinal), keys);
        // A short id finds a voice note too.
        Assert.Equal(Upper(voice), Json("meetings", "show", voice.ToString("D")[..8]).AsObject()["id"]!.GetValue<string>());
    }

    [Fact]
    public void Search_finds_text_in_the_filtered_recordings()
    {
        var hits = Json("search", "budget").AsArray();
        Assert.Equal(2, hits.Count);
        Assert.Empty(Json("search", "milk").AsArray());
        Assert.Single(Json("search", "milk", "--type", "all").AsArray());
        Assert.Equal(1, Run("search").Code);
    }

    [Fact]
    public void Typing_list_reads_the_typing_log()
    {
        var folder = Path.Combine(Root, "Typing");
        Directory.CreateDirectory(folder);
        File.WriteAllLines(Path.Combine(folder, "auto-fix-decisions.jsonl"),
        [
            """{"timestamp":"2026-12-02T10:00:00Z","source":"ghbdsn","selectedCandidate":"привіт","outcome":"replaced","candidateOrigin":"keyboardLayout"}""",
            """{"timestamp":"2026-12-02T11:00:00Z","source":"teh","selectedCandidate":"the","outcome":"proposed","candidateOrigin":"spelling"}""",
            "not json",
        ]);
        Assert.Equal(2, Json("typing", "list").AsArray().Count);
        var hints = Json("typing", "list", "--kind", "hints").AsArray();
        Assert.Equal("hint", hints.Single()!["kind"]!.GetValue<string>());
        Assert.Equal("spelling", hints.Single()!["origin"]!.GetValue<string>());
        Assert.Equal(1, Run("typing", "list", "--kind", "loud").Code);
    }

    [Fact]
    public void Notes_show_prints_the_saved_notes()
    {
        Assert.Contains("No notes for this recording yet.", Run("notes", "show", "latest").Out, StringComparison.Ordinal);
        new NotesStore(Root).Save(new RecordingNote
        {
            Id = Guid.NewGuid(),
            RecordingId = newerMeeting,
            CreatedAt = Now,
            Writer = "test",
            Template = NotesTemplate.Meeting,
            Summary = "We agreed.",
            Decisions = [],
            ActionItems = [],
            OpenQuestions = [],
        });
        Assert.Equal("We agreed.", Json("notes", "show", "latest")["summary"]!.GetValue<string>());
        Assert.Contains("We agreed.", Run("notes", "show", "latest").Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Status_reports_a_closed_app_and_what_the_app_does()
    {
        Assert.False(Json("status")["appRunning"]!.GetValue<bool>());
        Assert.Contains("not running", Run("status").Out, StringComparison.Ordinal);

        appRunning = true;
        Assert.Contains("idle", Run("status").Out, StringComparison.Ordinal);
        Center().WriteStatus([new AgentStatusItem { RecordingId = newerMeeting, Title = "Meeting", Kind = "transcription", Lane = "onThisPC", Percent = 40 }], 2, 0);
        var status = Json("status");
        Assert.Equal(2, status["queuedRecordings"]!.GetValue<int>());
        Assert.Equal("onThisPC", status["working"]![0]!["lane"]!.GetValue<string>());
        Assert.Contains("Transcribing on this PC", Run("status").Out, StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_list_get_and_set_use_the_builds_file()
    {
        Assert.Contains("No settings file", Run("settings", "list").Out, StringComparison.Ordinal);
        var path = AgentSettings.FilePath(Home, AppChannel.Dev);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, AgentSettings.FileData(new JsonObject { ["whisperPrompt"] = "Diduny", ["playSoundOnCompletion"] = false }, []));

        Assert.Equal(AgentSettings.Keys.Count, Json("settings", "list").AsArray().Count);
        Assert.Equal("\"Diduny\"\n", Run("settings", "get", "whisperPrompt").Out);
        Assert.Equal(0, Run("settings", "set", "playSoundOnCompletion", "on").Code);
        Assert.True(AgentJson.Bool(AgentSettings.ReadSettings(path)!["playSoundOnCompletion"]));

        var bad = Run("settings", "set", "meetingSilenceAutoStopSeconds", "5");
        Assert.Equal(1, bad.Code);
        Assert.Contains("must be from 10 to 300", bad.Error, StringComparison.Ordinal);
        Assert.Equal(1, Run("settings", "get", "proxyBaseURL").Code);
    }

    [Fact]
    public void A_change_to_another_library_is_refused()
    {
        var (code, _, error) = RunIn(Environment(Path.Combine(Root, "app")), "tag", newerMeeting.ToString("D"), "x", "--library", Root);
        Assert.Equal(1, code);
        Assert.Contains("can be read, not changed", error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(Root, AgentCommandProtocol.InboxFolder)));
    }

    [Fact]
    public void A_change_while_the_app_is_closed_waits_in_the_inbox()
    {
        var (code, output, _) = Run("project", "latest", "Apollo", "launch");
        Assert.Equal(0, code);
        Assert.Contains("applies this when it starts", output, StringComparison.Ordinal);
        var file = Directory.GetFiles(Path.Combine(Root, AgentCommandProtocol.InboxFolder)).Single();
        Assert.EndsWith(".json", file, StringComparison.Ordinal);
        var command = AgentCommandProtocol.Decode<AgentCommand>(File.ReadAllBytes(file))!;
        Assert.Equal(AgentAction.SetProject, command.Action);
        Assert.Equal(newerMeeting, command.RecordingId);
        Assert.Equal(["Apollo launch"], command.Values);
    }

    /// <summary>The tool writes the command, a fake app side applies it, and the tool prints the app's answer.</summary>
    [Fact]
    public async Task A_change_round_trips_through_the_app()
    {
        appRunning = true;
        var center = Center();
        using var stop = new CancellationTokenSource();
        var app = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await center.ProcessInboxAsync();
                await Task.Delay(10, CancellationToken.None);
            }
        }, TestContext.Current.CancellationToken);

        try
        {
            var tagged = Run("tag", newerMeeting.ToString("D")[..8], "hiring", "q4");
            Assert.Equal(0, tagged.Code);
            Assert.Equal("Tags added.\n", tagged.Out);
            Assert.Equal(["hiring", "q4"], storage.Recordings.Single(r => r.Id == newerMeeting).Tags);

            // A refusal comes back as an error.
            var refused = Run("notes", "add", "latest", "Follow", "up.");
            Assert.Equal(1, refused.Code);
            Assert.Contains("has no notes yet", refused.Error, StringComparison.Ordinal);
        }
        finally
        {
            await stop.CancelAsync();
            await app;
        }

        // The tool removed the answers it read, and the app removed the commands.
        Assert.Empty(Directory.GetFiles(Path.Combine(Root, AgentCommandProtocol.ResultsFolder)));
        Assert.Empty(Directory.GetFiles(Path.Combine(Root, AgentCommandProtocol.InboxFolder)));
    }
}
