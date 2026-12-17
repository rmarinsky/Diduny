// System audio capture bench (docs/specs/perf/02-calendar-meetings.md, MEET-6). Measurement only: it never
// touches the Diduny app, its folders or its settings.
//
//   DidunyPerfBench --mode sck|tap --seconds N --out <file.wav>
//
// sck: ScreenCaptureKit with the values of `SystemAudioCaptureService.makeStreamConfiguration` (16 kHz mono,
//      2x2 video at 1 fps, a `.screen` output to keep the stream alive, an `.audio` output).
// tap: a Core Audio process tap (`CATapDescription(monoGlobalTapButExcludeProcesses:)`, this process
//      excluded) on a private aggregate device; the IOProc copies into a ring buffer, a writer thread converts.
// Both write 16 kHz mono Int16 WAV through `AVAudioConverter` and print key=value lines:
//   frames, dropouts (gaps > 2x the buffer duration in the API's own timestamps), drift_pct (frames vs wall
//   time), wall_s, cpu_s_bench, footprint_end_mb.
// Exit codes: 0 done; 1 capture failed; 2 bad arguments or `tap` on macOS older than 14.2.

import AppKit
import AVFoundation
import CoreAudio
import CoreMedia
import Darwin
import Foundation
import ScreenCaptureKit

// MARK: - Output

/// 16 kHz mono Int16 WAV; the header sizes are written at `close()`.
final class WAVWriter {
    private let handle: FileHandle
    private(set) var frames = 0

    init(url: URL) throws {
        FileManager.default.createFile(atPath: url.path, contents: nil)
        handle = try FileHandle(forWritingTo: url)
        handle.write(Self.header(dataBytes: 0))
    }

    func append(_ buffer: AVAudioPCMBuffer) {
        guard let data = buffer.int16ChannelData, buffer.frameLength > 0 else { return }
        handle.write(Data(bytes: data[0], count: Int(buffer.frameLength) * 2))
        frames += Int(buffer.frameLength)
    }

    func close() {
        handle.seek(toFileOffset: 0)
        handle.write(Self.header(dataBytes: frames * 2))
        try? handle.close()
    }

    private static func header(dataBytes: Int) -> Data {
        var d = Data()
        func u32(_ v: UInt32) { withUnsafeBytes(of: v.littleEndian) { d.append(contentsOf: $0) } }
        func u16(_ v: UInt16) { withUnsafeBytes(of: v.littleEndian) { d.append(contentsOf: $0) } }
        d.append(contentsOf: Array("RIFF".utf8)); u32(UInt32(36 + dataBytes))
        d.append(contentsOf: Array("WAVE".utf8))
        d.append(contentsOf: Array("fmt ".utf8)); u32(16); u16(1); u16(1); u32(16000); u32(32000); u16(2); u16(16)
        d.append(contentsOf: Array("data".utf8)); u32(UInt32(dataBytes))
        return d
    }
}

/// Any input format → 16 kHz mono Int16, one converter per input format.
final class Converter {
    static let output = AVAudioFormat(commonFormat: .pcmFormatInt16, sampleRate: 16000, channels: 1, interleaved: true)!
    private var converter: AVAudioConverter?
    private var inputFormat: AVAudioFormat?
    private let writer: WAVWriter

    init(writer: WAVWriter) { self.writer = writer }

    func convert(_ input: AVAudioPCMBuffer) {
        if inputFormat != input.format {
            inputFormat = input.format
            converter = AVAudioConverter(from: input.format, to: Self.output)
        }
        guard let converter else { return }
        let capacity = AVAudioFrameCount(Double(input.frameLength) * 16000 / input.format.sampleRate) + 32
        guard let out = AVAudioPCMBuffer(pcmFormat: Self.output, frameCapacity: capacity) else { return }
        var given = false
        var error: NSError?
        converter.convert(to: out, error: &error) { _, status in
            if given { status.pointee = .noDataNow; return nil }
            given = true
            status.pointee = .haveData
            return input
        }
        if error == nil { writer.append(out) }
    }
}

final class Stats {
    var dropouts = 0
}

// MARK: - ScreenCaptureKit

final class SCKCapture: NSObject, SCStreamOutput, SCStreamDelegate {
    private let queue = DispatchQueue(label: "bench.sck")
    private let converter: Converter
    private let stats: Stats
    private var stream: SCStream?
    private var expectedNext: CMTime?

    init(converter: Converter, stats: Stats) {
        self.converter = converter
        self.stats = stats
    }

    func start() async throws {
        let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
        guard let display = content.displays.first else { throw NSError(domain: "bench", code: 1) }
        let filter = SCContentFilter(display: display, excludingWindows: [])
        // The values of SystemAudioCaptureService.makeStreamConfiguration.
        let config = SCStreamConfiguration()
        config.capturesAudio = true
        config.excludesCurrentProcessAudio = false
        config.width = 2
        config.height = 2
        config.minimumFrameInterval = CMTime(value: 1, timescale: 1)
        config.showsCursor = false
        config.sampleRate = 16000
        config.channelCount = 1
        let stream = SCStream(filter: filter, configuration: config, delegate: self)
        try stream.addStreamOutput(self, type: .screen, sampleHandlerQueue: queue)
        try stream.addStreamOutput(self, type: .audio, sampleHandlerQueue: queue)
        self.stream = stream
        try await stream.startCapture()
    }

    func stop() async {
        try? await stream?.stopCapture()
        queue.sync {}
    }

    func stream(_: SCStream, didOutputSampleBuffer sampleBuffer: CMSampleBuffer, of type: SCStreamOutputType) {
        guard type == .audio, sampleBuffer.isValid,
              let description = sampleBuffer.formatDescription else { return }
        let frames = CMSampleBufferGetNumSamples(sampleBuffer)
        guard frames > 0 else { return }
        let format = AVAudioFormat(cmAudioFormatDescription: description)
        let pts = sampleBuffer.presentationTimeStamp
        let duration = CMTime(value: CMTimeValue(frames), timescale: CMTimeScale(format.sampleRate))
        if let expectedNext, CMTimeGetSeconds(pts - expectedNext) > 2 * CMTimeGetSeconds(duration) { stats.dropouts += 1 }
        expectedNext = pts + duration
        guard let buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: AVAudioFrameCount(frames)) else { return }
        buffer.frameLength = AVAudioFrameCount(frames)
        let status = CMSampleBufferCopyPCMDataIntoAudioBufferList(
            sampleBuffer, at: 0, frameCount: Int32(frames), into: buffer.mutableAudioBufferList
        )
        guard status == noErr else { return }
        converter.convert(buffer)
    }

    func stream(_: SCStream, didStopWithError error: Error) {
        FileHandle.standardError.write(Data("sck stopped: \((error as NSError).domain) \((error as NSError).code)\n".utf8))
    }
}

// MARK: - Core Audio process tap

/// Single producer (IOProc), single consumer (writer thread); a lock held only for the copy.
final class FloatRing: @unchecked Sendable {
    private var storage: [Float]
    private var readIndex = 0
    private var count = 0
    private var lock = os_unfair_lock()
    private(set) var overflows = 0

    init(capacity: Int) { storage = [Float](repeating: 0, count: capacity) }

    func write(_ samples: UnsafeBufferPointer<Float>) {
        os_unfair_lock_lock(&lock)
        defer { os_unfair_lock_unlock(&lock) }
        for sample in samples {
            if count == storage.count {
                overflows += 1
                return
            }
            storage[(readIndex + count) % storage.count] = sample
            count += 1
        }
    }

    func read(max: Int) -> [Float] {
        os_unfair_lock_lock(&lock)
        defer { os_unfair_lock_unlock(&lock) }
        let n = min(max, count)
        var out = [Float](repeating: 0, count: n)
        for i in 0 ..< n { out[i] = storage[(readIndex + i) % storage.count] }
        readIndex = (readIndex + n) % storage.count
        count -= n
        return out
    }
}

@available(macOS 14.2, *)
final class TapCapture {
    private let converter: Converter
    private let stats: Stats
    private var tapID = AudioObjectID(kAudioObjectUnknown)
    private var aggregateID = AudioObjectID(kAudioObjectUnknown)
    private var procID: AudioDeviceIOProcID?
    private var ring = FloatRing(capacity: 48000 * 10)
    private var tapFormat: AVAudioFormat?
    private var writer: Thread?
    private var running = false
    private var expectedSampleTime: Double?
    private let ioQueue = DispatchQueue(label: "bench.tap.io", qos: .userInteractive)

    init(converter: Converter, stats: Stats) {
        self.converter = converter
        self.stats = stats
    }

    func start() throws {
        let own = try Self.processObject(pid: getpid())
        let description = CATapDescription(monoGlobalTapButExcludeProcesses: [own])
        description.uuid = UUID()
        description.isPrivate = true
        description.muteBehavior = .unmuted
        try check(AudioHardwareCreateProcessTap(description, &tapID), "create tap")

        var asbd = AudioStreamBasicDescription()
        var size = UInt32(MemoryLayout<AudioStreamBasicDescription>.size)
        var address = AudioObjectPropertyAddress(mSelector: kAudioTapPropertyFormat, mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        try check(AudioObjectGetPropertyData(tapID, &address, 0, nil, &size, &asbd), "tap format")
        guard let format = AVAudioFormat(standardFormatWithSampleRate: asbd.mSampleRate, channels: 1) else {
            throw NSError(domain: "bench", code: 2)
        }
        tapFormat = format
        ring = FloatRing(capacity: Int(asbd.mSampleRate) * 10)

        let outputUID = try Self.defaultOutputUID()
        let aggregate: [String: Any] = [
            kAudioAggregateDeviceNameKey: "Diduny perf bench tap",
            kAudioAggregateDeviceUIDKey: UUID().uuidString,
            kAudioAggregateDeviceMainSubDeviceKey: outputUID,
            kAudioAggregateDeviceIsPrivateKey: true,
            kAudioAggregateDeviceIsStackedKey: false,
            kAudioAggregateDeviceTapAutoStartKey: true,
            kAudioAggregateDeviceSubDeviceListKey: [[kAudioSubDeviceUIDKey: outputUID]],
            kAudioAggregateDeviceTapListKey: [[kAudioSubTapDriftCompensationKey: true,
                                               kAudioSubTapUIDKey: description.uuid.uuidString]],
        ]
        try check(AudioHardwareCreateAggregateDevice(aggregate as CFDictionary, &aggregateID), "aggregate device")

        let ring = ring
        let stats = stats
        try check(AudioDeviceCreateIOProcIDWithBlock(&procID, aggregateID, ioQueue) { [weak self] _, input, inputTime, _, _ in
            let list = UnsafeMutableAudioBufferListPointer(UnsafeMutablePointer(mutating: input))
            guard let first = list.first, let data = first.mData else { return }
            let frames = Int(first.mDataByteSize) / MemoryLayout<Float>.size / max(Int(first.mNumberChannels), 1)
            if let self {
                let sampleTime = inputTime.pointee.mSampleTime
                if let expected = self.expectedSampleTime, sampleTime - expected > 2 * Double(frames) { stats.dropouts += 1 }
                self.expectedSampleTime = sampleTime + Double(frames)
            }
            // Mono tap: one channel. If the stream is interleaved stereo, take the first channel's frames only.
            let pointer = data.assumingMemoryBound(to: Float.self)
            if first.mNumberChannels <= 1 {
                ring.write(UnsafeBufferPointer(start: pointer, count: frames))
            } else {
                let channels = Int(first.mNumberChannels)
                var mono = [Float](repeating: 0, count: frames)
                for i in 0 ..< frames { mono[i] = pointer[i * channels] }
                mono.withUnsafeBufferPointer { ring.write($0) }
            }
        }, "io proc")

        running = true
        let writer = Thread { [weak self] in self?.drainLoop() }
        writer.name = "bench.tap.writer"
        self.writer = writer
        writer.start()
        try check(AudioDeviceStart(aggregateID, procID), "device start")
    }

    func stop() {
        if let procID {
            AudioDeviceStop(aggregateID, procID)
            AudioDeviceDestroyIOProcID(aggregateID, procID)
        }
        running = false
        while writer?.isFinished == false { usleep(10000) }
        drainOnce()
        if aggregateID != kAudioObjectUnknown { AudioHardwareDestroyAggregateDevice(aggregateID) }
        if tapID != kAudioObjectUnknown { AudioHardwareDestroyProcessTap(tapID) }
    }

    var overflows: Int { ring.overflows }

    private func drainLoop() {
        while running {
            drainOnce()
            usleep(100_000)
        }
    }

    private func drainOnce() {
        guard let tapFormat else { return }
        let samples = ring.read(max: Int(tapFormat.sampleRate))
        guard !samples.isEmpty, let buffer = AVAudioPCMBuffer(pcmFormat: tapFormat, frameCapacity: AVAudioFrameCount(samples.count)),
              let channel = buffer.floatChannelData?[0] else { return }
        buffer.frameLength = AVAudioFrameCount(samples.count)
        samples.withUnsafeBufferPointer { channel.update(from: $0.baseAddress!, count: samples.count) }
        converter.convert(buffer)
    }

    private func check(_ status: OSStatus, _ what: String) throws {
        guard status == noErr else { throw NSError(domain: "bench.\(what)", code: Int(status)) }
    }

    private static func processObject(pid: pid_t) throws -> AudioObjectID {
        var address = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyTranslatePIDToProcessObject,
                                                 mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        var pid = pid
        var object = AudioObjectID(kAudioObjectUnknown)
        var size = UInt32(MemoryLayout<AudioObjectID>.size)
        let status = AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &address,
                                                UInt32(MemoryLayout<pid_t>.size), &pid, &size, &object)
        guard status == noErr else { throw NSError(domain: "bench.pid", code: Int(status)) }
        return object
    }

    private static func defaultOutputUID() throws -> String {
        var address = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDefaultSystemOutputDevice,
                                                 mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        var device = AudioObjectID(kAudioObjectUnknown)
        var size = UInt32(MemoryLayout<AudioObjectID>.size)
        var status = AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &address, 0, nil, &size, &device)
        guard status == noErr else { throw NSError(domain: "bench.output", code: Int(status)) }
        address.mSelector = kAudioDevicePropertyDeviceUID
        var uid: Unmanaged<CFString>?
        size = UInt32(MemoryLayout<Unmanaged<CFString>?>.size)
        status = AudioObjectGetPropertyData(device, &address, 0, nil, &size, &uid)
        guard status == noErr, let uid else { throw NSError(domain: "bench.uid", code: Int(status)) }
        return uid.takeRetainedValue() as String
    }
}

// MARK: - Process numbers

func cpuSeconds() -> Double {
    var usage = rusage()
    getrusage(RUSAGE_SELF, &usage)
    func s(_ t: timeval) -> Double { Double(t.tv_sec) + Double(t.tv_usec) / 1_000_000 }
    return s(usage.ru_utime) + s(usage.ru_stime)
}

func footprintMB() -> Double {
    var info = task_vm_info_data_t()
    var count = mach_msg_type_number_t(MemoryLayout<task_vm_info_data_t>.size / MemoryLayout<integer_t>.size)
    let status = withUnsafeMutablePointer(to: &info) {
        $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) { task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count) }
    }
    return status == KERN_SUCCESS ? Double(info.phys_footprint) / 1_048_576 : -1
}

// MARK: - Main

@main
enum Bench {
    static func main() async {
        var mode = "", seconds = 0.0, out = ""
        var args = CommandLine.arguments.dropFirst().makeIterator()
        while let arg = args.next() {
            switch arg {
            case "--mode": mode = args.next() ?? ""
            case "--seconds": seconds = Double(args.next() ?? "") ?? 0
            case "--out": out = args.next() ?? ""
            default: break
            }
        }
        guard ["sck", "tap"].contains(mode), seconds > 0, !out.isEmpty else {
            FileHandle.standardError.write(Data("usage: DidunyPerfBench --mode sck|tap --seconds N --out file.wav\n".utf8))
            exit(2)
        }
        // A WindowServer connection, as the app has; no Dock icon (LSUIElement).
        _ = NSApplication.shared

        let writer: WAVWriter
        do { writer = try WAVWriter(url: URL(fileURLWithPath: out)) } catch { exit(1) }
        let converter = Converter(writer: writer)
        let stats = Stats()
        let cpuStart = cpuSeconds()
        // Wall time counts from a running capture, so the connect time is not drift.
        var start = Date()
        var notes: [String] = []

        do {
            switch mode {
            case "sck":
                let capture = SCKCapture(converter: converter, stats: stats)
                try await capture.start()
                start = Date()
                try await Task.sleep(for: .seconds(seconds))
                await capture.stop()
            default:
                guard #available(macOS 14.2, *) else {
                    FileHandle.standardError.write(Data("tap needs macOS 14.2 or later\n".utf8))
                    exit(2)
                }
                let capture = TapCapture(converter: converter, stats: stats)
                try capture.start()
                start = Date()
                try await Task.sleep(for: .seconds(seconds))
                capture.stop()
                if capture.overflows > 0 { notes.append("ring_overflows=\(capture.overflows)") }
            }
        } catch {
            let ns = error as NSError
            FileHandle.standardError.write(Data("capture failed: \(ns.domain) \(ns.code)\n".utf8))
            writer.close()
            exit(1)
        }

        let wall = Date().timeIntervalSince(start)
        writer.close()
        let audioSeconds = Double(writer.frames) / 16000
        print("mode=\(mode)")
        print("wall_s=\(String(format: "%.3f", wall))")
        print("frames=\(writer.frames)")
        print("dropouts=\(stats.dropouts)")
        print("drift_pct=\(String(format: "%.4f", (audioSeconds - wall) / wall * 100))")
        print("cpu_s_bench=\(String(format: "%.3f", cpuSeconds() - cpuStart))")
        print("footprint_end_mb=\(String(format: "%.1f", footprintMB()))")
        print("wav=\(out)")
        if !notes.isEmpty { print("bench_notes=\(notes.joined(separator: ";"))") }
        exit(0)
    }
}
