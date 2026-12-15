import FluidAudio
import Foundation

/// The Parakeet-family batch models FluidAudio runs on this Mac (Apple silicon). The person picks one for
/// the Parakeet engine (`SettingsStorage.selectedParakeetModel`, V3 by default); the Benchmark can run each.
/// The raw value is stored in settings.
enum ParakeetModel: String, CaseIterable, Sendable {
    case v3
    case ultra
    case redux
    case v2
    case phonon2
    case tdtCtc110m = "110m"

    /// The model the Parakeet engine uses; V3 when nothing (or an unknown value) is stored.
    static var selected: ParakeetModel { SettingsStorage.shared.selectedParakeetModel }

    var version: AsrModelVersion {
        switch self {
        case .v3: .v3
        case .ultra: .ultra
        case .redux: .redux
        case .v2: .v2
        case .phonon2: .phonon2
        case .tdtCtc110m: .tdtCtc110m
        }
    }

    /// Benchmark engine and Local models row id. V3 keeps `parakeet-v3` (stored provider id, old Benchmark results).
    var engineID: String { self == .v3 ? EngineID.parakeet.rawValue : "parakeet-\(rawValue)" }

    var displayName: String {
        switch self {
        case .v3: "Parakeet V3"
        case .ultra: "Parakeet Ultra"
        case .redux: "Parakeet Redux"
        case .v2: "Parakeet V2"
        case .phonon2: "Phonon-2"
        case .tdtCtc110m: "Parakeet 110M"
        }
    }

    /// What the model is for, under its name in Local models.
    var subtitle: String {
        switch self {
        case .v3: String(localized: "25 languages · fast")
        case .ultra: String(localized: "25 languages · most accurate")
        case .redux: String(localized: "25 languages · smallest · first start takes minutes")
        case .v2: String(localized: "English only · accurate")
        case .phonon2: String(localized: "English only · fastest")
        case .tdtCtc110m: String(localized: "English only · smallest")
        }
    }

    /// About the download size (the files FluidAudio fetches from Hugging Face).
    var downloadBytes: Int64 {
        switch self {
        case .v3: ParakeetProvider.downloadBytes
        case .ultra: 630_000_000
        case .redux: 220_000_000
        case .v2: 460_000_000
        case .phonon2: 380_000_000
        case .tdtCtc110m: 230_000_000
        }
    }

    var isEnglishOnly: Bool {
        switch self {
        case .v2, .phonon2, .tdtCtc110m: true
        case .v3, .ultra, .redux: false
        }
    }

    /// What the engine comparison lists for this model.
    var languages: EngineLanguageList { isEnglishOnly ? EngineLanguages.english : EngineLanguages.parakeet }

    /// Redux and Phonon-2 use Core ML ops of macOS 15; FluidAudio refuses them on macOS 14.
    var needsMacOS15: Bool { self == .redux || self == .phonon2 }

    func isSupported(appleSilicon: Bool = ParakeetModelStore.isSupportedHardware,
                     macOSMajor: Int = ProcessInfo.processInfo.operatingSystemVersion.majorVersion) -> Bool
    {
        appleSilicon && (!needsMacOS15 || macOSMajor >= 15)
    }

    var directory: URL { AsrModels.defaultCacheDirectory(for: version) }
    var isDownloaded: Bool { AsrModels.modelsExist(at: directory, version: version) }

    /// The vocabulary model serves every Parakeet model: it is deleted only with the last one.
    static func keepsVocabularyModel(afterDeleting model: ParakeetModel, isDownloaded: (ParakeetModel) -> Bool) -> Bool {
        allCases.contains { $0 != model && isDownloaded($0) }
    }
}
