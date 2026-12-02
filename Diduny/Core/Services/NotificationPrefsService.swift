import Foundation

/// Which messages the Diduny bot sends to the linked messenger (Telegram).
@Observable
@MainActor
final class NotificationPrefsService {
    static let shared = NotificationPrefsService()

    /// The server's kinds, in display order.
    enum Kind: String, CaseIterable, Identifiable {
        case quotaLow = "quota_low"
        case quotaExhausted = "quota_exhausted"
        case billingFailed = "billing_failed"
        case subscriptionEnding = "subscription_ending"
        case news

        var id: String { rawValue }
    }

    typealias Transport = @Sendable (URLRequest) async throws -> (Data, HTTPURLResponse)

    /// nil until read.
    private(set) var prefs: [Kind: Bool]?
    private(set) var errorMessage: String?

    private let baseURL: @MainActor () -> String
    private let transport: Transport

    init(baseURL: @escaping @MainActor () -> String = { SettingsStorage.shared.proxyBaseURL },
         transport: @escaping Transport = { try await AuthService.shared.performWithAuth($0) })
    {
        self.baseURL = baseURL
        self.transport = transport
    }

    func refresh() async {
        guard let url = url() else { return }
        await load(URLRequest(url: url))
    }

    /// Turns one kind on or off; the server answers with every preference.
    func set(_ kind: Kind, _ enabled: Bool) async {
        guard let url = url() else { return }
        var request = URLRequest(url: url)
        request.httpMethod = "PUT"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try? JSONEncoder().encode([kind.rawValue: enabled])
        prefs?[kind] = enabled
        await load(request)
    }

    func reset() {
        prefs = nil
        errorMessage = nil
    }

    private func url() -> URL? {
        URL(string: baseURL().trimmingCharacters(in: CharacterSet(charactersIn: "/")) + "/api/v1/notifications/prefs")
    }

    private func load(_ request: URLRequest) async {
        do {
            let (data, response) = try await transport(request)
            guard (200 ... 299).contains(response.statusCode),
                  let values = try? JSONDecoder().decode([String: Bool].self, from: data)
            else { throw URLError(.badServerResponse) }
            prefs = Dictionary(uniqueKeysWithValues: Kind.allCases.compactMap { kind in
                values[kind.rawValue].map { (kind, $0) }
            })
            errorMessage = nil
        } catch {
            errorMessage = String(localized: "Couldn't update notifications. Try again.")
        }
    }
}
