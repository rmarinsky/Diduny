@testable import Diduny
import XCTest

/// IDLE-10 safety net: the settings file follows the app, edits to the file reach the app, and a
/// deleted file comes back. These pass on the UserDefaults notification + folder watch of today.
@MainActor
final class AgentSettingsSyncTests: XCTestCase {
    private var folder: URL!
    private var box: IsolatedSettings!
    private var sync: AgentSettingsSync!

    private var url: URL { folder.appendingPathComponent("settings.json") }

    override func setUp() async throws {
        folder = FileManager.default.temporaryDirectory.appendingPathComponent("AgentSettingsSync-\(UUID().uuidString)")
        box = IsolatedSettings("AgentSettingsSyncTests")
        sync = AgentSettingsSync(url: url, settings: box.settings, defaults: box.defaults, debounce: 0.3)
    }

    override func tearDown() async throws {
        sync.stop()
        sync = nil
        try? FileManager.default.removeItem(at: folder)
    }

    private func fileObject() -> [String: Any]? {
        guard let data = try? Data(contentsOf: url) else { return nil }
        return try? JSONSerialization.jsonObject(with: data) as? [String: Any]
    }

    /// Waits up to `timeout` on the main run loop for `condition`.
    private func waitFor(_ timeout: TimeInterval = 3, _ condition: () -> Bool) async -> Bool {
        let deadline = Date().addingTimeInterval(timeout)
        while Date() < deadline {
            if condition() { return true }
            try? await Task.sleep(nanoseconds: 50_000_000)
        }
        return condition()
    }

    func test_aSettingChangeReachesTheFile() async {
        box.settings.playSoundOnCompletion = true
        sync.start()
        XCTAssertEqual((fileObject()?["settings"] as? [String: Any])?["playSoundOnCompletion"] as? Bool, true)

        box.settings.playSoundOnCompletion = false
        let written = await waitFor {
            (fileObject()?["settings"] as? [String: Any])?["playSoundOnCompletion"] as? Bool == false
        }
        XCTAssertTrue(written)
    }

    func test_aFileEditIsAppliedAndProblemsListed() async throws {
        box.settings.whisperLanguage = "en"
        sync.start()
        var object = try XCTUnwrap(fileObject())
        var settings = try XCTUnwrap(object["settings"] as? [String: Any])
        settings["whisperLanguage"] = "uk"
        settings["dictationSilenceAutoStopSeconds"] = "x"
        object["settings"] = settings
        try JSONSerialization.data(withJSONObject: object).write(to: url, options: .atomic)

        let applied = await waitFor {
            box.settings.whisperLanguage == "uk" && (fileObject()?["problems"] as? [String])?.count == 1
        }
        XCTAssertTrue(applied)
    }

    func test_aDeletedFileIsWrittenAgain() async throws {
        sync.start()
        XCTAssertTrue(FileManager.default.fileExists(atPath: url.path))
        try FileManager.default.removeItem(at: url)
        let back = await waitFor { FileManager.default.fileExists(atPath: url.path) }
        XCTAssertTrue(back)
    }
}
