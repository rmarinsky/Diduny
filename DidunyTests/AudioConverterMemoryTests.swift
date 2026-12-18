import AVFoundation
@testable import Diduny
import Darwin
import Foundation
import XCTest

/// MOD-2: converting a long stereo file needs about the output's memory, not the whole source.
final class AudioConverterMemoryTests: XCTestCase {
    private static func physicalFootprint() -> Int64 {
        var info = task_vm_info_data_t()
        var count = mach_msg_type_number_t(MemoryLayout<task_vm_info_data_t>.size / MemoryLayout<integer_t>.size)
        let result = withUnsafeMutablePointer(to: &info) {
            $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
                task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count)
            }
        }
        return result == KERN_SUCCESS ? Int64(info.phys_footprint) : 0
    }

    /// Highest footprint seen while `work` runs (sampled every 2 ms on another thread).
    private final class PeakSampler: @unchecked Sendable {
        private let lock = NSLock()
        private var peak: Int64 = 0
        private var running = true
        var value: Int64 { lock.withLock { peak } }

        func start() {
            Thread.detachNewThread { [self] in
                while lock.withLock({ running }) {
                    let now = AudioConverterMemoryTests.physicalFootprint()
                    lock.withLock { peak = max(peak, now) }
                    usleep(2000)
                }
            }
        }

        func stop() { lock.withLock { running = false } }
    }

    /// 10 minutes of 48 kHz stereo Float32 (230 MB on disk; today's converter held it whole in memory).
    /// The spec names 20 minutes; 10 keeps the shared test machine's disk and time low, the ratio is the same.
    func test_peakMemoryIsAboutTheOutputOnly() throws {
        let url = try AudioConverterGoldenTests.write(
            "stereo48kFloat10min.wav",
            settings: AudioConverterGoldenTests.wavSettings(rate: 48000, channels: 2, bits: 32, float: true),
            processing: AudioConverterGoldenTests.floatFormat(rate: 48000, channels: 2),
            frames: 48000 * 600
        )
        let outputBytes = Int64(16000 * 600 * MemoryLayout<Float>.size)

        let start = Self.physicalFootprint()
        let sampler = PeakSampler()
        sampler.start()
        let samples = try AudioConverter.samples(from: url)
        sampler.stop()
        let delta = max(sampler.value, Self.physicalFootprint()) - start

        XCTAssertGreaterThan(samples.count, 16000 * 599)
        print("MOD-2 conversion peak footprint delta: \(delta / 1_048_576) MB for \(outputBytes / 1_048_576) MB of output")
        XCTAssertLessThan(delta, 2 * outputBytes, "peak \(delta / 1_048_576) MB")
    }
}
