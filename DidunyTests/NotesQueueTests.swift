import Foundation
import Testing
@testable import Diduny

/// When notes may start, when they are redone, and how failed automatic notes are retried.
@MainActor
struct NotesQueueTests {
    private func recording(text: String? = "We agreed.", processedAt: Date? = Date(timeIntervalSince1970: 1000),
                           status: Recording.ProcessingStatus = .transcribed, createdAt: Date = Date()) -> Recording {
        Recording(id: UUID(), createdAt: createdAt, type: .meeting, audioFileName: "a.m4a", durationSeconds: 60,
                  fileSizeBytes: 10, status: status, transcriptionText: text, processedAt: processedAt, sourceDevice: nil)
    }

    // MARK: - Fix 1: a requested note does not wait behind an automatic one

    @Test func requestedJobRunsPastAWaitingAutomaticJob() {
        let automatic = NotesService.blocker(automatic: true, waitsForIdle: true,
                                             waitForPower: true, isOnPower: false, idleSeconds: 0)
        let requested = NotesService.blocker(automatic: false, waitsForIdle: false,
                                             waitForPower: true, isOnPower: false, idleSeconds: 0)
        #expect(automatic != nil)
        #expect(requested == nil)
        #expect(NotesService.firstRunnable([automatic, requested]) == 1)
        #expect(NotesService.firstRunnable([automatic, automatic]) == nil)
    }

    // MARK: - An earlier recording transcribed again gets automatic notes

    @Test func automaticNotesCoverARecordingTranscribedAfterTheyWereTurnedOn() {
        let turnedOn = Date(timeIntervalSince1970: 5000)
        let earlier = recording(processedAt: turnedOn.addingTimeInterval(-60), createdAt: turnedOn.addingTimeInterval(-3600))
        #expect(!NotesService.isCoveredByAutomaticNotes(earlier, since: turnedOn))

        var transcribedAgain = earlier
        transcribedAgain.processedAt = turnedOn.addingTimeInterval(60)
        #expect(NotesService.isCoveredByAutomaticNotes(transcribedAgain, since: turnedOn))

        let new = recording(processedAt: nil, createdAt: turnedOn.addingTimeInterval(60))
        #expect(NotesService.isCoveredByAutomaticNotes(new, since: turnedOn))
        #expect(!NotesService.isCoveredByAutomaticNotes(new, since: nil))
    }

    @Test func meetingNotesAreWrittenRightAfterTheRecordingUnlessTheUserChoseOtherwise() {
        let defaults = UserDefaults.standard
        let keys = ["notes.meetingTiming2", "notes.meetingAutoSince"]
        let saved = keys.map { defaults.object(forKey: $0) }
        defer { for (key, value) in zip(keys, saved) { defaults.set(value, forKey: key) } }

        keys.forEach(defaults.removeObject)
        #expect(NotesSettings.meetingTiming == .afterRecording)
        NotesSettings.startDefaultMeetingNotes()
        #expect(NotesSettings.meetingAutoSince != nil)

        NotesSettings.meetingTiming = .onRequest
        NotesSettings.startDefaultMeetingNotes()
        #expect(NotesSettings.meetingTiming == .onRequest)
        #expect(NotesSettings.meetingAutoSince == nil)
    }

    @Test func claudeCodeUsesTheChosenModelAndFallsBackToTheEarlierTier() {
        let defaults = UserDefaults.standard
        let keys = ["notes.model.claudeCode", "notes.tier.claudeCode"]
        let saved = keys.map { defaults.object(forKey: $0) }
        defer { for (key, value) in zip(keys, saved) { defaults.set(value, forKey: key) } }

        keys.forEach(defaults.removeObject)
        #expect(NotesSettings.claudeModel == "sonnet")
        NotesSettings.setTier(.capable, for: .claudeCode)
        #expect(NotesSettings.claudeModel == "opus")
        NotesSettings.setModel("fable", for: .claudeCode)
        #expect(NotesSettings.claudeModel == "fable")
        NotesSettings.setModel("claude-opus-5-5", for: .claudeCode)
        #expect(NotesSettings.claudeModel == "claude-opus-5-5")
        #expect(CLIWriter(kind: .claudeCode, executable: "", tier: .standard, claudeModel: "fable").displayName == "Claude Code, fable")
    }

    @Test func claudeCodeModelListIsReadFromItsInitializeAnswer() {
        let output = #"""
        {"type":"system","subtype":"hook_started"}
        {"type":"control_response","response":{"subtype":"success","request_id":"models","response":{"commands":[],"models":[{"value":"default","displayName":"Default (recommended)"},{"value":"fable","displayName":"Fable 5.2"},{"value":"claude-opus-4-8"},{"displayName":"No value"}]}}}
        """#
        #expect(CLIWriter.parseClaudeModels(output) == [
            ClaudeModel(value: "default", name: "Default (recommended)"),
            ClaudeModel(value: "fable", name: "Fable 5.2"),
            ClaudeModel(value: "claude-opus-4-8", name: "claude-opus-4-8"),
        ])
        #expect(CLIWriter.parseClaudeModels(#"{"type":"result","is_error":true}"#) == nil)
        #expect(CLIWriter.parseClaudeModels("not json") == nil)
    }

    // MARK: - Fix 9: a recording in progress does not hold notes back

    /// Back-to-back meetings held the notes of the first one until the second stopped.
    @Test func onlyPowerAndIdleRulesHoldAnAutomaticJob() {
        #expect(NotesService.blocker(automatic: true, waitsForIdle: false,
                                     waitForPower: false, isOnPower: false, idleSeconds: 0) == nil)
        #expect(NotesService.blocker(automatic: false, waitsForIdle: true,
                                     waitForPower: true, isOnPower: false, idleSeconds: 0) == nil)
    }

    // MARK: - Fix 4: notes from a transcript that changed

    @Test func transcriptChangedWhenRedoneEditedOrNoLongerReady() {
        let written = recording()
        var same = written
        same.processedAt = written.processedAt?.addingTimeInterval(0.4)
        #expect(!RecordingNote.transcriptChanged(from: written, to: same))

        var redone = written
        redone.processedAt = written.processedAt?.addingTimeInterval(60)
        #expect(RecordingNote.transcriptChanged(from: written, to: redone))

        var edited = written
        edited.transcriptionText = "We did not agree."
        #expect(RecordingNote.transcriptChanged(from: written, to: edited))

        var processing = written
        processing.status = .processing
        #expect(RecordingNote.transcriptChanged(from: written, to: processing))
        #expect(RecordingNote.transcriptChanged(from: written, to: nil))
    }

    @Test func noteRemembersItsTranscriptAndKnowsWhenItIsStale() {
        let source = recording()
        let note = NotesService.note(from: NotesDraft(summary: "S"), recording: source, template: .meeting,
                                     writer: "test", withTimes: false)
        #expect(note.transcriptProcessedAt == source.processedAt)
        #expect(!note.isStale(for: source))
        var redone = source
        redone.processedAt = source.processedAt?.addingTimeInterval(120)
        #expect(note.isStale(for: redone))
    }

    @Test func noteWithoutTranscriptDateDecodesAndIsNeverStale() throws {
        let json = #"{"id":"\#(UUID())","recordingID":"\#(UUID())","createdAt":"2026-01-01T00:00:00Z","writer":"w","template":"meeting","summary":"","decisions":[],"actionItems":[],"openQuestions":[],"points":[]}"#
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        let note = try decoder.decode(RecordingNote.self, from: Data(json.utf8))
        #expect(note.transcriptProcessedAt == nil)
        #expect(!note.isStale(for: recording()))
    }

    // MARK: - Fix 8: failed automatic notes retry with growing pauses, then stop

    // MARK: - IDLE-11 safety: the scan decision and the next retry time (pure)

    @Test func tickCandidatesMatchToday() {
        let since = Date(timeIntervalSince1970: 500)
        func job(_ recording: Recording, hasNote: Bool = false, state: NotesService.JobState? = nil, retryDue: Bool = true,
                 meeting: NotesMeetingTiming = .afterRecording, voice: NotesVoiceTiming = .over2) -> Bool? {
            NotesService.automaticJob(for: recording, hasNote: hasNote, state: state, retryDue: retryDue,
                                      meetingTiming: meeting, voiceTiming: voice,
                                      meetingSince: since, voiceSince: since)?.waitsForIdle
        }
        let meeting = recording()
        #expect(job(meeting) == false)
        #expect(job(meeting, meeting: .whenIdle) == true)
        #expect(job(meeting, meeting: .onRequest) == nil)
        #expect(job(meeting, hasNote: true) == nil)
        #expect(job(meeting, state: .failed("x")) == nil)
        #expect(job(meeting, retryDue: false) == nil)
        #expect(job(recording(processedAt: Date(timeIntervalSince1970: 100))) == nil, "transcribed before notes were on")
        #expect(job(recording(text: nil)) == nil, "no transcript")

        func voice(_ seconds: TimeInterval) -> Recording {
            Recording(id: UUID(), createdAt: Date(), type: .voice, audioFileName: "v.m4a", durationSeconds: seconds,
                      fileSizeBytes: 10, status: .transcribed, transcriptionText: "Hello.",
                      processedAt: Date(timeIntervalSince1970: 1000), sourceDevice: nil)
        }
        let long = voice(600)
        let short = voice(60)
        #expect(job(long) == false)
        #expect(job(short) == nil, "too short")
        #expect(job(long, voice: .onRequest) == nil)
        #expect(job(long, voice: .over5) == false)
    }

    @Test func nextRetryDueIsTheEarliestFailurePlusItsDelay() {
        let t0 = Date(timeIntervalSince1970: 10000)
        typealias Failure = AutomaticNotesFailures.Failure
        #expect(AutomaticNotesFailures.nextRetryDue([:], now: t0) == nil)
        let failures: [UUID: Failure] = [
            UUID(): Failure(failedAt: t0, attempts: 1),                          // due t0 + 300
            UUID(): Failure(failedAt: t0.addingTimeInterval(-500), attempts: 2), // due t0 + 100
            UUID(): Failure(failedAt: t0.addingTimeInterval(-9000), attempts: AutomaticNotesFailures.maxAttempts),
        ]
        #expect(AutomaticNotesFailures.nextRetryDue(failures, now: t0) == t0.addingTimeInterval(100))
        let exhausted: [UUID: Failure] = [UUID(): Failure(failedAt: t0, attempts: AutomaticNotesFailures.maxAttempts)]
        #expect(AutomaticNotesFailures.nextRetryDue(exhausted, now: t0) == nil)
    }

    @Test func failedAutomaticNotesBackOffAndStop() throws {
        let suite = "NotesQueueTests-\(UUID())"
        let defaults = try #require(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        var now = Date(timeIntervalSince1970: 10000)
        let failures = AutomaticNotesFailures(defaults: defaults, now: { now })
        let id = UUID()

        #expect(failures.isRetryDue(id))
        failures.record(id)
        #expect(!failures.isRetryDue(id))
        now += 299
        #expect(!failures.isRetryDue(id))
        now += 1
        #expect(failures.isRetryDue(id))

        failures.record(id)
        now += 300
        #expect(!failures.isRetryDue(id), "second pause is 10 minutes")
        now += 300
        #expect(failures.isRetryDue(id))

        failures.record(id)
        failures.record(id)
        now += 100_000
        #expect(!failures.isRetryDue(id), "stops after \(AutomaticNotesFailures.maxAttempts) attempts")

        // Kept across launches.
        #expect(!AutomaticNotesFailures(defaults: defaults, now: { now }).isRetryDue(id))
        failures.clear(id)
        #expect(failures.isRetryDue(id))
    }
}
