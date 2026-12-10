import Foundation

/// The CLI shares `Recording` with the app; this stands in for the YouTube source type,
/// which lives in the app's networking code. Only its provider name is used by the model.
enum YouTubeRemoteMediaSource {
    static let provider = "youtube"
}

/// Reads the Diduny library. Never writes to it: changes go through the app (`AppCommands`).
struct Library {
    let directory: URL
    let bundleIdentifier: String

    /// The bundle this tool ships in decides which library it reads: the release app reads
    /// `ua.com.rmarinsky.diduny`, DEV reads `ua.com.rmarinsky.diduny.dev`.
    /// `DIDUNY_LIBRARY` or `--library` points at another folder.
    static func locate(override: String?) -> Library {
        let bundleID = enclosingAppBundleIdentifier() ?? "ua.com.rmarinsky.diduny"
        let support = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first!
        let appDirectory = support.appendingPathComponent(bundleID)
        if let path = override ?? ProcessInfo.processInfo.environment["DIDUNY_LIBRARY"] {
            let directory = URL(fileURLWithPath: (path as NSString).expandingTildeInPath)
            return Library(directory: directory, bundleIdentifier: bundleID,
                           isAppLibrary: directory.standardizedFileURL.path == appDirectory.standardizedFileURL.path)
        }
        return Library(directory: appDirectory, bundleIdentifier: bundleID, isAppLibrary: true)
    }

    /// `Diduny.app/Contents/Helpers/diduny`, reached directly or through a symlink in PATH.
    static func enclosingAppBundleIdentifier() -> String? {
        enclosingAppURL().flatMap { Bundle(url: $0)?.bundleIdentifier }
    }

    /// The app this binary ships in. Uses the kernel's path of the running executable, not
    /// `argv[0]`: a shell that finds `diduny-dev` through PATH passes just the name, which
    /// would make the DEV tool read the release library and settings.
    static func enclosingAppURL() -> URL? {
        var size: UInt32 = 0
        _ = _NSGetExecutablePath(nil, &size)
        var buffer = [CChar](repeating: 0, count: Int(size))
        guard _NSGetExecutablePath(&buffer, &size) == 0 else { return nil }
        let executable = URL(fileURLWithPath: String(cString: buffer)).resolvingSymlinksInPath()
        let app = executable.deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        return app.pathExtension == "app" ? app : nil
    }

    /// True for the library of the app this tool ships in, the only one a running Diduny watches for
    /// changes. `--library` and `DIDUNY_LIBRARY` folders can be read, not changed.
    let isAppLibrary: Bool

    func load() throws -> [Recording] {
        let snapshot: LibraryDatabase.LibrarySnapshot?
        do {
            snapshot = try LibraryDatabase.readLibrary(in: directory)
        } catch {
            throw CLIError("Could not read the library in \(directory.path) (\(error)). It may come from a newer Diduny than this tool.")
        }
        guard let snapshot else {
            throw CLIError("No Diduny library at \(directory.path). Record something in Diduny first, or pass --library <folder>.")
        }
        guard snapshot.skipped == 0 else {
            throw CLIError("Could not read \(snapshot.skipped) recording(s) in \(directory.path). Update this tool to match Diduny, or pass a full id instead of latest.")
        }
        return snapshot.recordings.sorted { $0.createdAt > $1.createdAt }
    }

    func audioURL(_ recording: Recording) -> URL {
        directory.appendingPathComponent("Recordings").appendingPathComponent(recording.audioFileName)
    }

    /// `latest`, a full id, or the first characters of one (as `meetings list` prints).
    func find(_ reference: String, in recordings: [Recording]) throws -> Recording {
        if reference == "latest" {
            guard let first = recordings.first else { throw CLIError("No recordings match.") }
            return first
        }
        let prefix = reference.lowercased()
        let matches = recordings.filter { $0.id.uuidString.lowercased().hasPrefix(prefix) }
        guard let match = matches.first else { throw CLIError("No recording with id \(reference).") }
        guard matches.count == 1 else { throw CLIError("\(reference) matches \(matches.count) recordings; use more characters.") }
        return match
    }
}

struct CLIError: Error, CustomStringConvertible {
    let description: String
    init(_ description: String) { self.description = description }
}

/// Which recordings a command covers. Meetings by default.
enum TypeFilter: String, CaseIterable {
    case meetings, voice, translations, files, all

    func includes(_ type: Recording.RecordingType) -> Bool {
        switch self {
        case .meetings: type == .meeting || type == .meetingTranslation
        case .voice: type == .voice
        case .translations: type == .translation || type == .meetingTranslation
        case .files: type == .fileTranscription
        case .all: true
        }
    }
}

/// "7d", "24h", "2w", or a date like 2026-11-01.
func parseSince(_ text: String) throws -> Date {
    let units: [Character: Double] = ["h": 3600, "d": 86400, "w": 604_800]
    if let unit = text.last, let seconds = units[unit], let count = Double(text.dropLast()) {
        return Date().addingTimeInterval(-count * seconds)
    }
    let formatter = DateFormatter()
    formatter.locale = Locale(identifier: "en_US_POSIX")
    formatter.dateFormat = "yyyy-MM-dd"
    if let date = formatter.date(from: text) { return date }
    throw CLIError("--since takes 24h, 7d, 2w or a date like 2026-11-01.")
}
