@testable import Diduny
import Foundation

/// In-memory Whisper store (test-plan 2.5): downloaded, progress, cancel, delete, failure.
@MainActor
final class FakeWhisperModelStore: WhisperModelStoring {
    var states: [String: ModelDownloadState] = [:]
    var selectedModelName = ""
    private(set) var cancelled: [String] = []
    private(set) var deleted: [String] = []

    init(_ states: [String: ModelDownloadState] = [:], active: String = "") {
        self.states = states
        selectedModelName = active
    }

    func state(of model: WhisperModelManager.WhisperModel) -> ModelDownloadState {
        states[model.name] ?? .notDownloaded
    }

    func download(_ model: WhisperModelManager.WhisperModel) { states[model.name] = .downloading(0) }
    func progress(_ name: String, _ value: Double) { states[name] = .downloading(value) }
    func complete(_ name: String) {
        states[name] = .downloaded
        if selectedModelName.isEmpty { selectedModelName = name }
    }

    func fail(_ name: String, _ message: String) { states[name] = .failed(message) }

    func cancel(_ model: WhisperModelManager.WhisperModel) {
        cancelled.append(model.name)
        states[model.name] = .notDownloaded
    }

    func delete(_ model: WhisperModelManager.WhisperModel) {
        deleted.append(model.name)
        states[model.name] = .notDownloaded
        if selectedModelName == model.name { selectedModelName = "" }
    }
}

/// In-memory Parakeet store for the table model; `ParakeetModelStoreTests` covers the real controller.
/// `state` is V3's; `states` holds the other models.
@MainActor
final class FakeParakeetModelStore: ParakeetModelStoring {
    var isSupportedHardware: Bool
    var unsupported: Set<ParakeetModel> = []
    var states: [ParakeetModel: ModelDownloadState] = [:]
    var selectedModel: ParakeetModel = .v3
    private(set) var cancelCount = 0
    private(set) var deleteCount = 0

    var state: ModelDownloadState {
        get { states[.v3] ?? .notDownloaded }
        set { states[.v3] = newValue }
    }

    init(_ state: ModelDownloadState = .downloaded, isSupportedHardware: Bool = true) {
        self.isSupportedHardware = isSupportedHardware
        states[.v3] = state
    }

    func isSupported(_ model: ParakeetModel) -> Bool { isSupportedHardware && !unsupported.contains(model) }
    func state(of model: ParakeetModel) -> ModelDownloadState { states[model] ?? .notDownloaded }
    func download(_ model: ParakeetModel) { states[model] = .downloading(0) }
    func cancel(_ model: ParakeetModel) {
        cancelCount += 1
        states[model] = .notDownloaded
    }

    func delete(_ model: ParakeetModel) {
        deleteCount += 1
        states[model] = .notDownloaded
        if selectedModel == model { selectedModel = .v3 }
    }
}
