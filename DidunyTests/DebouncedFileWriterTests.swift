@testable import Diduny
import Foundation
import Testing

/// SC1: one write per burst, `delay` after the first unsaved change; flush, removal, the termination guard.
@Suite(.serialized)
struct DebouncedFileWriterTests {
    final class CountingGuard: TerminationGuard, @unchecked Sendable {
        private let lock = NSLock()
        private var begins = 0
        private var ends = 0
        var beginCount: Int { lock.withLock { begins } }
        var endCount: Int { lock.withLock { ends } }
        func begin(reason _: String) -> AnyObject {
            lock.withLock { begins += 1 }
            return NSObject()
        }

        func end(_: AnyObject) {
            lock.withLock { ends += 1 }
        }
    }

    final class Recorder: @unchecked Sendable {
        private let lock = NSLock()
        private var writes: [Data] = []
        private var removes = 0
        var fail = false
        var written: [Data] { lock.withLock { writes } }
        var removeCount: Int { lock.withLock { removes } }
        var fileSystem: DebouncedFileSystem {
            DebouncedFileSystem(
                write: { [self] data, _ in
                    if fail { throw CocoaError(.fileWriteNoPermission) }
                    lock.withLock { writes.append(data) }
                },
                remove: { [self] _ in lock.withLock { removes += 1 } }
            )
        }
    }

    private let url = FileManager.default.temporaryDirectory.appendingPathComponent("DebouncedFileWriter-\(UUID().uuidString).json")

    private func writer(_ scheduler: ManualScheduler, _ recorder: Recorder, _ guardian: CountingGuard = CountingGuard(),
                        onFailure: (@Sendable (Error) -> Void)? = nil) -> DebouncedFileWriter {
        DebouncedFileWriter(url: url, delay: 30, label: "test", scheduler: scheduler, termination: guardian,
                            fileSystem: recorder.fileSystem, onFailure: onFailure)
    }

    private func data(_ text: String) -> Data { Data(text.utf8) }

    @Test func hundredSchedulesWriteOnceAfterTheDelay() throws {
        let scheduler = ManualScheduler(), recorder = Recorder()
        let writer = writer(scheduler, recorder)
        for index in 0 ..< 100 {
            let value = data("v\(index)")
            writer.schedule { value }
        }
        scheduler.advance(by: 29.9)
        try writer.flush() // waits for the queue
        #expect(recorder.written == [data("v99")], "flush writes what waits")

        let second = writer
        for index in 0 ..< 100 {
            let value = data("w\(index)")
            second.schedule { value }
        }
        scheduler.advance(by: 29.9)
        #expect(recorder.written.count == 1)
        scheduler.advance(by: 0.1)
        try second.flush() // the timer's write is queued first; this finds nothing left
        #expect(recorder.written == [data("v99"), data("w99")])
    }

    @Test func firstChangeArmsTheTimerLaterChangesDoNotPushItBack() throws {
        let scheduler = ManualScheduler(), recorder = Recorder()
        let writer = writer(scheduler, recorder)
        writer.schedule { Data("t0".utf8) }
        scheduler.advance(by: 20)
        writer.schedule { Data("t20".utf8) }
        scheduler.advance(by: 10)
        try writer.flush()
        #expect(recorder.written == [data("t20")])
        #expect(!writer.hasPendingWrite)
    }

    @Test func flushWritesNowAndIsANoOpWhenClean() throws {
        let scheduler = ManualScheduler(), recorder = Recorder()
        let writer = writer(scheduler, recorder)
        try writer.flush()
        #expect(recorder.written.isEmpty)
        writer.schedule { Data("now".utf8) }
        try writer.flush()
        try writer.flush()
        #expect(recorder.written == [data("now")])
        scheduler.advance(by: 30)
        try writer.flush()
        #expect(recorder.written.count == 1, "the timer of a flushed change writes nothing")
    }

    @Test func nilSnapshotRemovesTheFile() throws {
        let scheduler = ManualScheduler(), recorder = Recorder()
        let writer = writer(scheduler, recorder)
        try writer.writeNow { nil }
        #expect(recorder.removeCount == 1)
        #expect(recorder.written.isEmpty)
    }

    @Test func liveFileSystemWritesAndRemoves() throws {
        let scheduler = ManualScheduler()
        let writer = DebouncedFileWriter(url: url, delay: 30, label: "live", scheduler: scheduler, termination: CountingGuard())
        try writer.writeNow { Data("x".utf8) }
        #expect(try Data(contentsOf: url) == data("x"))
        try writer.writeNow { nil }
        #expect(!FileManager.default.fileExists(atPath: url.path))
        try writer.writeNow { nil } // already gone: no error
    }

    @Test func terminationGuardIsHeldOnlyWhileDirty() throws {
        let scheduler = ManualScheduler(), recorder = Recorder(), guardian = CountingGuard()
        let writer = writer(scheduler, recorder, guardian)
        writer.schedule { Data("a".utf8) }
        writer.schedule { Data("b".utf8) }
        #expect(guardian.beginCount == 1)
        #expect(guardian.endCount == 0)
        try writer.flush()
        #expect(guardian.endCount == 1)
        writer.schedule { Data("c".utf8) }
        #expect(guardian.beginCount == 2)
        scheduler.advance(by: 30)
        try writer.flush()
        #expect(guardian.endCount == 2)
    }

    @Test func flushAllFlushesEveryLiveWriter() throws {
        let scheduler = ManualScheduler(), first = Recorder(), second = Recorder()
        let a = writer(scheduler, first), b = writer(scheduler, second)
        a.schedule { Data("a".utf8) }
        b.schedule { Data("b".utf8) }
        DebouncedFileWriter.flushAll()
        #expect(first.written == [data("a")])
        #expect(second.written == [data("b")])
    }

    @Test func flushAllFromABackgroundThread() {
        let scheduler = ManualScheduler(), recorder = Recorder()
        let writer = writer(scheduler, recorder)
        writer.schedule { Data("bg".utf8) }
        DispatchQueue.global().sync { DebouncedFileWriter.flushAll() }
        #expect(recorder.written == [data("bg")])
    }

    @Test func failedWriteCallsOnFailureAndReleasesTheGuard() {
        let scheduler = ManualScheduler(), recorder = Recorder(), guardian = CountingGuard()
        recorder.fail = true
        final class Flag: @unchecked Sendable { var failed = false }
        let flag = Flag()
        let writer = writer(scheduler, recorder, guardian) { _ in flag.failed = true }
        writer.schedule { Data("x".utf8) }
        #expect(throws: (any Error).self) { try writer.flush() }
        #expect(flag.failed)
        #expect(guardian.endCount == 1)
        #expect(!writer.hasPendingWrite)
    }
}
