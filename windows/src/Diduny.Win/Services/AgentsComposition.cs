using System.Diagnostics;
using Diduny.Win.Core.Agents;
using Diduny.Win.Core.Engines.Whisper;
using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Notes;
using Diduny.Win.Core.Processing;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Vocabulary;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.Services;

/// <summary>What General → Agents needs (Mac AgentsGroup, spec 15 section 5).</summary>
public interface IAgentsSettings
{
    /// <summary><c>bin\diduny.exe</c> is next to the app (false in a dev run).</summary>
    bool ToolShipped { get; }

    bool ToolOnPath { get; }

    string ToolFolder { get; }

    /// <summary>Adds or removes the PATH entry and remembers the choice for updates.</summary>
    void SetToolOnPath(bool on);

    bool SkillEnabled { get; set; }

    /// <summary>Agent homes found on this PC (Claude Code, Codex, ...).</summary>
    IReadOnlyList<string> SkillAgents { get; }

    /// <summary>Explorer with the agent settings file selected.</summary>
    void ShowSettingsFile();
}

/// <summary>
/// P10 CLI (spec 15 section 4): the app side of <c>diduny</c>. Watches <c>AgentCommands\</c> and applies the commands
/// through the library, notes, vocabulary and the meeting queue (<see cref="AgentCommandCenter"/>); writes
/// <c>agent_status.json</c> every 2 s when it changed; keeps the agent settings file in step
/// (<see cref="AgentSettingsSync"/>); writes the agent skills (<see cref="AgentSkillInstaller"/>). All on the UI thread,
/// as the Mac runs them on the main actor. Logs action names and counts only.
/// </summary>
public sealed class AgentsComposition : IAgentsSettings, IDisposable
{
    private readonly DispatcherQueue dispatcher;
    private readonly SettingsStore settings;
    private readonly DictationComposition dictation;
    private readonly MeetingComposition meeting;
    private readonly Func<NotesComposition?> notes;
    private readonly Func<VocabularyStore?> vocabulary;
    private readonly AgentCommandCenter center;
    private readonly AgentSettingsSync settingsSync;
    private readonly RegistryUserEnvironment environment = new();
    private readonly string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private FileSystemWatcher? inboxWatcher;
    private FileSystemWatcher? settingsWatcher;
    private DispatcherQueueTimer? statusTimer;
    private DispatcherQueueTimer? settingsTimer;
    private bool pendingFileChange;
    private bool processing;
    private bool processAgain;

    public AgentsComposition(DispatcherQueue dispatcher, AppPaths paths, SettingsStore settings, DictationComposition dictation, MeetingComposition meeting, Func<NotesComposition?> notes, Func<VocabularyStore?> vocabulary)
    {
        this.dispatcher = dispatcher;
        this.settings = settings;
        this.dictation = dictation;
        this.meeting = meeting;
        this.notes = notes;
        this.vocabulary = vocabulary;
        var library = dictation.Library;
        center = new AgentCommandCenter(new AgentCommandDependencies
        {
            Directory = paths.Root,
            Recordings = () => library.Items,
            UpdateOrganization = library.UpdateOrganizationAsync,
            Title = r => this.notes()?.Title(r) ?? Core.Library.Search.RecordingsSearch.SpecificTitle(r) ?? string.Empty,
            NoteFor = id => this.notes()?.Store.NoteFor(id),
            AppendNote = (addition, id) => (this.notes()?.Store ?? throw new NotesException(NotesErrorKind.NoTranscript)).Append(addition, id),
            NotesWriterOff = () => settings.NotesWriter == NotesWriterKind.Off || this.notes() is null,
            WriteNotes = id => this.notes()?.Service.Write(id),
            HasPlayableAudio = r => r.HasAttachedAudio && File.Exists(library.AudioPath(r)),
            WhisperModelReady = WhisperModelReady,
            Retranscribe = (id, model) => dictation.Recordings.MeetingQueue is { } queue && queue.Enqueue(id, new MeetingQueueRequest(MeetingQueueAction.TranscribeDiarize)
            {
                EngineOverride = MeetingEngineIds.Whisper,
                WhisperModelOverride = ModelName(model) ?? dictation.WhisperModels.SelectedModel()?.Name,
            }),
            AcceptWord = word => this.vocabulary()?.AcceptWord(word) ?? VocabularyAcceptResult.Empty,
            AcceptReplacement = (from, to) => this.vocabulary()?.AcceptReplacement(from, to) ?? VocabularyAcceptResult.Empty,
        });
        settingsSync = new AgentSettingsSync(settings, AgentSettings.FilePath(home, AppInfo.Channel));
    }

    public bool ToolShipped => CommandLineTool.IsShipped;

    public bool ToolOnPath => CommandLineTool.IsOnPath(environment);

    public string ToolFolder => CommandLineTool.Folder;

    public bool SkillEnabled
    {
        get => settings.GetBool(AgentSkillInstaller.EnabledKey) ?? true;
        set
        {
            settings.Set(AgentSkillInstaller.EnabledKey, value);
            SyncSkill();
        }
    }

    public IReadOnlyList<string> SkillAgents => [.. Targets().Select(t => t.Agent)];

    public void Start()
    {
        try
        {
            center.CreateFolders();
            inboxWatcher = new FileSystemWatcher(center.InboxPath, "*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            inboxWatcher.Created += (_, _) => dispatcher.TryEnqueue(ProcessInbox);
            inboxWatcher.Renamed += (_, _) => dispatcher.TryEnqueue(ProcessInbox);
            inboxWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.App.Error($"agent inbox not watched {Log.Error(ex)}");
        }

        ProcessInbox();
        WriteStatus();
        statusTimer = dispatcher.CreateTimer();
        statusTimer.Interval = TimeSpan.FromSeconds(2);
        statusTimer.Tick += (_, _) => WriteStatus();
        statusTimer.Start();

        settingsSync.Start();
        settingsTimer = dispatcher.CreateTimer();
        settingsTimer.Interval = TimeSpan.FromMilliseconds(300);
        settingsTimer.IsRepeating = false;
        settingsTimer.Tick += (_, _) =>
        {
            var fileChanged = pendingFileChange;
            pendingFileChange = false;
            settingsSync.Check(fileChanged);
        };
        try
        {
            var folder = Path.GetDirectoryName(settingsSync.FilePath)!;
            Directory.CreateDirectory(folder);
            // The folder, not the file: editors and `diduny settings set` replace the file.
            settingsWatcher = new FileSystemWatcher(folder, Path.GetFileName(settingsSync.FilePath)) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            settingsWatcher.Changed += (_, _) => ScheduleSettingsCheck(fileChanged: true);
            settingsWatcher.Created += (_, _) => ScheduleSettingsCheck(fileChanged: true);
            settingsWatcher.Renamed += (_, _) => ScheduleSettingsCheck(fileChanged: true);
            settingsWatcher.Deleted += (_, _) => ScheduleSettingsCheck(fileChanged: true);
            settingsWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.App.Error($"agent settings file not watched {Log.Error(ex)}");
        }

        settings.Changed += key =>
        {
            if (AgentSettingsSync.IsMirrored(key))
            {
                ScheduleSettingsCheck(fileChanged: false);
            }
        };

        SyncSkill();
    }

    public void SetToolOnPath(bool on)
    {
        try
        {
            var changed = on ? UserPathEntry.Add(environment, CommandLineTool.Folder) : UserPathEntry.Remove(environment, CommandLineTool.Folder);
            settings.Set(UserPathEntry.OnPathKey, on);
            Log.App.Info($"command line tool on PATH: {on} changed={changed}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.App.Error($"command line tool PATH change failed {Log.Error(ex)}");
        }

        SyncSkill();
    }

    public void ShowSettingsFile()
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{settingsSync.FilePath}\"") { UseShellExecute = false })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Ui.Warning($"explorer did not open {Log.Error(ex)}");
        }
    }

    public void Dispose()
    {
        inboxWatcher?.Dispose();
        settingsWatcher?.Dispose();
        statusTimer?.Stop();
        settingsTimer?.Stop();
    }

    private void ScheduleSettingsCheck(bool fileChanged) => dispatcher.TryEnqueue(() =>
    {
        pendingFileChange = pendingFileChange || fileChanged;
        settingsTimer?.Stop();
        settingsTimer?.Start();
    });

    private async void ProcessInbox()
    {
        if (processing)
        {
            processAgain = true;
            return;
        }

        processing = true;
        try
        {
            do
            {
                processAgain = false;
                await center.ProcessInboxAsync();
            }
            while (processAgain);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.App.Error($"agent inbox failed {Log.Error(ex)}");
        }
        finally
        {
            processing = false;
        }
    }

    private void WriteStatus()
    {
        var items = new List<AgentStatusItem>();
        foreach (var (id, work) in meeting.Board.Ordered)
        {
            items.Add(new AgentStatusItem
            {
                RecordingId = id,
                Title = Title(id),
                Kind = work.Kind == WorkKind.Translation ? "translation" : "transcription",
                Lane = work.Lane == WorkLane.Cloud ? "cloud" : "onThisPC",
                Percent = ProcessingBoard.Percent(work),
            });
        }

        var notesService = notes()?.Service;
        foreach (var (id, state) in notesService?.States ?? new Dictionary<Guid, NotesJobState>())
        {
            var stage = state switch
            {
                NotesJobState.Writing writing => $"writing part {writing.Part} of {writing.Of}",
                NotesJobState.Checking => "checking",
                NotesJobState.Waiting => "waiting",
                _ => null,
            };
            if (stage is not null)
            {
                items.Add(new AgentStatusItem { RecordingId = id, Title = Title(id), Kind = "notes", Lane = "notes", Stage = stage });
            }
        }

        var queued = dictation.Recordings.MeetingQueue is MeetingTranscriptionQueue queue ? queue.PendingCount : 0;
        center.WriteStatus(items, queued, notesService?.QueuedCount ?? 0);
    }

    private string Title(Guid id) =>
        dictation.Library.Items.FirstOrDefault(r => r.Id == id) is { } recording
            ? notes()?.Title(recording) ?? Core.Library.Search.RecordingsSearch.SpecificTitle(recording) ?? string.Empty
            : string.Empty;

    /// <summary>A catalog name; the Mac CLI takes <c>large-v3-turbo</c>, the Windows catalog says <c>ggml-large-v3-turbo</c>.</summary>
    private static string? ModelName(string? name) =>
        name is null ? null : (WhisperModelCatalog.Find(name) ?? WhisperModelCatalog.Find("ggml-" + name))?.Name ?? name;

    private bool WhisperModelReady(string? name)
    {
        var manager = dictation.WhisperModels;
        var model = name is null ? manager.SelectedModel() : WhisperModelCatalog.Find(ModelName(name));
        return model is not null && manager.IsDownloaded(model);
    }

    private IReadOnlyList<AgentSkillInstaller.Target> Targets() =>
        AgentSkillInstaller.Targets(home, Environment.GetEnvironmentVariable("CODEX_HOME"));

    private void SyncSkill()
    {
        var text = AgentSkillInstaller.SkillText(CommandLineTool.CommandName, CommandLineTool.Invocation(environment));
        // A dev run has no bin\diduny.exe: a skill would point at nothing, so it writes none (it still removes its own).
        AgentSkillInstaller.Sync(SkillEnabled && CommandLineTool.IsShipped, Targets(), CommandLineTool.CommandName, text);
    }
}
