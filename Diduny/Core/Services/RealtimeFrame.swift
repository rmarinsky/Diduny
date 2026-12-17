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

    /// One JSON decode per frame (NET-2); the checks keep their order: proxy_ready, cleaned, proxy error, response.
    static func classify(_ data: Data) -> RealtimeFrame {
        guard let envelope = try? decoder.decode(Envelope.self, from: data) else { return .unparseable }
        if envelope.type == "proxy_ready" { return .proxyReady }
        if envelope.type == "cleaned", let text = envelope.text { return .cleaned(text) }
        if let error = envelope.error, !envelope.hasTokensKey { return .proxyError(error) }
        return .response(envelope.response)
    }

    /// JSONDecoder keeps no state between decodes.
    private static let decoder = JSONDecoder()

    private struct Envelope: Decodable {
        let type: String?
        let text: String?
        /// Only a String counts, as before.
        let error: String?
        /// True also for `"tokens": null`.
        let hasTokensKey: Bool
        let response: RealtimeResponse

        private enum CodingKeys: String, CodingKey {
            case type, text, error, tokens
        }

        init(from decoder: Decoder) throws {
            let container = try decoder.container(keyedBy: CodingKeys.self)
            type = try? container.decode(String.self, forKey: .type)
            text = try? container.decode(String.self, forKey: .text)
            error = try? container.decode(String.self, forKey: .error)
            hasTokensKey = container.contains(.tokens)
            response = try RealtimeResponse(from: decoder)
        }
    }
}
