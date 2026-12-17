@testable import Diduny
import Foundation
import Testing

/// Checks of the Debug-only performance tooling (docs/specs/perf/00-README.md sections 2.2, 2.5, 2.6).
@MainActor
@Suite struct PerfToolingTests {
    @Test func perfStateAnswersWithTheRecordingStateName() {
        let appState = AppState()
        #expect(PerfBridge.state(job: "voice", appState: appState) == "idle")
        appState.meetingRecordingState = .recording
        #expect(PerfBridge.state(job: "meeting", appState: appState) == "recording")
        // The bridge routes perf commands to PerfBridge (the test host has no AppDelegate).
        #expect(UITestBridge.shared.perform("perf.state", ["job": "voice"]) == "perf.noApp")
    }

    @Test func aRealIdentityAcceptsOnlyPerfCommandsAndHotkeys() {
        #expect(PerfBridge.isAllowedInRealIdentity("perf.open"))
        #expect(PerfBridge.isAllowedInRealIdentity("hotkey"))
        #expect(!PerfBridge.isAllowedInRealIdentity("clock.advance"))
        #expect(!PerfBridge.isAllowedInRealIdentity("selection.set"))
    }

    @Test func fixtureWritesThreeThousandRowsThatLoadAgainWithTheSameIDs() throws {
        let first = FileManager.default.temporaryDirectory.appendingPathComponent("perf-fixture-\(UUID().uuidString)")
        let second = FileManager.default.temporaryDirectory.appendingPathComponent("perf-fixture-\(UUID().uuidString)")
        defer {
            try? FileManager.default.removeItem(at: first)
            try? FileManager.default.removeItem(at: second)
        }
        let summary = try LibraryFixture.write(into: first, recordings: 3000)
        #expect(summary.recordings == 3000)
        #expect(summary.batches == 10)
        #expect(summary.notes > 600 && summary.notes < 1000)

        let storage = RecordingsLibraryStorage(baseDirectory: first, batchStorage: try TranscriptionBatchStorage(baseDirectory: first))
        #expect(storage.recordings.count == 3000)
        #expect(storage.loadIsComplete)
        #expect(NotesStore(directory: first).notes.count == summary.notes)
        #expect(try TranscriptionBatchStorage(baseDirectory: first).batches.count == 10)
        #expect(FileManager.default.fileExists(atPath: first.appendingPathComponent(LibraryFixture.markerFileName).path))
        // The compactor finds nothing to do: the fixture is a library it has already processed.
        #expect(storage.compactionCandidates().isEmpty)
        let playable = storage.recordings.filter { (try? FileManager.default.attributesOfItem(atPath: storage.audioFileURL(for: $0).path)[.size] as? Int) ?? 0 > 0 }
        #expect(playable.count == summary.playable)

        try LibraryFixture.write(into: second, recordings: 3000)
        let again = try LibraryDatabase.readRecordings(in: second) ?? []
        #expect(Set(again.map(\.id)) == Set(storage.recordings.map(\.id)))
    }

    @Test func fixtureRefusesAFolderWithOtherData() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("perf-fixture-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: folder) }
        #expect(LibraryFixture.mayWrite(into: folder))
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        #expect(LibraryFixture.mayWrite(into: folder))
        try Data("x".utf8).write(to: folder.appendingPathComponent("notes.json"))
        #expect(!LibraryFixture.mayWrite(into: folder))
        try Data().write(to: folder.appendingPathComponent(LibraryFixture.markerFileName))
        #expect(LibraryFixture.mayWrite(into: folder))
    }

    @Test(arguments: [0.1, 3.0])
    func replayMeetingHasTheRequestedWordAndTurnCounts(hours: Double) {
        let turns = PerfMeetingReplay.turns(hours: hours)
        let words = turns.reduce(0) { $0 + $1.words.count }
        let expectedWords = hours * 60 * 150
        #expect(abs(Double(words) - expectedWords) <= expectedWords * 0.05)
        // About 1 800 turns in 3 hours.
        let expectedTurns = 1800 * hours / 3
        #expect(Double(turns.count) > expectedTurns * 0.75 && Double(turns.count) < expectedTurns * 1.25)
        #expect(Set(turns.map(\.speaker)).count >= 2)
        #expect(turns == PerfMeetingReplay.turns(hours: hours))
    }

    @Test func replayBatchesEndWithEveryWordFinal() {
        var batcher = PerfMeetingReplay.Batcher(turns: PerfMeetingReplay.turns(hours: 0.1), wordsPerBatch: 75)
        var finals = 0
        var sawProvisional = false
        while !batcher.isDone {
            let tokens = batcher.next()
            finals += tokens.count(where: \.isFinal)
            sawProvisional = sawProvisional || tokens.contains { !$0.isFinal }
        }
        #expect(finals == PerfMeetingReplay.turns(hours: 0.1).reduce(0) { $0 + $1.words.count })
        #expect(sawProvisional)
    }
}
