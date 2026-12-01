import CryptoKit
import Foundation

@Observable
final class WhisperModelManager: NSObject {
    static let shared = WhisperModelManager()

    // MARK: - Model Catalog

    struct WhisperModel: Identifiable, Hashable {
        let name: String
        let displayName: String
        let sizeDescription: String
        let speed: Double // 0.0-1.0
        let accuracy: Double // 0.0-1.0
        let isEnglishOnly: Bool
        let ramUsage: String
        let description: String

        var id: String { name }

        static let recommendedName = "ggml-large-v3-turbo"

        /// Large v3 Turbo is the model the menus recommend.
        var isRecommended: Bool { name == Self.recommendedName }

        /// Whisper translates only into English, and only multilingual non-Turbo models do:
        /// OpenAI says Turbo is not trained for translation (`translation-support.md` bug 1).
        var translatesToEnglish: Bool { !isEnglishOnly && !name.contains("turbo") }

        /// `sizeDescription` in bytes, decimal units as the catalog prints them ("547 MB", "1.5 GB"); 0 if unreadable.
        var sizeBytes: Int64 {
            let parts = sizeDescription.split(separator: " ")
            guard parts.count == 2, let value = Double(parts[0]) else { return 0 }
            let unit: Double = switch parts[1] {
            case "GB": 1_000_000_000
            case "MB": 1_000_000
            default: 0
            }
            return Int64((value * unit).rounded())
        }

        var filename: String { "\(name).bin" }

        /// Pinned to one commit of the repository, so a changed file on `main` is never downloaded.
        static let pinnedCommit = "5359861c739e955e79d9a303bcbc70fb988958b1"

        /// SHA-256 of each file at `pinnedCommit` (Hugging Face `lfs.oid`). A download that does not match is deleted.
        static let sha256ByName: [String: String] = [
            "ggml-tiny": "be07e048e1e599ad46341c8d2a135645097a538221678b7acdd1b1919c6e1b21",
            "ggml-tiny.en": "921e4cf8686fdd993dcd081a5da5b6c365bfde1162e72b08d75ac75289920b1f",
            "ggml-base": "60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe",
            "ggml-base.en": "a03779c86df3323075f5e796cb2ce5029f00ec8869eee3fdfb897afe36c6d002",
            "ggml-small": "1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b",
            "ggml-small.en": "c6138d6d58ecc8322097e0f987c32f1be8bb0a18532a3f88f734d1bbf9c41e5d",
            "ggml-medium": "6c14d5adee5f86394037b4e4e8b59f1673b6cee10e3cf0b11bbdbee79c156208",
            "ggml-medium.en": "cc37e93478338ec7700281a7ac30a10128929eb8f427dda2e865faa8f6da4356",
            "ggml-large-v2": "9a423fe4d40c82774b6af34115b8b935f34152246eb19e80e376071d3f999487",
            "ggml-large-v3": "64d182b440b98d5203c4f9bd541544d84c605196c4f7b845dfa11fb23594d1e2",
            "ggml-large-v3-turbo": "1fc70f774d38eb169993ac391eea357ef47c88757ef72ee5943879b7e8e2bc69",
            "ggml-large-v3-turbo-q5_0": "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2",
        ]

        var sha256: String { Self.sha256ByName[name] ?? "" }

        var downloadURL: URL {
            URL(string: "https://huggingface.co/ggerganov/whisper.cpp/resolve/\(Self.pinnedCommit)/\(filename)")!
        }
    }

    static let availableModels: [WhisperModel] = [
        WhisperModel(
            name: "ggml-tiny",
            displayName: "Tiny",
            sizeDescription: "75 MB",
            speed: 0.95,
            accuracy: 0.60,
            isEnglishOnly: false,
            ramUsage: "~0.3 GB",
            description: "Fastest model, suitable for quick drafts"
        ),
        WhisperModel(
            name: "ggml-tiny.en",
            displayName: "Tiny (English)",
            sizeDescription: "75 MB",
            speed: 0.95,
            accuracy: 0.65,
            isEnglishOnly: true,
            ramUsage: "~0.3 GB",
            description: "English-optimized tiny model"
        ),
        WhisperModel(
            name: "ggml-base",
            displayName: "Base",
            sizeDescription: "142 MB",
            speed: 0.85,
            accuracy: 0.72,
            isEnglishOnly: false,
            ramUsage: "~0.5 GB",
            description: "Good balance for everyday use"
        ),
        WhisperModel(
            name: "ggml-base.en",
            displayName: "Base (English)",
            sizeDescription: "142 MB",
            speed: 0.85,
            accuracy: 0.75,
            isEnglishOnly: true,
            ramUsage: "~0.5 GB",
            description: "English-optimized base model"
        ),
        WhisperModel(
            name: "ggml-small",
            displayName: "Small",
            sizeDescription: "466 MB",
            speed: 0.65,
            accuracy: 0.82,
            isEnglishOnly: false,
            ramUsage: "~1.0 GB",
            description: "Higher accuracy, moderate speed"
        ),
        WhisperModel(
            name: "ggml-small.en",
            displayName: "Small (English)",
            sizeDescription: "466 MB",
            speed: 0.65,
            accuracy: 0.85,
            isEnglishOnly: true,
            ramUsage: "~1.0 GB",
            description: "English-optimized small model"
        ),
        WhisperModel(
            name: "ggml-medium",
            displayName: "Medium",
            sizeDescription: "1.5 GB",
            speed: 0.45,
            accuracy: 0.90,
            isEnglishOnly: false,
            ramUsage: "~2.6 GB",
            description: "High accuracy for demanding tasks"
        ),
        WhisperModel(
            name: "ggml-medium.en",
            displayName: "Medium (English)",
            sizeDescription: "1.5 GB",
            speed: 0.45,
            accuracy: 0.92,
            isEnglishOnly: true,
            ramUsage: "~2.6 GB",
            description: "English-optimized medium model"
        ),
        WhisperModel(
            name: "ggml-large-v2",
            displayName: "Large v2",
            sizeDescription: "2.9 GB",
            speed: 0.30,
            accuracy: 0.96,
            isEnglishOnly: false,
            ramUsage: "~3.8 GB",
            description: "Very high accuracy, slower processing"
        ),
        WhisperModel(
            name: "ggml-large-v3",
            displayName: "Large v3",
            sizeDescription: "2.9 GB",
            speed: 0.30,
            accuracy: 0.98,
            isEnglishOnly: false,
            ramUsage: "~3.9 GB",
            description: "Best accuracy, slower processing"
        ),
        WhisperModel(
            name: "ggml-large-v3-turbo",
            displayName: "Large v3 Turbo",
            sizeDescription: "1.5 GB",
            speed: 0.75,
            accuracy: 0.97,
            isEnglishOnly: false,
            ramUsage: "~1.8 GB",
            description: "Best balance of accuracy and speed"
        ),
        WhisperModel(
            name: "ggml-large-v3-turbo-q5_0",
            displayName: "Large v3 Turbo (Q5)",
            sizeDescription: "547 MB",
            speed: 0.75,
            accuracy: 0.95,
            isEnglishOnly: false,
            ramUsage: "~1.0 GB",
            description: "Quantized turbo — great accuracy, small size"
        ),
    ]

    // MARK: - State

    var downloadProgress: [String: Double] = [:]
    var isDownloading: [String: Bool] = [:]
    var downloadedModels: Set<String> = []
    /// Last download error per model name; cleared when a download starts or the model is deleted.
    var downloadErrors: [String: String] = [:]

    private var activeTasks: [String: URLSessionDownloadTask] = [:]
    private var progressObservations: [String: NSKeyValueObservation] = [:]

    // MARK: - Paths

    private var modelsDirectory: URL {
        let appSupport = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first!
        return appSupport.appendingPathComponent("Diduny/models")
    }

    override private init() {
        super.init()
        ensureModelsDirectory()
        refreshDownloadedModels()
    }

    // MARK: - Public API

    func modelPath(for model: WhisperModel) -> String {
        modelsDirectory.appendingPathComponent(model.filename).path
    }

    func isModelDownloaded(_ model: WhisperModel) -> Bool {
        downloadedModels.contains(model.name)
    }

    func selectedModel() -> WhisperModel? {
        let name = SettingsStorage.shared.selectedWhisperModel
        guard let model = Self.availableModels.first(where: { $0.name == name }) else { return nil }
        return isModelDownloaded(model) ? model : nil
    }

    func downloadModel(_ model: WhisperModel) {
        guard activeTasks[model.name] == nil else { return }

        Log.whisper.info("Starting download: \(model.displayName)")
        isDownloading[model.name] = true
        downloadProgress[model.name] = 0
        downloadErrors[model.name] = nil

        let task = URLSession.shared.downloadTask(with: model.downloadURL) { [weak self] tempURL, response, error in
            let statusCode = (response as? HTTPURLResponse)?.statusCode
            let isOK = statusCode.map { (200 ... 299).contains($0) } ?? true
            // Hashed here, off the main thread, while URLSession still keeps the file.
            let hashMatches = tempURL.map { Self.fileMatches($0, sha256: model.sha256) } ?? true
            if !hashMatches, let tempURL { try? FileManager.default.removeItem(at: tempURL) }
            DispatchQueue.main.async {
                if let statusCode, !isOK {
                    self?.handleDownloadCompletion(model: model, tempURL: nil, error: NSError(domain: "WhisperModelManager", code: statusCode, userInfo: [NSLocalizedDescriptionKey: "HTTP \(statusCode)"]))
                } else if !hashMatches {
                    self?.handleDownloadCompletion(model: model, tempURL: nil, error: NSError(domain: "WhisperModelManager", code: -1, userInfo: [NSLocalizedDescriptionKey: String(localized: "The downloaded model is damaged. Try again.")]))
                } else {
                    self?.handleDownloadCompletion(model: model, tempURL: tempURL, error: error)
                }
            }
        }

        // Observe progress
        let observation = task.progress.observe(\.fractionCompleted) { [weak self] progress, _ in
            DispatchQueue.main.async {
                self?.downloadProgress[model.name] = progress.fractionCompleted
            }
        }
        progressObservations[model.name] = observation

        activeTasks[model.name] = task
        task.resume()
    }

    func cancelDownload(_ model: WhisperModel) {
        activeTasks[model.name]?.cancel()
        cleanupDownload(model)
    }

    func deleteModel(_ model: WhisperModel) {
        cancelDownload(model)
        let path = modelPath(for: model)
        try? FileManager.default.removeItem(atPath: path)
        downloadedModels.remove(model.name)
        downloadErrors[model.name] = nil

        // If deleted model was selected, clear selection
        if SettingsStorage.shared.selectedWhisperModel == model.name {
            SettingsStorage.shared.selectedWhisperModel = ""
        }

        Log.whisper.info("Deleted model: \(model.displayName)")
    }

    // MARK: - Private

    private func ensureModelsDirectory() {
        try? FileManager.default.createDirectory(at: modelsDirectory, withIntermediateDirectories: true)
    }

    private func refreshDownloadedModels() {
        downloadedModels = Set(Self.availableModels.compactMap { model in
            FileManager.default.fileExists(atPath: modelPath(for: model)) ? model.name : nil
        })
    }

    private func handleDownloadCompletion(model: WhisperModel, tempURL: URL?, error: Error?) {
        defer { cleanupDownload(model) }

        if let error {
            if (error as NSError).code == NSURLErrorCancelled { return }
            Log.whisper.error("Download failed for \(model.displayName): \(error.localizedDescription)")
            downloadErrors[model.name] = error.localizedDescription
            return
        }

        guard let tempURL else {
            Log.whisper.error("Download completed but no file URL for \(model.displayName)")
            return
        }

        let destination = modelsDirectory.appendingPathComponent(model.filename)
        do {
            // Remove existing file if present
            try? FileManager.default.removeItem(at: destination)
            try FileManager.default.moveItem(at: tempURL, to: destination)
            downloadedModels.insert(model.name)

            // Auto-select if no model selected
            if SettingsStorage.shared.selectedWhisperModel.isEmpty {
                SettingsStorage.shared.selectedWhisperModel = model.name
            }

            Log.whisper.info("Download complete: \(model.displayName)")
        } catch {
            Log.whisper.error("Failed to save model \(model.displayName): \(error.localizedDescription)")
            downloadErrors[model.name] = error.localizedDescription
        }
    }

    /// True when the file's SHA-256 equals `sha256` (lowercase hex). Reads in 1 MB chunks.
    static func fileMatches(_ url: URL, sha256: String) -> Bool {
        guard let handle = try? FileHandle(forReadingFrom: url) else { return false }
        defer { try? handle.close() }
        var hasher = SHA256()
        while let chunk = try? handle.read(upToCount: 1 << 20), !chunk.isEmpty {
            hasher.update(data: chunk)
        }
        let digest = hasher.finalize().map { String(format: "%02x", $0) }.joined()
        return digest == sha256
    }

    private func cleanupDownload(_ model: WhisperModel) {
        progressObservations[model.name]?.invalidate()
        progressObservations[model.name] = nil
        activeTasks[model.name] = nil
        isDownloading[model.name] = false
        downloadProgress[model.name] = nil
    }
}
