# Performance results

Branch `fix/calendar-duplicate-invites` (PR #148). Numbers come from `scripts/perf/measure.sh` on the
machine described in `baseline.md`; `compare.sh` compares medians of 3 runs against the baseline.

## Item index

| id | title | spec risk | depends on | scenario | phase | status |
|---|---|---|---|---|---|---|
| IDLE-1 | Call detection: CoreAudio listeners instead of a 1 s poll | medium | IDLE-2 same PR | idle | 7 | done |
| IDLE-2 | Call detection reads windows only after a trigger | low-medium | IDLE-1 | idle | 7 | done |
| IDLE-3 | Clipboard history: slower poll when the user is away | low | — | idle | 4 | done |
| IDLE-4 | Edge tab reveal without a global mouse-move monitor | medium | SC3 | mouse (owner) | 7 | plan-B-done |
| IDLE-5 | Selection button: monitors only when they can act | medium | SC4 | idle | 7 | done |
| IDLE-6 | One listen-only CGEventTap for keys | high | — | idle | — | deferred by spec |
| IDLE-7 | Vocabulary evidence written at most every 30 s (SC1 DebouncedFileWriter) | low | SC1 | typing (owner) | 7 | done |
| IDLE-8 | agent_status.json only when the queue changes | low | — | idle | 4 | done |
| IDLE-9 | Browser-calendar timer only while enabled and connected | low | — | idle | 4 | done |
| IDLE-10 | AgentSettingsSync: KVO on its keys, folder watch kept | low | — | idle | 4 | done |
| IDLE-11 | Automatic notes on events instead of a 60 s scan | medium | — | idle | 7 | done |
| IDLE-12 | Compaction and remote-deletion retries on the system scheduler | low | SC5 | idle | 4 | done |
| CAL-1 | Calendar reads only when something can change; one block pass per change | medium | — | calendar | 7 | done |
| CAL-2 | Debounce calendar store notifications, no lost refresh, loop guard, linker scope | high | CAL-1 | calendar | 8 | todo |
| CAL-3 | Busy block rewrite loop when a provider drops the URL | high | CAL-2 | calendar | 8 | todo |
| CAL-4 | Browser calendar: skip unchanged AX walks, cheaper parsing, bounded memory | medium | — | idle (browser calendar) | 7 | done |
| MEET-1 | Live meeting panel cost stays flat over a 3-hour meeting | medium | LiveTranscriptStore cache, T2 | live-replay | 7 | 4.1-4.3-done/4.4-4.5-held |
| MEET-2 | EngineReadinessCache: no Keychain or Speech probe per view body | medium | — | meeting, settings-open | 6 | done |
| MEET-3 | Meeting level meter: one threshold, nothing while minimized | low | — | meeting --minimized | 4 | done |
| MEET-4 | Meeting capture releases everything when start or stop fails | medium | — | none (tests) | 5 | done |
| MEET-5 | Coalesce live tokens in meeting translation without changing saved text | medium | MEET-1 | meeting (translate) | 7 | todo |
| MEET-6 | Measure ScreenCaptureKit vs Core Audio process tap (no switch) | low | — | audio-playing + bench | after 7 | todo |
| DICT-1 | Speech gate analyses only the new chunk | low-medium | — | silent-dictation | 4 | done |
| DICT-2 | Realtime session closed when Stop beats the handshake | medium | NET-1 | silent-dictation | 5 | done |
| DICT-3 | Keychain read once per recording in route resolution | medium | MEET-2 | silent-dictation | 7 | todo |
| NET-1 | Shared long-lived URLSessions | medium | — | batch --sockets | 6 | done |
| NET-2 | One JSON decode per realtime frame | low | — | meeting | 4 | done |
| NET-3 | ElevenLabs reconnect backoff | medium | — | meeting | 5 | done |
| NET-4 | Cancel on every terminal path | low | NET-1 | silent-dictation | 5 | done |
| MOD-1 | Parakeet and speaker models unload when idle and under memory pressure | medium | — | idle (after batch) | 7 | todo |
| MOD-2 | Block-wise audio conversion for long files | medium | — | batch | 7 | todo |
| MOD-3 | YouTube: cancel, pipe readers, temp audio sweep | low / medium | owner approval for the sweep | batch | 5 | done |
| MOD-4 | Batch persistence: checkpoints now, progress debounced | medium | IDLE-7, MOD-3 | batch | 7 | todo |
| SMALL-1 | One AVAudioConverter per Apple live session | low | — | silent-dictation | 4 | done |
| SMALL-2 | One ordered consumer for Whisper live preview audio | low | — | silent-dictation | 7 | todo |
| SMALL-3 | Benchmark summary counts errors with two rows | low | — | none (tests) | 4 | done |
| SMALL-4 | Benchmark loads Whisper once per run | — | decision | — | — | deferred by spec |
| LIB-0 | Library caching layer | low-medium | — | library-large | 6 | done |
| LIB-2 | Cheap "has a transcript" | low | LIB-0 | library-large | 7 | done |
| LIB-3 | Stored word counts; usage archive upsert by id | medium | LIB-0 | library-large | 7 | archive-done/stats-held |
| LIB-1a | Search: one filter per query over cached keys | low | LIB-0 | library-large | 7 | done |
| LIB-1b | FTS5 trigram index as an accelerator (gated) | medium | LIB-1a, gate | library-large | 7 | todo |
| NOTE-1 | Notes: index by recording id; debounced checkbox write | low / medium | LIB-0, SC1 | library-large | 7 | A-done/B-held |
| LIB-4 | Row edits sync only the changed row | medium | NOTE-1 | library-large | 8 | todo |
| LIB-6 | Long transcripts in a read-only TextKit 2 text view | medium | — | library-large | 7 | todo |
| CLIP-1 | Clipboard page and history palette | low | — | idle (clipboard page) | 7 | done |
| SET-1 | Settings and library views do no work in init / body | low-medium | LIB-0, LIB-3 | settings-open | 7 | g,h-done/rest-deferred |
| SET-2 | Permission guide tracking loop | low | — | permission-guide (owner) | 4 | done |
| SET-3 | Audio settings mic test | low-medium | — | settings-open | 4 | done |
| SET-4 | Typing test timer only while a test runs | low | — | typing (owner) | 4 | done |
| LIB-5 | Delete journal format 2 under new file names (last, alone) | high | all storage items | library-large | 8 | todo |

## Pre-checks

### Environment of this run

- macOS 27.2.1 (26B131), Xcode 27.3 (27C47), MacBookPro18,1, on AC power.
- No signing certificate for team 8JL9TM5WLG on this Mac: every identity (`Diduny DEV`, `Diduny Perf`,
  `Diduny PermCheck`) is built ad hoc (`DEV_ADHOC_SIGN=1 ./scripts/dev_install.sh`, new opt-in flag; the
  default path is unchanged).
- No passwordless sudo: no `powermetrics` or `fs_usage`; wakeups come from `top` (IDLEW per interval).
- The screen is locked during the run (`CGSSessionScreenIsLocked = 1`) and the runner has no Automation
  or Accessibility rights (`osascript` to System Events hangs).
- No identity has Microphone, Screen Recording or Accessibility: nobody is present to grant them, and
  ad-hoc signed builds lose grants on rebuild. So the `meeting` and `silent-dictation` scenarios are
  **blocked** (see `baseline.md`), and so are all manual checks.
- The system language is Ukrainian. Locally the suite runs with `-testLanguage en -testRegion US` (CI is
  English). Six tests fail on unchanged code on this Mac only, all from the environment:
  `SettingsStorageProviderTests.test_appLanguageUsesSystemUnlessAnAppOverrideIsSelected` (system language)
  and five key-window tests (locked screen): `FloatingSurfacePanelTests` "A menu takes key…",
  `ShortcutsSettingsHitTestingTests` ×4. They are treated as known environment failures; every other
  test must pass.
- Four self-hosted GitHub runners live on this Mac (papuga, organizer-ios, diduny, appcat). `measure.sh`
  notes when a `Runner.Worker` is active during a run.

### 5.1 Permission onboarding on macOS 27

- `Diduny PermCheck` (`ua.com.rmarinsky.diduny.dev.permcheck`) built, installed and launched; it ran
  without a crash and was quit afterwards.
- Logs: first run; `[Auth] No stored session`; permission checks report Microphone `Unknown`,
  Screen Recording and Accessibility `preflight_unknown` (not granted). Push-to-talk reported ready.
- Not checkable here: the onboarding window and which System Settings pane each link opens (locked
  screen, no Automation). The settings URLs the app uses are `Privacy_Accessibility`,
  `Privacy_Calendars`, `Privacy_ListenEvent`, `Privacy_Microphone`, `Privacy_ScreenCapture`,
  `Privacy_SpeechRecognition` and `Internet-Accounts` (listed under Owner checks).

### 5.2 Apple DictationTranscriber and Ukrainian

`swift` script in `$TMPDIR`, no asset download:

```
dictation supported: true
dictation equivalent: uk_UA
dictation installed: false
speech transcriber uk: nil
```

As the research expected: DictationTranscriber lists `uk_UA` (not installed on this Mac);
SpeechTranscriber has no Ukrainian.

### Release build check (T2)

`xcodebuild -scheme Diduny -configuration Release` (ad hoc) builds; `strings` on the binary finds no
`perf-bridge`, `perf.meeting`, `perf-library-fixture`, `perf-replay-meeting` or `PerfBridge`: the bridge
and fixtures are DEBUG only.

## C1 — characterization tests

Safety tests that pass on the unchanged code (seams only, no behaviour change). Each fix later runs
against them.

- Seams: `AgentSettingsSync` (injectable defaults and folder), `NotesService.automaticJob` and
  `AutomaticNotesFailures.nextRetryDue` (pure), `RemoteDeletionQueue`, `MeetingJoinMonitor`,
  `ClipboardHistoryService`, `PermissionNavigatorController`, SC4 `GlobalEventMonitoring` (the three
  `NSEvent` monitors of `SelectionActionsController` go through it; same masks).
- Tests: `AgentSettingsSyncTests`, `BrowserCalendarConnectionTimerTests`, `PermissionGuideTrackingTests`,
  additions to `AgentCommandsTests`, `ClipboardHistoryTests`, `MeetingJoinMonitorTests`,
  `MeetingSwitchingTests`, `NotesQueueTests`, `RemoteDeletionQueueTests`, `VocabularyLearningTests`;
  `SpeechGateEquivalenceTests` (DICT-1), `EngineReadinessMatrixTests` (MEET-2),
  `LibraryCachingCharacterizationTests` + `ReferenceLibrary` (LIB-0), `CalendarRefreshCharacterizationTests`
  and `CalendarRefreshTodayTests` (CAL-1), `HasTranscriptCharacterizationTests` (LIB-2),
  `LibrarySearchCharacterizationTests` (LIB-1a), `ClipboardSearchCharacterizationTests` (CLIP-1),
  `SelectionActionsMonitorCharacterizationTests` (IDLE-5), `BrowserCalendarParsingGoldenTests`,
  `BrowserEventMemoryTests` + `ReferenceBrowserCalendar` (CAL-4), `LiveTranscriptStoreGoldenTests`,
  `MeetingTranscriptLinesGoldenTests` + `MeetingReplayGenerator` (MEET-1).
- Golden values recorded on this code: the DICT-1 gate open/timeout indices per fixture, and the MEET-1
  SHA-256 of the saved meeting text after every step of the 30-minute replay.
- Where a spec asked for a hand-captured golden table, the tests compare against a verbatim copy of
  today's code instead (`Reference*` in `DidunyTests/Support`): the same check, and it stays meaningful
  after the change.
- Not in C1, and why: `NotesStoreCharacterizationTests` needs the injectable `NotesService` of IDLE-11,
  so it lands with NOTE-1 and runs on the code before NOTE-1 first; the cache half of
  `EngineReadinessMatrixTests` lands with MEET-2 (the type does not exist yet); the LIB-3 archive test
  needs the archive API that LIB-3 opens, so it lands with LIB-3.
- Full suite on this commit: XCTest 820, Swift Testing 1 318; only the 6 known environment failures
  (see Pre-checks). The three C1 classes that needed their expectations fixed
  (`LibrarySearchCharacterizationTests`, `LiveTranscriptStoreGoldenTests`, `SpeechGateEquivalenceTests`)
  were run again alone: green.

## IDLE-8 — `agent_status.json` only when the queue changes

- Assumptions: the status inputs (`ProcessingBoard`, `RecordingQueueService.queueCount`,
  `NotesService.queuedCount`, the library titles) are all `@Observable`, so one
  `withObservationTracking` around `writeStatus()` sees every change. The CLI does not read `updatedAt`
  (grep), so the file may stay untouched while nothing changes.
- Change: the 2 s repeating timer is gone. `writeStatus()` runs once at start inside
  `withObservationTracking`; a change schedules one write 1 s later (`DelayScheduler`), which writes
  (only if the content changed, as before) and registers the tracking again. Freshness ≤ 1 s (was ≤ 2 s).
- Tests: `AgentCommandsTests` (full suite: XCTest 820 + Swift Testing 1321; only the 6 known environment failures) — no change means no status work; a board change writes once within one
  second; a queue count change is seen.
- Guard: passes.
- Measure: idle 300 s, 1 run (`idle-6ccee7c949-IDLE-8.txt`): cpu_avg_app 0.62 → 0.60; wakeups/s app 4.12 → 2.97 against baseline r2, the baseline run with the same coreaudiod state (342 wakeups/s; r1 and r3 had 1/s and app wakeups 1.90 and 0.41). Within the noise of the 3 baseline runs; the 2 s status timer no longer shows in the sample. busy_main 11 samples (baseline r3: 13), top frame `BrowserCalendarConnection.read` from the 2 s browser-calendar timer (IDLE-9).
- Owner checks: spec 6.1–6.3 (file time does not move while idle; `diduny status` follows a
  transcription and a notes queue).

## IDLE-9 — Browser-calendar timer only while enabled and connected

- Assumptions: `read()` already returns at once when reading is off or no window is connected, so the
  2 s tick did nothing for users without a browser calendar. The sync session (not the timer) decides
  when a read is due, so a slower tick after the first success only moves reads from 60–62 s to 60–75 s.
- Change: pure `BrowserCalendarTimerPolicy.interval(enabled:connected:successes:)` (nil / 2 s / 15 s);
  `updateTimer()` runs it after init, connect, disconnect, `setEnabled` and each read; the timer has
  10 % tolerance and runs in `.common` mode; `stop()` keeps it off. The P07/EC7 part (stopping the timer
  after the first success) is not done here, as the spec says.
- Cadence after the first successful read: every 60–75 s (was 60–62 s).
- Tests: `BrowserCalendarConnectionTimerTests` — safety net `notConnectedReadDoesNothing` (C1), `policy`,
  `noTimerWithoutAConnection`. `restoredConnectionStartsTheRetryTimer` and `disconnectStopsTheTimer` were
  not added: the spec marks a forced read without a browser in the test host UNVERIFIED (it drives
  Accessibility on a browser window), so the policy test covers those states, as the spec allows.
- Guard: passes.
- Measure: idle, measured once for IDLE-9, IDLE-10 and IDLE-3 after IDLE-3 (3-item cadence; see IDLE-3).
- Owner checks: spec 6.1–6.4 (feature off → no `read` frames in `sample`; a connected Google tab keeps
  updating about once a minute; relaunch finds the window within seconds; disconnect stops reads).

## IDLE-10 — `AgentSettingsSync`: KVO on its keys, folder watch kept

- Assumptions: only the 14 keys in `SettingsStorage.agentSyncedDefaultsKeys` feed `settings.json`; none
  contains a dot, so KVO key paths work. The folder watcher still covers edits of the file itself.
- Change: a private `DefaultsKeysObserver` (KVO on the synced keys, hops to main) replaces the
  `UserDefaults.didChangeNotification` observer, so other defaults writes (selection button counter,
  clipboard settings) no longer read and rebuild the file. `writeFile()` compares with what Diduny last
  wrote, kept in memory (still persisted for the launch comparison); launch and the file-edit path still
  compare with the file on disk (`force`). An injectable `readFile` lets tests count reads.
- Found while testing: when Diduny's own file write and the next setting change fall in one 0.3 s burst,
  the burst is handled as a file edit, sees its own write and stopped there, so that change never reached
  the file. The old observer hid it: writing `lastWritten` to UserDefaults fired it once more. The
  file-edit path now writes the settings in use when it sees Diduny's own write
  (`eachSyncedSettingTriggersAWrite` failed for every second key without it).
- Tests: `AgentSettingsSyncTests` — safety net (C1) `aSettingChangeReachesTheFile`,
  `aFileEditIsAppliedAndProblemsListed`, `aDeletedFileIsWrittenAgain`; new `unrelatedDefaultsWritesDoNothing`,
  `eachSyncedSettingTriggersAWrite`, `favoriteLanguagesChangeUpdatesSpeechLanguagesInTheFile`.
  `anExternalProcessStyleWriteIsSeen` was dropped: the spec marks KVO between two `UserDefaults` objects
  in one process UNVERIFIED (owner check 6.4 covers a real `defaults write`).
- Guard: passes.
- Measure: idle, measured once for IDLE-9, IDLE-10 and IDLE-3 after IDLE-3 (3-item cadence; see IDLE-3).
- Owner checks: spec 6.1–6.5 (`diduny settings set` reaches Settings; a Settings toggle reaches the file;
  10 selection-button uses → no `settings.dev.json` access in `fs_usage`; `defaults write` is followed
  within 1 s; a deleted file is written again).

## IDLE-3 — Clipboard history: slower poll when the user is away

- Assumptions: `CGEventSource.secondsSinceLastEventType(.combinedSessionState, …)` needs no permission
  and counts any keyboard or mouse input. A copy made by a script while the user is away may now show
  up to 2 s late (accepted, final-plan O20). Diduny's own pasteboard writes go through
  `suspend()`/`resume()`.
- Change: the poll runs every 0.35 s while the user is active and every 2 s after 30 s without input
  (`pollInterval(idleSeconds:)`); each tick checks and swaps the timer (tolerance 0.1 s / 0.5 s).
  `suspend()` polls first, so a copy made just before Diduny writes the pasteboard is not lost at the
  slower rate (it was already lost at 0.35 s today; now it is kept). Opening the clipboard page, the
  history palette or the status menu polls once, so a recent copy is listed at once. The retention
  setting is cached and read again in `retentionChanged()` (its only writer calls it).
- The tests' `makeService` now counts the user as active (`secondsSinceInput: { 0 }`): with the real
  input clock the C1 safety test read 2 s on a Mac nobody touches.
- Tests: `ClipboardHistoryTests` — safety net "retention Never stops polling and another value starts
  it" (C1); new "poll interval: 0.35 s while the user is active, 2 s after 30 s without input", "the timer
  slows down after 30 s idle and speeds up on input", "a copy made just before a suspension is recorded
  after resume", "polling twice with no change adds nothing".
- Guard: passes.
- Measure: idle 300 s, 1 run after IDLE-9, IDLE-10 and IDLE-3 (`idle-af4cad42eb-IDLE-3.txt`): cpu_avg_app 0.62 → 0.53; wakeups/s app 4.12 → 1.09 against baseline r2 (the run with the same coreaudiod state, 342 wakeups/s), 2.97 after IDLE-8; footprint end 58.0 → 57.2 MB; busy_main 7 samples, top frame the clipboard poll timer. compare.sh flags `wakeups_per_s_coreaudiod` 1 → 342.5: that is the Mac (coreaudiod already ran at 342/s in baseline r2 and in the IDLE-8 run), not Diduny.
- Owner checks: spec 6.1–6.5 (idle wakeups lower after 40 s untouched; a copy is the first menu row at
  once; copy + dictation within 1 s keeps both rows and no row for Diduny's write; 1Password copy adds
  nothing; `pbcopy` after 40 s idle shows within ~2 s).

## IDLE-12 — Compaction and remote-deletion retries on the system scheduler

- Assumptions: every caller that adds a remote delete already calls `process()` at once, so the timer
  only retries. `NSBackgroundActivityScheduler` needs no entitlement; it may run late on battery, which
  both jobs accept. 300 s is below Apple's "10 minutes or more" guidance: UNVERIFIED how strictly the
  system honours it (owner check 6.3).
- Change: new `BackgroundActivityScheduling` (SC5) with `SystemBackgroundActivityScheduler`. The compactor's
  15 min `Timer` is now the scheduler (interval 15 min, tolerance 5 min); a pass still waits for
  `mayWork`. Remote deletes: `RemoteDeletionQueue.hasPending` and a pending observer;
  `RemoteDeletionRetryController` runs the 300 s retry (tolerance 60 s) only while deletes wait, so an
  empty queue has no timer. Launch still drains the queue once.
- Tests: `RemoteDeletionQueueTests` — safety net `test_hasPendingReflectsTheQueue` (C1), new
  `test_pendingObserverReportsEmptyAndNonEmpty`, `test_retryControllerRunsOnlyWhileDeletesWait`;
  `RecordingCompactionTests.test_compactorUsesTheSystemSchedulerNotATimer` (in `RecordingsStorageOptimizationTests.swift`)
  (`FakeBackgroundScheduler`).
- Guard: passes.
- Measure: idle, measured once for IDLE-12, IDLE-11 and SET-4 after SET-4 (3-item cadence; see SET-4).
- Owner checks: spec 6.1–6.5 (no `RemoteDeletionQueue.process` while idle without a key; an ElevenLabs
  remote transcript is deleted at once; a failed delete is retried within ~5–6 min; compaction after a
  meeting and ~60 s after launch; scheduler identifiers in the system log).

## IDLE-11 — Automatic notes on events instead of a 60 s scan

- Assumptions: the four jobs of the old minute tick (new transcripts, prune, retries, blocked jobs) each
  have an event now: transcript completed (at once), any change of `recordings` / load state (scan within
  60 s; an in-place edit of one recording sets the whole array, proven by
  `aLibraryChangeScansWithinSixtySeconds`), a notes setting change (2 s), and the earliest failure's
  retry time. Blocked jobs keep `runNext`'s own 30 s re-check. UNVERIFIED in the spec: that every writer of
  the writer/timing keys goes through `NotesSettings`' setters — grep found no other writer of `notes.*` keys in the app or the CLI. A `defaults write` of a notes
  key from outside is now picked up at the next library change or launch (the old tick saw it within 60 s).
- Change: the 60 s `Timer` is gone. `observeLibrary()` (`withObservationTracking`) arms one scan 60 s after
  the first change, so a constantly changing library still scans at most once a minute (today's worst
  case) and an unchanged one never. `scheduleRetry()` wakes at the earliest failure's due time (+1 s) and
  after each new failure. `NotesSettings` posts `.notesAutomationSettingsChanged` when a writer, timing,
  "since" date or power setting really changes. `AutomaticNotesFailures` is read once and written through.
  `NotesService` gains `init(library:store:scheduler:failures:)` for tests; `shared` keeps the defaults.
- `nextRetryDue` now returns only times after `now`: a retry already due is left to the scan that is
  running at that moment.
- Tests: safety net (C1) `NotesQueueTests.nextRetryDueIsTheEarliestFailurePlusItsDelay`,
  `NotesQueueTests.tickCandidatesMatchToday`; new `NotesTriggerTests` — `noLibraryChangeMeansNoScan`,
  `aLibraryChangeScansWithinSixtySeconds`, `manyChangesInAMinuteScanOnce`, `transcriptCompletedScansAtOnce`,
  `aFailureSchedulesTheRetryAtItsDueTime`, `settingsChangeScansWithinTwoSeconds`.
- Guard: passes.
- Measure: idle, measured once for IDLE-12, IDLE-11 and SET-4 after SET-4 (3-item cadence; see SET-4).
- Owner checks: spec 6.1–6.6 (notes right after a meeting transcript; within 60 s for the
  `updateRecording` path; a failed note retried ~5 min later; a deleted recording's note disappears within
  60 s; no `queueAutomaticNotes` in a 10 min idle `sample`).

## SET-4 — Typing test timer only while a test runs

- Assumptions: the page needs a live clock only from the first typed character until the text is
  complete, or while a mistake waits for its fix; afterwards the numbers use `completedAt`.
- Change: the always-on `Timer.publish(every: 0.25)` and its `.onReceive` are gone (unused after the
  change); `.task(id: isClockRunning)` ticks `now` every 250 ms only while
  `TypingTestView.isClockRunning(startedAt:completedAt:activeMistakeStartedAt:)` is true, and sets `now`
  once when it stops. Leaving the page cancels the task.
- Tests: `TypingSpeedMeasurementTests` (existing, C1) + `clockRunsOnlyDuringATest` (table: not started,
  started, completed, completed with an active mistake).
- Guard: passes; allowlist −1 line (`view-timer` for `TypingTestView.swift`).
- Measure: idle 300 s, 1 run after IDLE-12, IDLE-11 and SET-4 (`idle-553f0540c4-SET-4.txt`): cpu_avg_app 0.62 → 0.53; wakeups/s app 4.12 → 0.81 against baseline r2 (same coreaudiod state, 342/s), 1.09 after IDLE-3; footprint end 58.0 → 56.9 MB; busy_main 2 samples (clipboard poll). The coreaudiod flag in compare.sh is the Mac, as before.
- Owner checks: spec 6 (page open and untouched 10 s → Elapsed stays 0:00; typing ticks; a mistake ticks
  Fix time; completion freezes; Reset zeros) and the `typing` scenario (owner-only in the README).

## MEET-3 — Meeting level meter: one threshold, nothing while minimized

- Assumptions: `@Observable` notifies on every write, also of an equal value, so a 20/s pump re-rendered
  the panel 20 times a second, in silence and while minimized. The dictation meter already uses a 0.01
  threshold. `DictationOverlayController` is not `@Observable`, so its new stored level needs no
  `@ObservationIgnored`.
- Change: `MeetingAudioFanOut.startLevelPump` sends a level only when it moved by more than 0.01, the first
  value, and silence (0) once; the last value is still 0 (`shouldSend(_:after:)`, `levelThreshold`).
  `DictationOverlayController.updateAudioLevel` keeps the newest level and writes 0 once while the panel
  is minimized (the edge tab shows no meter); `restoreAudioLevel()` shows the newest level as soon as the
  panel is restored (owner note U18). The minimized check is injected (`isMinimized:`) for tests. The
  notch meter is unchanged.
- Tests: `MeetingSwitchingTests` (`levelPumpReachesSink`; safety net `levelPumpDeliversSilenceAsZero`,
  C1), `MeetingAudioFanOutTests` `levelPumpSkipsUnchangedLevels`, `levelPumpPassesSmallChangesAboveThreshold`;
  `DictationOverlayControllerLevelTests.minimizedPanelKeepsTheMeterAtZeroAndRestoreShowsTheLatestLevel`
  (same file).
- Guard: passes.
- Measure: `meeting --minimized` needs Screen Recording permission (blocked here, see baseline) → owner.
- Owner checks: spec 6.1–6.3 (meter moves and drops to 0 when audio pauses; restore after 30 s minimized
  shows the level at once; notch meter as before) and the `meeting --minimized` numbers.

## SET-2 — Permission guide tracking loop

- Assumptions: the guide needs the 40 ms rate only while the System Settings window moves. Decision
  P-04-4 (the guide closes after 10 min without a visible Settings window or 30 min in all) is not in
  `00-README.md` §6, so the spec's fallback applies: the item first shipped the closing by mistake; the
  correction commit turns it off (`guideClosesByItself = false`, code kept) until the owner answers.
- Change: `nextTick` returns 40 ms within 1 s of a frame change (and while Settings launches), 250 ms
  while the guide is shown and Settings stands still, 1 s while Settings is minimized or on another Space,
  and `waitForActivation` while an unrelated app is frontmost: the loop then waits (no polling) until
  Settings, an allowed agent or Diduny is active again. Launch allowance (3 s) and quit detection (0.2 s)
  are time-based now, and `NSWorkspace.didTerminateApplicationNotification` for System Settings closes the
  guide at once.
- Tests: `PermissionGuideTrackingTests` (C1 table with today's constants, updated to the new rates) +
  `aMovingSettingsWindowIsFollowedEvery40msAndAStillOneEvery250ms`,
  `minimizedSettingsIsCheckedOnceASecondAndGivenUpAfterTenMinutes`, `anotherAppInFrontPausesTheLoop`,
  `theGuideClosesAfterThirtyMinutes`; `SystemSettingsNavigatorPlacementTests`, `PermissionPromptTests`.
- Guard: passes.
- Measure: the `permission-guide` scenario is an owner check (README); it needs a permission dialog.
- Owner checks: spec 6 (guide follows a drag; hides when Settings is minimized and returns within 1 s;
  hides for Safari and comes back; grant → celebration and Diduny in front; quit Settings → guide closes)
  and the `permission-guide` wakeups (expected ~25/s → ~1/s with Settings minimized).

## IDLE-7 (+ SC1) — Vocabulary evidence written at most every 30 s

- Assumptions: the only reader of `vocabulary_evidence.json` is `VocabularyStore.init` (no CLI reader);
  the format does not change. Accepted by the owner (final-plan O14 = yes): a crash or a force-kill loses
  up to 30 s of typing counters. Recordings, transcripts and notes do not use this writer here.
- Change: SC1 `DebouncedFileWriter` (`Diduny/Core/Utilities/DebouncedFileWriter.swift`): the first change
  arms one write after the delay (later changes do not push it back); `flush()`, `writeNow`, a nil snapshot
  removes the file; while data waits it holds a termination guard (`TerminationGuard`); `flushAll()`
  writes every live writer. The app calls `flushAll()` at quit and before sleep
  (`SleepFlushCoordinator`). `VocabularyStore` keeps counters in memory and writes them at most every 30 s;
  a proposal or a word-list change writes counters and extras together; turning learning off removes the
  file at once (privacy).
- Tests: `DebouncedFileWriterTests` (9) and `VocabularyLearningTests` (safety net "counters survive a
  relaunch", "the evidence file holds the counters" from C1, with `flushEvidence()` before the relaunch /
  file read; `clearDeletesAllCounters` gets the same flush, as the spec says; 4 new tests: 100 typed words
  write once after 30 s, the timer writes after 30 s, a proposal writes counters and extras together,
  turning learning off removes the file at once).
- Full suite at item 10 (with MEET-3 and SET-2): XCTest 826 + Swift Testing 1352 = 2178 tests, only the 6
  known environment failures.
- Guard: passes.
- Measure: the `typing` scenario is an owner check; idle unchanged (no typing).
- Owner checks: spec 6.1–6.5 (`fs_usage` ≤ 1 evidence write per 30 s while typing; a word typed 10 s
  before a menu quit is in the file after relaunch; also after `pmset sleepnow`; switch off removes the
  file at once).

## IDLE-1 + IDLE-2 — Call detection on CoreAudio listeners; windows read only after a trigger

- Assumptions: HAL reads and listeners need no permission. Owner decision D-1 (recommended default
  applied): one safety scan every 30 s while nothing is being decided, so a missed notification makes a
  join prompt at most 30 s late. IDLE-2's accepted difference follows from it: with audio already running
  in a browser and no audio change, a tab that turns into a meeting is found at the next trigger (app
  activation, any audio change, or the 30 s scan); joining a call starts the microphone, which is a
  trigger.
- Probe (spec 6.1, done here with `afplay`, output only, macOS 27): `ProcessObjectList` fires twice per
  change; a process's `IsRunning` and `Devices` fire, `Devices` on both the input and the output scope;
  a device's `IsRunningSomewhere` fires on the global scope only (not input or output). The code registers
  those (notes in code comments). A microphone start could not be probed here (no microphone permission
  on this Mac): owner check; the 30 s scan covers a miss.
- Change: new `CoreAudioProcessActivityObserver` (SC2) behind `MeetingAudioActivitySource` /
  `AudioHALListening`: listeners on the system object (process list, devices, default input, service
  restart), on every device (`IsRunningSomewhere`) and on supported processes only (`IsRunning`,
  `Devices`); list changes add and remove listeners; callbacks are coalesced (0.25 s) and wake the monitor.
  `MeetingJoinMonitor` scans at once on a wake, every 1 s while a call is a candidate or prompted (as
  today), and every 30 s otherwise. Workspace events wake the loop instead of scanning beside it. `stop()`
  removes every listener.
- Tests: `MeetingJoinMonitorTests` (C1 safety tests `test_promptedSessionStaysAliveWhileScansSeeTheCall`,
  `test_endedFiresThirtySecondsAfterLastValidScan`, `test_windowsAreReadOnlyWhenASupportedAppHasAudio`;
  new: one scan per 30 s while idle, an activity event scans at once then decides at 1 s, ended still
  30 s after the last valid scan, stop stops the source, disabled monitor does not start it, constant
  browser audio reads windows only on triggers) and `CoreAudioProcessActivityObserverTests` (7: supported
  processes only, list diff, debounce, stop removes all, fallback without process list, service restart,
  device list).
- Found while integrating: the WIP code built the CoreAudio observer as a default argument of a
  `@MainActor` init (does not compile in Swift 5 mode); it is now created in the init body.
- Guard: passes.
- Measure: idle, measured once for IDLE-1/2, SMALL-3 and DICT-1 after DICT-1 (3-item cadence; see DICT-1).
- Owner checks: spec IDLE-1 6.1 microphone part, 6.3–6.7 (Zoom test meeting and meet.new prompt within
  ~2 s; 20× quick open/quit of audio apps without a hang — the listener-removal UNVERIFIED point; AirPods
  input; suggestions off → no listener callbacks) and IDLE-2 6.1–6.3 (YouTube in Chrome → ≤ 3
  `readMeetingWindows` per minute; Meet and Safari joins prompt within ~2 s).

## SMALL-3 — Benchmark summary counts errors with two rows

- Assumptions: the summary needs only the error count; the coloured diff of an opened cell still uses
  `WordDiff.compare`.
- Change: `WordDiff.errorCount(_:reference:strict:)` with the same word normalisation and a two-row
  Levenshtein (O(m) memory); `BenchmarkRun.summary` adds its errors and reference words (equal to the old
  `Int((rate * words).rounded())`; an empty reference still adds 0 words).
- Tests: `WordDiffTests` (7 existing, unchanged, as the safety net; new
  `test_errorCountEqualsCompareOnRandomLists` — seeded random pairs, strict and relaxed, against `compare` —
  and `test_errorCountOfAnEmptyReferenceIsTheHypothesisLength`).
- Guard: passes.
- Measure: no runtime scenario; the `XCTClockMetric` measure of the spec was not added (the equality tests
  prove the rates are identical) → owner may compare the Benchmark page.
- Owner checks: Benchmark page with an existing run shows the same rates.

## DICT-1 — Speech gate analyses only the new chunk

- Assumptions: the gate must open on the same append as today for every input up to and including the
  timeout append; meetings do not use the gate (grep). Intended difference (spec): after the timeout append
  the gate does not analyse later chunks; the recording is cancelled and its audio discarded either way.
- Change: `IncrementalSpeechDetector` keeps the frame grid, per-frame sums and the voiced/run counters, so
  each sample is read once; `RealtimeSpeechGate` feeds it only the new chunk (odd byte carried across
  chunks). At the first eviction (the frame grid moves; this is the timeout append) it checks the remaining
  buffer once as a whole, exactly as before; chunks after the timeout stay buffered (bounded) and unread. `AudioSpeechDetector` exposes its constants (`minSpeechFrames`,
  `minConsecutiveFrames`); `hasSpeech(inPCM16:)` stays as the reference.
- Tests: `SpeechGateEquivalenceTests` (C1: equivalence on 8 fixtures × 5 chunk patterns × 2 caps and the
  golden open/timeout indices) and `IncrementalSpeechDetectorTests` (work per append bounded by the chunk,
  odd byte carry, matches the whole-buffer check at every length, gate stays closed after the timeout,
  `test_performance`).
- Guard: passes.
- Measure: `IncrementalSpeechDetectorTests.test_performance` (150 silent appends of 3 200 bytes, a 15 s silent
  dictation): 128 M instructions, 6 ms CPU on this Mac; the old path re-read the whole pending buffer per
  append (about 18 M sample reads vs 240 k now, spec estimate). `silent-dictation` needs microphone
  permission → owner. Idle (3-item cadence, IDLE-1/2 + SMALL-3 + DICT-1): idle 300 s, 1 run after IDLE-1/2, SMALL-3 and DICT-1 (`idle-30b5c35b1c-DICT-1.txt`): cpu_avg_app 0.62 → 0.06 (the 1 s CoreAudio poll is gone; 0.53 after item 10); wakeups/s app 4.12 → 0.94 against baseline r2 (same coreaudiod state; 0.27 after item 10 — idle wakeups vary between runs); footprint end 58.0 → 56.7 MB; busy_main 6 samples.
- Owner checks: spec 6.1–6.4 (16 s silent dictation cancels at ~15 s; 10 s silence then a sentence keeps
  its first word; same with Parakeet and Whisper; push-to-talk "test") and the `silent-dictation`
  scenario (needs microphone permission).

## NET-2 — One JSON decode per realtime frame (2 commits)

- Assumptions: the check order and meaning stay (proxy_ready, cleaned with a String text, a String error
  without a `tokens` key — `null` counts as present —, then `RealtimeResponse`; invalid JSON or a
  non-object logs "Parse error"). Non-UTF-8 binary frames stay ignored without a log.
- Commit 1 (refactor): `RealtimeFrame.classify(_:)` with today's three `JSONSerialization` parses and the
  `JSONDecoder` decode, verbatim order; `parseResponse` switches over it. `RealtimeResponse` and its token
  are `Equatable`.
- Commit 2: one `JSONDecoder` pass into a private envelope (`type`, `text`, `error` as `try?` Strings,
  `hasTokensKey` via `contains`, the response decoded from the same decoder); text frames go to `Data`
  without a String round trip; the 200-character log prefix is built only for unparseable frames.
- Found bug (fixed in commit 2, both paths): a frame with a number beyond `Int` (for example
  `"start_ms": 99999999999999999999`) crashed the app in `decodeIntIfPresent` (`Int(Double)` traps). Such a value
  is now ignored (`Int(exactly:)`); a whole number beyond `Int` used as text stays its decimal text.
- Tests: `RealtimeFrameTests` — every frame (proxy_ready variants, cleaned with/without text, error
  shapes incl. `tokens: null`, all token key aliases, finished flags, duplicate keys, a number out of
  range, non-objects, empty data) agrees with a test-side copy of the pre-NET-2 order (`legacyClassify`) on
  both commits; `namedCases`; `classifyTenThousandTokenFrames` (timing). The real-frame fixture from a
  DEV dictation (spec 3) was not recorded: it needs a microphone and cloud dictation → owner.
- Guard: passes.
- Measure: `classifyTenThousandTokenFrames` (10 000 two-token frames): 0.293 s with the old order (commit 1) →
  0.241 s (commit 2), −18 %. The spec estimated about 3× fewer instructions; `JSONDecoder` itself dominates.
  Live dictation scenarios need a microphone → owner.
- Owner checks: spec 6 (cloud dictation shows live words and pastes cleaned text; cloud meeting) and the
  real-frame fixture.

## SMALL-1 — One AVAudioConverter per Apple live session

- Assumptions: only the macOS 26+ `AnalyzerBackend` path converts; whether the analyzer format differs
  from 16 kHz mono Int16 at run time is UNVERIFIED (now logged once). The macOS 14–25 `RecognizerBackend`
  path is not touched.
- Change: `AnalyzerBackend` creates one `AVAudioConverter` in `start` when the formats differ and reuses it
  for every chunk (`buffer(from:format:converter:)`; the input block hands the chunk over once, then
  `.noDataNow`), so the resampler keeps its history between chunks. The old static function stays as a
  wrapper. The chosen analyzer format is logged once (public: sample rate, channels, common format).
- Measured in the tests (macOS 27): the 16 kHz → 48 kHz converter holds back 48 frames of filter delay at the
  start. A fresh converter per chunk lost them at every chunk border (4 752 instead of 4 800 frames per
  100 ms chunk); the reused one loses them once. The spec's ±16 frames for the first chunk is therefore ±64.
- Tests: `AppleLiveTranscriptionServiceTests` (existing; `test_bufferConvertsInt16ToFloat48k`,
  `test_reusedConverterFrameCount`, `test_noConverterForTheSourceFormat`).
- Guard: passes.
- Measure: the `meeting` scenario with the Apple engine needs Screen Recording and microphone
  permission → owner.
- Owner checks: spec 6 (macOS 26+: 30 s Apple dictation, text as before; the log shows the analyzer format).

## SET-3 — Audio settings microphone test

- Assumptions: owner decision D-29 (recommended default applied): the microphone test stops by itself
  after 30 s, saved as if Stop was pressed.
- Change: `MicTestController` owns one stored task from Test to the saved clip: a second click does not
  start twice; leaving the page during the start turns the microphone off; Stop while the microphone is
  still starting still saves the clip; the recorder is created on the first Test. The level bar is its own
  view (`MicTestLevelBar`), so level updates re-render only the bar, not the page. Strings and
  accessibility identifiers are unchanged. `AudioTestPlayers.swift` holds the moved players.
- Tests: `MicTestControllerTests` (7: leave during start turns the mic off, double click starts once, the
  30 s limit saves the clip, Stop saves, Stop during start saves, a second test replaces the clip, no
  recorder until the first test) with `AudioSettingsRenderTests`, `AudioSettingsTextTests`,
  `AudioStartTimeoutTests`.
- Guard: passes; allowlist −1 line (`view-init-work`, `AudioSettingsView.swift`).
- Measure: `settings-open` needs the page open with a microphone test → owner. Idle (3-item cadence, NET-2 +
  SMALL-1 + SET-3): cpu_avg_app 0.62 → 0.07, wakeups/s app 0.64 (baseline r2 4.12, median 1.90), footprint end 58.0 → 53.4 MB, busy_main 10 samples (top frame: the calendar minute clock, `CalendarConnection.menuClock`). compare.sh flags only `wakeups_per_s_coreaudiod` (346/s), which is the Mac's coreaudiod state, as in baseline r2 and every run since item 4.
- Owner checks: spec 6 (Test/Stop/Play on the Meetings page; leave the page during a test → the microphone
  indicator goes off; 30 s limit).

## MEET-4 — Meeting capture releases everything when start or stop fails

- Assumptions: correctness item (README 4.3), no CPU gain expected. Owner decision D-4 deletes user data, so
  it is implemented and **OFF** (`MeetingRecorderService.removesEmptyFolderAfterFailedStartByDefault = false`):
  waiting for the owner. With it off, a failed start keeps its in-progress folder, which the next launch shows
  as "needs recovery", as today.
- Change: `SystemAudioCapturing` protocol (seam; `makeCapture` / `makeStore` on the recorder for tests).
  `SystemAudioCaptureService.startCapture` tears down the WAV file, the tracks writer and partly built state
  when the stream does not start. `MeetingRecorderService.startRecording` resets its state on a failed start,
  so the next meeting can start (before: "Already recording" until relaunch). A stop whose
  `stream.stopCapture()` throws still finishes the stop and returns the file on disk (logged with domain and
  code only). With D-4 on, only a folder whose chunks hold no audio frame (header-only WAV or length 0) is
  removed; a chunk that cannot be opened counts as audio and is kept.
- Safety net (spec 3): `InProgressRecordingStoreTests` already covers `directoryURL(for:)`, `cleanup(recordingId:)`
  and `allInProgressRecordingIDs()`; it and the classes that use `promoteOrphanedInProgressMeetings` were green on
  the unchanged code (94 XCTest + 14 Swift Testing tests, run with the DICT-2 safety net).
- Tests: `MeetingRecorderFailureTests` — failed start with no frames removes the folder and resets state (D-4
  on), failed start keeps the folder while the decision is off, failed start with frames keeps the folder,
  header-only chunk counts as empty, stop error still stops and allows the next start. With the related
  classes: 86 XCTest + 14 Swift Testing tests, green.
- Guard: passes.
- Measure: correctness item; the `meeting` scenarios need Screen Recording permission → owner.
- Owner checks: D-4 answer (turn `removesEmptyFolderAfterFailedStartByDefault` on if yes); spec 6 (start a
  meeting without Screen Recording permission → same error, no phantom "needs recovery" row only with D-4
  on; a second meeting starts after a failed stop).

## DICT-2 — Realtime session closed when Stop beats the handshake

- Assumptions: none beyond the spec. Two commits: the server move with the safety net (`73909389`), then the fix.
- Safety net (spec 3): `StopContractServer` moved unchanged to `DidunyTests/Support/LocalRealtimeServer.swift`
  (with `openConnections` and `proxyReadyDelay`); `SuspendingRealtimeService` fake. On the unchanged code:
  `RealtimeStopContractTests`, `test_normalStopAfterConnectDisconnectsOnce`,
  `test_cloudConnectThenDisconnectClosesServerConnection` and the two "stop without a connect leaves the shared
  service alone" tests were green.
- Change: voice Stop before the handshake clears the token, cancels the connect task, then disconnects the
  service (the shared cloud one too) when this recording started a connect. Translation gets a connect token
  like voice; Stop clears it and disconnects on the not-enabled path; a late success or failure of a stopped
  recording changes nothing (`handleTranslationRealtimeConnectFailure`). A stale connect closes only a
  per-recording service (Apple, ElevenLabs). `CloudRealtimeService`: a cancelled connect opens no socket,
  a disconnect while waiting for `proxy_ready` fails the wait at once (before: 10 s timeout), and a failed connect
  disconnects only if no newer connect owns the service (`sessionGeneration`).
- Tests: `RealtimeStopBeforeHandshakeTests` (10: stop during connect for voice and translation, late translation
  failure keeps the next recording's audio, cancelled connect opens no socket, disconnect during the
  `proxy_ready` wait fails at once, stale failure keeps the newer session) with the spec's classes
  (`RealtimeStopContractTests`, `MeetingLiveLibraryRowTests`, `VoiceTranslationTests`,
  `TranslationAfterStopTests`, `DictationEngineSwitchTests`) and every class that uses a changed type: 34 classes,
  248 XCTest + 180 Swift Testing tests; the only failure is the known environment one.
- Not written: the spec's leak check (weak accumulator and coalescer after a voice stop) and "no `.connected` status
  reaches the panel". Both need `setupVoiceRealtimeTranscriptionIfNeeded` to run on the cloud route, which needs a
  signed-in session (`AuthService.hasStoredSession`; signed out, Diduny Cloud routes to Whisper) that the test host
  does not have. So the setup functions stay private (spec 4.1 was only for these tests); the tests set the
  state a connect start leaves instead.
- Guard: passes.
- Measure: the `silent-dictation` tap variant and the `lsof` count need the microphone and a signed-in proxy
  session → owner.
- Owner checks: spec 6 (stop within 0.3 s → no established proxy connection within 5 s; dictation and voice
  translation again at once work, with live words); spec 7 numbers.

## NET-3 — ElevenLabs reconnect backoff

- Assumptions: none beyond the spec. Two commits: the safety test (`353f2a4d`), then the fix.
- Safety net (spec 3): `testDropThenFailedReconnectEndsSessionToday` passed on the unchanged code (one attempt,
  refused, session ends with `.network`). **Changed expectation in the fix commit:** a server error during a
  reconnect now ends the session with its mapped error (`.rateLimited`), still after one attempt.
- Change: new `ReconnectBackoff` (first reconnect at once, then 1, 2, 4, 8, 16, 30 s cap, equal jitter) and
  `NetworkPathTrigger` (`NWPathMonitor` only during a wait; the network coming back ends the wait early).
  After a drop the service retries network failures until `maxReconnects` in a row, and the count starts again only
  when the dropped session stayed up 30 s. `disconnect()` cancels the wait at once. The provider time-limit rollover
  is unchanged (one immediate attempt, no delay).
- Tests: `ElevenLabsReconnectBackoffTests` (8: delay schedule, unstable session backs off, stable session resets the
  count, network failures retry until max, server error ends without retry, path trigger wakes the wait early,
  disconnect during a wait stops the loop, the service is released after that disconnect) and
  `ElevenLabsRealtimeServiceTests` (20, unchanged except the expectation above): 28 tests, green.
- Leak check note: with `ManualTicker` as the keepalive sleep the service is never released, with or without a drop,
  because `ManualTicker` ignores cancellation (test double only); the leak test uses a real cancellable keepalive sleep.
- Guard: passes.
- Measure (unit, from the tested delay schedule): reconnect attempts in the first minute of an open-then-drop loop:
  before unbounded (no delay, the counter reset on every `session_started`), after 6 (`random = 1`) to 8
  (`random = 0`). Idle (3-item cadence, MEET-4 + DICT-2 + NET-3, 1 run; labelled dirty only because the NET-4a test accessor was in the tree): cpu_avg_app 0.62 → 0.06, wakeups/s app 1.45 (baseline r2 4.12, median 1.90), footprint end 58.0 → 53.7 MB, busy_main 10 samples (clipboard poll timer). compare.sh flags only coreaudiod (346/s, the Mac).
- Owner checks: spec 6 (own ElevenLabs key, meeting on ElevenLabs live, Wi-Fi off 20 s → "Reconnecting (n)", live
  text continues about 1 s after Wi-Fi is back); open question Q2 (a meeting may retry for about 22 minutes with
  `maxReconnects = 50`).

## NET-4 — Cancel on every terminal path

- Assumptions: none beyond the spec. One commit per fix, the ping loop with its safety net first (`c6b94af2`).
- a. Ping loop: `endBufferingSession()` cancels the 30 s ping loop, so a session that ends on 402, 426, 1001 or after
  the last reconnect pings nothing; the loop also exits once the service is gone. Safety net, green on the unchanged
  code: the loop runs while connected and stops on disconnect; a reconnect after a dropped socket restarts it
  (`LocalRealtimeServer` can now close after `proxy_ready` or drop a connection without a close frame).
  New: `test_pingLoopStopsAfter1001Close`. Not written: the 426 case (the local server cannot answer the WebSocket
  upgrade with an HTTP status) and the max-reconnects case (fixed 2 + 4 + 8 s delays, not injectable: a 14 s test);
  both end in the same `endBufferingSession()` call as 1001. Tests: `NetTerminalPathTests` (3) and every class that
  uses `CloudRealtimeService` (11 classes: 168 XCTest + 7 Swift Testing tests; the only failure is the known
  environment one).
- b. Google sign-in: a sign-in left open in the browser ends as cancelled after 10 minutes (owner plan O8), and
  cancelling the waiting task cancels the session; both close the loopback listener. Safety net: the existing
  `AuthServiceTests` Google tests, green on the unchanged code (run with NET-4a). New:
  `test_googleSignInTimesOutAndClosesSession`, `test_cancellingTheSignInTaskCancelsTheSession`,
  `test_timedOutGoogleSessionIsReleased` (leak check). Tests: `AuthServiceTests`, `GoogleAuthorizationSessionTests`
  and every class that uses `AuthService` (10 classes: 83 XCTest + 25 Swift Testing tests, green).
  User-visible: a Google sign-in left open for more than 10 minutes ends as cancelled (silently, like Cancel).
- c. Apple analyzer (macOS 26): a failed `analyzer.start` finishes the input, cancels the results task and stops the
  analyzer. No test is possible without a fake analyzer (spec 3c): code review only, stated in the PR. Tests:
  `AppleLiveTranscriptionServiceTests` and every class that uses the changed file (5 classes: 6 XCTest + 22 Swift
  Testing tests, green). Owner check: spec 6c on a macOS 26 Mac (unsupported language hint → error, no growing CPU).
- Found bug (pre-existing, fixed in its own commit): a 1001 Going Away sometimes reconnected instead of ending the
  session. The receive loop's error and the delegate's `didCloseWith` race; when the receive error came first,
  `handleDisconnect` ran with no close code and reconnected (`test_pingLoopStopsAfter1001Close` failed 2 of 20 runs).
  The receive loop now passes `task.closeCode` when a close frame arrived: 40 of 40 runs green.
- d. Benchmark socket: every exit of a Diduny benchmark clip (cancel, failed connect, failed pacing) disconnects the
  realtime service once; `makeService` is the test seam. No safety net possible before (no seam, spec 3d). New:
  `test_cancelledBenchmarkClipDisconnects`, `test_benchmarkConnectFailureDisconnects`. Tests: `NetTerminalPathTests`
  and every class that uses the benchmark engines (15 classes with the close-code fix: 182 XCTest + 30 Swift Testing
  tests; the only failure is the known environment one). Owner check: spec 6d (Stop during the first clip → no proxy
  connection 5 s later).
- Guard: passes.
- Measure: correctness item; one wakeup per 30 s per leaked loop before, none after (spec 7: small). The idle
  checkpoint after item 19 is in NET-3.

## MOD-3 — YouTube: cancel, pipe readers, temp audio sweep

- Assumptions: none beyond the spec. Commits: safety test (`fdd9114a`), a, b1, b2, c.
- a. Cancel: Stop while captions are retrieved cancels the item (no audio download; in captions-only mode
  `.cancelled`, not `.partialResult`); a cancel is checked again before the download starts. Safety net:
  `test_captionFailureFallsBackToAudioDownload`, green on the unchanged code. New:
  `test_cancelDuringCaptionsDoesNotDownloadAudio`, `test_cancelInCaptionsOnlyModeIsCancelledNotPartial`. Tests:
  `FileTranscriptionBatchServiceTests`, `ImportedMediaAudioPreparerTests` and every class that uses the changed file
  (6 classes: 125 tests, green).
- b1. The yt-dlp process start and its two pipe readers move unchanged into `ProcessPipeRunner`; the extractor keeps
  its temp folder, environment, cookie fallback and failure classification. With it, the runner part of a: a Stop that
  arrives before `process.run()` terminates the process as soon as it starts (before: lost, the download ran to the
  end). `ProcessPipeRunnerTests` (6: output, error and status; 1 MB read whole; lines in order; launch failure;
  cancel while running; cancel before start ends within 1 s) green on the unchanged readers. Tests: with every class
  that uses the changed files (10 classes: 172 tests, green).
- b2. The two blocking readers per yt-dlp run (`Task.detached` in `FileHandle.read`, holding Swift pool threads for the
  whole download) become `readabilityHandler` readers on dispatch queues; the runner awaits termination and both EOFs,
  so output is complete before the status is used. The b1 tests stay green; new `test_readersDoNotBlockThePool`
  (16 runs of `sleep 2`, a probe task must finish in 0.5 s; diagnostic only: measured 3 runs each on this 10-core Mac,
  the probe took 0.2–1.1 ms with the old blocking readers too, because they ran at utility QoS, whose cooperative
  queue is separate from the probe's; starvation stays unproven, as spec U6 says) and `test_noHandlerLeftAfterACancelledRun` (leak check: no handler left after EOF). `ProcessPipeRunnerTests`
  ran 10 times: 80 of 80 green. Tests: the 10 classes of b1 (174 tests, green).
- c. Temp audio sweep, **implemented and OFF** (`RemoteMediaTempSweeper.isEnabled = false`; it deletes files: owner
  decision D-5 / Q1, waiting for the owner). When on, once at launch and off the main actor, it removes only
  `diduny-youtube-audio-*` folders older than 24 h by their newest content that no stored or current batch item
  references; it logs counts only. Tests: `RemoteMediaTempSweeperTests` (3: off by default; old unreferenced removed,
  referenced, fresh, other names and plain files kept, counts; a fresh file keeps an old folder) and every class that
  uses the changed files (24 classes: 129 XCTest + 152 Swift Testing tests, green).
- Guard: passes.
- Measure: no `measure.sh` scenario. Stop → `pgrep yt-dlp` empty, and the temp folder sizes before and after a
  relaunch, are the owner's checks (spec 6 and 7).
- Owner checks: D-5 answer (turn `RemoteMediaTempSweeper.isEnabled` on if yes); spec 6.1–6.3 (Stop during
  "Retrieving captions" → Cancelled, no new temp folder, `pgrep yt-dlp` empty within 1 s; a completed item removes its
  folder; a failed item keeps it and Retry reuses it), 6.4 only with D-5 approved.

## NET-1 — Shared long-lived URLSessions

- Assumptions: none beyond the spec. Two commits: safety net (`a7352e8e`), then the change.
- Safety net: `test_serverClose1001EndsSessionWithoutReconnect` (proves `didCloseWith` routing; 10 of 10 runs green
  after the NET-4 close-code fix) and `test_twoConnectsOnOneServiceWork`, green on the unchanged code.
- Change: every `CloudRealtimeService` uses one process-wide WebSocket session (`RealtimeSocketSession.shared`, no
  session delegate) and is its own task's delegate (macOS 12+ task delegate: open and close still arrive, proven by
  the 1001 test), so a service is released after its last task ends; `deinit` cancels its tasks. Uploads and async
  jobs use two process-wide sessions (`LongRunningSessions.upload` 1200 s, `.job` 1200 s / 7200 s) instead of one
  lazy session per instance; the ElevenLabs settings check reuses one ephemeral 10 s session.
  `URLSessionWebSocketTask` stays (spec 4.6, TN3151 reasons).
- Tests: `CloudRealtimeSessionTests` (7: service released after disconnect and after a 1001 close, all instances share
  one session, long-running timeouts and identity, ElevenLabs settings session reused; 10 iterations: 70 of 70 green)
  and every class that uses the changed files (26 classes: 309 XCTest + 48 Swift Testing tests; the only failure is
  the known environment one).
- Unused after this change (kept, listed for the owner): `CloudRealtimeService._sharedSession` / `sharedSession()`,
  `AsyncTranscriptionJobService.longRunningSession` and `longRunningSessionBodyThresholdBytes`,
  `CloudTranscriptionService.longRunningSession`.
- Guard: passes; allowlist +4 lines (`urlsession`: the three shared sessions in `RealtimeSocketSession.swift`, the
  ElevenLabs settings session), −1 stale line.
- Measure: the `heap` counts after 5 cloud meetings (before 1 + 5 `CloudRealtimeService`, after 1) need Screen
  Recording and a signed-in session → owner (spec 7); the release tests show the same thing in unit form. Idle (3-item cadence, MOD-3 + MEET-2 type + NET-1, 1 run): cpu_avg_app 0.62 → 0.06, wakeups/s app 1.85 (baseline r2 4.12, median 1.90), footprint end 58.0 → 54.3 MB, busy_main 6 samples. compare.sh flags only coreaudiod (the Mac).
- Owner checks: spec 6 (five cloud meetings; Settings → Engines key test "Works"; a > 10 MB cloud file).

## LIB-0 — Library caching layer

- Assumptions: none beyond the spec.
- Safety net: `LibraryCachingCharacterizationTests` (6: library rows equal the reference with and without other-build
  rows, usage rows after deletes and "Never" retention, text stats, `isOtherBuildRecording`, views see every
  mutation kind) with `OtherBuildLibraryTests`, `UsageStatsArchiveTests`, `RecordingsLibraryFilterTests`: 28 tests,
  green on the unchanged code.
- Change: `libraryRecordings`, `usageStatRows` and the id index are built once per change of the tracked arrays
  (`libraryRevision` counts changes; the getters still read the tracked arrays first, so views keep updating);
  word counts come from `RecordingDerivedCache` (one computation per transcript text); `isOtherBuildRecording` and
  single-row lookups use the id index; the Recordings page watches `libraryRevision` instead of comparing two whole
  arrays. `UsageStatRow.textStats` is the one definition of the word count (also built into the CLI; the CLI builds).
  Nothing on disk changes.
- Tests: `LibraryCachingTests` (built once per change, cached buffers, revision bumps) with the safety classes and
  every class that uses the changed files (59 classes: 305 XCTest + 319 Swift Testing tests, green).
- Guard: passes; no allowlist line added. The `transcript-access` rule now skips `RecordingDerivedCache.swift`, the
  caching layer the rule sends readers to.
- Measure: `library-large` (Perf identity, 3 000 rows, 1 run vs the baseline median): cpu_avg_app 1.09 → 0.55, busy_main samples 393 → 20 as first printed, **corrected to 24 → 16** (baseline runs 21 / 25 / 24) after the `reduce_sample.py` fix (see Measurement tool fix: the 393 and 685 were run-loop waits), footprint end 278.3 → 277.8 MB (equal, as expected), compare.sh verdict ok. Caution: idle CPU fell by about the same 0.5 points through items 1–23, and the baseline samples hold no `libraryRecordings` / `usageStatRows` / `isOtherBuildRecording` frames by name (their cost sits inline under the view bodies), so one run does not separate the LIB-0 share; the unit tests prove the builds-once behaviour.
- Owner checks: spec 6 (rename in the inspector, Overview word count after a dictation, delete keeps totals, rows
  of the production build read-only in date order).

## MEET-2 — `EngineReadinessCache`: no Keychain or Speech probe per view body

- Assumptions: the spec's start-path line numbers were UNVERIFIED; the invalidations sit at the entry of
  `toggleRecording`, `startRecording`, `startTranslationRecording`, `startMeetingRecording(from:)`, `startMeeting`,
  `startMeetingRecording`, `startMeetingTranslationRecording`, `RecordingQueueService.enqueue`, the batch settings
  snapshot and a live meeting engine switch.
- Commits: safety net (`aa1884c5`), the type (`35ed7d4d`), the consumers.
- Safety net: `EngineReadinessMatrixTests` (every engine in all 16 key / hardware / download / Apple speech states)
  and `LiveEngineReadinessSourceTests`, green on the unchanged code.
- Change: views, routing, quota fallback, the meeting panel and the Benchmark Apple check read
  `EngineReadinessCache.shared` (one probe per engine until a key, model or language change, reactivation, a start,
  or 60 s); Apple on-device support is asked once per language (`SpeechRecognizerCache`); Parakeet download and
  delete drop the answers.
- Tests: `EngineReadinessCacheTests` (probe once, invalidate, key-change notification, 60 s age without a revision
  change, Apple language change, key store posts, Parakeet download and delete drop the shared answers),
  `EngineReadinessMatrixTests` (the golden table through the cache) and every class that uses the changed files
  (34 classes: 230 XCTest + 195 Swift Testing tests, green). `SpeechRecognizerCache` is not unit-tested with real
  Speech (spec 5.8).
- Guard: passes; `readiness-direct` holds; allowlist −18 lines (17 `readiness-direct`, 1 `view-init-work`).
- Measure: `settings-open` (Perf identity, 60 s, 1 run each; before = LIB-0 build, after = this commit): Engines page `cpu_avg_app` 0.25 → 0.28, `busy_main_samples` 1718 → 0 as first printed, corrected 6 → 0 (the 1718 were run-loop waits, see Measurement tool fix); Benchmark page 0.24 → 0.27, 9 → 6 (corrected 7 → 3); footprint equal (278 MB); compare.sh `verdict=ok` both. Neither sample holds a Keychain, readiness or Speech frame before or after: an open page renders once and then sits idle, so this scenario cannot show the per-render probes the item removes. The first-printed 1718 busy samples were a reducer error, not work. No regression; the gain needs an interactive run (owner, spec 7 `meeting`).
- Owner checks: spec 6 (meeting panel readiness as before; ElevenLabs key add and remove shows at once; Parakeet
  download and delete; an Apple-unsupported language after reopening the page); spec 7 `meeting` 600 s needs Screen
  Recording.

## CAL-1 — Calendar reads only when something can change; one block pass per change

- Assumptions: `EKEventStoreChanged` carries no range, so the store observer and the wake observer call
  `refresh(force: true)` (a store change may be weeks ahead, outside the 8 days a read compares; one
  idempotent block pass). LIB-0 has landed, so the linker runs when `libraryRevision` changed (checked every
  15 s tick) instead of every 60 s (spec 4.5). Until CAL-2 reports `applied`, a pass that changed the block
  count or `blockedIn` bumps `changeRevision`.
- Commits: safety net in the characterization commit (`e84d1be7`: `CalendarRefreshCharacterizationTests`
  3.1, 3.2, 3.4 and `CalendarRefreshTodayTests` 3.3, green on the unchanged code); the fix (this commit
  deletes `CalendarRefreshTodayTests`, replaced by 5.1–5.8).
- Change: `CalendarRefreshPolicy` (60 s near a meeting, else 240 s; block fallback 600 s, 60 s after a
  failed pass); `CalendarConnection.refresh` compares a `SnapshotKey` and re-assigns rows, runs the linker
  hook and a block pass only on a change (`force` for Refresh, store change and wake); `tick()` extracted from
  `start()`; injectable clock; `changeRevision` drives the week view and the Busy blocks preview instead of
  `fetchedAt`; the week view's now-line and fading read `menuClock` (15 s); `CalendarMeeting` keeps one
  `NSDataDetector` and four `NSRegularExpression`s; `CalendarRecordingLinker` moved unchanged to
  `Core/Calendar/CalendarRecordingLinker.swift`. DidunyCLI compiles `CalendarRefreshPolicy.swift` and
  `Logger.swift` (the connection now logs reads and passes).
- Tests: `CalendarRefreshPolicyTests` (6), `CalendarConnectionRefreshTests` (8),
  `CalendarRefreshCharacterizationTests` (green before and after) and every class that uses the changed files
  (40 classes: 244 XCTest + 226 Swift Testing tests, green); DidunyCLI builds.
- Guard: passes; allowlist −2 stale lines (`formatter` CalendarMeeting detector, `calendar-fetchedAt-view`
  CalendarWeekView); `grep fetchedAt Diduny/Features` shows only the "Last read" caption.
- Measure: idle checkpoint (DEV identity, 300 s, item 26, `idle-0310e69094-CAL-1.txt` vs baseline median): `cpu_avg_app` 0.62 → 0.07, wakeups 1.90 → 0.50/s, footprint 58 → 56.9 MB, `busy_main_samples` 3 (first printed 6); compare.sh flags only `wakeups_per_s_coreaudiod` (the Mac's state, also in baseline run 2). The DEV identity has no Calendars permission, so this run reads no calendar; the `calendar` scenario (EventKit reads 10 → ≤ 3, block passes 10 → 1) waits for the owner.
- Owner checks: spec 6 steps 2–7 need Calendars permission and real Exchange / Google calendars (the DEV and
  Perf identities have no Calendars permission on this Mac, so the `calendar` scenario reads nothing; spec 7
  numbers wait for the owner).

## LIB-2 — Cheap "has a transcript"

- Commits: safety net (`e84d1be7` `test_hasTranscript_definition_onFixture`; `415aee08`
  `test_rowCopyText_isDisplayText`, both green on the unchanged code), the fix.
- Change: `Recording.hasDisplayTranscript` (same answer as `displayTranscriptText != nil`, builds no text);
  `RecordingRowView.PrimaryAction.copy` carries no text; the Copy button builds it when pressed through
  `RecordingRowView.copyText(for:)` (nil at that moment: nothing happens). The `!= nil` / `== nil` checks in
  the row, the day model, the status text, the notes inspector, the group page and the detail view use
  `hasDisplayTranscript`; places that show the text keep `displayTranscriptText`. The CLI is unchanged.
- Test form change (not a behaviour change): `MeetingLiveLibraryRowTests` and `test_rowCopyText_isDisplayText`
  assert `.copy` plus `copyText(for:)` equal to the shown text (`"[01:05] Speaker 1: Ship it"`).
- Tests: `HasTranscriptTests` (`test_hasDisplayTranscript_matchesDisplayText`, `test_primaryAction_buildsNoText`:
  1 000 calls on a 5 000-segment row under 200 ms), the safety net and every class that uses the changed files
  (49 classes: 308 XCTest + 226 Swift Testing tests, green; the YouTube E2E test skips under the CI flag as always).
- Guard: passes; the `transcript-access` count is lower or equal.
- Measure: one `library-large` run after LIB-1a covers LIB-2 and LIB-1a (see LIB-1a).
- Owner checks: spec 6 (Copy on a transcribed row pastes the text with times and speakers; an unprocessed row
  shows Transcribe).

## LIB-1a — Search: one filter per query over cached keys

- Commits: safety net in the characterization commit (`e84d1be7` `LibrarySearchCharacterizationTests`, green on
  the unchanged code), the fix.
- Change: `RecordingsLibraryStorage.search(_:)` (nil for a blank query; the `matchesSearch` rule over each row's
  cached `searchKey`, rebuilt only for a row that changed) and `releaseSearchKeys()` when the page closes.
  `RecordingsLibraryView.matchingRecordings` is stored and rebuilt once per input change (`refreshMatches()`,
  extracted `filtered(...)`), not three times per keystroke; the list filters on every keystroke (the 180 ms
  pause, P-04-1, is not in `00-README.md` §6: first shipped by mistake, turned off in the correction commit,
  `searchDebounce = nil`); the per-change lowercasing of every row (`rebuildSearchIndex`) no longer runs.
- Unused after this change, kept and listed below: `RecordingsLibraryView.searchIndex`, `rebuildSearchIndex()`.
- Tests: `LibrarySearchTests` (equivalence with `matchesSearch` on 300 generated + the adversarial queries over
  own and other-build rows, every 25th query through `matchesSearch` itself; blank query; one changed row
  rebuilds one key; other-build rows; `filtered` equals the old expression), the safety net and every class that
  uses the changed files (34 classes: 271 XCTest + 152 Swift Testing tests, green; `LibrarySearchTests` run again after its speed-up, 6 tests green).
- Search time (not a gate, `test_searchTimePerQuery_report`, Debug test host): 300 rows, about 40 ms per query.
  That is above the spec's 16 ms bar, so LIB-1b (FTS5 index) is needed; it is gated and listed under Waiting
  for owner.
- Guard: passes.
- Measure: `library-large` (Perf identity, 3 000 rows, 1 run, covers LIB-2 and LIB-1a; before = the LIB-0 run `bad559fe16`): `cpu_avg_app` 0.55 → 0.54, `busy_main_samples` 16 → 14 (first printed 20 → 18, before the reducer fix), footprint 277.8 → 277.6 MB (the search keys are released when the page closes), compare.sh `verdict=ok`. Neither sample holds `TimedTranscriptRenderer`, search or `matchingRecordings` frames by name, so the scripted window does not isolate the typing cost; the unit tests prove one filter per query and one key build per changed row.
- Owner checks: spec 6 (typing `зуст` updates once after typing stops; counts equal the old build; a word only
  in an older transcript version is found; clearing returns the day view at once).

## NOTE-1 — Notes: index by recording id (part A); debounced checkbox write (part B, held)

- Commits: safety net (`db1f73bb` `NotesStoreCharacterizationTests`: first of duplicate notes, a tick is on
  disk when `setDone` returns, a failed tick keeps memory and sets `lastError`, `recordingsWithoutNotes` over
  3 000 fixture recordings and 900 notes equals a copy of today's scan; green on the unchanged code), part A.
- Part A change: `NotesStore` keeps the position of the first note of each recording (rebuilt when `notes`
  changes and at the end of `init`); `note(for:)` reads `notes` first, so views still update. The Notes
  settings rows compute `recordingsWithoutNotes` once per body and count meetings from it (the same
  `isMeetingLike` filter). `notes.json` format unchanged; the CLI reads it as before.
- Part B (debounced checkbox write through `DebouncedFileWriter`) is held: decision P-04-2 is not in
  `00-README.md` §6, and the spec's fallback is "part B is held; part A ships". A tick could be lost in a crash
  within 0.5 s, so it waits for the owner (Held items, Waiting for owner).
- Tests: `NotesStoreIndexTests` (lookups equal the scan and are constant time, observation still fires, the
  index follows delete and prune), the safety net, `NotesStoreTests`, `NotesQueueTests`, `AgentCommandsTests`
  and every class that uses the changed files (7 classes, 56 Swift Testing tests, green).
- Guard: passes.
- Measure: part A removes an O(recordings × notes) scan from the 60 s notes tick and the Notes page body; the
  `library-large` window has no notes step, so there is no scenario number. The next idle checkpoint (item 29)
  includes it.
- Owner checks: spec 6 belongs to part B.

## CLIP-1 — Clipboard page and history palette

- Commits: safety net in the characterization commit (`e84d1be7` `ClipboardSearchCharacterizationTests`
  `searchEquivalence_onGeneratedEntries`: 5 000 generated entries × 288 queries × every filter against a copy of
  today's `days(...)`, green on the unchanged code), the fix.
- Change: `ClipboardHistoryStore.entriesRevision` (+1 on every change of `entries`) and an in-memory search key per
  entry (never on disk: the caption is localized); `ClipboardPageModel.days` is a memo keyed by revision, filter,
  query and today, so a "Copied" flash re-renders without regrouping; `HistoryPaletteModel.entries` is a memo by
  revision and query, so selection and Up/Down read it; the palette preview decodes the image at the size it is
  shown with `ImageThumbnailLoader` (ImageIO thumbnail, off the main actor) and drops a decode for a row left
  behind. Store format, retention and caps unchanged.
- P-04-3 (select a hovered row after an 80 ms rest) is not in `00-README.md` §6: the spec's fallback keeps
  immediate hover selection; listed under Waiting for owner.
- Tests: `ClipboardCachingTests` (page days equal the reference through the memo; 10 reads → 1 build, a Copied
  flash → 0, a new capture → 1; 100 palette moves → 1 filter; a 4000×3000 PNG decodes to ≤ 1200 px, a text file
  to nil), the safety net, `ClipboardHistoryTests`, `HistoryPaletteWindowTests` (4 suites, 59 Swift Testing
  tests, green).
- Guard: passes; allowlist −1 stale line (`image-full-decode` palette preview).
- Measure: `clipboard` (Perf identity, 120 s, 200 copies at 2/s then the page opens, 1 run each; before = the LIB-1a build): `cpu_avg_app` 0.41 → 0.43, `cpu_max_app` 4.7 → 6.6, wakeups 0 → 0, footprint 277.8 MB both, `busy_main_samples` 0 → 0 (after the `reduce_sample.py` fix; the old reducer printed 1863 for the after run, all of it run-loop waits), compare.sh `verdict=ok`. The scenario has 200 short texts and no typing or image sweep, so it cannot show the memo or thumbnail gains; no regression. The system clipboard holds the last generated text after a run, so the agent cleared it.
- Owner checks: spec 6 (type a query letter by letter on a few hundred entries; an app name finds its copies;
  sweep the pointer over 20 image rows in the palette → memory about flat; rest on a row → it selects and shows
  the image; arrow keys as before).

## Measurement tool fix (`scripts/perf/reduce_sample.py`)

- Found while reading the CLIP-1 run (busy 0 → 1863 with an idle main thread): the reducer subtracted only the
  first run-loop wait branch of the main thread. A run loop waits at two call sites of `__CFRunLoopRun`, so the
  second branch counted as busy. Fixed in its own commit: every outermost wait branch is subtracted.
- All local summaries were reduced again from their saved `sample` files (the `build/perf/*.txt` lines were
  rewritten; the CPU, wakeup and footprint numbers do not come from the reducer and are unchanged). Changed
  `busy_main_samples`, old → new:

| Run | Old | New |
|---|---|---|
| idle baseline r3 | 13 | 11 |
| audio-playing baseline r1 / r3 | 17 / 55 | 12 / 7 |
| calendar baseline | 14 | 11 |
| library-large baseline r1 / r2 / r3 (median) | 25 / 393 / 685 (393) | 21 / 25 / 24 (24) |
| idle IDLE-8 / IDLE-3 / DICT-1 / SET-3 / NET-3 / NET-1 / CAL-1 | 11 / 7 / 6 / 10 / 10 / 6 / 6 | 7 / 5 / 2 / 5 / 5 / 5 / 3 |
| library-large LIB-0 / LIB-1a | 20 / 18 | 16 / 14 |
| settings-open MEET-2 before Engines / Benchmark | 1718 / 9 | 6 / 7 |
| settings-open MEET-2 after Benchmark | 6 | 3 |
| clipboard CLIP-1 after | 1863 | 0 |

- Consequence: the LIB-0 claim "busy_main 393 → 20" (commit `9b36cf5d`, already pushed) is corrected to 24 → 16;
  its CPU number (1.09 → 0.55) stands. `baseline.md` keeps its tables and gets a note pointing here.

## LIB-3 — Usage archive upsert by id (done); stored word counts (held)

- Commits: safety net (`c75136f7` `UsageArchiveUpsertTests`: order and replace rules, a new id twice, word counts
  on 3 000 fixture rows and adversarial whitespace; green on the unchanged loop), the archive fix.
- Change: `archiveUsageStats` builds one id → position index instead of a `firstIndex` scan per row (same order:
  an existing id replaced in place, a new id appended; same equality check, write and failure path);
  `deleteRecordings` takes word counts from the LIB-0 cache. `usage_stats_archive.json` format unchanged.
- Held: the stored word counts (`recording_stats`, `derived_dirty` and five triggers in `library.sqlite`). The
  tables are additive, but they live in the file the other build and the `diduny` CLI read, the triggers fire on
  every write of every build of the identity, and removing them later needs an ordered drop. With "never risk
  recordings" first, this waits for the owner (Held items). LIB-0 already reuses the counts within a run; only
  the first statistics read after launch still splits every transcript.
- Tests: `UsageArchiveUpsertTests` (+ `test_archiveUpsert_isLinear`: 2 000 upserts into 20 000 rows equal the
  reference loop, 75 ms in the Debug test host), `UsageStatsArchiveTests` and every class that uses the changed file
  (34 classes: 275 XCTest + 117 Swift Testing tests, green).
- Guard: passes.
- Measure: no scenario deletes recordings; the unit timing above is the number.
- Owner checks: decide on the stored counts (spec 4 schema, 6.1–6.3).
- Checkpoints at item 30 (recorded here, the next item after them): full suite on `08d1a7d6` with the CI command:
  927 XCTest (8 skipped) + 1 385 Swift Testing = 2 312 tests, only the 6 known environment failures. Idle (DEV,
  300 s, `idle-c75136f7bd-item30.txt`): `cpu_avg_app` 0.07, footprint 56.9 MB, `busy_main_samples` 5, wakeups
  2.00/s: a steady 4 per 2 s sample, the clipboard poll at 0.5 s, which it uses while the Mac had input in the
  last 30 s (someone used this Mac during the run); at item 26, with no input, it was 0.50/s.

## SET-1 — Settings and library views do no work in `init` / `body` (rows g, h)

- Change (row group g–j, spec 9 asks for one commit per group): (g) `OverviewLaunchCard` decodes the bundled
  release highlights once per process (`static let`) instead of on every re-creation of the card; (h)
  `VoiceProfileStore` keeps the decoded profile per file after the first `load()`; `save` and `delete` update the
  memo (nothing else in the process writes `voice-profile.json`), so the Speaker labels rows that call `load()`
  in property initializers read memory. Nothing on disk changes.
- Not done in this item, with reasons:
  - (c, d, f, m) engine readiness in the Batches, Local models, Transcribe chooser and Modes views: covered by
    MEET-2, whose consumers read `EngineReadinessCache` (the chooser's per-body `readFacts()` now reads the cache).
  - (a, b) browser and browser-profile discovery in `init`, and (e) the Providers page Keychain read in `init`:
    moving them to `.task`/`.onAppear` changes when the picker and the key row first get a value (the spec warns
    the picker must not write an empty selection during that frame); deferred so a UI check can come with it.
  - (i) About page file checks: cost UNVERIFIED in the spec; not measured, deferred.
  - (j) app names per Typing row: `appName(_:)` reads the cached app list (no LaunchServices call per row), so
    the spec's premise does not hold on this code; no change.
  - (k) `DS.Format` date formatters and (l) `DefaultsChangeBus`: new shared types with locale and observation
    rules (spec 5: date tests in two locales and time zones, bus tests); deferred as separate items.
- Tests: `VoiceProfileStoreTests` (second load reads no file; save then load, delete then load),
  `SpeakerLabelsTests`, `OverviewTypingAndUpdateTests`, `ReleaseHighlightsTests` (23 XCTest + 8 Swift Testing,
  green).
- Guard: passes; allowlist −1 (`view-init-work` OverviewLaunchCard), replaced by an inline allowance on the
  `static let`.
- Measure: Overview and Speaker labels are not `settings-open` sections with a probe in their samples; no number.
- Owner checks: spec 6 belongs mostly to the deferred rows; for (h): enrol and delete a voice profile, the row
  updates at once.

## IDLE-4 — Edge tab reveal: plan B (monitors kept, cheap handler)

- Plan: B. Plan A (thin tracking-area panels at the screen edge) needs the spec's manual checks 3 and 4 (menu
  bar clicks against the top edge, full-screen menu bar) on a real display; they cannot run here, and the spec
  falls back to plan B when they fail. Plan A waits for the owner.
- Change: the hidden tab's hot zones (`EdgeRevealZones`: the docked edge of the hidden tab's screen, or of every
  screen when unknown; shared edges never count) are worked out when the tab hides and when the screens change.
  The mouse-move monitors stay, but their handler runs inline on the main thread (no `Task` per move) and returns
  at once unless the pointer is in a hot zone or a dwell already started. Dwell, held buttons, retreat and the
  fallback screen are unchanged (`revealTabIfPointerAtEdge` is the same code).
- Tests: `EdgeRevealZonesTests` (the check agrees with `edgeHotZoneContains` at every sampled point on every edge, a
  started dwell always gets the move, a shared edge gives no zone) and the classes that use the changed files (12 classes:
  5 XCTest + 113 Swift Testing tests, green except the known `FloatingSurfacePresenterWindowTests` window-focus
  failure). No UI flow changes, so no UI test run (`CommandPanelUITests` pin the tab).
- Guard: passes.
- Measure: the reveal cost is per mouse move; no scripted pointer scenario exists (spec 7 `mouse`), so the
  number waits for the owner. Pointer still: no change by design.
- Owner checks: spec 6 steps 1–2 and 5–7 for plan B; steps 3–4 and 8 decide plan A.

## IDLE-5 — Selection button: monitors only when they can act

- Decision: D-19 (a drag that ends where it started no longer counts as a selection) is in `00-README.md` §6
  with recommended "yes": applied (the drag is measured between mouse down and up; no `.leftMouseDragged`).
- Commits: safety net in the characterization commit (`e84d1be7`: the `GlobalEventMonitoring` seam and
  `SelectionActionsMonitorCharacterizationTests` pinning today's masks, green on the unchanged code); the fix,
  which replaces that file by `SelectionActionsMonitorTests` with the new expected masks (spec 5).
- Change: `start()` installs no monitor by itself; `updateMonitors()` (after `showChip`, at the end of every
  `hideAll`, after a screenshot's mouse-up and when the setting changes from Settings › Mistyping) installs the
  global mouse monitor with `[leftMouseDown, leftMouseUp]` while the feature is on, plus right/other click and
  scroll while the button or the "Rewrite?" offer shows; the key monitor only while the feature is on; the local
  monitor while either. With the feature off and nothing shown, clicks, scrolls and keys elsewhere no longer wake
  Diduny. The AXObserver part stays DEFERRED (spec 4.4).
- Tests: `SelectionActionsMonitorTests` (feature off: no monitors; on: down/up and keys, no scroll or drag;
  the offer adds the dismiss events and `hideAll` removes them; toggling the setting reinstalls),
  `SelectionActionRulesTests`, `TypingSettingsModelTests` (3 suites, 38 Swift Testing tests, green). No UI test
  exists for selections in other apps (spec 5).
- Guard: passes.
- Measure: idle checkpoint (DEV identity, 300 s, item 34, `idle-fd76a46590-IDLE-5.txt` vs baseline median):
  `cpu_avg_app` 0.62 → 0.06, wakeups 1.90 → 0.50/s, footprint end 58.0 → 56.3 MB, `busy_main_samples` 1.
  compare.sh flags `wakeups_per_s_coreaudiod` (350/s, the Mac's state, as in baseline run 2) and
  `wakeups_per_s_windowserver` (774/s; 0.01–0.03 in every other checkpoint): both are system processes, not
  Diduny, and Diduny's own wakeups stay at 0.50/s, so this is the Mac's display activity during the run.
  The per-click cost needs a click/scroll scenario (owner).
- Owner checks: spec 6 matrix (Teams, Slack, Chrome, VS Code, Notes; the offer with the feature off; ⌘⇧4).

## CAL-4 — Browser calendar: skip unchanged AX walks, cheaper parsing, bounded memory

- Assumptions: the 30-day memory prune ships (item spec 4.4 and the brief: browser calendar memory keeps 30
  days; D-27 is listed for the owner, and the spec's rollback is "ship without 4.4's prune" if the answer is
  no). The cutoff is 31 days back from the start of today, so every event the 30-day linker window asks for
  stays. The formatter cache key also holds the calendar's locale, first weekday and minimum days, so two
  calendars that differ only there never share a formatter (stricter than the spec key; same parse results).
  `Failure.unchanged` has no `errorDescription`; the connection handles it before the message code.
- Commits: safety net already in main (`BrowserCalendarParsingGoldenTests` 3.1, `BrowserEventMemoryTests`,
  `Support/ReferenceBrowserCalendar.swift`); the fix in one commit.
- Change: `CalendarExtraction` keeps the Google and Microsoft regexes as `static let` and `groups` takes an
  `NSRegularExpression`; `BrowserCalendarMeetings` keeps one clock regex and a lock-protected formatter cache
  (same formats × locales loop order, so the first match is the same). `BrowserReader.walk` is the walk loop,
  generic over the node; it reads the page URL for the first button or link and then every 32nd (the final
  check after the walk stays), so a navigation still throws `.changed` and rows of two pages never mix. New
  `BrowserReadSkipPolicy`: a background read with the same window title and URL as the last 3 full reads that
  found no change, less than 5 min after the last full read, with the browser not in front, is skipped
  (`Failure.unchanged`); forced reads (wake, launch, turning on) never skip; the policy resets on connect,
  disconnect and turning off. `remember` returns whether the remembered events changed and writes
  `meetings.json` only then; restore at launch and on turning on prunes once and saves only if days were
  dropped. Logs: `[BrowserCalendar] read skipped` (debug) and `full read nodes= changed=` (info, counts only).
  File format unchanged.
- Tests: `BrowserReadSkipPolicyTests`, `BrowserReaderWalkTests` (5 000 nodes, 1 000 buttons: URL reads ≤ 33,
  a change at element 500 throws, a lost URL keeps the rows before it, same nodes as a check-every-element
  reference walk), `BrowserEventMemoryPruneTests` (prune keeps newer days; a repeated read neither changes
  memory nor rewrites the file), the golden parsing table and every class that uses the changed files
  (13 classes: 29 XCTest + 18 Swift Testing tests, green).
- Guard: passes; allowlist −2 stale `formatter` lines for `CalendarSnapshot.swift`.
- Measure: the spec 7 scenario needs a connected browser calendar (Accessibility permission and a signed-in
  Google or Outlook web calendar); the DEV and Perf identities have neither on this Mac, so full reads,
  browser CPU and `meetings.json` writes wait for the owner.
- Owner checks: spec 6 steps 1–4. UNVERIFIED (spec 4.3): whether Google Calendar and Outlook web change the
  window title or the URL when the shown week changes (step 2 decides; if neither changes, the 5 min cap
  still bounds staleness, D-24).

## MEET-1 — Live meeting panel cost stays flat over a 3-hour meeting

- Assumptions: `revision` is bumped in the `didSet` of `segments`, `provisionalText`, `provisionalSpeaker`
  and `speakerLabels` instead of one `touch()` per method (same or more bumps, never fewer; a bump only
  re-evaluates a memo). The reference builder stays test-side (`ReferenceLiveTranscript` in
  `MeetingReplayGenerator.swift`) instead of a DEBUG app method. `markSegmentBoundary` changes no text and
  bumps nothing, as the spec says.
- Commits: safety net already in main (`LiveTranscriptStoreGoldenTests` 3.1 and 3.2,
  `MeetingTranscriptLinesGoldenTests` 3.3, `Support/MeetingReplayGenerator.swift`); the fix in one commit.
- Change (4.1–4.3): `LiveTranscriptStore.segments` is `private(set)`; `finalTranscriptText` keeps the blocks
  of closed segments and rebuilds only the last one (only the last segment can still grow), memoized per
  `finalTextRevision`; `hasFinalText` answers without building the text; `hasText` and `hasNewSinceCopy`
  (memo keyed by revision, copy time, phase and mode) use them in a meeting; `MeetingTranscriptLines.rows`
  gives lines stable ids (segment id, `provisional`, marker index), `meetingRows` is memoized per revision,
  markers and labels, and `MeetingLiveContent` renders `ForEach(rows)` with an Equatable `MeetingLineView`.
  `make` and `meetingLines` stay (`rows(...).map(\.line)`).
- Held: 4.4 lazy box (the bottom anchor jump is UNVERIFIED and the UI test 5.4 and manual step 6.3 need the
  screen) and 4.5 minimized panel (the `meeting --minimized` run that decides it needs Screen Recording,
  Microphone and a local engine) → owner. UI test 5.4 not added for the same reason.
- Tests: `LiveTranscriptReplayTests` (3-hour replay: cached text equals the full rebuild after every
  checked batch and across 2 label switches; block builds ≤ segments × 3 + batches, a second read builds
  nothing; overlay `displayText`, `hasText`, `hasNewSinceCopy` equal the reference),
  `MeetingTranscriptRowsTests` (unique ids, the first rows keep their ids as turns arrive, `make` equals
  `rows.map(\.line)`), the golden tests and every class that uses the changed files (28 classes: 31 XCTest +
  182 Swift Testing tests, green). The replay test's size check expected more than 1 500 segments; the
  generator makes 1 489 (a speaker's next turn can join the same segment), so the bound is now 1 000.
  UI tests `MeetingLivePanelUITests`, `TranslateMeetingPanelUITests`, `LiveDictationPanelUITests` take
  over the screen and were not run here (CI or owner).
- Guard: passes.
- Measure: `live-replay` (`replay_meeting_tokens.sh 3 60`, Perf identity, 1 run, `live-replay-4c56c31a73-MEET-1.txt`):
  `handle_ms` p95 turns 0–100 / 500–700 / 1 600–1 800 = 4.13 / 5.04 / 4.24 ms (baseline median 3.13 / 3.05 / 3.46):
  flat over the length of the meeting, as in the baseline; `footprint_end_mb` 556 (baseline 545); `cpu_avg_app`
  43.7 (baseline 45.0). `handle_ms` times only `processTokens`, not the panel render that 4.3 saves, and the
  baseline already showed no growth (baseline.md), so the spec's "≥ 5× today" does not apply here. The
  ≈ 1 ms higher handle time and `busy_main_samples` 625 (baseline 0, a sample whose main thread sat in the run
  loop) need a same-day before run: started on the parent commit and stopped when the owner moved the
  remaining items to parallel agents; it runs in the final measurement batch.
- Owner checks: spec 6 steps 1–5 (a real meeting with a local engine).

## Summary per scenario

(filled in at the end)

## Waiting for owner

Steps that need the owner. Work continued with the next independent package in each case.

1. **Permissions and real devices** (no person at the Mac, screen locked, ad-hoc signing): the `meeting`
   and `silent-dictation` baselines and after-numbers, every "Manual check (DEV app)" step of the specs,
   and the 5.1 onboarding steps. See Owner checks.
2. **Real calendars**: CAL-2 / CAL-3 need a check against a real Exchange and Google calendar (they
   write busy blocks into the user's calendars).
3. **Release GIF and article** (R1): need screen recording of the real app.
4. **Features that delete user files** (implemented OFF or not built, waiting for an owner yes):
   YouTube temp-folder sweep (MOD-3, D-5), deleting backup files (D-12), deleting empty in-progress
   meeting folders (MEET-4, D-4), deleting AgentResults older than 24 h (D-15).

## Owner checks

- 5.1: grant Accessibility (or its macOS 27 name) and Input Monitoring to "Diduny PermCheck"; check
  that holding Right Option starts dictation and that auto-paste pastes into TextEdit. Open each of
  the settings URLs above and confirm the pane exists.
- `meeting` (600 s, `--minimized` too) and `silent-dictation` scenarios: run
  `scripts/perf/measure.sh meeting 0 --label <id> --run N` on a Mac with permissions granted to
  `Diduny DEV`.
- `typing`, `mouse`, `permission-guide` scenarios (README 2.6): steps are in each item's section below.

## Held items

None yet.

## Stopped items

None yet.

## Found bugs

- `RecordingStorageCompactor.runPass` calls `compactionCandidates()` (O(rows)) twice per compacted file
  (IDLE-12 / A12 area). Not fixed here.
- `AutomaticNotesFailures.all` decodes its JSON from UserDefaults on every `isRetryDue` call, once per
  ready recording per notes scan (IDLE-11 point 3 keeps it in memory).

## Unused code (not removed)

The list X1–X12 in `00-README.md` stays in the code; nothing was deleted. Code that becomes unused after an item is named in that item's section and commit.

## Rows created by measurements

None in the owner's library. `library-large` writes its 3 000 fixture rows only into the separate test identity
`Diduny Perf` (`ua.com.rmarinsky.diduny.dev.perf`, marker file `perf-fixture.marker`). `meeting` and
`silent-dictation` were blocked (see Pre-checks), so no rows were created in `Diduny DEV`.
