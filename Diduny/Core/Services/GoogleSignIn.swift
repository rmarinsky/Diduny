import AppKit
import CryptoKit
import Network
import os

/// What the backend needs to finish Google sign-in: the code from the loopback redirect and its PKCE verifier.
struct GoogleGrant: Equatable, Sendable {
    let code: String
    let codeVerifier: String
    let redirectURI: String
}

enum GoogleSignInError: LocalizedError {
    case unavailable, cancelled, failed

    var errorDescription: String? {
        switch self {
        case .unavailable: String(localized: "Google sign-in isn't available now. Use an email code.")
        case .cancelled: String(localized: "Google sign-in was cancelled.")
        case .failed: String(localized: "Google sign-in didn't finish. Try again.")
        }
    }
}

/// An app on this Mac that opens web links. macOS lists them without a permission prompt.
struct BrowserApp: Identifiable, Equatable {
    let url: URL
    var id: URL { url }
    var name: String { url.deletingPathExtension().lastPathComponent }
    /// The app's own icon, at menu size.
    var icon: NSImage {
        let icon = NSWorkspace.shared.icon(forFile: url.path)
        icon.size = NSSize(width: 16, height: 16)
        return icon
    }

    private static let preferredKey = "googleSignIn.browserPath"
    private static let probe = URL(string: "https://accounts.google.com")!

    /// Known browsers by bundle ID. macOS cannot tell a browser from an app that only claims web
    /// links (ChatGPT, T3 Code, a terminal), so the menu lists these and the default browser.
    private static let knownBrowsers: Set<String> = [
        "com.apple.Safari", "com.apple.SafariTechnologyPreview",
        "com.google.Chrome", "com.google.Chrome.beta", "com.google.Chrome.canary", "org.chromium.Chromium",
        "org.mozilla.firefox", "org.mozilla.firefoxdeveloperedition", "org.mozilla.nightly",
        "com.microsoft.edgemac", "com.brave.Browser", "company.thebrowser.Browser", "company.thebrowser.dia",
        "com.operasoftware.Opera", "com.vivaldi.Vivaldi", "app.zen-browser.zen", "com.kagi.kagimacOS",
        "com.duckduckgo.macos.browser",
    ]

    /// The default browser first, then the known browsers on this Mac.
    static var installed: [BrowserApp] {
        let fallback = NSWorkspace.shared.urlForApplication(toOpen: probe)
        let known = NSWorkspace.shared.urlsForApplications(toOpen: probe).filter {
            $0 != fallback && knownBrowsers.contains(Bundle(url: $0)?.bundleIdentifier ?? "")
        }
        return ([fallback].compactMap { $0 } + known).map(BrowserApp.init)
    }

    /// The browser the user picked, while it is still installed; else the default one.
    static var preferred: BrowserApp? {
        let browsers = installed
        let saved = UserDefaults.standard.string(forKey: preferredKey)
        return browsers.first { $0.url.path == saved } ?? browsers.first
    }

    static func setPreferred(_ browser: BrowserApp) {
        UserDefaults.standard.set(browser.url.path, forKey: preferredKey)
    }

    func open(_ link: URL) {
        NSWorkspace.shared.open([link], withApplicationAt: url, configuration: NSWorkspace.OpenConfiguration())
    }
}

/// One Google authorization: the page in a browser, and the redirect back to this Mac.
@MainActor
protocol GoogleAuthorizing: AnyObject {
    var authorizationURL: URL { get }
    func open(in browser: BrowserApp?)
    func grant() async throws -> GoogleGrant
    func cancel()
}

/// Authorization code flow with PKCE and a loopback redirect (RFC 8252). Google sends the browser to
/// `http://127.0.0.1:<port>/`, so the app gets the code with no "Open Diduny?" prompt.
@MainActor
final class GoogleAuthorizationSession: GoogleAuthorizing {
    let authorizationURL: URL
    private let listener: NWListener
    private let state: String
    private let codeVerifier: String
    private let redirectURI: String
    private var result: Result<GoogleGrant, Error>?
    private var waiter: CheckedContinuation<GoogleGrant, Error>?

    static func start(clientID: String) async throws -> GoogleAuthorizationSession {
        let parameters = NWParameters.tcp
        parameters.requiredLocalEndpoint = .hostPort(host: .ipv4(.loopback), port: .any)
        let listener = try NWListener(using: parameters)
        let port: UInt16 = try await withCheckedThrowingContinuation { continuation in
            listener.stateUpdateHandler = { state in
                switch state {
                case .ready:
                    listener.stateUpdateHandler = nil
                    if let port = listener.port?.rawValue { continuation.resume(returning: port) }
                    else { continuation.resume(throwing: GoogleSignInError.failed) }
                case let .failed(error):
                    Log.network.error("Google sign-in: listener failed: \((error as NSError).domain, privacy: .public) \((error as NSError).code, privacy: .public)")
                    listener.stateUpdateHandler = nil
                    continuation.resume(throwing: GoogleSignInError.failed)
                case .cancelled:
                    listener.stateUpdateHandler = nil
                    continuation.resume(throwing: GoogleSignInError.failed)
                default: break
                }
            }
            // A listener with no connection handler does not start (EINVAL). The session sets the real one.
            listener.newConnectionHandler = { $0.cancel() }
            listener.start(queue: .main)
        }
        return GoogleAuthorizationSession(listener: listener, port: port, clientID: clientID)
    }

    private init(listener: NWListener, port: UInt16, clientID: String) {
        self.listener = listener
        state = Self.randomToken(bytes: 16)
        codeVerifier = Self.randomToken(bytes: 32)
        redirectURI = "http://127.0.0.1:\(port)/"
        let challenge = Data(SHA256.hash(data: Data(codeVerifier.utf8))).base64URLEncoded
        var components = URLComponents(string: "https://accounts.google.com/o/oauth2/v2/auth")!
        components.queryItems = [
            URLQueryItem(name: "client_id", value: clientID),
            URLQueryItem(name: "redirect_uri", value: redirectURI),
            URLQueryItem(name: "response_type", value: "code"),
            URLQueryItem(name: "scope", value: "openid email profile"),
            URLQueryItem(name: "code_challenge", value: challenge),
            URLQueryItem(name: "code_challenge_method", value: "S256"),
            URLQueryItem(name: "state", value: state),
            URLQueryItem(name: "prompt", value: "select_account"),
        ]
        authorizationURL = components.url!
        listener.newConnectionHandler = { [weak self] connection in
            connection.start(queue: .main)
            connection.receive(minimumIncompleteLength: 1, maximumLength: 8192) { [weak self] data, _, _, _ in
                Task { @MainActor [weak self] in self?.handle(data, on: connection) }
            }
        }
    }

    func open(in browser: BrowserApp?) {
        if let browser { browser.open(authorizationURL) } else { NSWorkspace.shared.open(authorizationURL) }
    }

    func grant() async throws -> GoogleGrant {
        if let result { return try result.get() }
        return try await withCheckedThrowingContinuation { waiter = $0 }
    }

    func cancel() {
        finish(.failure(GoogleSignInError.cancelled))
    }

    private func handle(_ data: Data?, on connection: NWConnection) {
        let requestLine = data.flatMap { String(data: $0, encoding: .utf8) }?.split(separator: "\r\n").first ?? ""
        let parts = requestLine.split(separator: " ")
        let query = parts.count > 1 ? URLComponents(string: String(parts[1]))?.queryItems ?? [] : []
        func value(_ name: String) -> String? { query.first { $0.name == name }?.value }

        // Anything without this session's state (a favicon request, another page) gets no answer.
        guard value("state") == state else { return reply(status: "404 Not Found", text: "", on: connection) }
        if let code = value("code") {
            reply(status: "200 OK", text: String(localized: "Done. Go back to Diduny. You can close this tab."), on: connection)
            finish(.success(GoogleGrant(code: code, codeVerifier: codeVerifier, redirectURI: redirectURI)))
        } else {
            reply(status: "200 OK", text: String(localized: "Google sign-in was cancelled. You can close this tab."), on: connection)
            finish(.failure(GoogleSignInError.cancelled))
        }
    }

    private func reply(status: String, text: String, on connection: NWConnection) {
        let page = """
        <!doctype html><meta charset="utf-8"><meta name="color-scheme" content="light dark"><title>Diduny</title>\
        <body style="font:16px -apple-system,sans-serif;margin:20vh auto;max-width:28em;padding:0 16px;text-align:center">\
        <p>\(text)</p>
        """
        let body = Data(page.utf8)
        let head = "HTTP/1.1 \(status)\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: \(body.count)\r\nConnection: close\r\n\r\n"
        connection.send(content: Data(head.utf8) + body, completion: .contentProcessed { _ in connection.cancel() })
    }

    private func finish(_ outcome: Result<GoogleGrant, Error>) {
        guard result == nil else { return }
        result = outcome
        listener.cancel()
        waiter?.resume(with: outcome)
        waiter = nil
    }

    private static func randomToken(bytes count: Int) -> String {
        var bytes = [UInt8](repeating: 0, count: count)
        _ = SecRandomCopyBytes(kSecRandomDefault, count, &bytes)
        return Data(bytes).base64URLEncoded
    }
}

private extension Data {
    var base64URLEncoded: String {
        base64EncodedString()
            .replacingOccurrences(of: "+", with: "-")
            .replacingOccurrences(of: "/", with: "_")
            .replacingOccurrences(of: "=", with: "")
    }
}
