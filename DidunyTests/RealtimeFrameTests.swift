@testable import Diduny
import Foundation
import Testing

/// NET-2 safety net: what each realtime frame means. `legacyClassify` is the check order before NET-2
/// (three JSONSerialization parses, then JSONDecoder); `RealtimeFrame.classify` must agree with it on every frame.
struct RealtimeFrameTests {
    private static func legacyClassify(_ data: Data) -> RealtimeFrame {
        if let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
           json["type"] as? String == "proxy_ready" {
            return .proxyReady
        }
        if let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
           json["type"] as? String == "cleaned", let cleaned = json["text"] as? String {
            return .cleaned(cleaned)
        }
        if let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
           let errorMsg = json["error"] as? String,
           json["tokens"] == nil {
            return .proxyError(errorMsg)
        }
        guard let response = try? JSONDecoder().decode(RealtimeResponse.self, from: data) else { return .unparseable }
        return .response(response)
    }

    private static func response(_ json: String) -> RealtimeResponse {
        // swiftlint:disable:next force_try
        try! JSONDecoder().decode(RealtimeResponse.self, from: Data(json.utf8))
    }

    static let frames: [String] = [
        #"{"type":"proxy_ready"}"#,
        #"{"type":"proxy_ready","session":"s1","tokens":[]}"#,
        #"{"type":"cleaned","text":"Привіт, світ."}"#,
        #"{"type":"cleaned"}"#,
        #"{"type":"cleaned","text":5}"#,
        #"{"type":5,"tokens":[{"text":"a"}]}"#,
        #"{"error":"x"}"#,
        #"{"error":"x","tokens":null}"#,
        #"{"error":"x","tokens":[]}"#,
        #"{"error":{"code":1}}"#,
        #"{"error_code":"c","error_message":"m"}"#,
        #"{"errorCode":"c","errorMessage":"m"}"#,
        #"{"message":"m"}"#,
        #"{"tokens":[{"text":"w1","is_final":true},{"token":" w2","isFinal":false},{"word":"w3","final":"yes"}]}"#,
        #"{"tokens":[{"text":42},{"text":1.5},{"text":true}]}"#,
        #"{"tokens":[{"text":"w1","speaker":"1"},{"text":"w2","speaker_id":2},{"text":"w3","speaker_index":3}]}"#,
        #"{"tokens":[{"text":"w1","start_ms":10,"end_ms":20.4,"language":"uk","source_language":"en","translation_status":"translation"}]}"#,
        #"{"tokens":[{"text":"w1","startMs":"10","endMs":"x","sourceLanguage":"en","translationStatus":"original"}]}"#,
        #"{"words":[{"text":"w1"}]}"#,
        #"{"tokens":[{"text":"<end>"},{"text":"w1"}]}"#,
        #"{"tokens":["bad"],"words":[{"text":"w1"}]}"#,
        #"{"finished":true}"#,
        #"{"is_finished":1}"#,
        #"{"tokens":[{"text":"w1"}],"finished":true}"#,
        #"{"type":"proxy_ready","type":"cleaned","text":"t"}"#,
        #"{"type":"cleaned","text":"a","text":"b"}"#,
        #"{"error":"x","error":"y"}"#,
        #"{"tokens":[{"text":"w1","start_ms":99999999999999999999}]}"#,
        #"{}"#,
        #"[]"#,
        #""abc""#,
        #"42"#,
        #"null"#,
        #"{"tokens":"#,
        "",
    ]

    @Test("classify agrees with the pre-NET-2 order on every frame", arguments: frames)
    func agreesWithLegacy(frame: String) {
        let data = Data(frame.utf8)
        #expect(RealtimeFrame.classify(data) == Self.legacyClassify(data))
    }

    @Test func namedCases() {
        func classify(_ json: String) -> RealtimeFrame { RealtimeFrame.classify(Data(json.utf8)) }
        #expect(classify(#"{"type":"proxy_ready"}"#) == .proxyReady)
        #expect(classify(#"{"type":"proxy_ready","session":"s1"}"#) == .proxyReady)
        #expect(classify(#"{"type":"cleaned","text":"Привіт"}"#) == .cleaned("Привіт"))
        #expect(classify(#"{"type":"cleaned"}"#) == .response(Self.response(#"{"type":"cleaned"}"#)))
        #expect(classify(#"{"error":"x"}"#) == .proxyError("x"))
        #expect(classify(#"{"error":"x","tokens":null}"#) == .response(Self.response(#"{"error":"x","tokens":null}"#)))
        #expect(classify(#"{"error":"x","tokens":[]}"#) == .response(Self.response(#"{"error":"x","tokens":[]}"#)))
        #expect(classify(#"{"error":{"code":1}}"#) == .response(Self.response(#"{}"#)))
        #expect(classify(#"[]"#) == .unparseable)
        #expect(classify(#""abc""#) == .unparseable)
        #expect(classify("") == .unparseable)

        guard case let .response(error) = classify(#"{"error_code":"c","error_message":"m"}"#) else {
            Issue.record("expected a response"); return
        }
        #expect(error.errorCode == "c")
        #expect(error.errorMessage == "m")
        guard case let .response(message) = classify(#"{"message":"m"}"#) else { Issue.record("expected a response"); return }
        #expect(message.errorMessage == "m")

        let tokensJSON = #"{"tokens":[{"text":"w1","is_final":true},{"token":" w2","isFinal":false},{"word":7,"final":"yes","speaker_id":2}]}"#
        guard case let .response(tokens) = classify(tokensJSON) else { Issue.record("expected a response"); return }
        #expect(tokens.tokens?.map(\.text) == ["w1", " w2", "7"])
        #expect(tokens.tokens?.map(\.isFinal) == [true, false, true])
        #expect(tokens.tokens?.last?.speaker == "2")

        guard case let .response(finished) = classify(#"{"is_finished":true}"#) else { Issue.record("expected a response"); return }
        #expect(finished.finished == true)
    }

    /// Clock and CPU of 10 000 token frames; the numbers go into the PR (no threshold).
    @Test func classifyTenThousandTokenFrames() {
        let frame = Data(#"{"tokens":[{"text":" w1","is_final":false,"speaker":"1","start_ms":120,"end_ms":360,"language":"uk"},{"text":" w2","is_final":false,"speaker":"1","start_ms":360,"end_ms":540,"language":"uk"}]}"#.utf8)
        let clock = ContinuousClock()
        var count = 0
        let elapsed = clock.measure {
            for _ in 0 ..< 10000 {
                if case .response = RealtimeFrame.classify(frame) { count += 1 }
            }
        }
        #expect(count == 10000)
        print("NET-2 classify 10000 token frames: \(elapsed)")
    }
}
