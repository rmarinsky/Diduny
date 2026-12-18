import AVFoundation
import Foundation

enum AudioConverter {
    static let whisperSampleRate: Double = 16000.0

    /// Largest output reserved up front: 4 h at 16 kHz (a wrong header length must not reserve more).
    private static let maximumReservedSamples = 16000 * 3600 * 4
    /// `eofErr`: AVAudioFile's read at the end of the file.
    private static let endOfFileStatus = -39
    /// Swift's error for an Objective-C call that failed without an `NSError`.
    private static let noErrorObjectDomain = "Foundation._GenericObjCError"

    static func convertToWhisperFormat(audioData: Data) throws -> [Float] {
        let tempFileExtension = detectedAudioFileExtension(for: audioData)

        // Write audio data to a temp file so AVAudioFile can read it
        let tempURL = FileManager.default.temporaryDirectory
            .appendingPathComponent(UUID().uuidString)
            .appendingPathExtension(tempFileExtension)

        defer { try? FileManager.default.removeItem(at: tempURL) }

        try audioData.write(to: tempURL)

        return try samples(from: tempURL)
    }

    /// 16 kHz mono Float32 samples of an audio file, converted block by block: peak memory ≈ the output only
    /// (MOD-2). Returns exactly what `convertToWhisperFormat(audioData:)` returns for the file's bytes.
    static func samples(from url: URL, blockSeconds: Double = 15) throws -> [Float] {
        // Same file-type hint as the Data path (magic bytes), without copying the file.
        let readURL = try typedReadURL(for: url)
        defer {
            if readURL != url { try? FileManager.default.removeItem(at: readURL) }
        }

        let sourceFile: AVAudioFile
        do {
            sourceFile = try AVAudioFile(forReading: readURL)
        } catch {
            Log.whisper.error("Failed to open audio file: \(error.localizedDescription)")
            throw WhisperError.audioConversionFailed
        }

        let sourceFormat = sourceFile.processingFormat
        let sourceFrameCount = AVAudioFrameCount(sourceFile.length)

        Log.whisper.info(
            "Source audio: \(sourceFormat.sampleRate)Hz, \(sourceFormat.channelCount)ch, \(sourceFrameCount) frames"
        )

        // Target format: 16kHz mono Float32
        guard let targetFormat = AVAudioFormat(
            commonFormat: .pcmFormatFloat32,
            sampleRate: whisperSampleRate,
            channels: 1,
            interleaved: false
        ) else {
            throw WhisperError.audioConversionFailed
        }

        // A file read without a format change (Float32, one channel or not interleaved) gets a multiple of
        // 1 024 frames from one whole-file read; block reads would return the rest too. Keep the whole read
        // there (and for an empty file) so the output stays exactly as before.
        if sourceFrameCount == 0 || readsWithoutFormatChange(sourceFile.fileFormat) {
            return try wholeFileSamples(sourceFile, targetFormat: targetFormat)
        }

        let isTargetFormat = sourceFormat.sampleRate == whisperSampleRate
            && sourceFormat.channelCount == 1
            && sourceFormat.commonFormat == .pcmFormatFloat32
        let ratio = whisperSampleRate / sourceFormat.sampleRate
        let estimated = Int(ceil(Double(sourceFile.length) * ratio))
        var output: [Float] = []
        output.reserveCapacity(min(estimated, maximumReservedSamples))

        // The converter releases a different number of final samples when the last piece it gets is small
        // (the values are the same). The last read therefore takes the rest when it is at most two blocks,
        // so the last piece is never shorter than one block: with blocks of 15 s or more the output equals
        // the whole-file conversion (AudioConverterGoldenTests).
        let blockFrames = AVAudioFrameCount(max(1, (blockSeconds * sourceFormat.sampleRate).rounded(.up)))
        guard let inBlock = AVAudioPCMBuffer(pcmFormat: sourceFormat, frameCapacity: blockFrames * 2) else {
            throw WhisperError.audioConversionFailed
        }

        var converter: AVAudioConverter?
        var outBlock: AVAudioPCMBuffer?
        if !isTargetFormat {
            guard let blockConverter = AVAudioConverter(from: sourceFormat, to: targetFormat) else {
                Log.whisper.error("Failed to create audio converter")
                throw WhisperError.audioConversionFailed
            }
            // Without this, 2 -> 1 channels keeps channel 0 only (meetings: mic and system on separate channels).
            blockConverter.downmix = true
            converter = blockConverter
            outBlock = AVAudioPCMBuffer(
                pcmFormat: targetFormat,
                frameCapacity: AVAudioFrameCount(ceil(Double(blockFrames * 2) * ratio)) + 4096
            )
            guard outBlock != nil else { throw WhisperError.audioConversionFailed }
        }

        while sourceFile.framePosition < sourceFile.length {
            let readMore = try autoreleasepool { () throws -> Bool in
                let remaining = AVAudioFrameCount(sourceFile.length - sourceFile.framePosition)
                do {
                    try sourceFile.read(into: inBlock, frameCount: remaining <= blockFrames * 2 ? remaining : blockFrames)
                } catch let error as NSError where error.domain == NSOSStatusErrorDomain && error.code == endOfFileStatus {
                    return false
                } catch let error as NSError where !output.isEmpty && error.domain == noErrorObjectDomain {
                    // macOS 26: the read past the data of a cut-off file (a crash) fails without an error object.
                    return false
                }
                guard inBlock.frameLength > 0 else { return false }
                if let converter, let outBlock {
                    try convertBlock(inBlock, with: converter, into: outBlock, appendingTo: &output)
                } else {
                    append(inBlock, to: &output)
                }
                return true
            }
            if !readMore { break }
        }

        Log.whisper.info("Converted to \(output.count) samples at \(whisperSampleRate)Hz")
        return output
    }

    /// Converts one source block. The input block gives `inBlock` once, then "no data now" (never end of
    /// stream, so the converter keeps its tail as before); a full output block is drained before the next read.
    private static func convertBlock(
        _ inBlock: AVAudioPCMBuffer,
        with converter: AVAudioConverter,
        into outBlock: AVAudioPCMBuffer,
        appendingTo output: inout [Float]
    ) throws {
        var consumed = false
        var status: AVAudioConverterOutputStatus
        repeat {
            outBlock.frameLength = 0
            var error: NSError?
            status = converter.convert(to: outBlock, error: &error) { _, outStatus in
                if consumed {
                    outStatus.pointee = .noDataNow
                    return nil
                }
                consumed = true
                outStatus.pointee = .haveData
                return inBlock
            }
            if let error {
                Log.whisper.error("Audio conversion failed: \(error.localizedDescription)")
                throw WhisperError.audioConversionFailed
            }
            append(outBlock, to: &output)
        } while status == .haveData
    }

    private static func append(_ buffer: AVAudioPCMBuffer, to output: inout [Float]) {
        guard let channelData = buffer.floatChannelData else { return }
        output.append(contentsOf: UnsafeBufferPointer(start: channelData[0], count: Int(buffer.frameLength)))
    }

    /// The file holds Float32 samples in the processing layout, so AVAudioFile reads them without a converter.
    private static func readsWithoutFormatChange(_ fileFormat: AVAudioFormat) -> Bool {
        fileFormat.commonFormat == .pcmFormatFloat32 && (fileFormat.channelCount == 1 || !fileFormat.isInterleaved)
    }

    /// The conversion before MOD-2: the whole file in one buffer, one `convert` call.
    private static func wholeFileSamples(_ sourceFile: AVAudioFile, targetFormat: AVAudioFormat) throws -> [Float] {
        let sourceFormat = sourceFile.processingFormat
        let sourceFrameCount = AVAudioFrameCount(sourceFile.length)

        // If source is already 16kHz mono Float32, read directly
        if sourceFormat.sampleRate == whisperSampleRate,
           sourceFormat.channelCount == 1,
           sourceFormat.commonFormat == .pcmFormatFloat32 {
            guard let buffer = AVAudioPCMBuffer(
                pcmFormat: sourceFormat,
                frameCapacity: sourceFrameCount
            ) else {
                throw WhisperError.audioConversionFailed
            }
            try sourceFile.read(into: buffer)
            return bufferToFloatArray(buffer)
        }

        // Need conversion
        guard let converter = AVAudioConverter(from: sourceFormat, to: targetFormat) else {
            Log.whisper.error("Failed to create audio converter")
            throw WhisperError.audioConversionFailed
        }
        // Without this, 2 -> 1 channels keeps channel 0 only (meetings: mic and system on separate channels).
        converter.downmix = true

        // Calculate output frame count
        let ratio = whisperSampleRate / sourceFormat.sampleRate
        let outputFrameCount = AVAudioFrameCount(ceil(Double(sourceFrameCount) * ratio))

        guard let outputBuffer = AVAudioPCMBuffer(
            pcmFormat: targetFormat,
            frameCapacity: outputFrameCount
        ) else {
            throw WhisperError.audioConversionFailed
        }

        // Read source into buffer
        guard let sourceBuffer = AVAudioPCMBuffer(
            pcmFormat: sourceFormat,
            frameCapacity: sourceFrameCount
        ) else {
            throw WhisperError.audioConversionFailed
        }
        try sourceFile.read(into: sourceBuffer)

        // Convert
        var error: NSError?
        var allConsumed = false
        converter.convert(to: outputBuffer, error: &error) { _, outStatus in
            if allConsumed {
                outStatus.pointee = .noDataNow
                return nil
            }
            allConsumed = true
            outStatus.pointee = .haveData
            return sourceBuffer
        }

        if let error {
            Log.whisper.error("Audio conversion failed: \(error.localizedDescription)")
            throw WhisperError.audioConversionFailed
        }

        let samples = bufferToFloatArray(outputBuffer)
        Log.whisper.info("Converted to \(samples.count) samples at \(whisperSampleRate)Hz")
        return samples
    }

    /// `url` itself when its extension is the one the magic bytes give, else a temporary link with that
    /// extension (the Data path writes a temp file named that way; AVAudioFile takes the type hint from it).
    private static func typedReadURL(for url: URL) throws -> URL {
        let handle = try FileHandle(forReadingFrom: url)
        let head = try handle.read(upToCount: 12) ?? Data()
        try? handle.close()
        let fileExtension = detectedAudioFileExtension(for: head)
        guard url.pathExtension != fileExtension else { return url }
        let link = FileManager.default.temporaryDirectory
            .appendingPathComponent(UUID().uuidString)
            .appendingPathExtension(fileExtension)
        try FileManager.default.createSymbolicLink(at: link, withDestinationURL: url)
        return link
    }

    private static func bufferToFloatArray(_ buffer: AVAudioPCMBuffer) -> [Float] {
        guard let channelData = buffer.floatChannelData else { return [] }
        let frameLength = Int(buffer.frameLength)
        return Array(UnsafeBufferPointer(start: channelData[0], count: frameLength))
    }

    private static func detectedAudioFileExtension(for audioData: Data) -> String {
        guard audioData.count >= 12 else {
            return "wav"
        }

        let bytes = [UInt8](audioData.prefix(12))

        if bytes[0] == 0x52, bytes[1] == 0x49, bytes[2] == 0x46, bytes[3] == 0x46,
           bytes[8] == 0x57, bytes[9] == 0x41, bytes[10] == 0x56, bytes[11] == 0x45
        {
            return "wav"
        }

        if bytes[0] == 0x66, bytes[1] == 0x4C, bytes[2] == 0x61, bytes[3] == 0x43 {
            return "flac"
        }

        if bytes[4] == 0x66, bytes[5] == 0x74, bytes[6] == 0x79, bytes[7] == 0x70 {
            return "m4a"
        }

        if (bytes[0] == 0x49 && bytes[1] == 0x44 && bytes[2] == 0x33) ||
            (bytes[0] == 0xFF && (bytes[1] & 0xE0) == 0xE0)
        {
            return "mp3"
        }

        if bytes[0] == 0x4F, bytes[1] == 0x67, bytes[2] == 0x67, bytes[3] == 0x53 {
            return "ogg"
        }

        return "wav"
    }
}
