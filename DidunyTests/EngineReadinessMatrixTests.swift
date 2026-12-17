@testable import Diduny
import Testing

/// MEET-2 safety net: readiness of every engine in every key / hardware / download / Apple speech state, as the
/// live source answers it. The same table must come out of `EngineReadinessCache`.
@MainActor
struct EngineReadinessMatrixTests {
    struct State: CustomStringConvertible, Sendable {
        let key: Bool, appleSilicon: Bool, parakeet: Bool, apple: Bool
        var description: String { "key \(key) silicon \(appleSilicon) parakeet \(parakeet) apple \(apple)" }
    }

    static let states: [State] = [false, true].flatMap { key in
        [false, true].flatMap { silicon in
            [false, true].flatMap { parakeet in
                [false, true].map { apple in State(key: key, appleSilicon: silicon, parakeet: parakeet, apple: apple) }
            }
        }
    }

    static func source(_ state: State) -> LiveEngineReadinessSource {
        LiveEngineReadinessSource(
            hasKey: { _ in state.key },
            isAppleSilicon: { state.appleSilicon },
            isParakeetDownloaded: { state.parakeet },
            appleSpeechOnThisMac: { state.apple }
        )
    }

    /// The golden answer, written from the rules the live source follows today.
    static func expected(_ engine: EngineID, _ state: State) -> EngineReadiness? {
        switch engine {
        case .didunyCloud, .whisper: .ready
        case .elevenLabs: state.key ? .ready : .needsKey
        case .appleSpeech: state.apple ? .ready : .unavailable
        case .parakeet: !state.appleSilicon ? .unsupportedHardware : (state.parakeet ? .ready : nil) // nil: notDownloaded
        }
    }

    @Test("live source matches the golden table", arguments: states)
    func liveSource(state: State) {
        for engine in EngineID.allCases {
            let value = Self.source(state).readiness(of: engine)
            if let want = Self.expected(engine, state) {
                #expect(value == want, "\(engine) \(state)")
            } else if case .notDownloaded = value {} else {
                Issue.record("\(engine) \(state): \(value)")
            }
        }
    }

    @Test("the cache gives the same table", arguments: states)
    func throughTheCache(state: State) {
        let cache = EngineReadinessCache(base: { Self.source(state) }, hasKey: { _ in state.key }, observe: false)
        for engine in EngineID.allCases {
            #expect(cache.readiness(of: engine) == Self.source(state).readiness(of: engine), "\(engine) \(state)")
        }
    }
}
