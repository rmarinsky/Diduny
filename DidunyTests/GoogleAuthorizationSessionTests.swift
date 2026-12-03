@testable import Diduny
import XCTest

/// The real loopback listener: the other auth tests use a fake Google session, so nothing started it.
@MainActor
final class GoogleAuthorizationSessionTests: XCTestCase {
    func testRedirectToTheLoopbackListenerReturnsTheCode() async throws {
        let session = try await GoogleAuthorizationSession.start(clientID: "client")
        let query = URLComponents(url: session.authorizationURL, resolvingAgainstBaseURL: false)?.queryItems ?? []
        let redirect = try XCTUnwrap(query.first { $0.name == "redirect_uri" }?.value)
        let state = try XCTUnwrap(query.first { $0.name == "state" }?.value)

        let url = try XCTUnwrap(URL(string: "\(redirect)?state=\(state)&code=the-code"))
        let (_, response) = try await URLSession(configuration: .ephemeral).data(from: url)
        XCTAssertEqual((response as? HTTPURLResponse)?.statusCode, 200)

        let grant = try await session.grant()
        XCTAssertEqual(grant.code, "the-code")
        XCTAssertEqual(grant.redirectURI, redirect)
    }
}
