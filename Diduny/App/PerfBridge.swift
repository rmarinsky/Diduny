import SwiftUI

#if DEBUG
    import AppKit

    /// Performance bridge (docs/specs/perf/00-README.md section 2.2), Debug builds only.
    ///
    /// `--perf-bridge` starts `UITestBridge`'s observer and nothing else: no fake clock, devices,
    /// engines or key sources, so real hotkeys and services stay active. It works in "Diduny DEV"
    /// too (which ignores every UI-test flag); there the bridge accepts only `perf.*` commands and
    /// `hotkey`. `scripts/perf/bridge.sh` sends commands and reads the reply file.
    @MainActor
    enum PerfBridge {
        static let argument = "--perf-bridge"

        static let isRequested: Bool = ProcessInfo.processInfo.arguments.contains(argument)

        /// Where the bridge writes `{"seq": …, "lastAction": …}` after each command. The app is not
        /// sandboxed, so this is the same `$TMPDIR` the script sees.
        static var replyURL: URL {
            FileManager.default.temporaryDirectory.appendingPathComponent("diduny-perf-bridge.json")
        }

        static func startIfRequested() {
            guard isRequested else { return }
            Log.app.info("[PerfBridge] listening")
            UITestBridge.shared.start()
            PerfMeetingReplay.startIfRequested()
        }

        /// Commands the bridge accepts in a build that holds real data.
        static func isAllowedInRealIdentity(_ cmd: String) -> Bool {
            cmd.hasPrefix("perf.") || cmd == "hotkey"
        }

        static func writeReply(seq: Int, lastAction: String) {
            guard isRequested else { return }
            let object: [String: Any] = ["seq": seq, "lastAction": lastAction]
            guard let data = try? JSONSerialization.data(withJSONObject: object, options: [.sortedKeys]) else { return }
            try? data.write(to: replyURL, options: .atomic)
        }

        /// Runs a `perf.*` command; returns the bridge's `lastAction`, or nil for another command.
        static func perform(_ cmd: String, _ args: [String: Any], appDelegate: AppDelegate?) -> String? {
            switch cmd {
            case "perf.state":
                return state(job: args["job"] as? String ?? "voice", appState: appDelegate?.appState)
            case "perf.meeting.toggle":
                guard let appDelegate else { return "perf.noApp" }
                appDelegate.toggleMeetingRecording()
                return cmd
            case "perf.dictation.toggle":
                guard let appDelegate else { return "perf.noApp" }
                appDelegate.toggleRecording()
                return cmd
            case "perf.dictation.cancel":
                // The path Escape takes (`EscapeCancelService.onCancel`, keepAudio false).
                guard let appDelegate else { return "perf.noApp" }
                Task { await appDelegate.cancelRecording() }
                return cmd
            case "perf.open":
                guard let appDelegate else { return "perf.noApp" }
                let section = (args["section"] as? String).flatMap(MainSection.init(rawValue:)) ?? .overview
                appDelegate.openMainWindow(section: section)
                return cmd
            case "perf.windows.close":
                // Scenarios that measure the app at rest start with no window open, as after a login launch.
                NSApp.windows.filter { $0.isVisible && $0.styleMask.contains(.titled) }.forEach { $0.performClose(nil) }
                return cmd
            case "perf.library.search":
                NotificationCenter.default.post(name: .perfLibrarySearch, object: nil,
                                                userInfo: ["text": args["text"] as? String ?? ""])
                return cmd
            case "perf.library.select":
                let index = (args["index"] as? NSNumber)?.intValue ?? 0
                NotificationCenter.default.post(name: .perfLibrarySelect, object: nil, userInfo: ["index": index])
                return cmd
            default:
                return nil
            }
        }

        /// The `RecordingState` name of one job: voice, translation, meeting or meetingTranslation.
        static func state(job: String, appState: AppState?) -> String {
            guard let appState else { return "perf.noApp" }
            return switch job {
            case "meeting": appState.meetingRecordingState.description
            case "translation": appState.translationRecordingState.description
            case "meetingTranslation": appState.meetingTranslationRecordingState.description
            default: appState.recordingState.description
            }
        }
    }

    extension Notification.Name {
        /// `perf.library.search`: userInfo `text`. Observed by the Recordings page (Debug only).
        static let perfLibrarySearch = Notification.Name("ua.com.rmarinsky.diduny.perf.librarySearch")
        /// `perf.library.select`: userInfo `index` into the page's matching recordings (Debug only).
        static let perfLibrarySelect = Notification.Name("ua.com.rmarinsky.diduny.perf.librarySelect")
    }
#endif

extension View {
    /// `perf.library.search` and `perf.library.select` of the perf bridge (Debug builds only; Release
    /// returns the view unchanged).
    func perfBridgeLibraryHooks(search: @escaping (String) -> Void, select: @escaping (Int) -> Void) -> some View {
        #if DEBUG
            onReceive(NotificationCenter.default.publisher(for: .perfLibrarySearch)) { note in
                search(note.userInfo?["text"] as? String ?? "")
            }
            .onReceive(NotificationCenter.default.publisher(for: .perfLibrarySelect)) { note in
                select(note.userInfo?["index"] as? Int ?? 0)
            }
        #else
            self
        #endif
    }
}
