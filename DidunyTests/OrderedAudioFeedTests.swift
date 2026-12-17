@testable import Diduny
import Foundation
import XCTest

/// SMALL-2: one ordered consumer for live-preview audio.
final class OrderedAudioFeedTests: XCTestCase {
    private final class Received: @unchecked Sendable {
        private let lock = NSLock()
        private var list: [Int] = []
        var open = true
        var all: [Int] { lock.withLock { list } }
        var isOpen: Bool { lock.withLock { open } }
        func add(_ data: Data) { lock.withLock { list.append(Self.number(data)) } }
        func setOpen(_ value: Bool) { lock.withLock { open = value } }

        static func chunk(_ number: Int) -> Data { withUnsafeBytes(of: number) { Data($0) } }
        static func number(_ data: Data) -> Int { data.withUnsafeBytes { $0.loadUnaligned(as: Int.self) } }
    }

    private func waitUntil(_ condition: () -> Bool, timeout: TimeInterval = 5) async {
        let deadline = Date().addingTimeInterval(timeout)
        while !condition(), Date() < deadline {
            try? await Task.sleep(for: .milliseconds(2))
        }
    }

    func test_chunksArriveInYieldOrderFromConcurrentThreads() async {
        let received = Received()
        let feed = OrderedAudioFeed(capacity: 2000) { received.add($0) }
        let lock = NSLock()
        var yielded: [Int] = []
        DispatchQueue.concurrentPerform(iterations: 1000) { index in
            lock.withLock {
                yielded.append(index)
                feed.yield(Received.chunk(index))
            }
        }
        feed.finish()
        await feed.waitUntilFinished()
        XCTAssertEqual(received.all.count, 1000)
        XCTAssertEqual(received.all, yielded)
    }

    func test_finishDrainsThenEndsTheConsumer() async {
        let received = Received()
        let feed = OrderedAudioFeed { received.add($0) }
        for index in 0 ..< 5 {
            feed.yield(Received.chunk(index))
        }
        feed.finish()
        feed.yield(Received.chunk(99)) // after finish: ignored
        await feed.waitUntilFinished()
        XCTAssertEqual(received.all, [0, 1, 2, 3, 4])
    }

    func test_blockedSinkDropsOldestWaitingChunks() async {
        let received = Received()
        received.setOpen(false)
        let feed = OrderedAudioFeed(capacity: 3) { data in
            received.add(data)
            while !received.isOpen {
                try? await Task.sleep(for: .milliseconds(2))
            }
        }
        feed.yield(Received.chunk(0))
        await waitUntil { received.all == [0] }
        for index in 1 ... 10 {
            feed.yield(Received.chunk(index))
        }
        received.setOpen(true)
        feed.finish()
        await feed.waitUntilFinished()
        XCTAssertEqual(received.all, [0, 8, 9, 10])
    }

    func test_feedIsReleasedAfterFinishAndItsConsumerEnds() async {
        let received = Received()
        weak var weakFeed: OrderedAudioFeed?
        var consumerEnded = false
        do {
            let feed = OrderedAudioFeed { received.add($0) }
            weakFeed = feed
            feed.yield(Received.chunk(1))
            feed.finish()
            await feed.waitUntilFinished()
            consumerEnded = true
        }
        XCTAssertTrue(consumerEnded)
        XCTAssertNil(weakFeed)
        XCTAssertEqual(received.all, [1])
    }

    func test_releasingTheFeedWithoutFinishEndsTheConsumer() async {
        let received = Received()
        weak var weakFeed: OrderedAudioFeed?
        var feed: OrderedAudioFeed? = OrderedAudioFeed { received.add($0) }
        weakFeed = feed
        feed?.yield(Received.chunk(7))
        feed = nil
        XCTAssertNil(weakFeed)
        await waitUntil { received.all == [7] }
        XCTAssertEqual(received.all, [7])
    }
}
