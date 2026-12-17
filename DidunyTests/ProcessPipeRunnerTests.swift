@testable import Diduny
import Foundation
import XCTest

/// MOD-3: the process runner behind the YouTube extractor.
final class ProcessPipeRunnerTests: XCTestCase {
    private let shell = URL(fileURLWithPath: "/bin/sh")

    private final class Lines: @unchecked Sendable {
        private let lock = NSLock()
        private var list: [String] = []
        var all: [String] { lock.withLock { list } }
        func add(_ data: Data) { lock.withLock { list.append(String(decoding: data, as: UTF8.self)) } }
    }

    func test_outputErrorAndStatus() async throws {
        let result = try await ProcessPipeRunner.run(
            executableURL: shell, arguments: ["-c", #"printf "a\nb\n"; printf "err" >&2; exit 3"#]
        )
        XCTAssertEqual(String(decoding: result.standardOutput, as: UTF8.self), "a\nb\n")
        XCTAssertEqual(String(decoding: result.standardError, as: UTF8.self), "err")
        XCTAssertEqual(result.status, 3)
    }

    func test_oneMegabyteIsReadWhole() async throws {
        let result = try await ProcessPipeRunner.run(executableURL: shell, arguments: ["-c", "head -c 1048576 /dev/zero"])
        XCTAssertEqual(result.standardOutput.count, 1_048_576)
        XCTAssertEqual(result.status, 0)
    }

    func test_linesArriveInOrder() async throws {
        let lines = Lines()
        _ = try await ProcessPipeRunner.run(
            executableURL: shell,
            arguments: ["-c", #"for i in 1 2 3 4 5; do echo "line$i"; done; printf tail"#],
            onLine: { lines.add($0) }
        )
        XCTAssertEqual(lines.all, ["line1", "line2", "line3", "line4", "line5", "tail"])
    }

    func test_launchFailure() async {
        do {
            _ = try await ProcessPipeRunner.run(executableURL: URL(fileURLWithPath: "/nonexistent/tool"), arguments: [])
            XCTFail("expected a launch failure")
        } catch is ProcessPipeRunner.LaunchFailed {} catch { XCTFail("unexpected \(error)") }
    }

    func test_cancelWhileRunning() async throws {
        let started = Date()
        let run = Task { try await ProcessPipeRunner.run(executableURL: shell, arguments: ["-c", "sleep 30"]) }
        try await Task.sleep(for: .milliseconds(200))
        run.cancel()
        do {
            _ = try await run.value
            XCTFail("expected a cancel")
        } catch is CancellationError {}
        XCTAssertLessThan(Date().timeIntervalSince(started), 5)
    }

    func test_cancelBeforeStartTerminatesWithinOneSecond() async throws {
        let marker = "diduny-mod3-\(UUID().uuidString.prefix(8))"
        let started = Date()
        let task = Task {
            try await ProcessPipeRunner.run(
                executableURL: shell,
                arguments: ["-c", "sleep 30; echo \(marker)"],
                beforeRun: { withUnsafeCurrentTask { $0?.cancel() } }
            )
        }
        do {
            _ = try await task.value
            XCTFail("expected a cancel")
        } catch is CancellationError {}
        XCTAssertLessThan(Date().timeIntervalSince(started), 1)
    }
}
