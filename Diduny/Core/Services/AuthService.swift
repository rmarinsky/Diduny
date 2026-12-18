import AppKit
import Foundation
import os

protocol AuthTokenStore: Sendable {
    func save(key: String, value: String) throws
    func read(key: String) -> String?
    func delete(key: String)
    /// Like `read`, but tells a missing item from one the store refused to give.
    func lookup(key: String) -> StoredValue
    /// A read was refused, so "no session" is not known to be true.
    var readFailed: Bool { get }
}

enum StoredValue: Equatable {
    case found(String), missing, unreadable
}

extension AuthTokenStore {
    func lookup(key: String) -> StoredValue { read(key: key).map(StoredValue.found) ?? .missing }
    var readFailed: Bool { false }
}

@Observable
@MainActor
final class AuthService {
    static let shared: AuthService = {
        #if DEBUG
            if let fake = makeForUITesting() { return fake }
        #endif
        return AuthService()
    }()

    nonisolated static var hasStoredSession: Bool {
        UserDefaults.standard.bool(forKey: Keys.sessionPresent)
    }

    #if DEBUG
        /// Forgets the signed-in session without a network call (UI test reset).
        nonisolated static func removeStoredSession(store: SessionKeychainStore = .shared) {
            store.removeAll()
            UserDefaults.standard.removeObject(forKey: Keys.sessionPresent)
        }
    #endif

    enum AuthState: Equatable {
        case loggedOut
        case otpSent
        case loggedIn
    }

    private(set) var authState: AuthState
    private(set) var showsMigrationNotice = false
    private(set) var pendingOtpEmail: String?

    var isLoggedIn: Bool {
        authState == .loggedIn
    }

    /// Cached: views read it on every redraw, and each Keychain read is a system call.
    /// Nil for an account made through a messenger until it adds an email.
    private(set) var userEmail: String?
    /// The server's account id; nil for sessions from before it was stored.
    private(set) var userId: String?
    /// Identifies the signed-in account for caches: the id, else the email.
    var accountID: String? {
        userId ?? userEmail
    }

    /// The Google account linked to the Diduny account: its email, name and photo.
    struct GoogleAccount: Codable, Equatable {
        var email: String
        var name: String?
        var pictureURL: URL?
    }

    private(set) var googleAccount: GoogleAccount?
    /// Google is open in a browser and the app waits for the redirect.
    private(set) var isWaitingForGoogle = false

    /// The Telegram account linked to the Diduny bot, which transcribes voice messages.
    struct TelegramLink: Decodable, Equatable {
        var linked: Bool
        var username: String?
    }

    /// nil until read, or while the server has no Telegram bot.
    private(set) var telegramLink: TelegramLink?

    private enum Keys {
        static let accessToken = "auth_access_token"
        static let refreshToken = "auth_refresh_token"
        static let accessTokenExpiresAt = "auth_access_token_expires_at"
        static let userEmail = "auth_user_email"
        static let userId = "auth_user_id"
        static let googleAccount = "auth_google_account"
        static let sessionPresent = "_diduny_auth_session_present"
        static let migrationNotice = "_diduny_auth_requires_relogin"
    }

    private nonisolated let session: URLSession
    private nonisolated let tokenStore: any AuthTokenStore
    private nonisolated let now: @Sendable () -> Date
    private let baseURLOverride: String?
    private var refreshTask: Task<Void, Error>?
    private var otpFlowGeneration = 0
    private let makeGoogleSession: @MainActor (String) async throws -> any GoogleAuthorizing
    private var googleSession: (any GoogleAuthorizing)?
    /// A Google sign-in left open in the browser ends as cancelled after this long (NET-4b).
    private let googleSignInTimeout: Duration
    private var accountRefreshedAt: Date?

    private var proxyBaseURL: String {
        (baseURLOverride ?? SettingsStorage.shared.proxyBaseURL)
            .trimmingCharacters(in: CharacterSet(charactersIn: "/"))
    }

    init(
        baseURL: String? = nil,
        session: URLSession = .shared,
        tokenStore: any AuthTokenStore = SessionKeychainStore.shared,
        now: @escaping @Sendable () -> Date = { Date() },
        migrateLegacySession: Bool = true,
        makeGoogleSession: @escaping @MainActor (String) async throws -> any GoogleAuthorizing = {
            try await GoogleAuthorizationSession.start(clientID: $0)
        },
        googleSignInTimeout: Duration = .seconds(600)
    ) {
        self.makeGoogleSession = makeGoogleSession
        self.googleSignInTimeout = googleSignInTimeout
        baseURLOverride = baseURL
        self.session = session
        self.tokenStore = tokenStore
        self.now = now
        let hasCompleteSession = tokenStore.read(key: Keys.accessToken) != nil
            && tokenStore.read(key: Keys.refreshToken) != nil
            && tokenStore.read(key: Keys.accessTokenExpiresAt).flatMap(Int64.init) != nil
        authState = hasCompleteSession ? .loggedIn : .loggedOut
        // A refused read ("Deny") is not a missing session: keep it for the next launch.
        let keepsUnreadSession = !hasCompleteSession && tokenStore.readFailed
        if !hasCompleteSession, !keepsUnreadSession {
            tokenStore.delete(key: Keys.accessToken)
            tokenStore.delete(key: Keys.refreshToken)
            tokenStore.delete(key: Keys.accessTokenExpiresAt)
            tokenStore.delete(key: Keys.userEmail)
            tokenStore.delete(key: Keys.userId)
            tokenStore.delete(key: Keys.googleAccount)
        }
        if !keepsUnreadSession { UserDefaults.standard.set(authState == .loggedIn, forKey: Keys.sessionPresent) }
        userEmail = tokenStore.read(key: Keys.userEmail)
        userId = tokenStore.read(key: Keys.userId)
        googleAccount = tokenStore.read(key: Keys.googleAccount)
            .flatMap { try? JSONDecoder().decode(GoogleAccount.self, from: Data($0.utf8)) }

        if migrateLegacySession,
           UserDefaults.standard.bool(forKey: "_diduny_supabase_session_present")
        {
            UserDefaults.standard.removeObject(forKey: "_diduny_supabase_session_present")
            KeychainManager.shared.delete(
                serviceName: "supabase.gotrue.swift",
                key: "sb-oplmqfsttetsosglilkb-auth-token"
            )
            UserDefaults.standard.set(true, forKey: Keys.migrationNotice)
        }
        showsMigrationNotice = migrateLegacySession
            && UserDefaults.standard.bool(forKey: Keys.migrationNotice)
    }

    func sendOtp(email: String) async throws {
        let email = email.trimmingCharacters(in: .whitespacesAndNewlines)
        guard Self.isValidEmail(email) else { throw AuthError.invalidEmail }
        let generation = otpFlowGeneration
        let request = try jsonRequest(path: "/api/v1/auth/send-otp", body: ["email": email])
        _ = try await perform(request, errorPrefix: String(localized: "Failed to send OTP"))
        guard generation == otpFlowGeneration else { return }
        pendingOtpEmail = email
        authState = .otpSent
    }

    nonisolated static func isValidEmail(_ email: String) -> Bool {
        guard !email.contains(where: \Character.isWhitespace) else { return false }
        let parts = email.split(separator: "@", omittingEmptySubsequences: false)
        guard parts.count == 2, !parts[0].isEmpty else { return false }
        let domain = parts[1].split(separator: ".", omittingEmptySubsequences: false)
        return domain.count >= 2 && domain.allSatisfy { !$0.isEmpty }
    }

    func resendOtp() async throws {
        guard let pendingOtpEmail else { throw AuthError.notAuthenticated }
        try await sendOtp(email: pendingOtpEmail)
    }

    func verifyOtp(email: String, code: String) async throws {
        guard code.count == 6, code.allSatisfy({ $0.isASCII && $0.isNumber }) else { throw AuthError.invalidOtp }
        let generation = otpFlowGeneration
        let request = try jsonRequest(
            path: "/api/v1/auth/verify-otp",
            body: ["email": email, "otp": code]
        )
        let data = try await perform(request, errorPrefix: String(localized: "Verification failed"))
        guard generation == otpFlowGeneration else { return }
        try completeSignIn(data, email: email)
    }

    private func completeSignIn(_ data: Data, email: String?) throws {
        let response = try JSONDecoder().decode(TokenResponse.self, from: data)
        try store(response, email: response.user?.email ?? email)
        setGoogleAccount(from: response.user)
        UserDefaults.standard.removeObject(forKey: Keys.migrationNotice)
        showsMigrationNotice = false
        pendingOtpEmail = nil
        authState = .loggedIn
    }

    // MARK: - Messenger sign-in

    /// A sign-in request: open `url` (the bot), then send the code it posts with `loginId`.
    struct MessengerSignIn: Decodable, Equatable {
        let loginId: String
        let url: URL
        let expiresAt: Int64
    }

    /// Starts sign-in through a messenger bot ("telegram").
    func messengerSignInStart(channel: String) async throws -> MessengerSignIn {
        let request = try jsonRequest(path: "/api/v1/auth/messenger/start", body: ["channel": channel])
        let (data, response) = try await Self.data(for: request, session: session)
        guard (200 ... 299).contains(response.statusCode),
              let start = try? JSONDecoder().decode(MessengerSignIn.self, from: data),
              start.url.scheme == "https", start.url.host?.lowercased() == "t.me"
        else {
            switch response.statusCode {
            case 429: throw MessengerSignInError.tooManyAttempts
            // The server has no bot: trying again will not help.
            case 404: throw AuthError.serverError(String(localized: "Telegram sign-in isn't available right now. Use Google or an email code."))
            default: throw AuthError.serverError(String(localized: "Couldn't open Telegram. Try again."))
            }
        }
        return start
    }

    /// Exchanges the code the bot sent for a session (an account without email on first sign-in).
    func messengerSignInVerify(loginId: String, code: String) async throws {
        guard code.count == 6, code.allSatisfy({ $0.isASCII && $0.isNumber }) else { throw AuthError.invalidOtp }
        let request = try jsonRequest(
            path: "/api/v1/auth/messenger/verify",
            body: ["loginId": loginId, "code": code]
        )
        let (data, response) = try await Self.data(for: request, session: session)
        guard (200 ... 299).contains(response.statusCode) else {
            if response.statusCode == 429 { throw MessengerSignInError.tooManyAttempts }
            // Only a 401 is about the code; an outage keeps the sign-in going.
            guard response.statusCode == 401 else {
                throw AuthError.serverError(String(localized: "Couldn't check the code. Try again."))
            }
            struct Failure: Decodable { let reason: String? }
            switch (try? JSONDecoder().decode(Failure.self, from: data))?.reason {
            case "wrong_code": throw MessengerSignInError.wrongCode
            case "not_started": throw MessengerSignInError.notStarted
            default: throw MessengerSignInError.expired
            }
        }
        try completeSignIn(data, email: nil)
    }

    // MARK: - Adding an email

    /// Sends a code to add an email to an account made through a messenger.
    func addEmailSend(email: String) async throws {
        let address = email.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard Self.isValidEmail(address) else { throw AuthError.invalidEmail }
        let request = try jsonRequest(path: "/api/v1/auth/email/link/send", body: ["email": address])
        let (data, response) = try await performWithAuth(request, session: session)
        await refreshIfEmailAddedElsewhere(response.statusCode, data)
        try Self.checkAddEmail(response.statusCode, data, verifying: false)
    }

    /// Adds the email with the code sent to it; the account shows it at once.
    func addEmailVerify(email: String, code: String) async throws {
        guard code.count == 6, code.allSatisfy({ $0.isASCII && $0.isNumber }) else { throw AuthError.invalidOtp }
        let address = email.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        let request = try jsonRequest(path: "/api/v1/auth/email/link/verify", body: ["email": address, "otp": code])
        let (data, response) = try await performWithAuth(request, session: session)
        await refreshIfEmailAddedElsewhere(response.statusCode, data)
        try Self.checkAddEmail(response.statusCode, data, verifying: true)
        let added = (try? JSONDecoder().decode(UserResponse.self, from: data).user.email) ?? address
        try tokenStore.save(key: Keys.userEmail, value: added)
        userEmail = added
    }

    /// The account got an email elsewhere (another Mac): read it, so the row goes away.
    private func refreshIfEmailAddedElsewhere(_ status: Int, _ data: Data) async {
        guard status == 409, String(data: data, encoding: .utf8)?.contains("email_already_set") == true else { return }
        accountRefreshedAt = nil
        await refreshAccount()
    }

    private nonisolated static func checkAddEmail(_ status: Int, _ data: Data, verifying: Bool) throws {
        guard !(200 ... 299).contains(status) else { return }
        struct Failure: Decodable { let error: String? }
        let error = (try? JSONDecoder().decode(Failure.self, from: data))?.error
        switch (status, error) {
        case (409, "email_taken"):
            if verifying, let ticket = AccountMergeTicket.fromConflict(data) {
                throw AccountMergeOffered(ticket: ticket, message: String(localized: "This email opens your other Diduny account. You proved that you own it, so you can join the two accounts."))
            }
            throw AuthError.serverError(String(localized: "This email belongs to another Diduny account."))
        case (409, _):
            throw AuthError.serverError(String(localized: "This account already has an email."))
        case (429, _):
            throw AuthError.serverError(String(localized: "Too many attempts. Try again in a few minutes."))
        // 422: a wrong or expired code (the server avoids 401, which means "session").
        case (422, _) where verifying:
            throw AuthError.serverError(String(localized: "Wrong or expired code. Check the latest email, or resend the code."))
        case (400, _) where !verifying:
            throw AuthError.serverError(String(localized: "Enter a valid email address."))
        default:
            throw AuthError.serverError(String(localized: "Couldn't add the email. Try again."))
        }
    }

    // MARK: - Google

    /// Opens Google in `browser`, waits for the redirect to this Mac, then signs in.
    func signInWithGoogle(browser: BrowserApp?) async throws {
        let grant = try await googleGrant(browser: browser)
        let request = try jsonRequest(path: "/api/v1/auth/google", body: grant.body)
        let (data, response) = try await Self.data(for: request, session: session)
        switch response.statusCode {
        case 200 ... 299: try completeSignIn(data, email: nil)
        case 403: throw AuthError.serverError(String(localized: "Google can't confirm this address. Use an email code."))
        default:
            Log.network.error("Google sign-in: server answered \(response.statusCode, privacy: .public)")
            throw GoogleSignInError.failed
        }
    }

    /// Adds a Google account to the signed-in user; its email may differ from the account email.
    func linkGoogle(browser: BrowserApp?) async throws {
        let grant = try await googleGrant(browser: browser)
        let request = try jsonRequest(path: "/api/v1/auth/google/link", body: grant.body)
        let (data, response) = try await performWithAuth(request, session: session)
        switch response.statusCode {
        case 200 ... 299: setGoogleAccount(from: try JSONDecoder().decode(UserResponse.self, from: data).user)
        case 409:
            if let ticket = AccountMergeTicket.fromConflict(data) {
                throw AccountMergeOffered(ticket: ticket, message: String(localized: "This Google account opens your other Diduny account. You proved that you own it, so you can join the two accounts."))
            }
            throw AuthError.serverError(String(localized: "This Google account is used by another Diduny account."))
        default:
            Log.network.error("Google link: server answered \(response.statusCode, privacy: .public)")
            throw GoogleSignInError.failed
        }
    }

    func unlinkGoogle() async throws {
        var request = try jsonRequest(path: "/api/v1/auth/google/link", body: [:])
        request.httpMethod = "DELETE"
        let (_, response) = try await performWithAuth(request, session: session)
        guard (200 ... 299).contains(response.statusCode) else {
            throw AuthError.serverError(String(localized: "Couldn't unlink Google. Try again."))
        }
        setGoogleAccount(nil)
    }

    // MARK: - Joining two accounts

    /// A join the Telegram bot confirmed for this account; nil when there is none (404) or the call fails.
    func pendingAccountMerge() async -> AccountMergeTicket? {
        #if DEBUG
            if let sample = Self.uiTestingMergeSample { return sample.ticket }
        #endif
        guard isLoggedIn, let url = URL(string: "\(proxyBaseURL)/api/v1/auth/merge/pending"),
              let (data, response) = try? await performWithAuth(URLRequest(url: url), session: session),
              response.statusCode == 200
        else { return nil }
        return try? JSONDecoder().decode(AccountMergeTicket.self, from: data)
    }

    /// Both accounts of a ticket, and the one the server suggests to keep.
    func accountMergePreview(_ ticket: AccountMergeTicket) async throws -> AccountMergePreview {
        #if DEBUG
            if let sample = Self.uiTestingMergeSample { return sample.preview }
        #endif
        guard let token = ticket.ticket.addingPercentEncoding(withAllowedCharacters: .urlPathAllowed),
              let url = URL(string: "\(proxyBaseURL)/api/v1/auth/merge/\(token)") else { throw AuthError.invalidURL }
        let (data, response) = try await performWithAuth(URLRequest(url: url), session: session)
        try Self.checkMerge(response.statusCode)
        guard let preview = try? JSONDecoder().decode(AccountMergePreview.self, from: data) else {
            throw AccountMergeError.failed
        }
        return preview
    }

    /// Joins the two accounts; this Mac then signs in to the kept one, as after a sign-in.
    func mergeAccounts(_ ticket: AccountMergeTicket, keep: AccountMergeKeep) async throws {
        let request = try jsonRequest(path: "/api/v1/auth/merge", body: ["ticket": ticket.ticket, "keep": keep.rawValue])
        let (data, response) = try await performWithAuth(request, session: session)
        try Self.checkMerge(response.statusCode)
        try completeSignIn(data, email: nil)
        Log.network.info("Accounts joined")
        accountRefreshedAt = nil
        await refreshAccount()
        await refreshTelegramLink()
    }

    private nonisolated static func checkMerge(_ status: Int) throws {
        switch status {
        case 200 ... 299: return
        case 409: throw AccountMergeError.bothPaid
        case 410: throw AccountMergeError.expired
        default:
            Log.network.error("Account join: server answered \(status, privacy: .public)")
            throw AccountMergeError.failed
        }
    }

    /// Reads the Telegram link; a server without the bot (404) leaves it nil.
    func refreshTelegramLink() async {
        guard isLoggedIn, let url = URL(string: "\(proxyBaseURL)/api/v1/telegram/link"),
              let (data, response) = try? await performWithAuth(URLRequest(url: url), session: session)
        else { return }
        if response.statusCode == 404 { telegramLink = nil }
        guard response.statusCode == 200,
              let link = try? JSONDecoder().decode(TelegramLink.self, from: data),
              isLoggedIn // signed out while the request ran: keep the cleared state
        else { return }
        telegramLink = link
    }

    /// A one-time t.me link: pressing Start in the bot links that Telegram account.
    func telegramConnectURL() async throws -> URL {
        let request = try jsonRequest(path: "/api/v1/telegram/link-code", body: [:])
        let (data, response) = try await performWithAuth(request, session: session)
        struct LinkCode: Decodable { let url: URL }
        guard (200 ... 299).contains(response.statusCode),
              let code = try? JSONDecoder().decode(LinkCode.self, from: data),
              code.url.scheme == "https", code.url.host?.lowercased() == "t.me"
        else { throw AuthError.serverError(String(localized: "Couldn't connect Telegram. Try again.")) }
        return code.url
    }

    func unlinkTelegram() async throws {
        var request = try jsonRequest(path: "/api/v1/telegram/link", body: [:])
        request.httpMethod = "DELETE"
        let (data, response) = try await performWithAuth(request, session: session)
        guard (200 ... 299).contains(response.statusCode) else {
            throw AuthError.serverError(String(localized: "Couldn't disconnect Telegram. Try again."))
        }
        telegramLink = (try? JSONDecoder().decode(TelegramLink.self, from: data)) ?? TelegramLink(linked: false)
    }

    /// Reads the linked Google account from the server (another Mac may have linked it); at most once a minute.
    func refreshAccount() async {
        guard isLoggedIn, accountRefreshedAt.map({ now().timeIntervalSince($0) > 60 }) ?? true,
              let url = URL(string: "\(proxyBaseURL)/api/v1/auth/me") else { return }
        accountRefreshedAt = now()
        guard let (data, response) = try? await performWithAuth(URLRequest(url: url), session: session),
              response.statusCode == 200,
              let user = try? JSONDecoder().decode(UserResponse.self, from: data).user else { return }
        setGoogleAccount(from: user)
        // Another Mac may have added the email; older sessions learn their id here.
        if let id = user.id, id != userId, (try? tokenStore.save(key: Keys.userId, value: id)) != nil {
            if userId == nil, let email = userEmail { Self.moveAnalyticsWithdrawals(from: email, to: id) }
            userId = id
        }
        if let email = user.email, email != userEmail, (try? tokenStore.save(key: Keys.userEmail, value: email)) != nil {
            userEmail = email
        }
    }

    /// Caches are keyed by account id once it is known; a withdrawal of analytics
    /// consent still waiting to reach the server (keyed by email) must not be lost.
    private static func moveAnalyticsWithdrawals(from email: String, to id: String) {
        let defaults = UserDefaults.standard
        let suffix = "." + email
        for (key, value) in defaults.dictionaryRepresentation()
            where key.hasPrefix("analytics.withdrawal.") && key.hasSuffix(suffix)
        {
            defaults.set(value, forKey: String(key.dropLast(suffix.count)) + "." + id)
            defaults.removeObject(forKey: key)
        }
    }

    /// While waiting: the same Google page in another browser.
    func reopenGoogle(in browser: BrowserApp) {
        googleSession?.open(in: browser)
    }

    /// While waiting: the link of the Google page, to paste into any browser.
    var googleAuthorizationURL: URL? {
        googleSession?.authorizationURL
    }

    func cancelGoogle() {
        googleSession?.cancel()
    }

    private func googleGrant(browser: BrowserApp?) async throws -> GoogleGrant {
        cancelGoogle()
        guard let url = URL(string: "\(proxyBaseURL)/api/v1/auth/google/config") else { throw AuthError.invalidURL }
        let (data, response) = try await Self.data(for: URLRequest(url: url), session: session)
        guard response.statusCode == 200,
              let clientID = try? JSONDecoder().decode(GoogleClient.self, from: data).clientId
        else { throw GoogleSignInError.unavailable }

        let google = try await makeGoogleSession(clientID)
        googleSession = google
        isWaitingForGoogle = true
        defer {
            if googleSession === google {
                googleSession = nil
                isWaitingForGoogle = false
            }
        }
        google.open(in: browser)
        // NET-4b: the loopback listener closes after the timeout or when the waiting task is cancelled.
        let timeout = googleSignInTimeout
        let timer = Task { @MainActor in
            try? await Task.sleep(for: timeout)
            if !Task.isCancelled { google.cancel() }
        }
        defer { timer.cancel() }
        let grant = try await withTaskCancellationHandler {
            try await google.grant()
        } onCancel: {
            Task { @MainActor in google.cancel() }
        }
        NSApp?.activate(ignoringOtherApps: true)
        return grant
    }

    private func setGoogleAccount(from user: AuthUser?) {
        setGoogleAccount(user?.googleEmail.map {
            GoogleAccount(email: $0, name: user?.name, pictureURL: user?.pictureUrl.flatMap(URL.init(string:)))
        })
    }

    private func setGoogleAccount(_ account: GoogleAccount?) {
        googleAccount = account
        if let account, let json = try? String(data: JSONEncoder().encode(account), encoding: .utf8) {
            try? tokenStore.save(key: Keys.googleAccount, value: json)
        } else {
            tokenStore.delete(key: Keys.googleAccount)
        }
    }

    func cancelOtpFlow() {
        otpFlowGeneration &+= 1
        pendingOtpEmail = nil
        authState = .loggedOut
    }

    func logout() async {
        let refreshInFlight = refreshTask
        refreshInFlight?.cancel()
        if let refreshInFlight {
            _ = try? await refreshInFlight.value
        }
        let accessToken = tokenStore.read(key: Keys.accessToken)
        clearTokens()

        if let url = URL(string: "\(proxyBaseURL)/api/v1/auth/logout") {
            var request = URLRequest(url: url)
            request.httpMethod = "POST"
            request.timeoutInterval = 10
            ClientIdentity.apply(to: &request)
            if let accessToken {
                request.setValue("Bearer \(accessToken)", forHTTPHeaderField: "Authorization")
            }
            _ = try? await session.data(for: request)
        }
    }

    nonisolated func getAccessToken() async -> String? {
        #if DEBUG
            if UITestHarness.isIsolated, let token = ProcessInfo.processInfo.environment["DIDUNY_E2E_ACCESS_TOKEN"],
               !token.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
            {
                return token
            }
        #endif

        guard let accessToken = tokenStore.read(key: Keys.accessToken) else { return nil }
        let expiresAt = tokenStore.read(key: Keys.accessTokenExpiresAt).flatMap(Int64.init)
        let nowMilliseconds = Int64(now().timeIntervalSince1970 * 1000)

        guard let expiresAt, expiresAt - nowMilliseconds > 60000 else {
            do {
                try await refreshTokens()
                return tokenStore.read(key: Keys.accessToken)
            } catch {
                Log.app.error("[Auth] Token refresh failed: \(error.localizedDescription)")
                return nil
            }
        }

        return accessToken
    }

    nonisolated func authenticatedRequest(_ request: inout URLRequest) async {
        ClientIdentity.apply(to: &request)
        guard let token = await getAccessToken() else { return }
        request.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
    }

    nonisolated func performWithAuth(
        _ request: URLRequest,
        session: URLSession = .shared
    ) async throws -> (Data, HTTPURLResponse) {
        var authedRequest = request
        await authenticatedRequest(&authedRequest)
        let first = try await Self.data(for: authedRequest, session: session)
        guard first.1.statusCode == 401 else { return first }

        try await refreshTokens()
        var retryRequest = request
        await authenticatedRequest(&retryRequest)
        return try await Self.data(for: retryRequest, session: session)
    }

    nonisolated func performUploadWithAuth(
        _ request: URLRequest,
        bodyFileURL: URL,
        session: URLSession,
        delegate: URLSessionTaskDelegate? = nil
    ) async throws -> (Data, HTTPURLResponse) {
        func upload(_ sourceRequest: URLRequest) async throws -> (Data, HTTPURLResponse) {
            var authedRequest = sourceRequest
            await authenticatedRequest(&authedRequest)
            let requestId = HTTPLogger.attachRequestId(&authedRequest)
            HTTPLogger.logRequest(authedRequest, requestId: requestId)
            let startTime = ContinuousClock.now
            let (data, response) = try await session.upload(for: authedRequest, fromFile: bodyFileURL, delegate: delegate)
            guard let httpResponse = response as? HTTPURLResponse else {
                throw AuthError.invalidResponse
            }
            HTTPLogger.logResponse(data: data, response: httpResponse, requestId: requestId, startTime: startTime)
            if let upgradeError = AppUpgradeRequiredError.check(httpResponse) { throw upgradeError }
            return (data, httpResponse)
        }

        let first = try await upload(request)
        guard first.1.statusCode == 401 else { return first }
        try await refreshTokens()
        return try await upload(request)
    }

    func refreshTokens() async throws {
        if let refreshTask {
            return try await refreshTask.value
        }

        let task = Task { @MainActor in try await performTokenRefresh() }
        refreshTask = task
        defer { refreshTask = nil }
        try await task.value
    }

    private func performTokenRefresh() async throws {
        guard let refreshToken = tokenStore.read(key: Keys.refreshToken) else {
            throw AuthError.notAuthenticated
        }

        let request = try jsonRequest(
            path: "/api/v1/auth/refresh",
            body: ["refreshToken": refreshToken]
        )

        do {
            let data = try await perform(request, errorPrefix: String(localized: "Token refresh failed"))
            let response: TokenResponse
            do {
                response = try JSONDecoder().decode(TokenResponse.self, from: data)
            } catch {
                clearTokens()
                throw error
            }
            try store(response, email: userEmail)
            authState = .loggedIn
        } catch AuthError.notAuthenticated {
            clearTokens()
            throw AuthError.notAuthenticated
        }
    }

    private func jsonRequest(path: String, body: [String: String]) throws -> URLRequest {
        guard let url = URL(string: "\(proxyBaseURL)\(path)") else { throw AuthError.invalidURL }
        var request = URLRequest(url: url)
        request.httpMethod = "POST"
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")
        request.httpBody = try JSONEncoder().encode(body)
        return request
    }

    private func perform(_ request: URLRequest, errorPrefix: String) async throws -> Data {
        let (data, response) = try await Self.data(for: request, session: session)
        if response.statusCode == 401 { throw AuthError.notAuthenticated }
        guard (200 ... 299).contains(response.statusCode) else {
            throw AuthError.serverError("\(errorPrefix) (\(response.statusCode))")
        }
        return data
    }

    private nonisolated static func data(
        for sourceRequest: URLRequest,
        session: URLSession
    ) async throws -> (Data, HTTPURLResponse) {
        var request = sourceRequest
        let requestId = HTTPLogger.attachRequestId(&request)
        HTTPLogger.logRequest(request, requestId: requestId)
        let startTime = ContinuousClock.now
        let (data, response) = try await session.data(for: request)
        guard let httpResponse = response as? HTTPURLResponse else {
            throw AuthError.invalidResponse
        }
        HTTPLogger.logResponse(data: data, response: httpResponse, requestId: requestId, startTime: startTime)
        if let upgradeError = AppUpgradeRequiredError.check(httpResponse) { throw upgradeError }
        return (data, httpResponse)
    }

    private func store(_ response: TokenResponse, email: String?) throws {
        do {
            try tokenStore.save(key: Keys.refreshToken, value: response.refreshToken)
            try tokenStore.save(key: Keys.accessToken, value: response.accessToken)
            try tokenStore.save(key: Keys.accessTokenExpiresAt, value: String(response.accessTokenExpiresAt))
            if let email, !email.isEmpty {
                try tokenStore.save(key: Keys.userEmail, value: email)
                userEmail = email
            }
            if let id = response.user?.id, !id.isEmpty {
                try tokenStore.save(key: Keys.userId, value: id)
                userId = id
            }
            UserDefaults.standard.set(true, forKey: Keys.sessionPresent)
        } catch {
            clearTokens()
            throw error
        }
    }

    private func clearTokens() {
        AnalyticsService.shared.reset()
        otpFlowGeneration &+= 1
        tokenStore.delete(key: Keys.accessToken)
        tokenStore.delete(key: Keys.refreshToken)
        tokenStore.delete(key: Keys.accessTokenExpiresAt)
        tokenStore.delete(key: Keys.userEmail)
        tokenStore.delete(key: Keys.userId)
        tokenStore.delete(key: Keys.googleAccount)
        userEmail = nil
        userId = nil
        googleAccount = nil
        telegramLink = nil
        cancelGoogle()
        UserDefaults.standard.set(false, forKey: Keys.sessionPresent)
        pendingOtpEmail = nil
        authState = .loggedOut
    }
}

/// Why the code from the messenger bot did not sign in.
enum MessengerSignInError: LocalizedError, Equatable {
    case wrongCode
    case notStarted
    /// Expired, used or locked: the sign-in has to start again.
    case expired
    case tooManyAttempts

    var errorDescription: String? {
        switch self {
        case .wrongCode: String(localized: "Wrong code. Check the latest message from the Diduny bot.")
        case .notStarted: String(localized: "Press Start in the Diduny bot first. It then sends the code.")
        case .expired: String(localized: "This sign-in has expired. Start again.")
        case .tooManyAttempts: String(localized: "Too many attempts. Try again in a few minutes.")
        }
    }
}

/// A 409 "taken" with a merge ticket: the person proved owning the other account and can join the two.
struct AccountMergeOffered: LocalizedError, Equatable {
    let ticket: AccountMergeTicket
    let message: String

    var errorDescription: String? { message }
}

private struct TokenResponse: Decodable {
    let accessToken: String
    let accessTokenExpiresAt: Int64
    let refreshToken: String
    let user: AuthUser?
}

private struct AuthUser: Decodable {
    let id: String?
    /// Null for an account made through a messenger until it adds one.
    let email: String?
    let name: String?
    let pictureUrl: String?
    let googleEmail: String?
}

private struct UserResponse: Decodable {
    let user: AuthUser
}

private struct GoogleClient: Decodable {
    let clientId: String
}

private extension GoogleGrant {
    var body: [String: String] {
        ["code": code, "codeVerifier": codeVerifier, "redirectUri": redirectURI]
    }
}

enum AuthError: LocalizedError {
    case invalidEmail
    case invalidOtp
    case invalidURL
    case invalidResponse
    case notAuthenticated
    case serverError(String)

    var errorDescription: String? {
        switch self {
        case .invalidEmail: String(localized: "Enter a valid email address")
        case .invalidOtp: String(localized: "Enter the six-digit code")
        case .invalidURL: String(localized: "Invalid auth URL")
        case .invalidResponse: String(localized: "Invalid server response")
        case .notAuthenticated: String(localized: "Not authenticated — please log in")
        case let .serverError(message): message
        }
    }
}

#if DEBUG
    extension AuthService {
        /// `--ui-testing-signed-in`: a fake session for `tester@example.com` held in memory, never the
        /// Keychain; `--ui-testing-signed-out`: no session. No network either way.
        /// `--ui-testing-google-linked` adds a linked Google account to the signed-in session.
        static func makeForUITesting() -> AuthService? {
            let store = InMemoryKeyBackend()
            if UITestHarness.has("--ui-testing-signed-in") {
                try? store.save(key: Keys.accessToken, value: "ui-test-access")
                try? store.save(key: Keys.refreshToken, value: "ui-test-refresh")
                try? store.save(key: Keys.accessTokenExpiresAt, value: "4102444800000")
                try? store.save(key: Keys.userEmail, value: "tester@example.com")
                if UITestHarness.has("--ui-testing-google-linked") {
                    try? store.save(key: Keys.googleAccount, value: #"{"email":"tester@example.com","name":"Olena Kovalenko"}"#)
                }
            } else if !UITestHarness.has("--ui-testing-signed-out") {
                return nil
            }
            return AuthService(tokenStore: store, migrateLegacySession: false)
        }

        /// `--ui-testing-account-merge=sample`: a join confirmed in the Telegram bot, between the signed-in demo
        /// account and a Telegram-only one. No network.
        static var uiTestingMergeSample: (ticket: AccountMergeTicket, preview: AccountMergePreview)? {
            guard UITestHarness.value(of: "--ui-testing-account-merge") == "sample" else { return nil }
            let current = AccountMergeSummary(
                id: "demo-current", displayName: "Olena Kovalenko", email: "tester@example.com", plan: "pro",
                isUnlimited: false, usageMsThisPeriod: 312 * 60000, methods: ["email", "google"], createdAt: 1_756_684_800_000
            )
            let other = AccountMergeSummary(
                id: "demo-telegram", displayName: "Olena K.", email: nil, plan: "free",
                isUnlimited: false, usageMsThisPeriod: 18 * 60000, methods: ["telegram"], createdAt: 1_762_041_600_000
            )
            return (AccountMergeTicket(ticket: "ui-test-merge", expiresAt: 4_102_444_800_000),
                    AccountMergePreview(current: current, other: other, suggestedKeep: .current, blocker: nil))
        }

        /// Writes the session flag at seed time: `hasStoredSession` is read at launch, long before
        /// `shared` is first created.
        nonisolated static func seedUITestingSessionFlag() {
            if UITestHarness.has("--ui-testing-signed-in") {
                UserDefaults.standard.set(true, forKey: Keys.sessionPresent)
            } else if UITestHarness.has("--ui-testing-signed-out") {
                UserDefaults.standard.set(false, forKey: Keys.sessionPresent)
            }
        }
    }
#endif
