import Foundation

/// What one text frame of the Diduny realtime socket means, in the order `CloudRealtimeService` checks it.
enum RealtimeFrame: Equatable {
    /// `{"type":"proxy_ready"}` (other keys allowed).
    case proxyReady
    /// `{"type":"cleaned","text":…}`: cleaned text the proxy sends right before `finished`.
    case cleaned(String)
    /// A String `error` without a `tokens` key (a JSON null counts as a key).
    case proxyError(String)
    /// Anything else that decodes as a `RealtimeResponse`.
    case response(RealtimeResponse)
    /// Invalid JSON or not an object.
    case unparseable

    static func classify(_ data: Data) -> RealtimeFrame {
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
}
