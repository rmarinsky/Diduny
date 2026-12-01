import Foundation
import os

// MARK: - HTTP Logger
// Every build sends X-Request-Id and writes failed calls (status, path, request ID;
// never bodies) to the exportable DiagnosticLog. Verbose logging is DEV_BUILD only.

/// The app version, build, channel, macOS version and Mac architecture, sent on every backend request,
/// SSE stream and WebSocket upgrade, so the backend can tell app versions apart.
enum ClientIdentity {
    static let headers: [String: String] = makeHeaders(
        info: Bundle.main.infoDictionary ?? [:],
        os: ProcessInfo.processInfo.operatingSystemVersion,
        arch: AppLaunchTracker.hardwareArchitecture()
    )

    static var channel: String {
        #if DEV_BUILD
            "dev"
        #elseif TEST_BUILD
            "test"
        #else
            "release"
        #endif
    }

    static func makeHeaders(info: [String: Any], os: OperatingSystemVersion, arch: String) -> [String: String] {
        [
            "X-App-Version": info["CFBundleShortVersionString"] as? String ?? "0",
            "X-App-Build": info["CFBundleVersion"] as? String ?? "0",
            "X-App-Channel": channel,
            "X-OS-Version": "\(os.majorVersion).\(os.minorVersion).\(os.patchVersion)",
            "X-App-Arch": arch,
        ]
    }

    static func apply(to request: inout URLRequest) {
        for (field, value) in headers {
            request.setValue(value, forHTTPHeaderField: field)
        }
    }
}

/// The backend answers HTTP 426 (or refuses the WebSocket upgrade with 426) when this build is below
/// its minimum. The person sees "Update Diduny to continue" and Sparkle checks for an update once per launch.
struct AppUpgradeRequiredError: LocalizedError {
    var errorDescription: String? { String(localized: "Update Diduny to continue") }

    @MainActor static var onUpgradeRequired: () -> Void = { MainWindowController.shared.checkForUpdates() }
    @MainActor private static var didRequestUpdate = false

    /// The error for a 426 response, nil for any other. The first 426 of a launch starts an update check.
    static func check(_ response: URLResponse?) -> AppUpgradeRequiredError? {
        guard (response as? HTTPURLResponse)?.statusCode == 426 else { return nil }
        Task { @MainActor in
            guard !didRequestUpdate else { return }
            didRequestUpdate = true
            onUpgradeRequired()
        }
        return AppUpgradeRequiredError()
    }
}

enum HTTPLogger {
    /// Attaches an X-Request-Id header and the client identity headers to the request.
    static func attachRequestId(_ request: inout URLRequest) -> String {
        let requestId = UUID().uuidString.lowercased()
        request.setValue(requestId, forHTTPHeaderField: "X-Request-Id")
        ClientIdentity.apply(to: &request)
        return requestId
    }

    /// Path segments that name an API route. Anything else (ids, file names, emails) is replaced with
    /// `:x`, so an exported log keeps the route and never a recording's or account's own value.
    static let routeSegments: Set<String> = [
        "api", "analytics", "auth", "billing", "chat", "checkout", "clean", "completions", "config", "events",
        "feature-usage", "health", "jobs", "logout", "me", "messages", "models", "realtime", "refresh",
        "send-otp", "speech-to-text", "subscription", "tags", "transcriptions", "transcripts", "translations",
        "usage", "user", "verify-otp", "public", "stats", "incidents", "diagnostics",
    ]

    /// `/api/v1/jobs/7f3c…/events` → `/api/v1/jobs/:x/events`.
    static func routeTemplate(_ path: String) -> String {
        path.split(separator: "/", omittingEmptySubsequences: false).map { segment -> String in
            let part = String(segment)
            if part.isEmpty || routeSegments.contains(part) { return part }
            if part.count <= 3, part.hasPrefix("v"), part.dropFirst().allSatisfy(\.isNumber) { return part }
            return ":x"
        }.joined(separator: "/")
    }

    /// Records a non-2xx response in the diagnostics log.
    static func recordFailure(response: HTTPURLResponse, requestId: String) {
        guard !(200 ... 299).contains(response.statusCode) else { return }
        let serverRequestId = response.value(forHTTPHeaderField: "X-Request-Id") ?? requestId
        DiagnosticLog.shared.record(.httpError, [
            .httpStatus: .int(response.statusCode),
            .path: .string(routeTemplate(response.url?.path ?? "")),
            .requestId: .string(serverRequestId),
        ])
    }

    #if DEV_BUILD
    /// Logs outgoing request: method, path, and body size for multipart.
    static func logRequest(_ request: URLRequest, requestId: String) {
        let method = request.httpMethod ?? "GET"
        let path = request.url?.path ?? "unknown"
        var message = "→ \(method) \(path) [rid:\(requestId.prefix(8))]"

        if let body = request.httpBody, body.count > 1024 {
            let sizeMB = Double(body.count) / (1024.0 * 1024.0)
            message += " body=\(String(format: "%.1f", sizeMB))MB"
        }

        Log.network.debug("\(message)")
    }

    /// Logs response: status, duration, and body preview on error.
    static func logResponse(
        data: Data,
        response: HTTPURLResponse,
        requestId: String,
        startTime: ContinuousClock.Instant
    ) {
        recordFailure(response: response, requestId: requestId)
        let duration = startTime.duration(to: .now)
        let ms = Int(duration.components.seconds * 1000 + duration.components.attoseconds / 1_000_000_000_000_000)
        let serverRequestId = response.value(forHTTPHeaderField: "X-Request-Id") ?? requestId.prefix(8).description
        let status = response.statusCode

        var message = "← \(status) [\(ms)ms] [rid:\(serverRequestId.prefix(8))]"

        if !(200...299).contains(status) {
            let preview = String(data: data.prefix(500), encoding: .utf8) ?? "<binary>"
            message += " body: \(preview)"
        }

        if (200...299).contains(status) {
            Log.network.debug("\(message)")
        } else {
            Log.network.warning("\(message)")
        }
    }
    #else
    @inline(__always)
    static func logRequest(_: URLRequest, requestId _: String) {}

    static func logResponse(data _: Data, response: HTTPURLResponse, requestId: String, startTime _: ContinuousClock.Instant) {
        recordFailure(response: response, requestId: requestId)
    }
    #endif
}
