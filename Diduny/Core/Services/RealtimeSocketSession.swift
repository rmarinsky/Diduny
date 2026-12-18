import Foundation

/// Process-wide sessions, one per purpose (NET-1; Apple: one long-lived session per kind of work).
/// Never invalidated: they live as long as the app. No session delegate, so no service is kept alive by them.
enum RealtimeSocketSession {
    /// Realtime WebSockets of every `CloudRealtimeService`; each task gets its service as its own delegate.
    static let shared = URLSession(configuration: .default)
}

enum LongRunningSessions {
    /// Cloud file transcription upload and processing.
    static let upload: URLSession = {
        let config = URLSessionConfiguration.default
        config.timeoutIntervalForRequest = 1200 // 20 min for large file upload + processing
        return URLSession(configuration: config)
    }()

    /// Async jobs: upload, status and the event stream.
    static let job: URLSession = {
        let config = URLSessionConfiguration.default
        config.timeoutIntervalForRequest = 1200
        config.timeoutIntervalForResource = 7200
        return URLSession(configuration: config)
    }()
}
