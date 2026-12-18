import AVFoundation
@testable import Diduny
import XCTest

final class AppleLiveTranscriptionServiceTests: XCTestCase {
    private let pcm16k = AVAudioFormat(commonFormat: .pcmFormatInt16, sampleRate: 16000, channels: 1, interleaved: true)!

    func testPCM16DataBecomesSameFormatBuffer() throws {
        let samples: [Int16] = [0, 1000, -1000, 32767]
        let data = samples.withUnsafeBufferPointer { Data(buffer: $0) }
        let buffer = try XCTUnwrap(AppleLiveTranscriptionService.buffer(from: data, format: pcm16k))
        XCTAssertEqual(buffer.frameLength, 4)
        XCTAssertEqual(buffer.int16ChannelData?[0][3], 32767)
    }

    func testConvertsToAnotherEngineFormat() throws {
        let float48k = try XCTUnwrap(AVAudioFormat(standardFormatWithSampleRate: 48000, channels: 1))
        let data = Data(count: 1600 * 2) // 100 ms of silence
        let buffer = try XCTUnwrap(AppleLiveTranscriptionService.buffer(from: data, format: float48k))
        XCTAssertEqual(buffer.format.sampleRate, 48000)
        XCTAssertGreaterThan(buffer.frameLength, 4000)
    }

    // SMALL-1 safety net: one 1 600-frame chunk → about 4 800 frames at 48 kHz. The resampler holds back its
    // filter delay at the start (48 frames on macOS 27), so a fresh converter gives a little less.
    func test_bufferConvertsInt16ToFloat48k() throws {
        let float48k = try XCTUnwrap(AVAudioFormat(standardFormatWithSampleRate: 48000, channels: 1))
        let buffer = try XCTUnwrap(AppleLiveTranscriptionService.buffer(from: tone(1600), format: float48k))
        XCTAssertEqual(Double(buffer.frameLength), 4800, accuracy: 64)
    }

    // SMALL-1: a reused converter pays the filter delay once; the next chunk comes out whole (a fresh converter
    // per chunk lost it at every chunk border).
    func test_reusedConverterFrameCount() throws {
        let float48k = try XCTUnwrap(AVAudioFormat(standardFormatWithSampleRate: 48000, channels: 1))
        let converter = try XCTUnwrap(AppleLiveTranscriptionService.converter(to: float48k))
        let first = try XCTUnwrap(AppleLiveTranscriptionService.buffer(from: tone(1600), format: float48k, converter: converter))
        let second = try XCTUnwrap(AppleLiveTranscriptionService.buffer(from: tone(1600), format: float48k, converter: converter))
        XCTAssertEqual(Double(second.frameLength), 4800, accuracy: 16)
        let fresh = try XCTUnwrap(AppleLiveTranscriptionService.buffer(from: tone(1600), format: float48k))
        XCTAssertGreaterThan(first.frameLength + second.frameLength, 2 * fresh.frameLength)
    }

    func test_noConverterForTheSourceFormat() {
        XCTAssertNil(AppleLiveTranscriptionService.converter(to: pcm16k))
    }

    private func tone(_ frames: Int) -> Data {
        let samples = (0 ..< frames).map { Int16(8000 * sin(Double($0) * 2 * .pi * 440 / 16000)) }
        return samples.withUnsafeBufferPointer { Data(buffer: $0) }
    }

    func testEmptyDataGivesNoBuffer() {
        XCTAssertNil(AppleLiveTranscriptionService.buffer(from: Data(), format: pcm16k))
    }
}
