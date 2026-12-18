import Foundation
import os

/// Keeps `~/.config/diduny/settings.json` and UserDefaults in step for the keys in
/// `AgentSettings`. UserDefaults stays the store; the file is a copy agents may edit.
///
/// - At launch and whenever Diduny changes a listed setting, the file is rewritten with the
///   values in use.
/// - When the file changes on disk (an agent or `diduny settings set`), valid values are
///   applied, invalid ones are listed under "problems", and the file is rewritten.
/// - A file edited while Diduny was closed is applied at the next launch.
@MainActor
final class AgentSettingsSync {
    static let shared = AgentSettingsSync()

    private let logger = Logger(subsystem: "ua.com.rmarinsky.diduny", category: "Agents")
    private let url: URL
    private let settings: SettingsStorage
    private let defaults: UserDefaults
    private let debounce: TimeInterval
    private let readFile: (URL) -> Data?
    private let lastWrittenKey = "agents.settingsFile.lastWritten"
    private var source: DispatchSourceFileSystemObject?
    private var defaultsObserver: DefaultsKeysObserver?
    /// What Diduny last wrote, kept in memory after `start()`; persisted for the launch comparison.
    private var lastWrittenCache: Data?
    private var pendingCheck: DispatchWorkItem?
    private var pendingFileChange = false
    private var lastProblems: [String] = []

    var fileURL: URL { url }

    init(
        url: URL = AgentSettings.fileURL(bundleIdentifier: Bundle.main.bundleIdentifier ?? "ua.com.rmarinsky.diduny"),
        settings: SettingsStorage = .shared,
        defaults: UserDefaults = .standard,
        debounce: TimeInterval = 0.3,
        readFile: @escaping (URL) -> Data? = { try? Data(contentsOf: $0) }
    ) {
        self.url = url
        self.settings = settings
        self.defaults = defaults
        self.debounce = debounce
        self.readFile = readFile
    }

    func start() {
        lastWrittenCache = defaults.data(forKey: lastWrittenKey)
        // An edit made while Diduny was closed differs from what Diduny last wrote.
        if let data = readFile(url), data != lastWritten {
            applyFile()
        } else {
            writeFile(force: true)
        }
        watch()
        // Only the synced keys: other settings change often (the selection button counts its uses).
        defaultsObserver = DefaultsKeysObserver(defaults: settings.defaults, keys: SettingsStorage.agentSyncedDefaultsKeys) { [weak self] in
            self?.scheduleCheck(fileChanged: false)
        }
    }

    /// Stops watching (tests; the app keeps it running).
    func stop() {
        source?.cancel()
        source = nil
        defaultsObserver?.invalidate()
        defaultsObserver = nil
        pendingCheck?.cancel()
        pendingCheck = nil
    }

    // MARK: - Values

    /// Current values from SettingsStorage, as JSON values.
    static func currentValues(_ storage: SettingsStorage = .shared) -> [String: Any] {
        return [
            "whisperPrompt": storage.whisperPrompt,
            "whisperLanguage": storage.whisperLanguage,
            "speechLanguages": storage.manualSpeechLanguageHints,
            "translationTargetLanguages": storage.translationTargetLanguages,
            "fillerWords": storage.fillerWords,
            "messageFormattingMode": storage.messageFormattingMode.rawValue,
            "dictationSilenceAutoStopEnabled": storage.dictationSilenceAutoStopEnabled,
            "dictationSilenceAutoStopSeconds": storage.dictationSilenceAutoStopSeconds,
            "meetingSilenceAutoStopEnabled": storage.meetingSilenceAutoStopEnabled,
            "meetingSilenceAutoStopSeconds": storage.meetingSilenceAutoStopSeconds,
            "speakerIdentificationEnabled": storage.speakerIdentificationEnabled,
            "playSoundOnCompletion": storage.playSoundOnCompletion
        ]
    }

    /// Writes one validated value through SettingsStorage, so the app reacts as if the user
    /// changed it in Settings.
    static func apply(_ name: String, _ value: Any, storage: SettingsStorage = .shared) {
        switch name {
        case "whisperPrompt": if let text = value as? String { storage.whisperPrompt = text }
        case "whisperLanguage": if let code = value as? String { storage.whisperLanguage = code }
        case "speechLanguages": if let codes = value as? [String] { storage.manualSpeechLanguageHints = codes }
        case "translationTargetLanguages": if let codes = value as? [String], !codes.isEmpty { storage.translationTargetLanguages = codes }
        case "fillerWords": if let words = value as? [String] { storage.fillerWords = words }
        case "messageFormattingMode":
            if let raw = value as? String, let mode = MessageFormattingMode(rawValue: raw) { storage.messageFormattingMode = mode }
        case "dictationSilenceAutoStopEnabled": if let flag = value as? Bool { storage.dictationSilenceAutoStopEnabled = flag }
        case "dictationSilenceAutoStopSeconds": if let number = value as? Double { storage.dictationSilenceAutoStopSeconds = number }
        case "meetingSilenceAutoStopEnabled": if let flag = value as? Bool { storage.meetingSilenceAutoStopEnabled = flag }
        case "meetingSilenceAutoStopSeconds": if let number = value as? Double { storage.meetingSilenceAutoStopSeconds = number }
        case "speakerIdentificationEnabled": if let flag = value as? Bool { storage.speakerIdentificationEnabled = flag }
        case "playSoundOnCompletion": if let flag = value as? Bool { storage.playSoundOnCompletion = flag }
        default: break
        }
    }

    /// Validates every key of an edited file and applies the valid ones that differ.
    /// Returns the problems, one line each.
    static func applyEdits(_ settings: [String: Any], current: [String: Any], storage: SettingsStorage = .shared) -> [String] {
        var problems: [String] = []
        for (name, raw) in settings {
            switch AgentSettings.validate(name, raw) {
            case let .success(value):
                if !Self.same(value, current[name]) { apply(name, value, storage: storage) }
            case let .failure(error):
                problems.append(error.description)
            }
        }
        return problems.sorted()
    }

    static func same(_ lhs: Any, _ rhs: Any?) -> Bool {
        guard let rhs else { return false }
        return (lhs as AnyObject).isEqual(rhs)
    }

    // MARK: - File

    private var lastWritten: Data? {
        get { lastWrittenCache }
        set {
            lastWrittenCache = newValue
            defaults.set(newValue, forKey: lastWrittenKey)
        }
    }

    private func applyFile() {
        guard let data = readFile(url) else { return writeFile(force: true) }
        // Diduny's own write: a settings change in the same burst still has to reach the file.
        guard data != lastWritten else { return writeFile() }
        guard let edited = AgentSettings.readSettings(at: url) else {
            lastProblems = ["The file is not valid JSON with a \"settings\" object, so it was rewritten with the settings in use."]
            logger.error("Agent settings file was not readable; rewriting it")
            return writeFile(force: true)
        }
        lastProblems = Self.applyEdits(edited, current: Self.currentValues(settings), storage: settings)
        if !lastProblems.isEmpty { logger.info("Agent settings: \(self.lastProblems.count) values ignored") }
        writeFile(force: true)
    }

    /// Writes the settings in use. Without `force` it compares with what Diduny last wrote (in memory)
    /// and does not read the file: a settings change that leaves the file's content the same writes nothing.
    /// `force` (launch and the file-edit path) compares with the file on disk, which may differ.
    private func writeFile(force: Bool = false) {
        let data = AgentSettings.fileData(settings: Self.currentValues(settings), problems: lastProblems)
        if !force, data == lastWritten { return }
        guard data != (readFile(url)) else {
            // Applying an edit sets UserDefaults, which schedules this again, so only a real change may write it.
            if lastWritten != data { lastWritten = data }
            return
        }
        let previous = lastWritten
        do {
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            lastWritten = data
            try data.write(to: url, options: .atomic)
        } catch {
            lastWritten = previous // Not on disk: the next pass must try again.
            logger.error("Could not write the agent settings file")
        }
    }

    /// Watches the folder: editors and `diduny settings set` replace the file atomically,
    /// which a watch on the file itself would lose.
    private func watch() {
        let folder = url.deletingLastPathComponent()
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let descriptor = open(folder.path, O_EVTONLY)
        guard descriptor >= 0 else { return }
        let source = DispatchSource.makeFileSystemObjectSource(fileDescriptor: descriptor, eventMask: [.write, .rename, .delete], queue: .main)
        source.setEventHandler { [weak self] in
            MainActor.assumeIsolated { self?.scheduleCheck(fileChanged: true) }
        }
        source.setCancelHandler { close(descriptor) }
        source.resume()
        self.source = source
    }

    /// Coalesces bursts of events (an editor saves in several steps; one settings change can
    /// post several UserDefaults notifications).
    /// A file edit seen in the burst wins over a settings change, so an edit is never lost.
    private func scheduleCheck(fileChanged: Bool) {
        pendingFileChange = pendingFileChange || fileChanged
        pendingCheck?.cancel()
        let work = DispatchWorkItem { [weak self] in
            guard let self else { return }
            let fileChanged = pendingFileChange
            pendingFileChange = false
            if fileChanged { applyFile() } else { writeFile() }
        }
        pendingCheck = work
        DispatchQueue.main.asyncAfter(deadline: .now() + debounce, execute: work)
    }
}

/// Calls `onChange` on the main actor when one of `keys` changes in `defaults`, whichever process
/// wrote it. KVO may report on any thread.
private final class DefaultsKeysObserver: NSObject {
    private let defaults: UserDefaults
    private let keys: [String]
    private let onChange: @MainActor () -> Void
    private var isObserving = true
    nonisolated(unsafe) private static var context = 0

    init(defaults: UserDefaults, keys: [String], onChange: @escaping @MainActor () -> Void) {
        self.defaults = defaults
        self.keys = keys
        self.onChange = onChange
        super.init()
        for key in keys {
            defaults.addObserver(self, forKeyPath: key, options: [.new], context: &Self.context)
        }
    }

    override func observeValue(forKeyPath keyPath: String?, of object: Any?, change: [NSKeyValueChangeKey: Any]?,
                               context: UnsafeMutableRawPointer?) {
        guard context == &Self.context else {
            return super.observeValue(forKeyPath: keyPath, of: object, change: change, context: context)
        }
        let onChange = onChange
        DispatchQueue.main.async { MainActor.assumeIsolated { onChange() } }
    }

    func invalidate() {
        guard isObserving else { return }
        isObserving = false
        for key in keys {
            defaults.removeObserver(self, forKeyPath: key, context: &Self.context)
        }
    }

    deinit {
        invalidate()
    }
}
