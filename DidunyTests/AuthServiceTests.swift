import SwiftUI
import XCTest
@testable import Diduny

final class AuthServiceTests: XCTestCase {
    private let sessionPresentKey = "_diduny_auth_session_present"
    private let migrationNoticeKey = "_diduny_auth_requires_relogin"
    private let legacySessionPresentKey = "_diduny_supabase_session_present"
    private var storedDefaults: [String: Any] = [:]

    override func setUp() {
        super.setUp()
        for key in [sessionPresentKey, migrationNoticeKey, legacySessionPresentKey] {
            storedDefaults[key] = UserDefaults.standard.object(forKey: key)
            UserDefaults.standard.removeObject(forKey: key)
        }
    }

    override func tearDown() {
        MockAuthURLProtocol.handler = nil
        for key in [sessionPresentKey, migrationNoticeKey, legacySessionPresentKey] {
            if let value = storedDefaults[key] {
                UserDefaults.standard.set(value, forKey: key)
            } else {
                UserDefaults.standard.removeObject(forKey: key)
            }
        }
        storedDefaults.removeAll()
        super.tearDown()
    }

    func test_legacySessionRequiresNewSignInBeforeLocalAccess() {
        UserDefaults.standard.set(true, forKey: legacySessionPresentKey)

        XCTAssertFalse(AuthService.hasStoredSession)
    }

    @MainActor
    func test_initClearsPreexistingPartialCredentials() {
        let store = MemoryAuthTokenStore(values: ["auth_access_token": "orphaned-access"])

        let service = makeService(store: store) { request in
            Self.response(for: request, body: #"{"message":"unused"}"#)
        }

        XCTAssertEqual(service.authState, .loggedOut)
        XCTAssertNil(store.read(key: "auth_access_token"))
        XCTAssertFalse(AuthService.hasStoredSession)
    }

    @MainActor
    func test_sendOtp_postsToOwnedBackendAndTransitionsToOtpSent() async throws {
        let service = makeService { request in
            XCTAssertEqual(request.url?.path, "/api/v1/auth/send-otp")
            XCTAssertEqual(request.httpMethod, "POST")
            XCTAssertEqual(
                try JSONSerialization.jsonObject(with: request.httpBody ?? Data()) as? [String: String],
                ["email": "roman@example.com"]
            )
            return Self.response(for: request, body: #"{"message":"OTP sent"}"#)
        }

        try await service.sendOtp(email: "roman@example.com")

        XCTAssertEqual(service.authState, .otpSent)
        XCTAssertEqual(service.pendingOtpEmail, "roman@example.com")
    }

    @MainActor
    func test_sendOtpRejectsMalformedEmailBeforeNetworkRequest() async {
        let service = makeService { request in
            XCTFail("Unexpected request to \(request.url?.absoluteString ?? "unknown URL")")
            return Self.response(for: request, body: #"{"message":"unused"}"#)
        }

        for email in ["", "roman", "@example.com", "roman@", "roman@example"] {
            do {
                try await service.sendOtp(email: email)
                XCTFail("Expected invalid email: \(email)")
            } catch {
                guard let authError = error as? AuthError, case .invalidEmail = authError else {
                    return XCTFail("Expected invalidEmail, got \(error)")
                }
            }
        }
    }

    @MainActor
    func test_verifyOtpRejectsMalformedCodeBeforeNetworkRequest() async {
        let service = makeService { request in
            XCTFail("Unexpected request to \(request.url?.absoluteString ?? "unknown URL")")
            return Self.response(for: request, body: #"{"message":"unused"}"#)
        }

        for code in ["", "12345", "1234567", "12A456", "١٢٣٤٥٦"] {
            do {
                try await service.verifyOtp(email: "roman@example.com", code: code)
                XCTFail("Expected invalid OTP: \(code)")
            } catch {
                guard let authError = error as? AuthError, case .invalidOtp = authError else {
                    return XCTFail("Expected invalidOtp, got \(error)")
                }
            }
        }
    }

    @MainActor
    func test_resendUsesSharedOtpDestinationAndCancellationClearsIt() async throws {
        let service = makeService { request in
            XCTAssertEqual(request.url?.path, "/api/v1/auth/send-otp")
            XCTAssertEqual(
                try JSONSerialization.jsonObject(with: request.httpBody ?? Data()) as? [String: String],
                ["email": "roman@example.com"]
            )
            return Self.response(for: request, body: #"{"message":"OTP sent"}"#)
        }

        try await service.sendOtp(email: "roman@example.com")
        try await service.resendOtp()

        XCTAssertEqual(service.pendingOtpEmail, "roman@example.com")

        service.cancelOtpFlow()

        XCTAssertEqual(service.authState, .loggedOut)
        XCTAssertNil(service.pendingOtpEmail)
    }

    @MainActor
    func test_cancelIgnoresLateResendResponse() async throws {
        let service = makeService { request in
            Self.response(for: request, body: #"{"message":"OTP sent"}"#)
        }
        try await service.sendOtp(email: "roman@example.com")

        let requestStarted = expectation(description: "Resend request started")
        let allowResponse = DispatchSemaphore(value: 0)
        MockAuthURLProtocol.handler = { request in
            requestStarted.fulfill()
            _ = allowResponse.wait(timeout: .now() + 2)
            return Self.response(for: request, body: #"{"message":"OTP sent"}"#)
        }

        let resend = Task { try await service.resendOtp() }
        await fulfillment(of: [requestStarted], timeout: 2)
        service.cancelOtpFlow()
        allowResponse.signal()
        try await resend.value

        XCTAssertEqual(service.authState, .loggedOut)
        XCTAssertNil(service.pendingOtpEmail)
    }

    @MainActor
    func test_cancelIgnoresLateVerificationResponse() async throws {
        let store = MemoryAuthTokenStore()
        let service = makeService(store: store) { request in
            Self.response(for: request, body: #"{"message":"OTP sent"}"#)
        }
        try await service.sendOtp(email: "roman@example.com")

        let requestStarted = expectation(description: "Verification request started")
        let allowResponse = DispatchSemaphore(value: 0)
        MockAuthURLProtocol.handler = { request in
            requestStarted.fulfill()
            _ = allowResponse.wait(timeout: .now() + 2)
            return Self.response(
                for: request,
                body: #"{"accessToken":"access","accessTokenExpiresAt":2000000,"refreshToken":"refresh"}"#
            )
        }

        let verification = Task {
            try await service.verifyOtp(email: "roman@example.com", code: "123456")
        }
        await fulfillment(of: [requestStarted], timeout: 2)
        service.cancelOtpFlow()
        allowResponse.signal()
        try await verification.value

        XCTAssertEqual(service.authState, .loggedOut)
        XCTAssertNil(store.read(key: "auth_access_token"))
        XCTAssertNil(store.read(key: "auth_refresh_token"))
    }

    @MainActor
    func test_verifyOtpStoresOwnedTokensAndUser() async throws {
        let store = MemoryAuthTokenStore()
        let service = makeService(store: store) { request in
            XCTAssertEqual(request.url?.path, "/api/v1/auth/verify-otp")
            XCTAssertEqual(
                try JSONSerialization.jsonObject(with: request.httpBody ?? Data()) as? [String: String],
                ["email": "roman@example.com", "otp": "123456"]
            )
            return Self.response(
                for: request,
                body: #"{"accessToken":"access","accessTokenExpiresAt":2000000,"refreshToken":"refresh","user":{"id":"user-1","email":"roman@example.com"}}"#
            )
        }

        try await service.verifyOtp(email: "roman@example.com", code: "123456")

        XCTAssertEqual(store.read(key: "auth_access_token"), "access")
        XCTAssertEqual(store.read(key: "auth_refresh_token"), "refresh")
        XCTAssertEqual(store.read(key: "auth_access_token_expires_at"), "2000000")
        XCTAssertEqual(store.read(key: "auth_user_email"), "roman@example.com")
        XCTAssertEqual(service.authState, .loggedIn)
    }

    @MainActor
    func test_userEmailIsCachedAndClearedOnLogout() async {
        let store = MemoryAuthTokenStore(values: [
            "auth_access_token": "access",
            "auth_access_token_expires_at": "2000000",
            "auth_refresh_token": "refresh",
            "auth_user_email": "roman@example.com",
        ])
        let service = makeService(store: store) { request in Self.response(for: request, body: "{}") }
        let reads = store.emailReads
        for _ in 0 ..< 5 { XCTAssertEqual(service.userEmail, "roman@example.com") }
        XCTAssertEqual(store.emailReads, reads, "a view redraw must not read the Keychain")

        await service.logout()
        XCTAssertNil(service.userEmail)
    }

    @MainActor
    func test_getAccessTokenRefreshesWhenExpiryIsNear() async throws {
        let store = MemoryAuthTokenStore(values: [
            "auth_access_token": "old-access",
            "auth_access_token_expires_at": "1050000",
            "auth_refresh_token": "old-refresh",
            "auth_user_email": "roman@example.com",
        ])
        let service = makeService(store: store) { request in
            XCTAssertEqual(request.url?.path, "/api/v1/auth/refresh")
            XCTAssertEqual(
                try JSONSerialization.jsonObject(with: request.httpBody ?? Data()) as? [String: String],
                ["refreshToken": "old-refresh"]
            )
            return Self.response(
                for: request,
                body: #"{"accessToken":"new-access","accessTokenExpiresAt":2000000,"refreshToken":"new-refresh"}"#
            )
        }

        let token = await service.getAccessToken()

        XCTAssertEqual(token, "new-access")
        XCTAssertEqual(store.read(key: "auth_refresh_token"), "new-refresh")
    }

    @MainActor
    func test_refreshClearsPartialCredentialsWhenRotatedTokenPersistenceFails() async {
        let store = MemoryAuthTokenStore(
            values: [
                "auth_access_token": "old-access",
                "auth_access_token_expires_at": "1050000",
                "auth_refresh_token": "old-refresh",
                "auth_user_email": "roman@example.com",
            ],
            failOnSaveKey: "auth_access_token"
        )
        let service = makeService(store: store) { request in
            Self.response(
                for: request,
                body: #"{"accessToken":"new-access","accessTokenExpiresAt":2000000,"refreshToken":"new-refresh"}"#
            )
        }

        let token = await service.getAccessToken()

        XCTAssertNil(token)
        XCTAssertNil(store.read(key: "auth_access_token"))
        XCTAssertNil(store.read(key: "auth_refresh_token"))
        XCTAssertNil(store.read(key: "auth_access_token_expires_at"))
        XCTAssertNil(store.read(key: "auth_user_email"))
        XCTAssertEqual(service.authState, .loggedOut)
    }

    @MainActor
    func test_refreshClearsCredentialsWhenRotatedResponseCannotBeDecoded() async {
        let store = MemoryAuthTokenStore(values: [
            "auth_access_token": "old-access",
            "auth_access_token_expires_at": "1050000",
            "auth_refresh_token": "old-refresh",
            "auth_user_email": "roman@example.com",
        ])
        let service = makeService(store: store) { request in
            Self.response(for: request, body: #"{"accessToken":"new-access"}"#)
        }

        let token = await service.getAccessToken()

        XCTAssertNil(token)
        XCTAssertNil(store.read(key: "auth_access_token"))
        XCTAssertNil(store.read(key: "auth_refresh_token"))
        XCTAssertNil(store.read(key: "auth_access_token_expires_at"))
        XCTAssertNil(store.read(key: "auth_user_email"))
        XCTAssertEqual(service.authState, .loggedOut)
    }

    @MainActor
    func test_logoutRevokesBearerSessionAndClearsLocalTokens() async throws {
        let store = MemoryAuthTokenStore(values: [
            "auth_access_token": "access",
            "auth_access_token_expires_at": "2000000",
            "auth_refresh_token": "refresh",
            "auth_user_email": "roman@example.com",
        ])
        let service = makeService(store: store) { request in
            XCTAssertEqual(request.url?.path, "/api/v1/auth/logout")
            XCTAssertEqual(request.value(forHTTPHeaderField: "Authorization"), "Bearer access")
            XCTAssertEqual(request.timeoutInterval, 10)
            XCTAssertNil(store.read(key: "auth_access_token"))
            XCTAssertNil(store.read(key: "auth_refresh_token"))
            return Self.response(for: request, body: #"{"message":"Logged out"}"#)
        }

        await service.logout()

        XCTAssertNil(store.read(key: "auth_access_token"))
        XCTAssertNil(store.read(key: "auth_refresh_token"))
        XCTAssertNil(store.read(key: "auth_access_token_expires_at"))
        XCTAssertNil(store.read(key: "auth_user_email"))
        XCTAssertEqual(service.authState, .loggedOut)
    }

    @MainActor
    func test_requestsCarryClientIdentityAnd426AsksForOneUpdateCheck() async throws {
        var updateChecks = 0
        let previous = AppUpgradeRequiredError.onUpgradeRequired
        AppUpgradeRequiredError.onUpgradeRequired = { updateChecks += 1 }
        defer { AppUpgradeRequiredError.onUpgradeRequired = previous }
        let service = makeService { request in
            for (field, value) in ClientIdentity.headers {
                XCTAssertEqual(request.value(forHTTPHeaderField: field), value, field)
            }
            return Self.response(for: request, status: 426, body: #"{"error":"upgrade_required","minBuild":900}"#)
        }

        for _ in 0 ..< 2 {
            do {
                try await service.sendOtp(email: "roman@example.com")
                XCTFail("426 must throw")
            } catch {
                XCTAssertTrue(error is AppUpgradeRequiredError)
                XCTAssertEqual(error.localizedDescription, "Update Diduny to continue")
            }
        }
        for _ in 0 ..< 100 where updateChecks == 0 {
            try await Task.sleep(for: .milliseconds(10))
        }
        try await Task.sleep(for: .milliseconds(50))

        XCTAssertEqual(updateChecks, 1)
        XCTAssertEqual(service.authState, .loggedOut)
    }

    func test_authErrorDescriptions() {
        XCTAssertEqual(AuthError.invalidURL.errorDescription, "Invalid auth URL")
        XCTAssertEqual(AuthError.invalidOtp.errorDescription, "Enter the six-digit code")
        XCTAssertEqual(AuthError.invalidResponse.errorDescription, "Invalid server response")
        XCTAssertEqual(AuthError.notAuthenticated.errorDescription, "Not authenticated — please log in")
        XCTAssertEqual(AuthError.serverError("Rate limited").errorDescription, "Rate limited")
    }

    // MARK: - Google

    @MainActor
    func test_googleSignInSendsTheCodeAndStoresNameAndPhoto() async throws {
        let google = FakeGoogleSession()
        let store = MemoryAuthTokenStore()
        var paths: [String] = []
        let service = makeService(store: store, google: google) { request in
            paths.append(request.url?.path ?? "")
            if request.url?.path == "/api/v1/auth/google/config" {
                return Self.response(for: request, body: #"{"clientId":"app-client"}"#)
            }
            XCTAssertEqual(
                try JSONSerialization.jsonObject(with: request.httpBody ?? Data()) as? [String: String],
                ["code": "auth-code", "codeVerifier": "verifier", "redirectUri": "http://127.0.0.1:5000/"]
            )
            return Self.response(for: request, body: #"""
            {"accessToken":"a","accessTokenExpiresAt":4102444800000,"refreshToken":"r",
             "user":{"id":"u","email":"roman@gmail.com","name":"Roman M",
                     "pictureUrl":"https://lh3.example/p.jpg","googleEmail":"roman@gmail.com"}}
            """#)
        }

        try await service.signInWithGoogle(browser: nil)

        XCTAssertEqual(paths, ["/api/v1/auth/google/config", "/api/v1/auth/google"])
        XCTAssertEqual(google.clientID, "app-client")
        XCTAssertEqual(google.opened, 1)
        XCTAssertTrue(service.isLoggedIn)
        XCTAssertFalse(service.isWaitingForGoogle)
        XCTAssertEqual(service.userEmail, "roman@gmail.com")
        XCTAssertEqual(service.googleAccount, AuthService.GoogleAccount(
            email: "roman@gmail.com", name: "Roman M", pictureURL: URL(string: "https://lh3.example/p.jpg")
        ))
        // The profile survives a relaunch.
        XCTAssertEqual(makeService(store: store) { Self.response(for: $0, body: "{}") }.googleAccount?.name, "Roman M")
    }

    @MainActor
    func test_googleSignInIsUnavailableWhenTheServerHasNoClient() async {
        let google = FakeGoogleSession()
        let service = makeService(google: google) { Self.response(for: $0, status: 404, body: #"{"error":"off"}"#) }

        do {
            try await service.signInWithGoogle(browser: nil)
            XCTFail("Expected unavailable")
        } catch GoogleSignInError.unavailable {} catch { XCTFail("Unexpected \(error)") }
        XCTAssertEqual(google.opened, 0)
        XCTAssertFalse(service.isLoggedIn)
    }

    @MainActor
    func test_cancelWhileWaitingForGoogleKeepsTheUserSignedOut() async {
        let google = FakeGoogleSession(result: nil)
        let service = makeService(google: google) { Self.response(for: $0, body: #"{"clientId":"app-client"}"#) }

        let attempt = Task { try await service.signInWithGoogle(browser: nil) }
        while !service.isWaitingForGoogle { await Task.yield() }
        service.cancelGoogle()

        do {
            try await attempt.value
            XCTFail("Expected cancelled")
        } catch GoogleSignInError.cancelled {} catch { XCTFail("Unexpected \(error)") }
        XCTAssertFalse(service.isWaitingForGoogle)
        XCTAssertFalse(service.isLoggedIn)
    }

    // NET-4b: a sign-in left open in the browser ends after the timeout and closes the session.
    @MainActor
    func test_googleSignInTimesOutAndClosesSession() async {
        let google = FakeGoogleSession(result: nil)
        let service = makeService(google: google, googleSignInTimeout: .milliseconds(50)) {
            Self.response(for: $0, body: #"{"clientId":"app-client"}"#)
        }
        do {
            try await service.signInWithGoogle(browser: nil)
            XCTFail("Expected cancelled")
        } catch GoogleSignInError.cancelled {} catch { XCTFail("Unexpected \(error)") }
        XCTAssertFalse(service.isWaitingForGoogle)
        XCTAssertEqual(google.cancelCount, 1)
    }

    /// Nothing keeps the Google session after a timed-out sign-in.
    @MainActor
    func test_timedOutGoogleSessionIsReleased() async {
        weak var weakGoogle: FakeGoogleSession?
        do {
            let google = FakeGoogleSession(result: nil)
            weakGoogle = google
            let service = makeService(google: google, googleSignInTimeout: .milliseconds(50)) {
                Self.response(for: $0, body: #"{"clientId":"app-client"}"#)
            }
            _ = try? await service.signInWithGoogle(browser: nil)
        }
        let deadline = Date().addingTimeInterval(2)
        while weakGoogle != nil, Date() < deadline {
            try? await Task.sleep(for: .milliseconds(10))
        }
        XCTAssertNil(weakGoogle)
    }

    @MainActor
    func test_cancellingTheSignInTaskCancelsTheSession() async {
        let google = FakeGoogleSession(result: nil)
        let service = makeService(google: google) { Self.response(for: $0, body: #"{"clientId":"app-client"}"#) }
        let attempt = Task { try await service.signInWithGoogle(browser: nil) }
        while !service.isWaitingForGoogle { await Task.yield() }
        attempt.cancel()
        do {
            try await attempt.value
            XCTFail("Expected cancelled")
        } catch GoogleSignInError.cancelled {} catch { XCTFail("Unexpected \(error)") }
        XCTAssertFalse(service.isWaitingForGoogle)
        XCTAssertEqual(google.cancelCount, 1)
    }

    @MainActor
    func test_emailUserLinksAndUnlinksGoogle() async throws {
        let store = MemoryAuthTokenStore(values: [
            "auth_access_token": "access", "auth_refresh_token": "refresh",
            "auth_access_token_expires_at": "4102444800000", "auth_user_email": "roman@acme.ua",
        ])
        var calls: [String] = []
        let service = makeService(store: store, google: FakeGoogleSession()) { request in
            calls.append("\(request.httpMethod ?? "") \(request.url?.path ?? "")")
            switch (request.httpMethod, request.url?.path) {
            case ("GET", "/api/v1/auth/google/config"):
                return Self.response(for: request, body: #"{"clientId":"app-client"}"#)
            case ("POST", "/api/v1/auth/google/link"):
                XCTAssertEqual(request.value(forHTTPHeaderField: "Authorization"), "Bearer access")
                return Self.response(for: request, body:
                    #"{"user":{"id":"u","email":"roman@acme.ua","name":"R","pictureUrl":null,"googleEmail":"other@gmail.com"}}"#)
            default:
                return Self.response(for: request, body: #"{"user":{"id":"u","email":"roman@acme.ua"}}"#)
            }
        }

        try await service.linkGoogle(browser: nil)
        XCTAssertEqual(service.googleAccount?.email, "other@gmail.com")
        XCTAssertEqual(service.userEmail, "roman@acme.ua")

        try await service.unlinkGoogle()
        XCTAssertNil(service.googleAccount)
        XCTAssertNil(store.read(key: "auth_google_account"))
        XCTAssertEqual(calls.last, "DELETE /api/v1/auth/google/link")
    }

    @MainActor
    func test_telegramSignInOpensTheBotAndTheCodeSignsInAnAccountWithoutEmail() async throws {
        let store = MemoryAuthTokenStore()
        var calls: [String] = []
        let service = makeService(store: store) { request in
            calls.append("\(request.httpMethod ?? "") \(request.url?.path ?? "")")
            switch request.url?.path {
            case "/api/v1/auth/messenger/start":
                let body = try JSONSerialization.jsonObject(with: request.httpBody ?? Data()) as? [String: String]
                XCTAssertEqual(body?["channel"], "telegram")
                return Self.response(for: request, body:
                    #"{"loginId":"L1","url":"https://t.me/diduny_bot?start=login_abc","expiresAt":4102444800000}"#)
            case "/api/v1/auth/messenger/verify":
                let body = try JSONSerialization.jsonObject(with: request.httpBody ?? Data()) as? [String: String]
                XCTAssertEqual(body, ["loginId": "L1", "code": "482913"])
                return Self.response(for: request, body: #"""
                {"accessToken":"a","accessTokenExpiresAt":4102444800000,"refreshToken":"r",
                 "user":{"id":"user-tg","email":null}}
                """#)
            default:
                return Self.response(for: request, status: 404, body: "{}")
            }
        }

        let start = try await service.messengerSignInStart(channel: "telegram")
        XCTAssertEqual(start.url.absoluteString, "https://t.me/diduny_bot?start=login_abc")

        try await service.messengerSignInVerify(loginId: start.loginId, code: "482913")

        XCTAssertTrue(service.isLoggedIn)
        XCTAssertNil(service.userEmail)
        XCTAssertEqual(service.accountID, "user-tg")
        XCTAssertEqual(store.read(key: "auth_user_id"), "user-tg")
        XCTAssertEqual(calls, ["POST /api/v1/auth/messenger/start", "POST /api/v1/auth/messenger/verify"])
    }

    @MainActor
    func test_telegramSignInRejectsAWrongCodeLocallyAndAFailedVerifyKeepsYouSignedOut() async {
        let service = makeService(store: MemoryAuthTokenStore()) { request in
            Self.response(for: request, status: 401, body: #"{"error":"Invalid or expired code"}"#)
        }
        do {
            try await service.messengerSignInVerify(loginId: "L1", code: "12ab56")
            XCTFail("Expected a local refusal")
        } catch AuthError.invalidOtp {} catch { XCTFail("Unexpected \(error)") }
        do {
            try await service.messengerSignInVerify(loginId: "L1", code: "123456")
            XCTFail("Expected refusal")
        } catch MessengerSignInError.expired {} catch { XCTFail("Unexpected \(error)") }
        XCTAssertFalse(service.isLoggedIn)
    }

    @MainActor
    func test_telegramSignInTellsAWrongCodeFromAnExpiredSignIn() async {
        var reason = "wrong_code"
        let service = makeService(store: MemoryAuthTokenStore()) { request in
            Self.response(for: request, status: 401, body: #"{"error":"Invalid or expired code","reason":"\#(reason)"}"#)
        }
        for (sent, expected) in [
            ("wrong_code", MessengerSignInError.wrongCode),
            ("not_started", .notStarted),
            ("expired", .expired),
        ] {
            reason = sent
            do {
                try await service.messengerSignInVerify(loginId: "L1", code: "123456")
                XCTFail("Expected refusal")
            } catch let error as MessengerSignInError {
                XCTAssertEqual(error, expected)
            } catch { XCTFail("Unexpected \(error)") }
        }
    }

    @MainActor
    func test_aServerOutageDuringVerifyKeepsTheSignInGoing() async {
        let service = makeService(store: MemoryAuthTokenStore()) { request in
            Self.response(for: request, status: 503, body: #"{"error":"down"}"#)
        }
        do {
            try await service.messengerSignInVerify(loginId: "L1", code: "123456")
            XCTFail("Expected refusal")
        } catch let error as MessengerSignInError {
            XCTFail("A 503 is not a sign-in failure: \(error)")
        } catch {}
    }

    @MainActor
    func test_telegramSignInSaysItIsUnavailableWhenTheServerHasNoBot() async {
        let service = makeService(store: MemoryAuthTokenStore()) { request in
            Self.response(for: request, status: 404, body: #"{"error":"Not found"}"#)
        }
        do {
            _ = try await service.messengerSignInStart(channel: "telegram")
            XCTFail("Expected refusal")
        } catch {
            XCTAssertEqual(error.localizedDescription, "Telegram sign-in isn't available right now. Use Google or an email code.")
        }
    }

    @MainActor
    func test_learningTheAccountIdKeepsAPendingAnalyticsWithdrawal() async {
        let store = MemoryAuthTokenStore(values: [
            "auth_access_token": "access", "auth_refresh_token": "refresh",
            "auth_access_token_expires_at": "4102444800000", "auth_user_email": "roman@acme.ua",
        ])
        let oldKey = "analytics.withdrawal.https://api.test.roman@acme.ua"
        let newKey = "analytics.withdrawal.https://api.test.user-1"
        UserDefaults.standard.set(true, forKey: oldKey)
        defer {
            UserDefaults.standard.removeObject(forKey: oldKey)
            UserDefaults.standard.removeObject(forKey: newKey)
        }
        let service = makeService(store: store) { request in
            Self.response(for: request, body: #"{"user":{"id":"user-1","email":"roman@acme.ua"}}"#)
        }

        await service.refreshAccount()

        XCTAssertEqual(service.accountID, "user-1")
        XCTAssertTrue(UserDefaults.standard.bool(forKey: newKey))
        XCTAssertNil(UserDefaults.standard.object(forKey: oldKey))
    }

    @MainActor
    func test_anAccountWithoutEmailAddsOneWithACode() async throws {
        let store = MemoryAuthTokenStore(values: [
            "auth_access_token": "access", "auth_refresh_token": "refresh",
            "auth_access_token_expires_at": "4102444800000", "auth_user_id": "user-tg",
        ])
        var calls: [String] = []
        let service = makeService(store: store) { request in
            calls.append(request.url?.path ?? "")
            XCTAssertEqual(request.value(forHTTPHeaderField: "Authorization"), "Bearer access")
            switch request.url?.path {
            case "/api/v1/auth/email/link/send":
                return Self.response(for: request, body: #"{"message":"OTP sent"}"#)
            default:
                let body = try JSONSerialization.jsonObject(with: request.httpBody ?? Data()) as? [String: String]
                XCTAssertEqual(body, ["email": "new@example.com", "otp": "123456"])
                return Self.response(for: request, body: #"{"user":{"id":"user-tg","email":"new@example.com"}}"#)
            }
        }

        try await service.addEmailSend(email: "New@Example.com")
        try await service.addEmailVerify(email: "New@Example.com", code: "123456")

        XCTAssertEqual(service.userEmail, "new@example.com")
        XCTAssertEqual(store.read(key: "auth_user_email"), "new@example.com")
        XCTAssertEqual(calls, ["/api/v1/auth/email/link/send", "/api/v1/auth/email/link/verify"])
    }

    @MainActor
    func test_aWrongCodeWhenAddingAnEmailIsNotASessionError() async {
        let store = MemoryAuthTokenStore(values: [
            "auth_access_token": "access", "auth_refresh_token": "refresh",
            "auth_access_token_expires_at": "4102444800000",
        ])
        var calls = 0
        let service = makeService(store: store) { request in
            calls += 1
            return Self.response(for: request, status: 422, body: #"{"error":"Invalid or expired OTP"}"#)
        }
        do {
            try await service.addEmailVerify(email: "a@example.com", code: "123456")
            XCTFail("Expected refusal")
        } catch {
            XCTAssertEqual(error.localizedDescription, "Wrong or expired code. Check the latest email, or resend the code.")
        }
        XCTAssertEqual(calls, 1, "No session refresh and retry for a wrong code")
        XCTAssertTrue(service.isLoggedIn)
    }

    @MainActor
    func test_anEmailAddedOnAnotherMacIsPickedUp() async {
        let store = MemoryAuthTokenStore(values: [
            "auth_access_token": "access", "auth_refresh_token": "refresh",
            "auth_access_token_expires_at": "4102444800000",
        ])
        let service = makeService(store: store) { request in
            request.url?.path == "/api/v1/auth/me"
                ? Self.response(for: request, body: #"{"user":{"id":"u","email":"other-mac@example.com"}}"#)
                : Self.response(for: request, status: 409, body: #"{"error":"email_already_set"}"#)
        }
        do {
            try await service.addEmailSend(email: "a@example.com")
            XCTFail("Expected refusal")
        } catch {}
        XCTAssertEqual(service.userEmail, "other-mac@example.com")
    }

    @MainActor
    func test_addingAnEmailOfAnotherAccountSaysSo() async {
        let store = MemoryAuthTokenStore(values: [
            "auth_access_token": "access", "auth_refresh_token": "refresh",
            "auth_access_token_expires_at": "4102444800000",
        ])
        let service = makeService(store: store) { request in
            Self.response(for: request, status: 409, body: #"{"error":"email_taken"}"#)
        }
        do {
            try await service.addEmailVerify(email: "a@example.com", code: "123456")
            XCTFail("Expected refusal")
        } catch {
            XCTAssertEqual(error.localizedDescription, "This email belongs to another Diduny account.")
        }
        XCTAssertNil(service.userEmail)
    }

    @MainActor
    func test_telegramSignInStartRefusesALinkThatIsNotHttpsTelegram() async {
        let service = makeService(store: MemoryAuthTokenStore()) { request in
            Self.response(for: request, body:
                #"{"loginId":"L1","url":"http://t.me/x?start=login_a","expiresAt":4102444800000}"#)
        }
        do {
            _ = try await service.messengerSignInStart(channel: "telegram")
            XCTFail("Expected refusal")
        } catch {}
    }

    @MainActor
    func test_telegramConnectOpensTheBotDeepLinkAndStatusFollowsTheServer() async throws {
        let store = MemoryAuthTokenStore(values: [
            "auth_access_token": "access", "auth_refresh_token": "refresh",
            "auth_access_token_expires_at": "4102444800000",
        ])
        var linked = false
        var calls: [String] = []
        let service = makeService(store: store) { request in
            calls.append("\(request.httpMethod ?? "") \(request.url?.path ?? "")")
            XCTAssertEqual(request.value(forHTTPHeaderField: "Authorization"), "Bearer access")
            switch (request.httpMethod, request.url?.path) {
            case ("POST", "/api/v1/telegram/link-code"):
                return Self.response(for: request, body:
                    #"{"url":"https://t.me/diduny_bot?start=abc","expiresAt":4102444800000}"#)
            case ("DELETE", "/api/v1/telegram/link"):
                linked = false
                return Self.response(for: request, body: #"{"linked":false,"username":null}"#)
            default:
                return Self.response(for: request, body: linked
                    ? #"{"linked":true,"username":"roman"}"#
                    : #"{"linked":false,"username":null}"#)
            }
        }

        await service.refreshTelegramLink()
        XCTAssertEqual(service.telegramLink, AuthService.TelegramLink(linked: false, username: nil))

        let url = try await service.telegramConnectURL()
        XCTAssertEqual(url.absoluteString, "https://t.me/diduny_bot?start=abc")

        linked = true // the user pressed Start in Telegram
        await service.refreshTelegramLink()
        XCTAssertEqual(service.telegramLink, AuthService.TelegramLink(linked: true, username: "roman"))

        try await service.unlinkTelegram()
        XCTAssertEqual(service.telegramLink, AuthService.TelegramLink(linked: false, username: nil))
        XCTAssertEqual(calls.last, "DELETE /api/v1/telegram/link")
    }

    @MainActor
    func test_telegramConnectRefusesALinkThatIsNotHttpsTelegram() async {
        let store = MemoryAuthTokenStore(values: [
            "auth_access_token": "access", "auth_refresh_token": "refresh",
            "auth_access_token_expires_at": "4102444800000",
        ])
        for url in ["http://t.me/diduny_bot?start=abc", "https://evil.example/t.me?start=abc"] {
            let service = makeService(store: store) { request in
                Self.response(for: request, body: #"{"url":"\#(url)","expiresAt":4102444800000}"#)
            }
            do {
                _ = try await service.telegramConnectURL()
                XCTFail("Expected refusal of \(url)")
            } catch {
                XCTAssertEqual(error.localizedDescription, "Couldn't connect Telegram. Try again.")
            }
        }
    }

    @MainActor
    func test_telegramSectionStaysHiddenWhileTheServerHasNoBot() async {
        let store = MemoryAuthTokenStore(values: [
            "auth_access_token": "access", "auth_refresh_token": "refresh",
            "auth_access_token_expires_at": "4102444800000",
        ])
        let service = makeService(store: store) { request in
            Self.response(for: request, status: 404, body: #"{"error":"Not found"}"#)
        }

        await service.refreshTelegramLink()

        XCTAssertNil(service.telegramLink)
    }

    @MainActor
    func test_linkRefusedForAGoogleAccountOfAnotherUser() async {
        let store = MemoryAuthTokenStore(values: [
            "auth_access_token": "access", "auth_refresh_token": "refresh",
            "auth_access_token_expires_at": "4102444800000",
        ])
        let service = makeService(store: store, google: FakeGoogleSession()) { request in
            request.url?.path == "/api/v1/auth/google/config"
                ? Self.response(for: request, body: #"{"clientId":"app-client"}"#)
                : Self.response(for: request, status: 409, body: #"{"error":"taken"}"#)
        }

        do {
            try await service.linkGoogle(browser: nil)
            XCTFail("Expected refusal")
        } catch {
            XCTAssertEqual(error.localizedDescription, "This Google account is used by another Diduny account.")
        }
        XCTAssertNil(service.googleAccount)
    }

    /// Onboarding shows the sign-in card in a 620 pt column. The code row's five controls once left the
    /// text no width, and the caption grew thousands of points tall (the page looked empty).
    @MainActor
    func testEmailCodeRowFitsTheOnboardingColumn() async throws {
        let service = makeService { request in Self.response(for: request, body: "{}") }
        try await service.sendOtp(email: "demo@example.com")
        XCTAssertEqual(service.authState, .otpSent)

        let host = NSHostingView(rootView: AccountSignInView(authService: service)
            .padding(18)
            .environment(\.locale, Locale(identifier: "uk"))
            .frame(width: 620))
        XCTAssertLessThan(host.fittingSize.height, 200)
    }

    // MARK: - Joining two accounts

    private static let signedInValues = [
        "auth_access_token": "access", "auth_refresh_token": "refresh",
        "auth_access_token_expires_at": "4102444800000", "auth_user_id": "user-tg",
    ]

    private static let previewJSON = #"""
    {"current":{"id":"user-tg","displayName":"newromka","email":null,"plan":"free","isUnlimited":false,
    "usageMsThisPeriod":3600000,"methods":["telegram"],"createdAt":1796000000000},
    "other":{"id":"user-old","displayName":"Roman","email":"roman@example.com","plan":"pro","isUnlimited":true,
    "usageMsThisPeriod":74400000,"methods":["email","google"],"createdAt":1740000000000},
    "suggestedKeep":"other","blocker":null}
    """#

    func test_aTakenConflictCarriesAMergeTicketOnlyWhenTheServerGivesOne() {
        let ticket = AccountMergeTicket.fromConflict(Data(
            #"{"error":"email_taken","merge":{"ticket":"T-1","expiresAt":4102444800000}}"#.utf8))
        XCTAssertEqual(ticket, AccountMergeTicket(ticket: "T-1", expiresAt: 4_102_444_800_000))
        XCTAssertNil(AccountMergeTicket.fromConflict(Data(#"{"error":"email_taken"}"#.utf8)))
        XCTAssertNil(AccountMergeTicket.fromConflict(Data("not json".utf8)))
    }

    @MainActor
    func test_addingAnEmailOfAnotherOwnAccountOffersTheJoin() async {
        let service = makeService(store: MemoryAuthTokenStore(values: Self.signedInValues)) { request in
            Self.response(for: request, status: 409,
                          body: #"{"error":"email_taken","merge":{"ticket":"T-1","expiresAt":4102444800000}}"#)
        }
        do {
            try await service.addEmailVerify(email: "roman@example.com", code: "123456")
            XCTFail("Expected the join offer")
        } catch let offer as AccountMergeOffered {
            XCTAssertEqual(offer.ticket.ticket, "T-1")
        } catch {
            XCTFail("Unexpected \(error)")
        }
        XCTAssertNil(service.userEmail)
    }

    @MainActor
    func test_linkingAGoogleAccountOfAnotherOwnAccountOffersTheJoin() async {
        let service = makeService(store: MemoryAuthTokenStore(values: Self.signedInValues), google: FakeGoogleSession()) { request in
            request.url?.path == "/api/v1/auth/google/config"
                ? Self.response(for: request, body: #"{"clientId":"app-client"}"#)
                : Self.response(for: request, status: 409, body:
                    #"{"error":"This Google account is used by another Diduny account","merge":{"ticket":"G-1","expiresAt":4102444800000}}"#)
        }
        do {
            try await service.linkGoogle(browser: nil)
            XCTFail("Expected the join offer")
        } catch let offer as AccountMergeOffered {
            XCTAssertEqual(offer.ticket.ticket, "G-1")
        } catch {
            XCTFail("Unexpected \(error)")
        }
    }

    func test_mergePreviewDecodesBothAccountsAndPreselectsTheSuggestedOne() throws {
        let preview = try JSONDecoder().decode(AccountMergePreview.self, from: Data(Self.previewJSON.utf8))
        XCTAssertNil(preview.current.email)
        XCTAssertEqual(preview.current.methods, ["telegram"])
        XCTAssertEqual(preview.other.usageMsThisPeriod, 74_400_000)
        XCTAssertTrue(preview.other.isUnlimited)
        XCTAssertEqual(preview.other.createdAt, 1_740_000_000_000)

        var choice = AccountMergeChoice(preview)
        XCTAssertEqual(choice.keep, .other)
        XCTAssertTrue(choice.canPick)
        XCTAssertFalse(choice.isBlocked)
        XCTAssertEqual(choice.kept.id, "user-old")
        XCTAssertEqual(choice.closing.id, "user-tg")
        choice.keep = .current
        XCTAssertEqual(choice.kept.id, "user-tg")
        XCTAssertEqual(choice.closing.id, "user-old")
    }

    func test_bothPaidBlocksTheJoinAndABotTicketKeepsOnlyThisMacsAccount() throws {
        let blocked = try JSONDecoder().decode(AccountMergePreview.self, from: Data(
            Self.previewJSON.replacingOccurrences(of: #""blocker":null"#, with: #""blocker":"both_paid""#).utf8))
        XCTAssertTrue(AccountMergeChoice(blocked).isBlocked)

        let preview = try JSONDecoder().decode(AccountMergePreview.self, from: Data(Self.previewJSON.utf8))
        let bot = AccountMergeChoice(preview, keepsCurrentOnly: true)
        XCTAssertEqual(bot.keep, .current, "The server refuses keep=other for a Telegram ticket")
        XCTAssertFalse(bot.canPick)
    }

    @MainActor
    func test_noPendingMergeIsNothing() async {
        var calls: [String] = []
        let service = makeService(store: MemoryAuthTokenStore(values: Self.signedInValues)) { request in
            calls.append(request.url?.path ?? "")
            return Self.response(for: request, status: 404, body: #"{"error":"no_pending_merge"}"#)
        }
        let ticket = await service.pendingAccountMerge()
        XCTAssertNil(ticket)
        XCTAssertEqual(calls, ["/api/v1/auth/merge/pending"])
        XCTAssertTrue(service.isLoggedIn)
    }

    @MainActor
    func test_aPendingMergeFromTheBotGivesItsTicket() async {
        let service = makeService(store: MemoryAuthTokenStore(values: Self.signedInValues)) { request in
            Self.response(for: request, body: #"{"ticket":"B-1","expiresAt":4102444800000}"#)
        }
        let ticket = await service.pendingAccountMerge()
        XCTAssertEqual(ticket?.ticket, "B-1")
    }

    @MainActor
    func test_noPendingMergeCallWhenSignedOut() async {
        let service = makeService { request in
            XCTFail("Unexpected request to \(request.url?.path ?? "")")
            return Self.response(for: request, body: "{}")
        }
        let ticket = await service.pendingAccountMerge()
        XCTAssertNil(ticket)
    }

    @MainActor
    func test_joiningStoresTheKeptAccountsSessionLikeASignIn() async throws {
        let store = MemoryAuthTokenStore(values: Self.signedInValues)
        let ticket = AccountMergeTicket(ticket: "T-1", expiresAt: 4_102_444_800_000)
        let service = makeService(store: store) { request in
            switch request.url?.path {
            case "/api/v1/auth/merge/T-1":
                return Self.response(for: request, body: Self.previewJSON)
            case "/api/v1/auth/merge":
                XCTAssertEqual(request.httpMethod, "POST")
                XCTAssertEqual(
                    try JSONSerialization.jsonObject(with: request.httpBody ?? Data()) as? [String: String],
                    ["ticket": "T-1", "keep": "other"]
                )
                return Self.response(for: request, body:
                    #"{"accessToken":"kept-access","accessTokenExpiresAt":4102444800000,"refreshToken":"kept-refresh","user":{"id":"user-old","email":"roman@example.com","googleEmail":"roman@example.com","name":"Roman"}}"#)
            case "/api/v1/auth/me":
                return Self.response(for: request, body: #"{"user":{"id":"user-old","email":"roman@example.com","googleEmail":"roman@example.com"}}"#)
            default:
                return Self.response(for: request, status: 404, body: "{}")
            }
        }

        let preview = try await service.accountMergePreview(ticket)
        try await service.mergeAccounts(ticket, keep: AccountMergeChoice(preview).keep)

        XCTAssertEqual(store.read(key: "auth_access_token"), "kept-access")
        XCTAssertEqual(store.read(key: "auth_refresh_token"), "kept-refresh")
        XCTAssertEqual(service.userId, "user-old")
        XCTAssertEqual(service.userEmail, "roman@example.com")
        XCTAssertEqual(service.googleAccount?.email, "roman@example.com")
        XCTAssertTrue(service.isLoggedIn)
    }

    @MainActor
    func test_joinErrorsMapToExpiredBothPaidAndFailedAndKeepTheSession() async {
        let store = MemoryAuthTokenStore(values: Self.signedInValues)
        var status = 410
        let service = makeService(store: store) { request in
            Self.response(for: request, status: status, body: #"{"error":"x"}"#)
        }
        let ticket = AccountMergeTicket(ticket: "T-1", expiresAt: 0)
        for (code, expected) in [(410, AccountMergeError.expired), (409, .bothPaid), (500, .failed), (403, .failed)] {
            status = code
            do {
                try await service.mergeAccounts(ticket, keep: .current)
                XCTFail("Expected \(expected)")
            } catch {
                XCTAssertEqual(error as? AccountMergeError, expected, "status \(code)")
            }
        }
        status = 410
        do {
            _ = try await service.accountMergePreview(ticket)
            XCTFail("Expected expiry")
        } catch {
            XCTAssertEqual(error as? AccountMergeError, .expired)
        }
        XCTAssertEqual(store.read(key: "auth_access_token"), "access")
        XCTAssertEqual(service.userId, "user-tg")
    }

    @MainActor
    private func makeService(
        store: MemoryAuthTokenStore = MemoryAuthTokenStore(),
        google: FakeGoogleSession? = nil,
        googleSignInTimeout: Duration = .seconds(600),
        handler: @escaping (URLRequest) throws -> (HTTPURLResponse, Data)
    ) -> AuthService {
        MockAuthURLProtocol.handler = handler
        let configuration = URLSessionConfiguration.ephemeral
        configuration.protocolClasses = [MockAuthURLProtocol.self]
        return AuthService(
            baseURL: "https://api.test",
            session: URLSession(configuration: configuration),
            tokenStore: store,
            now: { Date(timeIntervalSince1970: 1_000) },
            migrateLegacySession: false,
            makeGoogleSession: { clientID in
                guard let google else { throw GoogleSignInError.failed }
                google.clientID = clientID
                return google
            },
            googleSignInTimeout: googleSignInTimeout
        )
    }

    private static func response(
        for request: URLRequest,
        status: Int = 200,
        body: String
    ) -> (HTTPURLResponse, Data) {
        (
            HTTPURLResponse(
                url: request.url!,
                statusCode: status,
                httpVersion: nil,
                headerFields: ["Content-Type": "application/json"]
            )!,
            Data(body.utf8)
        )
    }
}

private final class MemoryAuthTokenStore: AuthTokenStore, @unchecked Sendable {
    private let lock = NSLock()
    private var values: [String: String]
    private let failOnSaveKey: String?

    init(values: [String: String] = [:], failOnSaveKey: String? = nil) {
        self.values = values
        self.failOnSaveKey = failOnSaveKey
    }

    func save(key: String, value: String) throws {
        if key == failOnSaveKey { throw TestStoreError.saveFailed }
        lock.withLock { values[key] = value }
    }

    private(set) var emailReads = 0

    func read(key: String) -> String? {
        lock.withLock {
            if key == "auth_user_email" { emailReads += 1 }
            return values[key]
        }
    }

    func delete(key: String) {
        _ = lock.withLock { values.removeValue(forKey: key) }
    }
}

private enum TestStoreError: Error {
    case saveFailed
}

private final class MockAuthURLProtocol: URLProtocol, @unchecked Sendable {
    static var handler: ((URLRequest) throws -> (HTTPURLResponse, Data))?

    override class func canInit(with _: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }

    override func startLoading() {
        do {
            var handledRequest = request
            if handledRequest.httpBody == nil, let stream = handledRequest.httpBodyStream {
                stream.open()
                defer { stream.close() }
                var body = Data()
                var buffer = [UInt8](repeating: 0, count: 1_024)
                while stream.hasBytesAvailable {
                    let count = stream.read(&buffer, maxLength: buffer.count)
                    guard count > 0 else { break }
                    body.append(buffer, count: count)
                }
                handledRequest.httpBody = body
            }
            let (response, data) = try Self.handler!(handledRequest)
            client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
            client?.urlProtocol(self, didLoad: data)
            client?.urlProtocolDidFinishLoading(self)
        } catch {
            client?.urlProtocol(self, didFailWithError: error)
        }
    }

    override func stopLoading() {}
}

final class ClientIdentityTests: XCTestCase {
    func test_headersNameVersionBuildChannelOSAndArch() {
        let headers = ClientIdentity.makeHeaders(
            info: ["CFBundleShortVersionString": "2.25.0", "CFBundleVersion": "760"],
            os: OperatingSystemVersion(majorVersion: 15, minorVersion: 3, patchVersion: 1),
            arch: "arm64"
        )

        XCTAssertEqual(headers, [
            "X-App-Version": "2.25.0",
            "X-App-Build": "760",
            "X-App-Channel": ClientIdentity.channel,
            "X-OS-Version": "15.3.1",
            "X-App-Arch": "arm64",
        ])
        XCTAssertTrue(["release", "dev"].contains(ClientIdentity.channel))
        let allowed = try! NSRegularExpression(pattern: "^[0-9A-Za-z.+_-]{1,32}$")
        for (field, value) in ClientIdentity.headers {
            let range = NSRange(value.startIndex..., in: value)
            XCTAssertNotNil(allowed.firstMatch(in: value, range: range), field)
        }
    }

    func test_realtimeUpgradeSendsTokenInHeaderNeverInURL() throws {
        let request = try XCTUnwrap(CloudRealtimeService.makeUpgradeRequest(
            wsURL: "wss://api.test/api/v1/realtime",
            accessToken: "secret-token"
        ))

        XCTAssertEqual(request.url?.absoluteString, "wss://api.test/api/v1/realtime")
        XCTAssertEqual(request.value(forHTTPHeaderField: "Authorization"), "Bearer secret-token")
        XCTAssertEqual(request.value(forHTTPHeaderField: "X-Request-Id")?.count, 36)
        XCTAssertEqual(request.value(forHTTPHeaderField: "X-App-Build"), ClientIdentity.headers["X-App-Build"])
        XCTAssertNil(CloudRealtimeService.makeUpgradeRequest(wsURL: "https://api.test/x", accessToken: nil))
    }
}

@MainActor
final class OptionalAnalyticsTests: XCTestCase {
    func test_withdrawalDuringRefreshRejectsStaleEnabledResponse() async {
        var pending: CheckedContinuation<(Data, HTTPURLResponse), Error>?
        var events = 0
        let service = AnalyticsService(baseURL: { "https://race.example" }, account: { "race@example.test" }) { request in
            if request.url!.path.hasSuffix("events") { events += 1 }
            if request.httpMethod == "GET" {
                return try await withCheckedThrowingContinuation { pending = $0 }
            }
            let enabled = String(data: request.httpBody ?? Data(), encoding: .utf8)?.contains("true") == true
            return (Data("{\"enabled\":\(enabled),\"revision\":\"revision\"}".utf8), HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil, headerFields: nil)!)
        }
        await service.setEnabled(true)
        let refresh = Task { await service.refresh() }
        while pending == nil { await Task.yield() }
        await service.setEnabled(false)
        XCTAssertFalse(service.enabled)
        pending?.resume(returning: (Data(#"{"enabled":true,"revision":"old"}"#.utf8), HTTPURLResponse(url: URL(string:"https://race.example")!, statusCode:200,httpVersion:nil,headerFields:nil)!))
        await refresh.value
        await service.record(duration: 10, mode: "local", scenario: "dictation")
        XCTAssertFalse(service.enabled)
        XCTAssertEqual(events, 0)
    }

    func test_defaultOffAndWithdrawalStopsEventsWithoutChangingAccount() async {
        var paths: [String] = []
        let service = AnalyticsService(baseURL: { "https://test.example" }, account: { "a@example.test" }) { request in
            paths.append(request.url!.path)
            let enabled = String(data: request.httpBody ?? Data(), encoding: .utf8)?.contains("true") == true
            let body = request.url!.path.hasSuffix("consent") ? "{\"enabled\":\(enabled),\"revision\":\"revision-1\"}" : "{\"accepted\":true}"
            return (Data(body.utf8), HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil, headerFields: nil)!)
        }
        await service.record(duration: 12, mode: "local", scenario: "dictation")
        XCTAssertTrue(paths.isEmpty)
        await service.setEnabled(true)
        await service.record(duration: 12, mode: "local", scenario: "dictation")
        XCTAssertEqual(paths.filter { $0.hasSuffix("events") }.count, 1)
        await service.setEnabled(false)
        await service.record(duration: 12, mode: "local", scenario: "dictation")
        XCTAssertEqual(paths.filter { $0.hasSuffix("events") }.count, 1)
        XCTAssertFalse(service.enabled)
    }
}

@MainActor
final class AppLaunchLifecycleTests: XCTestCase {
    private func isolatedDefaults() -> UserDefaults {
        let suite = "AppLaunchLifecycleTests-\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suite)!
        addTeardownBlock { defaults.removePersistentDomain(forName: suite) }
        return defaults
    }

    private func ok(_ request: URLRequest, _ body: String) -> (Data, HTTPURLResponse) {
        (Data(body.utf8), HTTPURLResponse(url: request.url!, statusCode: 200, httpVersion: nil, headerFields: nil)!)
    }

    func test_launchesReportFirstRunCleanRestartAndUncleanExitAcrossReboot() {
        let defaults = isolatedDefaults()
        var clock = Date(timeIntervalSince1970: 1_800_000_000)
        var boot = "boot-a"
        func tracker() -> AppLaunchTracker { AppLaunchTracker(defaults: defaults, bootID: { boot }, now: { clock }) }

        let firstProcess = tracker()
        let first = firstProcess.begin()
        XCTAssertEqual(first.previousExit, .firstRun)
        XCTAssertNil(first.previousSessionMs)
        XCTAssertFalse(first.rebootedSinceLast)
        XCTAssertEqual(firstProcess.current, first)

        clock += 90
        firstProcess.markCleanExit()
        clock += 5
        let second = tracker().begin()
        XCTAssertEqual(second.previousExit, .clean)
        XCTAssertEqual(second.previousSessionMs, 90000)
        XCTAssertFalse(second.rebootedSinceLast)
        XCTAssertNotEqual(second.sessionID, first.sessionID)

        // Second process crashes (no markCleanExit), then the Mac reboots.
        clock += 600
        boot = "boot-b"
        let third = tracker().begin()
        XCTAssertEqual(third.previousExit, .unclean)
        XCTAssertNil(third.previousSessionMs)
        XCTAssertTrue(third.rebootedSinceLast)
        XCTAssertEqual(third.bootID, "boot-b")
    }

    func test_bootIDIsASaltedHexDigestStablePerInstall() {
        let salt = Data(repeating: 1, count: 32)
        let id = AppLaunchTracker.hashedBootSessionID(salt: salt)
        XCTAssertEqual(id.count, 64)
        XCTAssertTrue(id.allSatisfy { "0123456789abcdef".contains($0) })
        XCTAssertEqual(id, AppLaunchTracker.hashedBootSessionID(salt: salt))
        XCTAssertNotEqual(id, AppLaunchTracker.hashedBootSessionID(salt: Data(repeating: 2, count: 32)))

        let defaults = isolatedDefaults()
        XCTAssertEqual(AppLaunchTracker(defaults: defaults).begin().bootID,
                       AppLaunchTracker(defaults: defaults).begin().bootID,
                       "The salt persists, so launches in one boot share a boot id")
    }

    func test_hardwareArchitectureReportsTheMacNotTheProcess() {
        XCTAssertEqual(AppLaunchTracker.hardwareArchitecture(arm64Flag: 1), "arm64")
        XCTAssertEqual(AppLaunchTracker.hardwareArchitecture(arm64Flag: 0), "x86_64")
        XCTAssertEqual(AppLaunchTracker.hardwareArchitecture(arm64Flag: nil), "x86_64",
                       "Intel Macs may not define hw.optional.arm64 at all")
        #if arch(arm64)
            XCTAssertEqual(AppLaunchTracker.hardwareArchitecture(), "arm64")
        #endif
    }

    func test_launchCarriesTheAppSessionOnlyWithConsent() async throws {
        let sessionID = UUID()
        var bodies: [String: [String: Any]] = [:]
        let service = AnalyticsService(baseURL: { "https://test.example" }, account: { "a@example.test" }) { request in
            let path = request.url!.lastPathComponent
            if path == "consent" {
                let enabled = String(data: request.httpBody ?? Data(), encoding: .utf8)?.contains("true") == true
                return self.ok(request, "{\"enabled\":\(enabled),\"revision\":\"rev-1\"}")
            }
            bodies[path] = try JSONSerialization.jsonObject(with: request.httpBody ?? Data()) as? [String: Any]
            return self.ok(request, "{\"accepted\":true}")
        }
        let launch = AppLaunch(sessionID: sessionID, bootID: String(repeating: "a", count: 64),
                               previousExit: .clean, previousSessionMs: 1234, rebootedSinceLast: false)

        await service.recordLaunch(launch, appVersion: "1.15.0", osVersion: "15.1", arch: "arm64")
        XCTAssertTrue(bodies.isEmpty, "Nothing is sent before consent")

        await service.setEnabled(true)
        await service.recordLaunch(launch, appVersion: "1.15.0", osVersion: "15.1", arch: "arm64")
        await service.record(duration: 3, mode: "cloud", scenario: "dictation")

        let sent = try XCTUnwrap(bodies["launches"])
        XCTAssertEqual(Set(sent.keys), ["id", "revision", "appSessionId", "bootId", "previousExit",
                                        "previousSessionMs", "rebootedSinceLast", "appVersion", "osVersion", "arch"])
        XCTAssertEqual(sent["revision"] as? String, "rev-1")
        XCTAssertEqual(sent["appSessionId"] as? String, sessionID.uuidString.lowercased())
        XCTAssertEqual(sent["previousExit"] as? String, "clean")
        XCTAssertEqual(sent["previousSessionMs"] as? Int, 1234)
        XCTAssertEqual(sent["rebootedSinceLast"] as? Bool, false)
        XCTAssertEqual(sent["arch"] as? String, "arm64")
        XCTAssertNil(bodies["events"]?["appSessionId"], "Usage events keep the shipped schema")
    }
}

/// Stands in for the browser round trip: resolves at once, or waits for `cancel()` when `result` is nil.
@MainActor
private final class FakeGoogleSession: GoogleAuthorizing {
    let authorizationURL = URL(string: "https://accounts.google.com/o/oauth2/v2/auth")!
    var clientID: String?
    private(set) var opened = 0
    private(set) var cancelCount = 0
    private let result: GoogleGrant?
    private var waiter: CheckedContinuation<GoogleGrant, Error>?

    nonisolated init(
        result: GoogleGrant? = GoogleGrant(code: "auth-code", codeVerifier: "verifier", redirectURI: "http://127.0.0.1:5000/")
    ) {
        self.result = result
    }

    func open(in _: BrowserApp?) { opened += 1 }

    func grant() async throws -> GoogleGrant {
        if let result { return result }
        return try await withCheckedThrowingContinuation { waiter = $0 }
    }

    func cancel() {
        cancelCount += 1
        waiter?.resume(throwing: GoogleSignInError.cancelled)
        waiter = nil
    }
}
