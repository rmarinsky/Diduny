import AppKit
import Foundation
import Observation
import Speech

/// Readiness without a Keychain, file or Speech probe per view body (MEET-2). Probes once per engine and drops
/// its answers on key, model and language changes, when Diduny becomes active, before each start, and after 60 s.
/// Keys are never cached, only whether one exists.
@MainActor
@Observable
final class EngineReadinessCache: EngineReadinessSource {
    static let shared = EngineReadinessCache()
    static let maxAge: TimeInterval = 60

    /// Views that read readiness re-render when it changes.
    private(set) var revision = 0

    /// Nil: the live source, asking this cache whether a key exists (one Keychain read per provider, DICT-3).
    @ObservationIgnored private let base: (@MainActor () -> any EngineReadinessSource)?
    @ObservationIgnored private let hasKeyProbe: (String) -> Bool
    @ObservationIgnored private let now: () -> Date
    @ObservationIgnored private let appleLanguage: () -> String
    @ObservationIgnored private var table: [EngineID: EngineReadiness] = [:]
    @ObservationIgnored private var keys: [String: Bool] = [:]
    /// `table[.appleSpeech]` holds the answer for this language.
    @ObservationIgnored private var appleLanguageInTable: String?
    @ObservationIgnored private var filledAt: Date?
    @ObservationIgnored private var observers: [NSObjectProtocol] = []

    init(
        base: (@MainActor () -> any EngineReadinessSource)? = nil,
        hasKey: @escaping (String) -> Bool = { ProviderKeyStore.shared.hasKey(for: $0) },
        now: @escaping () -> Date = Date.init,
        appleLanguage: @escaping () -> String = { BenchmarkRunner.defaultLanguage },
        observe: Bool = true
    ) {
        self.base = base
        hasKeyProbe = hasKey
        self.now = now
        self.appleLanguage = appleLanguage
        guard observe else { return }
        let center = NotificationCenter.default
        for name in [ProviderKeyStore.didChange, NSApplication.didBecomeActiveNotification] {
            observers.append(center.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.invalidate() }
            })
        }
    }

    func readiness(of engine: EngineID) -> EngineReadiness {
        _ = revision
        expireIfOld()
        if engine == .appleSpeech {
            let language = appleLanguage()
            if appleLanguageInTable != language {
                table[.appleSpeech] = nil
                appleLanguageInTable = language
            }
        }
        if let cached = table[engine] { return cached }
        let source = base?() ?? LiveEngineReadinessSource(hasKey: { [unowned self] in hasKey(for: $0) })
        let value = source.readiness(of: engine)
        table[engine] = value
        return value
    }

    func hasKey(for providerID: String) -> Bool {
        _ = revision
        expireIfOld()
        if let cached = keys[providerID] { return cached }
        let value = hasKeyProbe(providerID)
        keys[providerID] = value
        return value
    }

    /// Drops every cached answer; views re-read on their next body.
    func invalidate() {
        table = [:]
        keys = [:]
        appleLanguageInTable = nil
        filledAt = nil
        SpeechRecognizerCache.invalidate()
        revision += 1
    }

    /// Answers older than `maxAge` are dropped without a `revision` change (a change during a body would loop).
    private func expireIfOld() {
        let current = now()
        guard let filledAt else {
            self.filledAt = current
            return
        }
        if current.timeIntervalSince(filledAt) > Self.maxAge {
            table = [:]
            keys = [:]
            appleLanguageInTable = nil
            SpeechRecognizerCache.invalidate()
            self.filledAt = current
        }
    }
}

/// Whether on-device speech recognition works for a language: one `SFSpeechRecognizer` per language until
/// the readiness cache drops its answers (creating one costs milliseconds).
@MainActor
enum SpeechRecognizerCache {
    private static var onDevice: [String: Bool] = [:]

    static func supportsOnDevice(_ language: String) -> Bool {
        if let known = onDevice[language] { return known }
        let value = SFSpeechRecognizer(locale: Locale(identifier: language))?.supportsOnDeviceRecognition == true
        onDevice[language] = value
        return value
    }

    static func invalidate() {
        onDevice = [:]
    }
}
