@testable import Diduny
import Foundation

/// LIB-5: a frozen copy of the delete-journal logic of builds before format 2 (`RecordingsLibraryStorage` at
/// 6fde6c2b: `allowsMutations(in:)`, `finishCommittedDeletion`, `retryPendingDeletionCleanup` and the start of
/// `loadAndPrune`). It works on file names only, so a test can show what an older build does with a folder in
/// which a format 2 delete is pending. Do not update it with the app code: it stands for builds already shipped.
enum LegacyDeletionJournal {
    static let recoveryName = "recordings_delete_recovery.json"
    static let cleanupName = "recordings_delete_cleanup.json"
    static let commitName = "recordings_delete_commit.json"

    private static func decode(_ data: Data) throws -> RecordingDeletionRecovery {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        return try decoder.decode(RecordingDeletionRecovery.self, from: data)
    }

    private static func isOwnedStagedDeletionPath(_ path: String, in appDirectory: URL) -> Bool {
        let url = URL(fileURLWithPath: path).standardizedFileURL
        let allowedParents = [
            appDirectory.appendingPathComponent("Recordings").standardizedFileURL,
            appDirectory.appendingPathComponent("InProgressRecordings").standardizedFileURL,
        ]
        let name = url.lastPathComponent
        return allowedParents.contains(url.deletingLastPathComponent())
            && name.hasPrefix(".")
            && name.contains(".deleting-")
    }

    static func allowsMutations(in appDirectory: URL) -> Bool {
        let commitURL = appDirectory.appendingPathComponent(commitName)
        if FileManager.default.fileExists(atPath: commitURL.path) {
            guard let data = try? Data(contentsOf: commitURL),
                  let commit = try? decode(data)
            else { return false }
            return commit.stagedFiles.allSatisfy({
                isOwnedStagedDeletionPath($0.stagedPath, in: appDirectory)
            }) && (commit.deferredBatchArtifactPaths ?? []).allSatisfy(
                TranscriptionBatchStorage.isValidDownloadedArtifactPath
            )
        }
        let recoveryURL = appDirectory.appendingPathComponent(recoveryName)
        guard FileManager.default.fileExists(atPath: recoveryURL.path) else { return true }
        guard let data = try? Data(contentsOf: recoveryURL),
              let recovery = try? decode(data)
        else { return false }
        return recovery.rollbackApplied == true
    }

    /// What an older build's launch does with the journal files, and the rows it then shows.
    /// - Returns: the rows read from `library.sqlite` (nil when it would not load the library), and whether it
    ///   found a journal of its own.
    static func launch(in appDirectory: URL) throws -> (rows: [Recording]?, foundJournal: Bool) {
        let fm = FileManager.default
        let commitURL = appDirectory.appendingPathComponent(commitName)
        let recoveryURL = appDirectory.appendingPathComponent(recoveryName)
        let hasCommittedDeletion = fm.fileExists(atPath: commitURL.path)
        let foundJournal = hasCommittedDeletion || fm.fileExists(atPath: recoveryURL.path)
        // finishCommittedDeletion and the recovery branch run only with an old-name journal; with none, the
        // library is read from the index as it is.
        precondition(!foundJournal, "LegacyDeletionJournal covers only folders without an old-name journal")
        let database = LibraryDatabase(url: appDirectory.appendingPathComponent(LibraryDatabase.fileName))
        defer { database.close() }
        let rows = database.fileExists ? try database.load().recordings : nil
        if !hasCommittedDeletion && !fm.fileExists(atPath: recoveryURL.path) {
            retryPendingDeletionCleanup(in: appDirectory)
        }
        return (rows, foundJournal)
    }

    static func retryPendingDeletionCleanup(in appDirectory: URL) {
        let fm = FileManager.default
        let cleanupURL = appDirectory.appendingPathComponent(cleanupName)
        guard fm.fileExists(atPath: cleanupURL.path) else { return }
        guard let data = try? Data(contentsOf: cleanupURL),
              let paths = try? JSONDecoder().decode([String].self, from: data),
              paths.allSatisfy({ isOwnedStagedDeletionPath($0, in: appDirectory) })
        else { return }
        for path in paths where fm.fileExists(atPath: path) {
            try? fm.removeItem(at: URL(fileURLWithPath: path))
        }
        if paths.allSatisfy({ !fm.fileExists(atPath: $0) }) {
            try? fm.removeItem(at: cleanupURL)
        }
    }
}
