using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Notes;
using Diduny.Win.Core.Vocabulary;

namespace Diduny.Win.Core.Agents;

/// <summary>What <see cref="AgentCommandCenter"/> needs from the app. Tests pass fakes.</summary>
public sealed class AgentCommandDependencies
{
    /// <summary>The library folder (the inbox, the answers and the status file live in it).</summary>
    public required string Directory { get; init; }

    public required Func<IReadOnlyList<Recording>> Recordings { get; init; }

    /// <summary>Mac <c>storage.updateOrganization</c>: project, tags, people; false when not saved.</summary>
    public required Func<Guid, Func<Recording, Recording>, Task<bool>> UpdateOrganization { get; init; }

    /// <summary>The recording's title as the app shows it.</summary>
    public Func<Recording, string> Title { get; init; } = r => Library.Search.RecordingsSearch.SpecificTitle(r) ?? r.Type.RawValue();

    public required Func<Guid, RecordingNote?> NoteFor { get; init; }

    /// <summary>Appends a block to the notes; throws when it could not be saved.</summary>
    public required Action<NoteAddition, Guid> AppendNote { get; init; }

    /// <summary>True when no notes writer is chosen.</summary>
    public Func<bool> NotesWriterOff { get; init; } = () => false;

    public Action<Guid> WriteNotes { get; init; } = _ => { };

    public required Func<Recording, bool> HasPlayableAudio { get; init; }

    /// <summary>Whether this Whisper model (null: the one chosen in Settings) is downloaded.</summary>
    public Func<string?, bool> WhisperModelReady { get; init; } = _ => false;

    /// <summary>Queues Whisper on this PC; false when the queue refused it.</summary>
    public Func<Guid, string?, bool> Retranscribe { get; init; } = (_, _) => false;

    public Func<string, VocabularyAcceptResult> AcceptWord { get; init; } = _ => VocabularyAcceptResult.Empty;

    public Func<string, string, VocabularyAcceptResult> AcceptReplacement { get; init; } = (_, _) => VocabularyAcceptResult.Empty;

    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;
}

// Port of: AgentCommandCenter (Diduny/Core/Agents/AgentCommandCenter.swift)
/// <summary>
/// Applies the changes <c>diduny</c> asks for and keeps <c>agent_status.json</c> current (spec 15 section 4). The tool
/// writes <c>AgentCommands\&lt;id&gt;.json</c>; this applies it, writes <c>AgentResults\&lt;id&gt;.json</c> and removes the
/// command. Commands left while Diduny was closed run at launch. Agents run a command only when the user asked in the
/// conversation (the guide says so); the app cannot tell, so every change is small, visible in the app, and none
/// deletes anything. Call on the UI thread (the Mac center runs on the main actor). Never logs text or names.
/// </summary>
public sealed class AgentCommandCenter(AgentCommandDependencies deps)
{
    private readonly SemaphoreSlim busy = new(1, 1);
    private byte[]? lastStatus;

    public string InboxPath => Path.Combine(deps.Directory, AgentCommandProtocol.InboxFolder);

    public string ResultsPath => Path.Combine(deps.Directory, AgentCommandProtocol.ResultsFolder);

    public string StatusPath => Path.Combine(deps.Directory, AgentCommandProtocol.StatusFile);

    public void CreateFolders()
    {
        System.IO.Directory.CreateDirectory(InboxPath);
        System.IO.Directory.CreateDirectory(ResultsPath);
    }

    /// <summary>Applies every finished command file, oldest first. Files still being written end in <c>.tmp</c>.</summary>
    public async Task ProcessInboxAsync()
    {
        await busy.WaitAsync();
        try
        {
            if (!System.IO.Directory.Exists(InboxPath))
            {
                return;
            }

            var commands = System.IO.Directory.GetFiles(InboxPath, "*.json")
                .Where(p => p.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                .Select(p => (Path: p, Command: Read(p)))
                .OrderBy(c => c.Command?.SortKey ?? 0)
                .ToList();
            foreach (var (path, command) in commands)
            {
                if (command is null)
                {
                    Log.App.Error($"agent command file was not readable; removed");
                    TryDelete(path);
                    continue;
                }

                // The command stays in the inbox until its answer is on disk, so a quit in between applies it at the
                // next launch. An answer already written means it was applied.
                var resultPath = Path.Combine(ResultsPath, command.Id.ToString("D").ToUpperInvariant() + ".json");
                if (!File.Exists(resultPath))
                {
                    var result = await ApplyAsync(command);
                    Log.App.Info($"agent command {Log.Public(command.Action)}: {Log.Public(result.Ok ? "done" : "refused")}");
                    try
                    {
                        System.IO.Directory.CreateDirectory(ResultsPath);
                        var temp = resultPath + ".tmp";
                        File.WriteAllBytes(temp, AgentCommandProtocol.Encode(result));
                        File.Move(temp, resultPath, overwrite: true);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Log.App.Error($"agent result not saved {Log.Error(ex)}");
                        continue;
                    }
                }

                TryDelete(path);
            }
        }
        finally
        {
            busy.Release();
        }
    }

    public async Task<AgentResult> ApplyAsync(AgentCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        AgentResult Done(string message) => new(command.Id, true, message);
        AgentResult Refused(string message) => new(command.Id, false, message);

        var values = command.Values.Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
        switch (command.Action)
        {
            case AgentAction.AddVocabularyWord:
                {
                    if (values.Count == 0)
                    {
                        return Refused("Give a word.");
                    }

                    var (ok, message) = WordMessage(deps.AcceptWord(values[0]), values[0]);
                    return ok ? Done(message) : Refused(message);
                }

            case AgentAction.AddReplacement:
                {
                    if (values.Count < 2)
                    {
                        return Refused("Give the typed text and what it should become.");
                    }

                    var (ok, message) = ReplacementMessage(deps.AcceptReplacement(values[0], values[1]), values[0], values[1]);
                    return ok ? Done(message) : Refused(message);
                }

            default:
                break;
        }

        if (deps.Recordings().FirstOrDefault(r => r.Id == command.RecordingId) is not { } recording)
        {
            return Refused($"No recording with id {command.RecordingId?.ToString("D").ToUpperInvariant() ?? string.Empty} in this library.");
        }

        async Task<AgentResult> Organize(Func<Recording, Recording> change, string message) =>
            await deps.UpdateOrganization(recording.Id, change) ? Done(message) : Refused("Diduny could not save the change.");

        var title = deps.Title(recording);
        switch (command.Action)
        {
            case AgentAction.AddToNotes:
                if (values.Count == 0)
                {
                    return Refused("Give the text to add.");
                }

                if (deps.NoteFor(recording.Id) is not { } note)
                {
                    return Refused("This recording has no notes yet. Write them first with `notes write`.");
                }

                // Applying the same command twice (a quit before its answer was saved) adds the block once.
                if (note.Additions?.Any(a => a.CommandId == command.Id) == true)
                {
                    return Done($"Already added to the notes of \"{title}\".");
                }

                try
                {
                    deps.AppendNote(new NoteAddition { Text = values[0], AddedAt = deps.Now(), Author = "Claude", CommandId = command.Id }, recording.Id);
                    return Done($"Added to the notes of \"{title}\", marked as added by Claude.");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotesException)
                {
                    return Refused("Diduny could not save the notes.");
                }

            case AgentAction.WriteNotes:
                if (!NotesService.IsReady(recording))
                {
                    return Refused("The recording has no finished transcript yet.");
                }

                if (deps.NotesWriterOff())
                {
                    return Refused("No notes writer is chosen in Diduny's Notes settings.");
                }

                deps.WriteNotes(recording.Id);
                return Done($"Notes for \"{title}\" are queued. `status` shows progress.");
            case AgentAction.AddTags:
                return values.Count == 0
                    ? Refused("Give at least one tag.")
                    : await Organize(r => r with { Tags = [.. r.Tags ?? [], .. values] }, "Tags added.");
            case AgentAction.RemoveTags:
                {
                    var remove = values.Select(v => v.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
                    return await Organize(r => r with { Tags = r.Tags?.Where(t => !remove.Contains(t.ToLowerInvariant())).ToList() }, "Tags removed.");
                }

            case AgentAction.SetProject:
                return await Organize(r => r with { Project = values.FirstOrDefault() }, values.Count == 0 ? "Project cleared." : $"Project set to \"{values[0]}\".");
            case AgentAction.AddPeople:
                return values.Count == 0
                    ? Refused("Give at least one name.")
                    : await Organize(r => r with { People = [.. r.People ?? [], .. values] }, "People linked.");
            case AgentAction.RemovePeople:
                {
                    var remove = values.Select(v => v.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
                    return await Organize(r => r with { People = r.People?.Where(p => !remove.Contains(p.ToLowerInvariant())).ToList() }, "People unlinked.");
                }

            case AgentAction.Retranscribe:
                if (!deps.HasPlayableAudio(recording))
                {
                    return Refused("The audio of this recording is not on this PC.");
                }

                if (recording.Status.IsInProgressCapture())
                {
                    return Refused("The recording is still being captured or needs recovery in Diduny first.");
                }

                // Checked here: a refused queue preflight would mark a finished recording as failed.
                if (!deps.WhisperModelReady(command.Model))
                {
                    return Refused(command.Model is { } model
                        ? $"The Whisper model {model} is not downloaded in Diduny."
                        : "No Whisper model is downloaded in Diduny.");
                }

                return deps.Retranscribe(recording.Id, command.Model)
                    ? Done("Queued for Whisper on this PC. The current transcript stays in the history. `status` shows progress.")
                    : Refused("Whisper could not start. Check that a Whisper model is downloaded in Diduny.");
            default:
                return Refused("Handled above.");
        }
    }

    /// <summary>Writes the status file when what is running changed. False when nothing was written.</summary>
    public bool WriteStatus(IReadOnlyList<AgentStatusItem> working, int queuedRecordings, int queuedNotes)
    {
        var fingerprint = AgentCommandProtocol.Encode(new AgentStatus
        {
            UpdatedAt = DateTimeOffset.UnixEpoch,
            Working = working,
            QueuedRecordings = queuedRecordings,
            QueuedNotes = queuedNotes,
        });
        if (lastStatus is not null && lastStatus.AsSpan().SequenceEqual(fingerprint))
        {
            return false;
        }

        lastStatus = fingerprint;
        try
        {
            var temp = StatusPath + ".tmp";
            File.WriteAllBytes(temp, AgentCommandProtocol.Encode(new AgentStatus
            {
                UpdatedAt = deps.Now(),
                Working = working,
                QueuedRecordings = queuedRecordings,
                QueuedNotes = queuedNotes,
            }));
            File.Move(temp, StatusPath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.App.Warning($"agent status not saved {Log.Error(ex)}");
            return false;
        }
    }

    /// <summary>Port of: VocabularyStore.acceptWord messages (Diduny/Core/Vocabulary/VocabularyStore.swift).</summary>
    public static (bool Ok, string Message) WordMessage(VocabularyAcceptResult result, string word) => result switch
    {
        VocabularyAcceptResult.Added => (true, $"Added \"{word.Trim()}\" to the vocabulary."),
        VocabularyAcceptResult.AlreadyThere => (true, $"\"{word.Trim()}\" is already in the vocabulary."),
        VocabularyAcceptResult.NotAWord => (false, "That does not look like a word Diduny can keep."),
        VocabularyAcceptResult.Full => (false, $"The vocabulary list is full ({Net.SpeechUserContext.TermsLimit} words)."),
        _ => (false, "Give a word."),
    };

    /// <summary>Port of: VocabularyStore.acceptReplacement messages.</summary>
    public static (bool Ok, string Message) ReplacementMessage(VocabularyAcceptResult result, string from, string to) => result switch
    {
        VocabularyAcceptResult.Added => (true, $"Saved the replacement \"{from.Trim()}\" → \"{to.Trim()}\"."),
        VocabularyAcceptResult.AlreadyThere => (true, $"A replacement for \"{from.Trim()}\" already exists."),
        VocabularyAcceptResult.SameSides => (false, "The two sides are the same."),
        _ => (false, "Give the typed text and what it should become."),
    };

    private static AgentCommand? Read(string path)
    {
        try
        {
            return AgentCommandProtocol.Decode<AgentCommand>(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.App.Warning($"agent command not removed {Log.Error(ex)}");
        }
    }
}
