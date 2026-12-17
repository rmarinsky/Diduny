import Foundation
import os

/// Applies the changes `diduny` asks for and keeps `agent_status.json` current.
/// The tool writes `AgentCommands/<id>.json`; this applies it on the main actor, writes
/// `AgentResults/<id>.json` and removes the command. Commands left while Diduny was closed run at launch.
/// Agents run a command only when the user asked in the conversation (the guide says so); the app
/// cannot tell, so every change is small, visible in the app, and none deletes anything.
@MainActor
final class AgentCommandCenter {
    static let shared = AgentCommandCenter()

    private let logger = Logger(subsystem: "ua.com.rmarinsky.diduny", category: "Agents")
    private let directory: URL
    private let storage: RecordingsLibraryStorage
    private let notes: NotesStore
    private let writeNotes: (UUID) -> Void
    private let retranscribe: (UUID, String?) -> Bool
    /// Whether this Whisper model (nil: the one chosen in Settings) is downloaded.
    private let whisperModelReady: (String?) -> Bool
    private let acceptWord: (String) -> (ok: Bool, message: String)
    private let acceptReplacement: (String, String) -> (ok: Bool, message: String)
    private let now: () -> Date
    private let board: ProcessingBoard
    private let queuedRecordings: () -> Int
    private let queuedNotes: () -> Int
    private let scheduler: DelayScheduler
    private var source: DispatchSourceFileSystemObject?
    /// The status write waiting after a change; one per second at most.
    private var statusWork: (any ScheduledWork)?
    private var lastStatus: Data?

    init(
        storage: RecordingsLibraryStorage? = nil,
        notes: NotesStore? = nil,
        writeNotes: ((UUID) -> Void)? = nil,
        retranscribe: ((UUID, String?) -> Bool)? = nil,
        whisperModelReady: ((String?) -> Bool)? = nil,
        acceptWord: ((String) -> (ok: Bool, message: String))? = nil,
        acceptReplacement: ((String, String) -> (ok: Bool, message: String))? = nil,
        now: @escaping () -> Date = Date.init,
        board: ProcessingBoard? = nil,
        queuedRecordings: (() -> Int)? = nil,
        queuedNotes: (() -> Int)? = nil,
        scheduler: DelayScheduler = TaskDelayScheduler()
    ) {
        self.storage = storage ?? .shared
        self.notes = notes ?? .shared
        directory = self.storage.appDirectory
        self.writeNotes = writeNotes ?? { NotesService.shared.write($0) }
        self.retranscribe = retranscribe ?? { id, model in
            RecordingQueueService.shared.enqueue([id], action: .transcribeDiarize, providerOverride: .local,
                                                 whisperModelOverride: model, engineOverride: .whisper)
        }
        self.whisperModelReady = whisperModelReady ?? { name in
            let manager = WhisperModelManager.shared
            let model = name.map { name in WhisperModelManager.availableModels.first { $0.name == name } } ?? manager.selectedModel()
            return model.map(manager.isModelDownloaded) ?? false
        }
        self.acceptWord = acceptWord ?? { VocabularyStore.shared.acceptWord($0) }
        self.acceptReplacement = acceptReplacement ?? { VocabularyStore.shared.acceptReplacement(from: $0, to: $1) }
        self.now = now
        self.board = board ?? .shared
        self.queuedRecordings = queuedRecordings ?? { RecordingQueueService.shared.queueCount }
        self.queuedNotes = queuedNotes ?? { NotesService.shared.queuedCount }
        self.scheduler = scheduler
    }

    var inboxURL: URL { directory.appendingPathComponent(AgentCommandProtocol.inboxFolder) }
    var resultsURL: URL { directory.appendingPathComponent(AgentCommandProtocol.resultsFolder) }

    func start() {
        try? FileManager.default.createDirectory(at: inboxURL, withIntermediateDirectories: true)
        try? FileManager.default.createDirectory(at: resultsURL, withIntermediateDirectories: true)
        processInbox()
        watch()
        startStatusUpdates()
    }

    /// Writes `agent_status.json` now and again whenever what it shows changes: the processing board,
    /// the recording queue or the notes queue. Nothing runs while nothing changes.
    func startStatusUpdates() {
        observeStatus()
    }

    private func observeStatus() {
        withObservationTracking {
            writeStatus()
        } onChange: { [weak self] in
            // Called before the change is applied and off the main actor in general: hop, then wait.
            DispatchQueue.main.async { MainActor.assumeIsolated { self?.statusInputsChanged() } }
        }
    }

    private func statusInputsChanged() {
        guard statusWork == nil else { return }
        statusWork = scheduler.schedule(after: 1) { [weak self] in
            self?.statusWork = nil
            // Writes if changed and registers the tracking again (it fires once per registration).
            self?.observeStatus()
        }
    }

    /// Applies every finished command file, oldest first. Files still being written end in `.tmp`.
    func processInbox() {
        let files = (try? FileManager.default.contentsOfDirectory(at: inboxURL, includingPropertiesForKeys: nil)) ?? []
        let commands = files.filter { $0.pathExtension == "json" }.compactMap { url -> (URL, AgentCommandProtocol.Command?) in
            (url, try? AgentCommandProtocol.decoder.decode(AgentCommandProtocol.Command.self, from: Data(contentsOf: url)))
        }
        for (url, command) in commands.sorted(by: { ($0.1?.sortKey ?? 0) < ($1.1?.sortKey ?? 0) }) {
            guard let command else {
                logger.error("Agent command file was not readable; removed")
                try? FileManager.default.removeItem(at: url)
                continue
            }
            // The command stays in the inbox until its answer is on disk, so a quit in between
            // applies it at the next launch. An answer already written means it was applied.
            let resultURL = resultsURL.appendingPathComponent("\(command.id.uuidString).json")
            if !FileManager.default.fileExists(atPath: resultURL.path) {
                let result = apply(command)
                logger.info("Agent command \(command.action.rawValue, privacy: .public): \(result.ok ? "done" : "refused", privacy: .public)")
                guard let data = try? AgentCommandProtocol.encoder.encode(result),
                      (try? data.write(to: resultURL, options: .atomic)) != nil else { continue }
            }
            try? FileManager.default.removeItem(at: url)
        }
    }

    func apply(_ command: AgentCommandProtocol.Command) -> AgentCommandProtocol.Result {
        func done(_ message: String) -> AgentCommandProtocol.Result { .init(commandID: command.id, ok: true, message: message) }
        func refused(_ message: String) -> AgentCommandProtocol.Result { .init(commandID: command.id, ok: false, message: message) }

        let values = command.values.map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }.filter { !$0.isEmpty }
        switch command.action {
        case .addVocabularyWord:
            guard let word = values.first else { return refused("Give a word.") }
            let answer = acceptWord(word)
            return answer.ok ? done(answer.message) : refused(answer.message)
        case .addReplacement:
            guard values.count >= 2 else { return refused("Give the typed text and what it should become.") }
            let answer = acceptReplacement(values[0], values[1])
            return answer.ok ? done(answer.message) : refused(answer.message)
        default:
            break
        }

        guard let recording = storage.recordings.first(where: { $0.id == command.recordingID }) else {
            return refused("No recording with id \(command.recordingID?.uuidString ?? "") in this library.")
        }
        func organize(_ change: (inout Recording) -> Void, _ message: String) -> AgentCommandProtocol.Result {
            storage.updateOrganization(id: recording.id, change) ? done(message) : refused("Diduny could not save the change.")
        }

        switch command.action {
        case .addVocabularyWord, .addReplacement:
            return refused("Handled above.")
        case .addToNotes:
            guard let text = values.first else { return refused("Give the text to add.") }
            guard notes.note(for: recording.id) != nil else {
                return refused("This recording has no notes yet. Write them first with `notes write`.")
            }
            do {
                // Applying the same command twice (a quit before its answer was saved) adds the block once.
                if notes.note(for: recording.id)?.additions?.contains(where: { $0.commandID == command.id }) == true {
                    return done("Already added to the notes of \"\(recording.displayTitle)\".")
                }
                try notes.append(.init(text: text, addedAt: now(), author: "Claude", commandID: command.id), to: recording.id)
                return done("Added to the notes of \"\(recording.displayTitle)\", marked as added by Claude.")
            } catch {
                return refused("Diduny could not save the notes: \(error.localizedDescription)")
            }
        case .writeNotes:
            guard NotesService.isReady(recording) else { return refused("The recording has no finished transcript yet.") }
            guard NotesSettings.writer != .off else { return refused("No notes writer is chosen in Diduny's Notes settings.") }
            writeNotes(recording.id)
            return done("Notes for \"\(recording.displayTitle)\" are queued. `status` shows progress.")
        case .addTags:
            guard !values.isEmpty else { return refused("Give at least one tag.") }
            return organize({ $0.tags = ($0.tags ?? []) + values }, "Tags added.")
        case .removeTags:
            let remove = Set(values.map { $0.lowercased() })
            return organize({ $0.tags?.removeAll { remove.contains($0.lowercased()) } }, "Tags removed.")
        case .setProject:
            return organize({ $0.project = values.first }, values.isEmpty ? "Project cleared." : "Project set to \"\(values[0])\".")
        case .addPeople:
            guard !values.isEmpty else { return refused("Give at least one name.") }
            return organize({ $0.people = ($0.people ?? []) + values }, "People linked.")
        case .removePeople:
            let remove = Set(values.map { $0.lowercased() })
            return organize({ $0.people?.removeAll { remove.contains($0.lowercased()) } }, "People unlinked.")
        case .retranscribe:
            guard storage.hasPlayableAudio(for: recording) else { return refused("The audio of this recording is not on this Mac.") }
            guard !recording.status.isInProgressCapture, recording.status != .needsRecovery else {
                return refused("The recording is still being captured or needs recovery in Diduny first.")
            }
            // Checked here: a refused queue preflight would mark a finished recording as failed.
            guard whisperModelReady(command.model) else {
                return refused(command.model.map { "The Whisper model \($0) is not downloaded in Diduny." }
                    ?? "No Whisper model is downloaded in Diduny.")
            }
            return retranscribe(recording.id, command.model)
                ? done("Queued for Whisper on this Mac. The current transcript stays in the history. `status` shows progress.")
                : refused("Whisper could not start. Check that a Whisper model is downloaded in Diduny.")
        }
    }

    /// Writes the status file when what is running changed.
    func writeStatus() {
        let items = board.ordered.map { entry in
            AgentCommandProtocol.Status.Item(
                recordingID: entry.id,
                title: storage.recordings.first { $0.id == entry.id }?.displayTitle ?? "",
                kind: Self.name(entry.work.kind),
                lane: Self.name(entry.work.lane),
                stage: entry.work.progress?.stage.rawValue ?? entry.work.notes.map(Self.notesStage),
                percent: entry.work.progress.flatMap(QueueProgressFormatter.percent)
            )
        }
        let queued = queuedRecordings()
        let queuedNotes = queuedNotes()
        let fingerprint = try? AgentCommandProtocol.encoder.encode(
            AgentCommandProtocol.Status(updatedAt: .distantPast, working: items, queuedRecordings: queued, queuedNotes: queuedNotes))
        guard fingerprint != lastStatus else { return }
        lastStatus = fingerprint
        let status = AgentCommandProtocol.Status(updatedAt: now(), working: items, queuedRecordings: queued, queuedNotes: queuedNotes)
        if let data = try? AgentCommandProtocol.encoder.encode(status) {
            try? data.write(to: directory.appendingPathComponent(AgentCommandProtocol.statusFile), options: .atomic)
        }
    }

    private static func name(_ kind: ProcessingBoard.Work.Kind) -> String {
        switch kind {
        case .transcription: "transcription"
        case .translation: "translation"
        case .notes: "notes"
        }
    }

    private static func name(_ lane: ProcessingBoard.Work.Lane) -> String {
        switch lane {
        case .onThisMac: "onThisMac"
        case .cloud: "cloud"
        case .notes: "notes"
        }
    }

    private static func notesStage(_ state: NotesService.JobState) -> String {
        switch state {
        case let .writing(part, total): "writing part \(part) of \(total)"
        case .checking: "checking"
        case .waiting: "waiting"
        case .failed: "failed"
        }
    }

    /// Same folder watch as the agent settings file: the tool renames finished files into place.
    private func watch() {
        let descriptor = open(inboxURL.path, O_EVTONLY)
        guard descriptor >= 0 else { return }
        let source = DispatchSource.makeFileSystemObjectSource(fileDescriptor: descriptor, eventMask: [.write, .rename], queue: .main)
        source.setEventHandler { [weak self] in
            MainActor.assumeIsolated { self?.processInbox() }
        }
        source.setCancelHandler { close(descriptor) }
        source.resume()
        self.source = source
    }
}
