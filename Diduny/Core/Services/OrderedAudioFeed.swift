import Foundation

/// One consumer for live-preview audio chunks (SMALL-2, perf spec 03): `sink` gets the chunks one at a time,
/// in the order of the `yield` calls, from a single task (instead of one unordered `Task` per chunk).
/// When the sink falls behind by more than `capacity` chunks, the oldest waiting chunks are dropped:
/// use it only for a preview, never for audio that is saved (owner decision D-2).
final class OrderedAudioFeed: Sendable {
    private let continuation: AsyncStream<Data>.Continuation
    private let consumer: Task<Void, Never>

    /// `capacity` 100 ≈ 10 s of recorder chunks.
    init(capacity: Int = 100, sink: @escaping @Sendable (Data) async -> Void) {
        let (stream, continuation) = AsyncStream<Data>.makeStream(bufferingPolicy: .bufferingNewest(capacity))
        self.continuation = continuation
        // The consumer holds the stream and the sink, not the feed: releasing the feed ends it (deinit).
        consumer = Task {
            for await chunk in stream {
                await sink(chunk)
            }
        }
    }

    deinit {
        continuation.finish()
    }

    /// Any thread. Ignored after `finish()`.
    func yield(_ data: Data) {
        continuation.yield(data)
    }

    /// No more chunks; the consumer delivers what waits and ends.
    func finish() {
        continuation.finish()
    }

    /// Returns when the consumer has ended (after `finish()` or release of the feed).
    func waitUntilFinished() async {
        await consumer.value
    }
}
