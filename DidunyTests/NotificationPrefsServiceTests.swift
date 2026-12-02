@testable import Diduny
import Foundation
import Testing

@MainActor
struct NotificationPrefsServiceTests {
    private nonisolated static func reply(_ request: URLRequest, _ body: String, status: Int = 200) -> (Data, HTTPURLResponse) {
        (Data(body.utf8), HTTPURLResponse(url: request.url!, statusCode: status, httpVersion: nil, headerFields: nil)!)
    }

    @Test("Reads the preferences and turns one kind on with a PUT of only that kind")
    func readAndToggle() async throws {
        let all = #"{"quotaLow":true,"quotaExhausted":true,"billingFailed":true,"subscriptionEnding":true,"news":false}"#
        let service = NotificationPrefsService(baseURL: { "https://proxy.example/" }) { request in
            #expect(request.url?.absoluteString == "https://proxy.example/api/v1/notifications/prefs")
            if request.httpMethod == "PUT" {
                let body = try JSONSerialization.jsonObject(with: request.httpBody ?? Data()) as? [String: Bool]
                #expect(body == ["news": true])
                return Self.reply(request, all.replacingOccurrences(of: #""news":false"#, with: #""news":true"#))
            }
            return Self.reply(request, all)
        }

        await service.refresh()
        #expect(service.prefs?[.news] == false)
        #expect(service.prefs?[.quotaLow] == true)

        await service.set(.news, true)
        #expect(service.prefs?[.news] == true)
        #expect(service.errorMessage == nil)
    }

    @Test("A failed save says so")
    func failure() async {
        let service = NotificationPrefsService(baseURL: { "https://proxy.example" }) { request in
            Self.reply(request, #"{"error":"down"}"#, status: 503)
        }
        await service.set(.news, true)
        #expect(service.errorMessage == "Couldn't update notifications. Try again.")
    }
}
