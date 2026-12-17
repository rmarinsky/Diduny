import Foundation

// MARK: - Realtime Token

struct RealtimeToken: Identifiable, Equatable {
    let id: UUID
    let text: String
    let isFinal: Bool
    let speaker: String?
    let startMs: Int
    let endMs: Int
    let language: String?
    let sourceLanguage: String?
    let translationStatus: String?

    init(
        text: String,
        isFinal: Bool,
        speaker: String? = nil,
        startMs: Int = 0,
        endMs: Int = 0,
        language: String? = nil,
        sourceLanguage: String? = nil,
        translationStatus: String? = nil
    ) {
        self.id = UUID()
        self.text = text
        self.isFinal = isFinal
        self.speaker = speaker
        self.startMs = startMs
        self.endMs = endMs
        self.language = language
        self.sourceLanguage = sourceLanguage
        self.translationStatus = translationStatus
    }
}

// MARK: - Transcript Segment

struct TranscriptSegment: Identifiable {
    let id: UUID
    var speaker: String?
    private(set) var tokens: [RealtimeToken]
    /// Concatenated token text, maintained incrementally by append(_:).
    /// Stored rather than computed: the growing segment is on screen and
    /// re-rendered on every token, so re-joining all tokens per access made
    /// live-transcript cost O(n²) over a long single-speaker stretch.
    private(set) var text: String
    var startMs: Int

    init(speaker: String? = nil, tokens: [RealtimeToken] = [], startMs: Int = 0) {
        self.id = UUID()
        self.speaker = speaker
        self.tokens = tokens
        self.text = tokens.map(\.text).joined()
        self.startMs = startMs
    }

    mutating func append(_ token: RealtimeToken) {
        tokens.append(token)
        text += token.text
    }

    var isFinal: Bool {
        tokens.allSatisfy(\.isFinal)
    }

    var timestamp: String {
        let totalSeconds = startMs / 1000
        let minutes = totalSeconds / 60
        let seconds = totalSeconds % 60
        return String(format: "%02d:%02d", minutes, seconds)
    }
}

// MARK: - Connection Status

enum RealtimeConnectionStatus: Equatable {
    case disconnected
    case connecting
    case connected
    case reconnecting(attempt: Int)
    case failed(String)
}

enum RealtimeSegmentBoundary {
    case endpoint
    case finalize
}

// MARK: - Realtime Finalize

struct RealtimeFinalizeProfile: Equatable {
    let name: String
    let controlMessageDelayMs: Int
    let timeoutSeconds: TimeInterval
    let quietWindowSeconds: TimeInterval

    static let safe = RealtimeFinalizeProfile(
        name: "safe",
        controlMessageDelayMs: 350,
        timeoutSeconds: 5.0,
        quietWindowSeconds: 0.35
    )

    /// Callers flush the mic tail before finalizing (AudioRecorderService.flushRealtimeAudio),
    /// so no fixed delay is needed between the finalize and end-of-stream frames.
    static let dictationFast = RealtimeFinalizeProfile(
        name: "dictation_fast",
        controlMessageDelayMs: 0,
        timeoutSeconds: 1.2,
        quietWindowSeconds: 0.18
    )
}

struct RealtimeFinalizeResult: Equatable {
    let profileName: String
    let didReceiveFinishedSignal: Bool
    let durationMs: Int
    let tokensAfterFinalize: Int
    let charactersAfterFinalize: Int
    let timedOut: Bool
    let quietWindowReached: Bool

    static let skipped = RealtimeFinalizeResult(
        profileName: "skipped",
        didReceiveFinishedSignal: false,
        durationMs: 0,
        tokensAfterFinalize: 0,
        charactersAfterFinalize: 0,
        timedOut: false,
        quietWindowReached: true
    )
}

extension RealtimeToken {
    /// Translated output rather than spoken words.
    var isTranslationOutput: Bool {
        switch translationStatus?.lowercased() {
        case "translation", "translated", "target":
            true
        default:
            false
        }
    }
}

struct RealtimeSessionStopResult: Equatable {
    let text: String
    let preFinalizeText: String
    let optimisticCleanedText: String?
    let finalizeResult: RealtimeFinalizeResult
    /// Spoken words of a translation session, used when the output is switched.
    var originalText = ""
    /// Cleaned text the proxy pushed with `finished`; replaces the cleanup HTTP call.
    var serverCleanedText: String?

    var didReceiveFinalization: Bool {
        finalizeResult.didReceiveFinishedSignal
    }

    var textChangedAfterFinalize: Bool {
        text.trimmingCharacters(in: .whitespacesAndNewlines) !=
            preFinalizeText.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    static let empty = RealtimeSessionStopResult(
        text: "",
        preFinalizeText: "",
        optimisticCleanedText: nil,
        finalizeResult: .skipped
    )
}

// MARK: - Realtime Config

struct RealtimeAudioConfig: Equatable {
    let audioFormat: String
    let sampleRate: Int
    let numChannels: Int

    static let defaultPCM16kMono = RealtimeAudioConfig(
        audioFormat: "s16le",
        sampleRate: 16000,
        numChannels: 1
    )
}

struct RealtimeTranslationConfig: Equatable {
    enum Mode: Equatable {
        case twoWay(languageA: String, languageB: String)
        case oneWay(targetLanguage: String)
    }

    let mode: Mode
}

// MARK: - RT API Response

struct RealtimeResponse: Decodable, Equatable {
    let tokens: [RealtimeResponseToken]?
    let finished: Bool?
    let errorCode: String?
    let errorMessage: String?

    private enum CodingKeys: String, CodingKey {
        case tokens
        case words
        case finished
        case isFinished = "is_finished"
        case errorCode = "error_code"
        case errorCodeCamel = "errorCode"
        case errorMessage = "error_message"
        case errorMessageCamel = "errorMessage"
        case message
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)

        tokens = (try? container.decode([RealtimeResponseToken].self, forKey: .tokens))
            ?? (try? container.decode([RealtimeResponseToken].self, forKey: .words))
        finished = container.decodeBoolIfPresent(forKeys: [.finished, .isFinished])
        errorCode = container.decodeStringIfPresent(forKeys: [.errorCode, .errorCodeCamel])
        errorMessage = container.decodeStringIfPresent(forKeys: [.errorMessage, .errorMessageCamel, .message])
    }

    struct RealtimeResponseToken: Decodable, Equatable {
        let text: String
        let isFinal: Bool
        let speaker: String?
        let startMs: Int?
        let endMs: Int?
        let language: String?
        let sourceLanguage: String?
        let translationStatus: String?

        private enum CodingKeys: String, CodingKey {
            case text
            case token
            case word
            case isFinalSnake = "is_final"
            case isFinalCamel = "isFinal"
            case final
            case speaker
            case speakerId = "speaker_id"
            case speakerIndex = "speaker_index"
            case startMsSnake = "start_ms"
            case startMsCamel = "startMs"
            case endMsSnake = "end_ms"
            case endMsCamel = "endMs"
            case language
            case sourceLanguageSnake = "source_language"
            case sourceLanguageCamel = "sourceLanguage"
            case translationStatusSnake = "translation_status"
            case translationStatusCamel = "translationStatus"
        }

        init(from decoder: Decoder) throws {
            let container = try decoder.container(keyedBy: CodingKeys.self)

            // Keep token spacing exactly as provided by API (space/newline tokens are meaningful).
            text = container.decodeRawStringIfPresent(forKeys: [.text, .token, .word]) ?? ""
            isFinal = container.decodeBoolIfPresent(forKeys: [.isFinalSnake, .isFinalCamel, .final]) ?? false
            speaker = container.decodeStringIfPresent(forKeys: [.speaker, .speakerId, .speakerIndex])
            startMs = container.decodeIntIfPresent(forKeys: [.startMsSnake, .startMsCamel])
            endMs = container.decodeIntIfPresent(forKeys: [.endMsSnake, .endMsCamel])
            language = container.decodeStringIfPresent(forKeys: [.language])
            sourceLanguage = container.decodeStringIfPresent(forKeys: [.sourceLanguageSnake, .sourceLanguageCamel])
            translationStatus = container.decodeStringIfPresent(
                forKeys: [.translationStatusSnake, .translationStatusCamel]
            )
        }
    }
}

private extension KeyedDecodingContainer {
    func decodeRawStringIfPresent(forKeys keys: [Key]) -> String? {
        for key in keys {
            if let value = try? decodeIfPresent(String.self, forKey: key) {
                return value
            }

            if let value = try? decodeIfPresent(Int.self, forKey: key) {
                return String(value)
            }

            if let value = try? decodeIfPresent(Double.self, forKey: key) {
                if value.isFinite {
                    return Int(exactly: value).map { String($0) } ?? String(value)
                }
            }

            if let value = try? decodeIfPresent(Bool.self, forKey: key) {
                return value ? "true" : "false"
            }
        }

        return nil
    }

    func decodeStringIfPresent(forKeys keys: [Key]) -> String? {
        for key in keys {
            if let value = try? decodeIfPresent(String.self, forKey: key) {
                let trimmed = value.trimmingCharacters(in: .whitespacesAndNewlines)
                if !trimmed.isEmpty {
                    return trimmed
                }
            }

            if let value = try? decodeIfPresent(Int.self, forKey: key) {
                return String(value)
            }

            if let value = try? decodeIfPresent(Double.self, forKey: key) {
                if value.isFinite {
                    return Int(exactly: value).map { String($0) } ?? String(value)
                }
            }

            if let value = try? decodeIfPresent(Bool.self, forKey: key) {
                return value ? "true" : "false"
            }
        }

        return nil
    }

    func decodeBoolIfPresent(forKeys keys: [Key]) -> Bool? {
        for key in keys {
            if let value = try? decodeIfPresent(Bool.self, forKey: key) {
                return value
            }

            if let value = try? decodeIfPresent(Int.self, forKey: key) {
                return value != 0
            }

            if let value = try? decodeIfPresent(Double.self, forKey: key) {
                return value != 0
            }

            if let value = try? decodeIfPresent(String.self, forKey: key) {
                switch value.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() {
                case "1", "true", "t", "yes", "y", "final":
                    return true
                case "0", "false", "f", "no", "n":
                    return false
                default:
                    continue
                }
            }
        }

        return nil
    }

    func decodeIntIfPresent(forKeys keys: [Key]) -> Int? {
        for key in keys {
            if let value = try? decodeIfPresent(Int.self, forKey: key) {
                return value
            }

            if let value = try? decodeIfPresent(Double.self, forKey: key) {
                // A number beyond Int (a broken frame) is ignored instead of crashing the app.
                if value.isFinite, let rounded = Int(exactly: value.rounded()) {
                    return rounded
                }
            }

            if let value = try? decodeIfPresent(String.self, forKey: key) {
                let trimmed = value.trimmingCharacters(in: .whitespacesAndNewlines)
                if let intValue = Int(trimmed) {
                    return intValue
                }
                if let doubleValue = Double(trimmed), doubleValue.isFinite, let rounded = Int(exactly: doubleValue.rounded()) {
                    return rounded
                }
            }
        }

        return nil
    }
}
