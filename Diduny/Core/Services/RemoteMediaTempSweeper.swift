import Foundation

/// Removes YouTube audio downloads left in the temporary folder by items that failed or were dropped (MOD-3c).
///
/// Waits for the owner (decision D-5): it deletes files on disk, so it stays off (`isEnabled == false`) until the
/// owner approves. Rules when on: only `diduny-youtube-audio-*` folders, older than `maxAge` by their newest
/// content, and not referenced by any stored or current batch item (a failed item keeps its download for Retry).
enum RemoteMediaTempSweeper {
    /// D-5, waiting for the owner. Off: nothing is deleted.
    static let isEnabled = false
    static let folderPrefix = "diduny-youtube-audio-"

    /// Deletes unreferenced download folders older than `maxAge`. Returns the count and bytes removed.
    @discardableResult
    static func sweep(
        temporaryDirectory: URL = FileManager.default.temporaryDirectory,
        referencedPaths: Set<String>,
        now: Date = Date(),
        maxAge: TimeInterval = 24 * 3600,
        fileManager: FileManager = .default
    ) -> (removed: Int, bytes: Int64) {
        guard let names = try? fileManager.contentsOfDirectory(atPath: temporaryDirectory.path) else { return (0, 0) }
        var removed = 0
        var bytes: Int64 = 0
        for name in names where name.hasPrefix(folderPrefix) {
            let folder = temporaryDirectory.appendingPathComponent(name, isDirectory: true)
            var isDirectory: ObjCBool = false
            guard fileManager.fileExists(atPath: folder.path, isDirectory: &isDirectory), isDirectory.boolValue else { continue }
            guard !referencedPaths.contains(folder.standardizedFileURL.path) else { continue }
            let (newest, size) = newestModification(in: folder, fileManager: fileManager)
            guard now.timeIntervalSince(newest) >= maxAge else { continue }
            if (try? fileManager.removeItem(at: folder)) != nil {
                removed += 1
                bytes += size
            }
        }
        return (removed, bytes)
    }

    /// The folder's own date or its newest content's, whichever is later, and the total size.
    private static func newestModification(in folder: URL, fileManager: FileManager) -> (Date, Int64) {
        let keys: [URLResourceKey] = [.contentModificationDateKey, .fileSizeKey]
        var newest = (try? folder.resourceValues(forKeys: [.contentModificationDateKey]).contentModificationDate) ?? .distantFuture
        var size: Int64 = 0
        let enumerator = fileManager.enumerator(at: folder, includingPropertiesForKeys: keys)
        while let url = enumerator?.nextObject() as? URL {
            let values = try? url.resourceValues(forKeys: Set(keys))
            if let date = values?.contentModificationDate { newest = max(newest == .distantFuture ? date : newest, date) }
            size += Int64(values?.fileSize ?? 0)
        }
        return (newest, size)
    }

    /// Download folders still referenced by stored batches and the current one.
    @MainActor
    static func referencedPaths(
        batches: [TranscriptionBatch]? = nil,
        currentItems: [BatchTranscriptionItem]? = nil
    ) -> Set<String> {
        // nil: the stored batches and the batch in progress.
        let batches = batches ?? TranscriptionBatchStorage.shared.batches
        let currentItems = currentItems ?? FileTranscriptionBatchService.shared.items
        let items = batches.flatMap { $0.workItems ?? [] } + currentItems
        return Set(items.compactMap { $0.downloadedAudioURL?.deletingLastPathComponent().standardizedFileURL.path })
    }

    /// One sweep at launch, off the main actor, when the owner turned it on and the batch list loaded.
    @MainActor
    static func sweepAtLaunchIfEnabled() {
        guard isEnabled, TranscriptionBatchStorage.shared.loadErrorMessage == nil else { return }
        let referenced = referencedPaths()
        Task.detached(priority: .background) {
            let result = sweep(referencedPaths: referenced)
            Log.app.info("YouTube temp sweep: removed \(result.removed, privacy: .public) folders, \(result.bytes, privacy: .public) bytes")
        }
    }
}
