import Foundation

/// Bounded FIFO for audio produced while the realtime socket is still
/// connecting (or reconnecting). Once the cap is exceeded the oldest chunks
/// are evicted, so a stalled connection costs the oldest audio, never
/// unbounded memory. Not thread-safe — callers synchronize externally
/// (CloudRealtimeService guards it with lifecycleLock).
struct PreConnectAudioBuffer {
    /// ~15s of 16kHz mono s16le — enough to cover connect plus one
    /// reconnect backoff without losing speech.
    static let defaultMaxBytes = 480_000

    private(set) var totalBytes = 0
    private(set) var didOverflow = false
    private var chunks: [Data] = []
    let maxBytes: Int

    init(maxBytes: Int = PreConnectAudioBuffer.defaultMaxBytes) {
        self.maxBytes = maxBytes
    }

    var isEmpty: Bool { chunks.isEmpty }
    var count: Int { chunks.count }

    var data: Data {
        var all = Data()
        all.reserveCapacity(totalBytes)
        for chunk in chunks { all.append(chunk) }
        return all
    }

    mutating func append(_ data: Data) {
        chunks.append(data)
        totalBytes += data.count
        while totalBytes > maxBytes, chunks.count > 1 {
            totalBytes -= chunks.removeFirst().count
            didOverflow = true
        }
    }

    mutating func removeFirst() -> Data? {
        guard !chunks.isEmpty else { return nil }
        let chunk = chunks.removeFirst()
        totalBytes -= chunk.count
        return chunk
    }

    mutating func removeAll() {
        chunks.removeAll()
        totalBytes = 0
        didOverflow = false
    }
}

/// `AudioSpeechDetector.hasSpeech(inPCM16:)` over everything appended since the start, computed as the data
/// arrives: each sample is read once (DICT-1). Frames of 320 samples start at the first sample; byte pairs are
/// read across chunk borders and a final odd byte waits for the next chunk; a last frame of at least 160 samples
/// counts, as in the whole-buffer check. Each frame sums its squares in sample order, so the result is the same
/// to the bit. Valid only while nothing was evicted from the front (the frame grid would move).
struct IncrementalSpeechDetector {
    private(set) var voicedFrames = 0 // complete frames only
    private(set) var longestRun = 0
    private var currentRun = 0 // run that ends at the last complete frame
    private var carryByte: UInt8?
    private var frameSumSquares: Float = 0
    private var framePeak: Float = 0
    private var frameCount = 0
    /// Samples read so far (tests check the work is linear).
    private(set) var samplesAnalysed = 0

    mutating func reset() {
        self = IncrementalSpeechDetector()
    }

    /// Adds the chunk and returns the whole-buffer speech result for everything added since `reset()`.
    mutating func append(_ data: Data) -> Bool {
        data.withUnsafeBytes { (raw: UnsafeRawBufferPointer) in
            var index = 0
            let count = raw.count
            if let low = carryByte, count > 0 {
                add(low, raw[0])
                carryByte = nil
                index = 1
            }
            while index + 1 < count {
                add(raw[index], raw[index + 1])
                index += 2
            }
            if index < count { carryByte = raw[index] }
        }
        return hasSpeech
    }

    private mutating func add(_ low: UInt8, _ high: UInt8) {
        let sample = Float(Int16(bitPattern: UInt16(low) | (UInt16(high) << 8))) / 32768
        frameSumSquares += sample * sample
        framePeak = max(framePeak, abs(sample))
        frameCount += 1
        samplesAnalysed += 1
        guard frameCount == AudioSpeechDetector.frameSize else { return }
        if frameIsVoiced {
            voicedFrames += 1
            currentRun += 1
            longestRun = max(longestRun, currentRun)
        } else {
            currentRun = 0
        }
        frameSumSquares = 0
        framePeak = 0
        frameCount = 0
    }

    private var frameIsVoiced: Bool {
        AudioSpeechDetector.isVoiced(rms: sqrt(frameSumSquares / Float(frameCount)), peak: framePeak)
    }

    private var hasSpeech: Bool {
        var voiced = voicedFrames, longest = longestRun
        if frameCount >= AudioSpeechDetector.frameSize / 2, frameIsVoiced {
            voiced += 1
            longest = max(longest, currentRun + 1)
        }
        return voiced >= AudioSpeechDetector.minSpeechFrames && longest >= AudioSpeechDetector.minConsecutiveFrames
    }
}

/// Keeps realtime PCM local until speech is present. The buffer cap doubles as
/// the no-speech timeout: 480 KB is 15 seconds of 16 kHz mono s16le audio.
final class RealtimeSpeechGate: @unchecked Sendable {
    private let lock = NSLock()
    private var pendingAudio: PreConnectAudioBuffer
    private var isOpen = false
    private var noSpeechTimeoutPending = false
    private var didReportNoSpeechTimeout = false
    /// Analyses each chunk once instead of the whole pending buffer per chunk (DICT-1).
    private var detector = IncrementalSpeechDetector()

    init(maxBytes: Int = PreConnectAudioBuffer.defaultMaxBytes) {
        pendingAudio = PreConnectAudioBuffer(maxBytes: maxBytes)
    }

    func append(_ data: Data) -> [Data] {
        guard !data.isEmpty else { return [] }

        return lock.withLock {
            if isOpen { return [data] }

            // After the timeout the recording is being cancelled: later chunks stay buffered (bounded), unread.
            if didReportNoSpeechTimeout {
                pendingAudio.append(data)
                return []
            }

            pendingAudio.append(data)
            let speech: Bool
            if pendingAudio.didOverflow {
                // First eviction: the frame grid moved with the evicted chunk, so check the remaining buffer
                // once as a whole, exactly as before; this append reports the timeout unless it holds speech.
                speech = AudioSpeechDetector.hasSpeech(inPCM16: pendingAudio.data)
            } else {
                speech = detector.append(data)
            }
            if speech {
                isOpen = true
                var released: [Data] = []
                while let chunk = pendingAudio.removeFirst() {
                    released.append(chunk)
                }
                return released
            }

            if pendingAudio.didOverflow {
                noSpeechTimeoutPending = true
                didReportNoSpeechTimeout = true
            }
            return []
        }
    }

    func consumeNoSpeechTimeout() -> Bool {
        lock.withLock {
            let value = noSpeechTimeoutPending
            noSpeechTimeoutPending = false
            return value
        }
    }
}
