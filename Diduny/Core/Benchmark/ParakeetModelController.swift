import Foundation

/// Observable download state of one Parakeet model with percent and cancel (changes/04 §3, §10), shared
/// outside the Local models view. Wraps `ParakeetModelStore`; the operations are injected for tests.
@MainActor
@Observable
final class ParakeetModelController {
    typealias Load = (@escaping @Sendable (Double) -> Void) async throws -> Void

    /// The selected Parakeet model's controller.
    static var shared: ParakeetModelController { of(.selected) }

    private static var controllers: [ParakeetModel: ParakeetModelController] = [:]

    /// One controller per model, so a download keeps its state while the page is closed.
    static func of(_ model: ParakeetModel) -> ParakeetModelController {
        if let controller = controllers[model] { return controller }
        let controller: ParakeetModelController
        #if DEBUG
            if model == .v3, let fake = UITestFakeParakeetDownload.makeController() {
                controller = fake
            } else {
                controller = ParakeetModelController(model: model)
            }
        #else
            controller = ParakeetModelController(model: model)
        #endif
        controllers[model] = controller
        return controller
    }

    let isSupportedHardware: Bool
    private(set) var state: ModelDownloadState

    @ObservationIgnored private let isDownloaded: () -> Bool
    @ObservationIgnored private let load: Load
    @ObservationIgnored private let remove: () async throws -> Void
    @ObservationIgnored private var activeDownload: (id: UUID, task: Task<Void, Never>)?
    @ObservationIgnored private(set) var pendingWork: Task<Void, Never>?

    /// The defaults work on `model`; `isSupportedHardware` also covers its macOS (Redux, Phonon-2: macOS 15).
    convenience init(model: ParakeetModel = .v3) {
        self.init(
            isSupportedHardware: model.isSupported(),
            isDownloaded: { model.isDownloaded },
            load: { progress in
                try await ParakeetVocabulary.downloadWithParakeet(
                    terms: ParakeetVocabulary.terms(), progress: progress, parakeetBytes: model.downloadBytes,
                    parakeet: { progress in
                        // The download also loads (compiles) the model; it then unloads after the idle interval (MOD-1).
                        ParakeetModelStore.unloader.beginUse()
                        defer { ParakeetModelStore.unloader.endUse() }
                        _ = try await ParakeetModelStore.shared.loaded(model, progress: progress)
                    },
                    vocabularyModel: ParakeetVocabulary.download
                )
                // The first model downloaded while the selected one is missing becomes the one in use.
                let settings = SettingsStorage.shared
                if settings.selectedParakeetModel != model, !settings.selectedParakeetModel.isDownloaded {
                    settings.selectedParakeetModel = model
                    Log.transcription.info("Parakeet model selected after download: \(model.engineID, privacy: .public)")
                }
            },
            remove: { try await ParakeetModelStore.shared.delete(model) }
        )
    }

    init(
        isSupportedHardware: Bool,
        isDownloaded: @escaping () -> Bool,
        load: @escaping Load,
        remove: @escaping () async throws -> Void
    ) {
        self.isSupportedHardware = isSupportedHardware
        self.isDownloaded = isDownloaded
        self.load = load
        self.remove = remove
        state = isDownloaded() ? .downloaded : .notDownloaded
    }

    func download() {
        guard isSupportedHardware, activeDownload == nil, state != .downloaded else { return }
        let id = UUID()
        state = .downloading(0)
        let task = Task { [weak self, load] in
            do {
                try await load { value in
                    if Thread.isMainThread {
                        MainActor.assumeIsolated { self?.progress(value, id: id) }
                    } else {
                        Task { @MainActor in self?.progress(value, id: id) }
                    }
                }
                self?.finish(id: id, error: nil)
            } catch {
                self?.finish(id: id, error: error)
            }
        }
        activeDownload = (id, task)
        pendingWork = task
    }

    /// Stops the download; the partial files are removed, the cell returns to "Download".
    func cancel() {
        cancelDownload(thenRemove: true)
    }

    func delete() {
        // One removal, after any running download has stopped writing.
        let running = cancelDownload(thenRemove: false)
        state = .notDownloaded
        pendingWork = Task { [weak self, remove] in
            _ = await running?.value
            try? await remove()
            // Readiness shown elsewhere reads the model files (MEET-2).
            EngineReadinessCache.shared.invalidate()
            guard let self else { return }
            state = isDownloaded() ? .downloaded : .notDownloaded
        }
    }

    /// Cancels the running download; removal waits until the download task has ended,
    /// so it cannot race files the cancelled download is still writing.
    @discardableResult
    private func cancelDownload(thenRemove: Bool) -> Task<Void, Never>? {
        guard let activeDownload else { return nil }
        let task = activeDownload.task
        task.cancel()
        self.activeDownload = nil
        state = .notDownloaded
        if thenRemove {
            pendingWork = Task { [remove] in
                _ = await task.value
                try? await remove()
                EngineReadinessCache.shared.invalidate()
            }
        }
        return task
    }

    /// Re-reads the disk: the Benchmark tab can download Parakeet through `ParakeetModelStore` directly.
    func refresh() {
        guard activeDownload == nil else { return }
        let before = state
        if isDownloaded() { state = .downloaded } else if state == .downloaded { state = .notDownloaded }
        if state != before { EngineReadinessCache.shared.invalidate() }
    }

    private func progress(_ value: Double, id: UUID) {
        guard activeDownload?.id == id else { return }
        state = .downloading(min(max(value, 0), 1))
    }

    private func finish(id: UUID, error: Error?) {
        guard activeDownload?.id == id else { return }
        activeDownload = nil
        if let error, !(error is CancellationError) {
            state = .failed(error.localizedDescription)
        } else {
            state = isDownloaded() ? .downloaded : .notDownloaded
        }
        EngineReadinessCache.shared.invalidate()
    }
}
