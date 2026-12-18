#if DEBUG
    import AVFoundation
    import Foundation

    /// A large generated library for performance work (docs/specs/perf/00-README.md section 2.5).
    /// Debug builds only. It writes through today's storage code, so the files have the exact format:
    /// rows through `LibraryDatabase.sync`, notes through `NotesStore.save`, batches through
    /// `TranscriptionBatchStorage`. Deterministic: the same seed gives the same rows, ids, dates and text.
    ///
    /// The app runs it only with `--perf-library-fixture=<count>`, only when its bundle id ends in
    /// `.perf`, and only into an empty folder or one that holds `perf-fixture.marker`.
    @MainActor
    enum LibraryFixture {
        static let markerFileName = "perf-fixture.marker"
        static let argumentPrefix = "--perf-library-fixture="
        /// Dates are spread over the 730 days before this instant (fixed, so runs repeat).
        nonisolated static let referenceDate = Date(timeIntervalSince1970: 1_797_465_600) // 2026-12-17 00:00 UTC

        struct Summary: Equatable {
            var recordings: Int
            var notes: Int
            var batches: Int
            var playable: Int
        }

        // MARK: App launch

        /// Called before anything reads the library (`AppState.init`). Never touches a folder that
        /// holds data the fixture did not write.
        static func writeIfRequested(arguments: [String] = ProcessInfo.processInfo.arguments,
                                     bundleID: String? = Bundle.main.bundleIdentifier)
        {
            guard let argument = arguments.last(where: { $0.hasPrefix(argumentPrefix) }),
                  let count = Int(argument.dropFirst(argumentPrefix.count)), count > 0
            else { return }
            guard let bundleID, bundleID.hasSuffix(".perf"),
                  let appSupport = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            else {
                Log.app.error("[PerfFixture] perf fixture refused: not the Perf identity")
                return
            }
            let directory = appSupport.appendingPathComponent(bundleID)
            guard mayWrite(into: directory) else {
                Log.app.error("[PerfFixture] perf fixture refused: the folder holds other data")
                return
            }
            do {
                let summary = try write(into: directory, recordings: count)
                Log.app.info("[PerfFixture] wrote \(summary.recordings, privacy: .public) recordings")
            } catch {
                Log.app.error("[PerfFixture] failed: \(String(describing: error), privacy: .public)")
            }
        }

        /// An empty (or missing) folder, or one the fixture wrote before.
        static func mayWrite(into directory: URL) -> Bool {
            let fm = FileManager.default
            guard fm.fileExists(atPath: directory.path) else { return true }
            if fm.fileExists(atPath: directory.appendingPathComponent(markerFileName).path) { return true }
            let contents = (try? fm.contentsOfDirectory(atPath: directory.path)) ?? []
            return contents.filter { $0 != ".DS_Store" }.isEmpty
        }

        // MARK: Generator

        @discardableResult
        static func write(into appDirectory: URL, recordings count: Int = 3000, seed: UInt64 = 42) throws -> Summary {
            let fm = FileManager.default
            try fm.createDirectory(at: appDirectory, withIntermediateDirectories: true)
            let recordingsDir = appDirectory.appendingPathComponent("Recordings")
            try fm.createDirectory(at: recordingsDir, withIntermediateDirectories: true)

            var rng = SplitMix64(seed: seed)
            // Audio files are `.m4a`, as in a library the compactor has already processed: a `.wav` row is a
            // compaction candidate, and the compactor would rewrite the fixture while it is measured.
            let silentAudio = try silentM4A()
            let emptyAudio = Data()
            var rows: [Recording] = []
            var notes: [RecordingNote] = []
            var playable = 0
            rows.reserveCapacity(count)

            for index in 0 ..< count {
                let id = rng.uuid()
                let roll = rng.unit()
                let type: Recording.RecordingType = roll < 0.70 ? .voice : (roll < 0.95 ? .meeting : .translation)
                let ukrainian = rng.unit() < 0.6
                let createdAt = referenceDate.addingTimeInterval(-rng.unit() * 730 * 86400)
                let duration: TimeInterval
                let text: String
                var segments: [TimedTranscriptSegment]?
                switch type {
                case .meeting:
                    duration = Double(rng.int(in: 30 ... 120)) * 60
                    let targetBytes = rng.int(in: 20_000 ... 80_000)
                    let built = meetingTranscript(bytes: targetBytes, duration: duration, ukrainian: ukrainian, rng: &rng)
                    text = built.text
                    segments = built.segments
                default:
                    duration = Double(rng.int(in: 10 ... 180))
                    text = sentence(words: rng.int(in: 50 ... 400), ukrainian: ukrainian, rng: &rng)
                }
                let hasAudio = rng.unit() < 0.10
                if hasAudio { playable += 1 }
                let fileName = "\(id.uuidString).m4a"
                // Every row needs its audio file: the load drops rows whose file is missing. Playable rows get
                // one second of silence; the others an empty file.
                try (hasAudio ? silentAudio : emptyAudio).write(to: recordingsDir.appendingPathComponent(fileName))
                let failed = index % 97 == 0
                let unprocessed = !failed && index % 53 == 0
                var recording = Recording(
                    id: id,
                    createdAt: createdAt,
                    endedAt: createdAt.addingTimeInterval(duration),
                    type: type,
                    audioFileName: fileName,
                    durationSeconds: duration,
                    fileSizeBytes: Int64(hasAudio ? silentAudio.count : emptyAudio.count),
                    status: failed ? .failed : (unprocessed ? .unprocessed : (type == .translation ? .translated : .transcribed)),
                    transcriptionText: failed || unprocessed ? nil : text,
                    processedAt: failed || unprocessed ? nil : createdAt.addingTimeInterval(duration + 30),
                    sourceDevice: nil,
                    translationTargetLanguageCode: type == .translation ? (ukrainian ? "en" : "uk") : nil,
                    transcriptSegments: failed || unprocessed ? nil : segments
                )
                if failed { recording.errorMessage = "Fixture: the engine did not answer" }
                if type == .meeting, !failed, !unprocessed {
                    let versions = rng.int(in: 1 ... 3)
                    recording.transcriptHistory = (0 ..< versions).map { version in
                        TranscriptVersion(
                            id: rng.uuid(),
                            createdAt: createdAt.addingTimeInterval(duration + Double(30 + version * 600)),
                            kind: version == 0 ? .cloud : .local,
                            provider: version == 0 ? "diduny" : "parakeet",
                            text: version == versions - 1 ? text : sentence(words: 300, ukrainian: ukrainian, rng: &rng),
                            segments: version == versions - 1 ? segments : nil
                        )
                    }
                    recording.title = sentence(words: rng.int(in: 2 ... 5), ukrainian: ukrainian, rng: &rng)
                }
                if rng.unit() < 0.20 {
                    recording.tags = Array(Set((0 ..< rng.int(in: 1 ... 3)).map { _ in rng.pick(tags) })).sorted()
                }
                if rng.unit() < 0.30, recording.transcriptionText != nil {
                    notes.append(note(for: recording, ukrainian: ukrainian, rng: &rng))
                }
                rows.append(recording)
            }

            rows.sort { $0.createdAt > $1.createdAt }
            let database = LibraryDatabase(url: appDirectory.appendingPathComponent(LibraryDatabase.fileName))
            try database.sync(rows)
            database.close()

            // Notes: all but the last are encoded as NotesStore encodes them; the last is saved through
            // `NotesStore.save`, which writes the whole file with today's code.
            if let last = notes.last {
                let encoder = JSONEncoder()
                encoder.dateEncodingStrategy = .iso8601
                try encoder.encode(Array(notes.dropLast())).write(to: appDirectory.appendingPathComponent("notes.json"), options: .atomic)
                try NotesStore(directory: appDirectory).save(last)
            }

            // Batches: 10, of rows with mixed states (done, failed, waiting); 3 are closed, 2 are groups.
            let batchStorage = try TranscriptionBatchStorage(baseDirectory: appDirectory)
            var batchCount = 0
            for batchIndex in 0 ..< 10 {
                let start = (batchIndex * 211) % max(1, rows.count - 12)
                let members = rows[start ..< min(rows.count, start + 4 + batchIndex)].map(\.id)
                let name = "Fixture batch \(batchIndex + 1)"
                if batchIndex >= 8 {
                    try batchStorage.createRecordingGroup(name: name, recordingIDs: members,
                                                         createdAt: referenceDate.addingTimeInterval(Double(-batchIndex) * 86400))
                } else {
                    let batch = try batchStorage.create(name: name, recordingIDs: members,
                                                        createdAt: referenceDate.addingTimeInterval(Double(-batchIndex) * 86400))
                    if batchIndex < 3 { try batchStorage.close(batchID: batch.id) }
                }
                batchCount += 1
            }

            try Data("seed=\(seed) recordings=\(count)\n".utf8)
                .write(to: appDirectory.appendingPathComponent(markerFileName), options: .atomic)
            return Summary(recordings: rows.count, notes: notes.count, batches: batchCount, playable: playable)
        }

        // MARK: Content

        private static func meetingTranscript(bytes: Int, duration: TimeInterval, ukrainian: Bool,
                                              rng: inout SplitMix64) -> (text: String, segments: [TimedTranscriptSegment])
        {
            var segments: [TimedTranscriptSegment] = []
            var size = 0
            let speakers = rng.int(in: 2 ... 4)
            while size < bytes {
                let turn = sentence(words: rng.int(in: 5 ... 40), ukrainian: rng.unit() < 0.9 ? ukrainian : !ukrainian, rng: &rng)
                segments.append(TimedTranscriptSegment(startMilliseconds: 0, speaker: "\(rng.int(in: 1 ... speakers))", text: turn))
                size += turn.utf8.count + 1
            }
            let step = Int(duration * 1000) / max(1, segments.count)
            for index in segments.indices {
                segments[index] = TimedTranscriptSegment(
                    startMilliseconds: index * step, endMilliseconds: (index + 1) * step,
                    speaker: segments[index].speaker, text: segments[index].text
                )
            }
            return (segments.map(\.text).joined(separator: "\n"), segments)
        }

        private static func note(for recording: Recording, ukrainian: Bool, rng: inout SplitMix64) -> RecordingNote {
            let meeting = recording.type == .meeting
            return RecordingNote(
                id: rng.uuid(),
                recordingID: recording.id,
                createdAt: recording.createdAt.addingTimeInterval(recording.durationSeconds + 120),
                writer: "Fixture writer",
                template: meeting ? .meeting : .voiceNote,
                summary: sentence(words: rng.int(in: 20 ... 60), ukrainian: ukrainian, rng: &rng),
                decisions: meeting ? (0 ..< rng.int(in: 0 ... 3)).map { _ in
                    .init(text: sentence(words: 8, ukrainian: ukrainian, rng: &rng), time: "")
                } : [],
                actionItems: meeting ? (0 ..< rng.int(in: 0 ... 4)).map { index in
                    .init(id: rng.uuid(), owner: rng.pick(names), task: sentence(words: 6, ukrainian: ukrainian, rng: &rng),
                          deadline: "", time: "", done: index == 0)
                } : [],
                openQuestions: [],
                points: meeting ? [] : (0 ..< 3).map { _ in sentence(words: 7, ukrainian: ukrainian, rng: &rng) }
            )
        }

        nonisolated static func sentence(words count: Int, ukrainian: Bool, rng: inout SplitMix64) -> String {
            let list = ukrainian ? ukrainianWords : englishWords
            var out: [String] = []
            out.reserveCapacity(count)
            for index in 0 ..< count {
                var word = rng.pick(list)
                if index == 0 { word = word.prefix(1).uppercased() + word.dropFirst() }
                out.append(word)
                if index % 12 == 11, index != count - 1 { out[out.count - 1] += "." }
            }
            return out.joined(separator: " ") + "."
        }

        /// One second of 16 kHz mono silence as AAC in `.m4a`.
        static func silentM4A() throws -> Data {
            let url = FileManager.default.temporaryDirectory.appendingPathComponent("perf-fixture-\(UUID().uuidString).m4a")
            defer { try? FileManager.default.removeItem(at: url) }
            do {
                let settings: [String: Any] = [
                    AVFormatIDKey: kAudioFormatMPEG4AAC, AVSampleRateKey: 16000, AVNumberOfChannelsKey: 1,
                    AVEncoderBitRateKey: 32000,
                ]
                let file = try AVAudioFile(forWriting: url, settings: settings, commonFormat: .pcmFormatFloat32, interleaved: false)
                guard let buffer = AVAudioPCMBuffer(pcmFormat: file.processingFormat, frameCapacity: 16000) else {
                    throw CocoaError(.fileWriteUnknown)
                }
                buffer.frameLength = 16000
                try file.write(from: buffer)
            }
            return try Data(contentsOf: url)
        }

        // Word lists written for this fixture (no real data).
        private nonisolated static let englishWords = """
        meeting plan team release build review design customer support budget report quarter goal update \
        question answer decision task owner deadline week month today tomorrow morning call schedule project \
        feature screen button window setting shortcut record transcript summary note draft version test fix \
        issue bug crash memory speed battery network server client account sign price invoice contract \
        office room kitchen coffee walk travel ticket hotel flight station train river city garden weather \
        rain sun cloud winter summer spring autumn yellow green blue large small quick slow early late \
        simple clear short long first last next good better best open close start finish write read
        """.split(separator: " ").map(String.init)

        private nonisolated static let ukrainianWords = """
        зустріч план команда реліз збірка огляд дизайн клієнт підтримка бюджет звіт квартал мета оновлення \
        питання відповідь рішення завдання власник термін тиждень місяць сьогодні завтра ранок дзвінок \
        розклад проєкт функція екран кнопка вікно налаштування запис транскрипт підсумок нотатка чернетка \
        версія тест виправлення помилка пам'ять швидкість батарея мережа сервер обліковий ціна рахунок \
        договір офіс кімната кухня кава прогулянка подорож квиток готель потяг річка місто сад погода дощ \
        сонце хмара зима літо весна осінь жовтий зелений синій великий малий швидкий повільний ранній \
        пізній простий ясний короткий довгий перший останній наступний добре краще найкраще відкрити \
        закрити почати закінчити писати читати
        """.split(separator: " ").map(String.init)

        private static let tags = ["work", "home", "ideas", "клієнти", "навчання", "travel", "health", "проєкт"]
        private static let names = ["Anna", "Mark", "Олена", "Петро", "Sofia", "Tom"]
    }

    /// Small deterministic generator (SplitMix64).
    struct SplitMix64 {
        private var state: UInt64
        init(seed: UInt64) { state = seed }

        mutating func next() -> UInt64 {
            state &+= 0x9E37_79B9_7F4A_7C15
            var z = state
            z = (z ^ (z >> 30)) &* 0xBF58_476D_1CE4_E5B9
            z = (z ^ (z >> 27)) &* 0x94D0_49BB_1331_11EB
            return z ^ (z >> 31)
        }

        mutating func unit() -> Double { Double(next() >> 11) / Double(1 << 53) }
        mutating func int(in range: ClosedRange<Int>) -> Int {
            range.lowerBound + Int(next() % UInt64(range.count))
        }

        mutating func pick<T>(_ list: [T]) -> T { list[Int(next() % UInt64(list.count))] }

        mutating func uuid() -> UUID {
            let a = next(), b = next()
            var bytes = [UInt8](repeating: 0, count: 16)
            for i in 0 ..< 8 { bytes[i] = UInt8(truncatingIfNeeded: a >> (8 * UInt64(i))) }
            for i in 0 ..< 8 { bytes[8 + i] = UInt8(truncatingIfNeeded: b >> (8 * UInt64(i))) }
            bytes[6] = (bytes[6] & 0x0F) | 0x40
            bytes[8] = (bytes[8] & 0x3F) | 0x80
            return UUID(uuid: (bytes[0], bytes[1], bytes[2], bytes[3], bytes[4], bytes[5], bytes[6], bytes[7],
                               bytes[8], bytes[9], bytes[10], bytes[11], bytes[12], bytes[13], bytes[14], bytes[15]))
        }
    }
#endif
