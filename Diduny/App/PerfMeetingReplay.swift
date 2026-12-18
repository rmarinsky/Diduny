#if DEBUG
    import AppKit
    import os

    /// Meeting token replay (docs/specs/perf/00-README.md section 2.6), Debug builds only.
    ///
    /// `--perf-replay-meeting=<hours>,<speed>,<csvPath>` opens the live meeting panel with no audio
    /// capture (as the UI-test fixtures do) and feeds generated tokens through the entry the realtime
    /// engine uses (`DictationOverlayController.processTokens`). For each batch it appends
    /// `batch_index,turn_count,word_count,handle_ms` to the CSV; the last line is `end`.
    @MainActor
    enum PerfMeetingReplay {
        static let argumentPrefix = "--perf-replay-meeting="

        struct Turn: Equatable {
            let speaker: String
            let language: String
            let words: [String]
        }

        /// The generated meeting: about 150 words per minute, turns of 5–40 words, 2–4 speakers,
        /// 10 % of turns in the other language.
        static func turns(hours: Double, seed: UInt64 = 7) -> [Turn] {
            var rng = SplitMix64(seed: seed)
            let totalWords = Int((hours * 60 * 150).rounded())
            let speakers = rng.int(in: 2 ... 4)
            var turns: [Turn] = []
            var words = 0
            while words < totalWords {
                // Skewed toward short turns: mean about 15 words, as live meetings are.
                let length = min(totalWords - words, 5 + Int(pow(rng.unit(), 2.2) * 35))
                let other = rng.unit() < 0.10
                let language = other ? "uk" : "en"
                let text = LibraryFixture.sentence(words: max(1, length), ukrainian: other, rng: &rng)
                let turnWords = text.split(separator: " ").map(String.init)
                turns.append(Turn(speaker: "\(rng.int(in: 1 ... speakers))", language: language, words: turnWords))
                words += turnWords.count
            }
            return turns
        }

        /// Token batches as the proxy sends them: each batch carries the newly final words and the
        /// words of the turn in progress as provisional tokens.
        struct Batcher {
            let turns: [Turn]
            let wordsPerBatch: Int
            private var turnIndex = 0
            private var wordIndex = 0

            init(turns: [Turn], wordsPerBatch: Int) {
                self.turns = turns
                self.wordsPerBatch = max(1, wordsPerBatch)
            }

            var isDone: Bool { turnIndex >= turns.count }
            var completedTurns: Int { turnIndex }

            mutating func next() -> [RealtimeToken] {
                var tokens: [RealtimeToken] = []
                var budget = wordsPerBatch
                while budget > 0, turnIndex < turns.count {
                    let turn = turns[turnIndex]
                    let take = min(budget, turn.words.count - wordIndex)
                    let end = wordIndex + take
                    budget -= take
                    if end == turn.words.count {
                        // The turn is complete: all its words arrive final.
                        tokens += turn.words.map {
                            RealtimeToken(text: $0 + " ", isFinal: true, speaker: turn.speaker, language: turn.language)
                        }
                        turnIndex += 1
                        wordIndex = 0
                    } else {
                        // Still speaking: the words so far are provisional.
                        tokens += turn.words[0 ..< end].map {
                            RealtimeToken(text: $0 + " ", isFinal: false, speaker: turn.speaker, language: turn.language)
                        }
                        wordIndex = end
                    }
                }
                return tokens
            }
        }

        private static var timer: Timer?

        static func startIfRequested() {
            guard let argument = ProcessInfo.processInfo.arguments.last(where: { $0.hasPrefix(argumentPrefix) }) else { return }
            let parts = argument.dropFirst(argumentPrefix.count).split(separator: ",", maxSplits: 2).map(String.init)
            guard parts.count == 3, let hours = Double(parts[0]), let speed = Double(parts[1]), speed > 0 else {
                Log.app.error("[PerfReplay] bad argument")
                return
            }
            start(hours: hours, speed: speed, csv: URL(fileURLWithPath: parts[2]))
        }

        static func start(hours: Double, speed: Double, csv: URL) {
            let overlay = DictationOverlayController.shared
            let settings = SettingsStorage.shared
            overlay.begin(mode: .meeting)
            overlay.store.showRunningMeeting(segment: .cloud, engine: settings.modeDefaults.engine(for: .cloud))
            overlay.startRecording(mode: .meeting)
            overlay.updateConnectionStatus(.connected)

            let interval = 0.5 * 60 / speed // seconds between batches
            let meetingSecondsPerBatch = interval * speed
            var batcher = Batcher(turns: turns(hours: hours), wordsPerBatch: Int((meetingSecondsPerBatch * 150 / 60).rounded()))
            FileManager.default.createFile(atPath: csv.path, contents: Data("batch_index,turn_count,word_count,handle_ms\n".utf8))
            let handle = try? FileHandle(forWritingTo: csv)
            handle?.seekToEndOfFile()
            var batchIndex = 0
            var wordCount = 0
            Log.app.info("[PerfReplay] start hours=\(hours, privacy: .public) speed=\(speed, privacy: .public)")
            timer = Timer.scheduledTimer(withTimeInterval: interval, repeats: true) { timer in
                MainActor.assumeIsolated {
                    guard !batcher.isDone else {
                        timer.invalidate()
                        handle?.write(Data("end\n".utf8))
                        try? handle?.close()
                        Log.app.info("[PerfReplay] end")
                        return
                    }
                    let tokens = batcher.next()
                    wordCount += tokens.count(where: \.isFinal)
                    let state = Log.perf.beginInterval("replayBatch", id: Log.perf.makeSignpostID())
                    let started = DispatchTime.now().uptimeNanoseconds
                    overlay.processTokens(tokens)
                    let elapsed = Double(DispatchTime.now().uptimeNanoseconds - started) / 1_000_000
                    Log.perf.endInterval("replayBatch", state)
                    handle?.write(Data(String(format: "%d,%d,%d,%.3f\n", batchIndex, batcher.completedTurns, wordCount, elapsed).utf8))
                    batchIndex += 1
                }
            }
            timer?.tolerance = interval * 0.1
        }
    }
#endif
