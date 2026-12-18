# Perf spec 01 — App at rest (idle CPU)

Implementation and verification spec. Another machine implements it from this file alone.
Repo: `diduny/wt/diduny-calendar-dedup` (branch `fix/calendar-duplicate-invites`). Paths are relative
to the repo root. Line numbers are from this branch on 2026-12-17; re-check them before editing.

Sources read: `final-plan.md` (P00–P29), designs A–E, Apple research 1–3, and the app code for every
item. Where Apple research and a design disagree, the research wins (it was tested on macOS 27.3).
Claims I could not prove in code or in an Apple source are marked **UNVERIFIED**.

## Index

| ID | Item | Decision | Final-plan package | Risk | Idle wakeups saved (from timer rates, not measured) |
|---|---|---|---|---|---|
| IDLE-1 | Call detection: 1 s CoreAudio poll → HAL property listeners + 30 s safety poll | Do | P05 (A1) | medium | ~1/s, plus 3 HAL IPC calls per audio process per second in `coreaudiod` |
| IDLE-2 | Call detection: window list read every 1 s while a supported app has audio → only after a trigger | Do (with IDLE-1, same PR) | P05 (A2) | low-medium | 1 `SCShareableContent` + 1 `CGWindowListCopyWindowInfo` per second while e.g. music plays in a browser |
| IDLE-3 | Clipboard poll 0.35 s → 2 s after 30 s without user input | Do | P03 (D13) | low | ~2.3/s (2.86/s → 0.5/s) |
| IDLE-4 | Edge tab: global `mouseMoved` monitor → edge strip panel with `NSTrackingArea` | Do, with plan B | P03 (D10, upgraded) | medium | 1 main-thread wakeup + 1 `Task` per mouse move system-wide while the tab is hidden |
| IDLE-5 | Selection button monitors always installed → only when enabled / visible | Do (monitor part). **AXObserver part DEFERRED** | P26 (D6, D11) | medium | per mouse click/drag/scroll/key event system-wide when the feature is off |
| IDLE-6 | Keyboard monitors → one listen-only `CGEventTap` | **DEFERRED** (reason in the item) | none | high | 0 at idle (keys only arrive while typing) |
| IDLE-7 | `vocabulary_evidence.json` written per typed word → in memory, write ≤ every 30 s | Do; defines SC1 | P17 (C1) | low | not idle; 1 atomic file write per typed word while typing |
| IDLE-8 | `agent_status.json` built every 2 s → on change only | Do | P02 (C13) | low | 0.5/s |
| IDLE-9 | Browser-calendar 2 s timer always runs → only while enabled and connected | Do | P07 (EC7, narrowed) | low | 0.5/s for every user without a browser calendar |
| IDLE-10 | `AgentSettingsSync` reacts to every UserDefaults change → KVO on its keys | Do | P02 (C11) | low | 1 file read + JSON build per any defaults write (e.g. every selection-button show) |
| IDLE-11 | Auto-notes 60 s library scan → events + one-shot timers | Do | P19 (C4) — supersedes P19's gate | medium | 1/60 s + a whole-library scan each minute |
| IDLE-12 | Compaction 15 min timer and deletion 300 s timer → `NSBackgroundActivityScheduler`; deletion only while pending | Do (small) | P16 (A12 neighbour), C15 (was deferred in the plan) | low | 1/300 s + 1/900 s |

Idle wakeups from these sources today (code facts, default settings, no window open): call
monitor 1/s + clipboard 2.86/s + agent status 0.5/s + browser calendar 0.5/s + notes 1/60 s +
compaction 1/900 s + deletion 1/300 s ≈ **4.9 wakeups/s**. After this spec: 30 s safety poll
(0.033/s) + clipboard idle tick (0.5/s) ≈ **0.55 wakeups/s**. App Nap may already stretch some of
these timers (**UNVERIFIED**); the P00 baseline gives the real numbers.

## Shared components defined here

| ID | Type | File | Used by |
|---|---|---|---|
| SC1 | `DebouncedFileWriter` (+ `TerminationGuard`) | `Diduny/Core/Utilities/DebouncedFileWriter.swift` | IDLE-7; later notes (C8) and transcription batches (C14, final-plan S4/S5) |
| SC2 | `MeetingAudioActivitySource`, `CoreAudioProcessActivityObserver`, `AudioHALListening` | `Diduny/Core/Services/CoreAudioProcessActivityObserver.swift` | IDLE-1 |
| SC3 | `EdgeRevealSensor`, `EdgeRevealStripPanel`, `EdgeRevealStrip.frame(...)` | `Diduny/Features/EdgeCommandPanel/EdgeRevealSensor.swift` | IDLE-4 |
| SC4 | `GlobalEventMonitoring` (+ `NSEventMonitoring`) | `Diduny/Core/Services/GlobalEventMonitoring.swift` | IDLE-5 (IDLE-4 plan B may use it) |
| SC5 | `BackgroundActivityScheduling` (+ `SystemBackgroundActivityScheduler`) | `Diduny/Core/Utilities/BackgroundActivityScheduling.swift` | IDLE-12 |

Existing types reused (do not duplicate):
- `DelayScheduler`, `ScheduledWork`, `TaskDelayScheduler` (`Diduny/Core/Services/ShortcutPressTracker.swift:19-51`) for one-shot timers; test double `ManualScheduler` (`DidunyTests/Support/ShortcutTestDoubles.swift:21`).
- `IsolatedSettings` (`DidunyTests/Support/ShortcutTestDoubles.swift:177`) for a private `UserDefaults` suite in tests.

## Common rules for every item

**Tests.** One class:
```bash
./scripts/generate_project.sh   # or: xcodegen generate --quiet
xcodebuild test -project Diduny.xcodeproj -derivedDataPath build/DerivedData \
  -scheme "Diduny DEV" -destination "platform=macOS,arch=arm64" \
  DEV_APP_NAME="Diduny Tests" DEV_BUNDLE_ID=ua.com.rmarinsky.diduny.dev.testing \
  CODE_SIGN_IDENTITY=- CODE_SIGN_STYLE=Manual DEVELOPMENT_TEAM= ONLY_ACTIVE_ARCH=YES \
  SKIP_REMOTE_MEDIA_RUNTIME=YES \
  -only-testing:DidunyTests/<ClassOrSuite>
```
Swift Testing suites (`@Test`) are selected the same way (`-only-testing:DidunyTests/VocabularyLearningTests`).
Full run: the same command without `-only-testing` (this is `.github/workflows/test.yml` "Run unit tests").

**Order inside each item:** write the "Safety net" tests first, run them on today's code, they must
pass; commit them; then change the code; then add the "Tests for the fix".

**No real system APIs in unit tests:** no real CoreAudio listener, NSEvent global monitor, CGEventTap,
EventKit, `NSBackgroundActivityScheduler`, Timer of the shared singletons. Inject protocols or closures.
Tests may use temp directories and `IsolatedSettings`.

**Measurement.** `scripts/perf/measure.sh <scenario> <seconds> [--fs]` comes from P00 and does not exist on
this branch yet. Scenarios used here: `idle`, `audio-playing`, `meeting`, `silent-dictation`,
`library-large` (final-plan names: `idle`, `audio`, `meeting`, `dictation-silent`, `library`). Metrics:
idle wakeups/s, average %CPU of `Diduny DEV`, `coreaudiod`, `WindowServer`, main-thread samples by
Diduny symbol, file writes per file (`--fs`). If P00 has not landed, use:
```bash
PID=$(pgrep -x "Diduny DEV")
top -l 3 -s 20 -pid $PID -stats pid,command,cpu,idlew      # idle wakeups and CPU
top -l 3 -s 20 -stats pid,command,cpu | grep -E "coreaudiod|WindowServer"
sample $PID 10 -file /tmp/diduny.sample.txt                  # then grep the symbol
sudo fs_usage -w -f filesys $PID | grep <file name>          # file writes
```
Record before/after numbers in the commit message (final-plan rule).

**Logging.** `Log.<category>` only. File names, text and device names stay private; counts, ids, states `privacy: .public`.

**Release.** The PR that carries these items needs `release:patch` and the release-highlights/GIF steps
of `CLAUDE.md`; nothing in this spec is user-visible as a feature, except the documented timing
differences.

---

## IDLE-1 — Call detection: CoreAudio listeners instead of a 1 s poll

### 1. Problem
`MeetingJoinMonitor.start` (`Diduny/Core/Services/MeetingJoinMonitor.swift:115-130`) runs
`while !Task.isCancelled { await pollOnce(); try await sleep(1) }` for the whole app life when
"meeting suggestions" are on. Each `pollOnce` → `captureSignals()` (`:191-207`) →
`readCoreAudioActivity()` (`:209-248`): reads `kAudioHardwarePropertyProcessObjectList`, then for
**every** audio process 3 HAL reads (`BundleID`, `IsRunningInput`, `IsRunningOutput`). Each read is a
mach round trip to `coreaudiod`. Design A saw it in a live sample (129 of ~1588 samples) with
`coreaudiod` near 10 % CPU (audit number, not re-measured).

### 2. Behaviour that must not change
- `ingest(_:at:)` (`:461-502`) unchanged: candidate needs two valid scans ≥ 1 s apart; `.prompted`
  ends 30 s after the last valid scan; a different client does not keep a session alive; frontmost
  call window, then duplex, then `MeetingClient.allCases` order (`preferredSignal`, `:504-518`).
- `start` is a no-op when `SettingsStorage.shared.meetingSuggestionsEnabled` is false or already
  started (`:116`). `stop()` (`:138-148`) leaves nothing installed: no task, no workspace observer, and
  after this change no CoreAudio listener; it resets state to `.idle` and bumps `scanGeneration` so a
  late snapshot is ignored (`:150-159`).
- `isCallActive` (`:133-136`) — read by `AppDelegate+SilenceAutoStop.swift:70` and
  `AppDelegate+Calendar.swift:55`.
- Callers: `AppDelegate.swift:221` (lazy `MeetingJoinMonitor()`), `:535`/`:541`/`:544-553`
  (`updateMeetingJoinMonitoring` on launch and on `.meetingSuggestionsEnabledChanged`, `:472`), `:990`
  (`stop()` in `applicationWillTerminate`). Events go to `handleMeetingPresenceEvent` (`AppDelegate.swift:554-566`):
  `.joined` → `CalendarConnection.acknowledgeMeetingsInProgress`, reminder dismissed,
  `closeStopOfferAfterRejoin`, `EdgeCommandPanelController.showMeetingSuggestion` unless recording;
  `.ended` → `dismissMeetingSuggestion`, `offerStopAfterCallEnded`.
- Workspace triggers stay: launch/activate/terminate of a supported app causes a scan (`:161-181`).
- Fallback when `kAudioHardwarePropertyProcessObjectList` is missing (`:216-227`): signals from the
  default input device's `IsRunningSomewhere` (`isSystemInputActive`, `:301-323`) and a call window.
- Static API used by tests: `signals(audio:windows:supportsProcessActivity:systemInputActive:)`,
  `frontmostCallWindowID(callWindowIDs:orderedWindowIDs:)`.
- No TCC prompt: HAL reads/listeners need no permission (Apple research Q1, tested on 27.3); window reads
  still require `CGPreflightScreenCaptureAccess()` (`:326`).
- Join prompt latency after a call really starts: today ≤ ~2 s (1 s poll + 1 s dwell); must stay ≤ ~2 s
  when a listener fires (see accepted difference in IDLE-2 for the no-event case).

### 3. Safety net BEFORE the change
Existing: `DidunyTests/MeetingJoinMonitorTests.swift` — 16 tests (`:6`–`:479`), incl.
`test_startedMonitorUsesInjectedClockAndSleepToEmitOneJoin` (asserts `pollCount == 2`, one `.joined`),
`test_restartIgnoresSnapshotStartedBeforeStop`, `test_disabledMonitorDoesNotPollOrEmitEvents`,
`test_sessionEndsAfterThirtySecondsWithoutSignal_andNextMeetingCanJoin`, `test_shortSignalFlapDoesNotJoin`.

Add first (pass on today's code), in `MeetingJoinMonitorTests.swift`:
- `test_promptedSessionStaysAliveWhileScansSeeTheCall` — drive `start` with injected `snapshot`
  (always one valid Zoom signal), `now` = fake clock advanced by the injected `sleep(seconds)`;
  run 40 fake seconds; assert exactly one `.joined` and no `.ended`; `isCallActive == true`.
- `test_endedFiresThirtySecondsAfterLastValidScan` — snapshot valid for fake t 0…10, then `[]`;
  assert `.ended` arrives at the first scan with `now - 10 >= 30` and not before.
  Both tests use only the injected `sleep`; on today's code the loop scans every 1 fake second.

### 4. Implementation
1. **New file** `Diduny/Core/Services/CoreAudioProcessActivityObserver.swift` (SC2):
   ```swift
   /// Something changed in who plays or records audio. Calls are coalesced.
   protocol MeetingAudioActivitySource: AnyObject {
       /// `onChange` runs on the main queue, at most once per `debounce` window.
       func start(onChange: @escaping @MainActor () -> Void)
       func stop()   // removes every listener; idempotent
   }

   /// Thin seam over the HAL so the bookkeeping is unit-testable. Live type calls CoreAudio.
   protocol AudioHALListening: AnyObject {
       func hasProperty(_ object: AudioObjectID, _ address: AudioObjectPropertyAddress) -> Bool
       func objectIDs(of object: AudioObjectID, _ address: AudioObjectPropertyAddress) -> [AudioObjectID]?
       func bundleID(ofProcess object: AudioObjectID) -> String?
       func addListener(_ object: AudioObjectID, _ address: AudioObjectPropertyAddress,
                        _ queue: DispatchQueue, _ block: @escaping AudioObjectPropertyListenerBlock) -> OSStatus
       func removeListener(_ object: AudioObjectID, _ address: AudioObjectPropertyAddress,
                           _ queue: DispatchQueue, _ block: @escaping AudioObjectPropertyListenerBlock) -> OSStatus
   }
   final class LiveAudioHAL: AudioHALListening { /* AudioObjectHasProperty, AudioObjectGetPropertyData,
       AudioObjectAddPropertyListenerBlock, AudioObjectRemovePropertyListenerBlock */ }

   final class CoreAudioProcessActivityObserver: MeetingAudioActivitySource {
       init(hal: AudioHALListening = LiveAudioHAL(),
            queue: DispatchQueue = DispatchQueue(label: "ua.com.rmarinsky.diduny.meeting-audio-activity"),
            debounce: TimeInterval = 0.25,
            isSupportedProcess: @escaping (String) -> Bool = MeetingJoinMonitor.isSupportedApplicationBundle)
   }
   ```
   Listeners (all via `AudioObjectAddPropertyListenerBlock` on the private serial `queue`; keep each
   registered `(object, address, block)` in a dictionary so `removeListener` gets the same block):
   - System object (`kAudioObjectSystemObject`):
     `kAudioHardwarePropertyProcessObjectList` (if `hasProperty`), `kAudioHardwarePropertyDevices`,
     `kAudioHardwarePropertyDefaultInputDevice`, `kAudioHardwarePropertyServiceRestarted`.
   - Every device in `kAudioHardwarePropertyDevices`: `kAudioDevicePropertyDeviceIsRunningSomewhere`,
     scope `kAudioObjectPropertyScopeGlobal` (**UNVERIFIED** which scope fires; the research table says
     the device property fires; the app reads it with scope Input at `:318-321`. Verify with the probe in
     section 6 and register the scope that fires).
   - Every process object whose bundle ID passes `isSupportedProcess` (read once per new object):
     `kAudioProcessPropertyIsRunning` (global), `kAudioProcessPropertyDevices` scope Input, and scope
     Output (**UNVERIFIED** that the Output scope fires; harmless if it never does). **Do not** register
     `kAudioProcessPropertyIsRunningInput/Output`: they never fire (research Q1, tested 27.3; forum 770348).
   - On `ProcessObjectList` change: diff the list; add listeners to new supported processes, remove from
     gone ones; objects whose bundle ID is still nil are retried on the next list change.
   - On `Devices` change: same diff for device listeners. On `ServiceRestarted`: remove all, add all.
   - Every listener callback (and every list change) → `scheduleChange()`: cancel the pending
     `DispatchWorkItem`, schedule a new one `debounce` later on `queue`, which does
     `DispatchQueue.main.async { onChange() }`. HAL sends 2 notifications per list change (research), so
     the debounce is required.
   - When `ProcessObjectList` is missing (`hasProperty` false): only system `Devices` + `DefaultInputDevice`
     + device `IsRunningSomewhere` listeners (matches today's fallback scan).
   - `stop()`: `queue.sync { remove every listener; cancel pending work }`. Ignore callbacks that arrive
     after stop (generation counter checked in the block). **UNVERIFIED**: whether
     `AudioObjectRemovePropertyListenerBlock` called on the listener's own queue can wait on itself;
     section 6 has a stress check.
2. `MeetingJoinMonitor`:
   - Make `isSupportedApplicationBundle` `nonisolated static` with internal access (drop `private`, `:524`).
   - `init(snapshot:now:sleep:activity: MeetingAudioActivitySource = CoreAudioProcessActivityObserver())`.
     Constructing the observer must not register anything (only `start` does).
   - Add `private var wakeRequested = false`, `private var waitTask: Task<Void, Error>?`.
   - `start`: after `installWorkspaceObservers()`, call `activity.start { [weak self] in self?.wake() }`.
     Loop becomes:
     ```swift
     pollingTask = Task { [weak self] in
         guard let self else { return }
         while !Task.isCancelled {
             await pollOnce()
             guard await waitForNextScan(Self.scanInterval(isDeciding: isDeciding)) else { return }
         }
     }
     ```
     `nonisolated static func scanInterval(isDeciding: Bool) -> TimeInterval { isDeciding ? 1 : 30 }`;
     `isDeciding` = state is `.candidate` or `.prompted` (exactly today's 1 s cadence while a call is
     being decided or is on; 30 s safety poll in `.idle`/`.ended`, final-plan O1).
   - `waitForNextScan(_:)`: if `wakeRequested` → clear, return true. Else start
     `waitTask = Task { try await self.sleep(seconds) }`; `await` it; on success return true; on throw
     return true only if `wakeRequested` was set by `wake()` (clear it), else false (keeps the current
     "injected sleep throws → loop ends" contract the tests rely on).
   - `func wake()` (`@MainActor`): `guard pollingTask != nil`; `wakeRequested = true`; `waitTask?.cancel()`.
   - Workspace observers (`:174-177`): replace `await self?.pollOnce()` with `self?.wake()`, so the loop
     scans and then re-evaluates the interval (a scan outside the loop could move `.idle` → `.candidate`
     while the loop sleeps 30 s).
   - `stop()`: also `activity.stop()`, `waitTask?.cancel()`, `wakeRequested = false`.
3. No settings change. `meetingSuggestionsEnabled` gates everything as today.
4. Minimum macOS: `kAudioHardwarePropertyProcessObjectList` and `kAudioProcessProperty*` have no
   availability macro; treated as macOS 14.0+ (research Q1, 3P source). The existing `hasProperty`
   fallback covers a system without them. `AudioObjectAddPropertyListenerBlock`: macOS 10.7+.

### 5. Tests for the fix
In `MeetingJoinMonitorTests.swift` (fake `FakeActivitySource: MeetingAudioActivitySource` with a
`fire()` method and start/stop counters; fake clock moved by the injected `sleep`):
- `test_noEventsMeansOneScanPerThirtySecondsWhileIdle` — snapshot returns `[]`; run 60 fake seconds;
  `snapshotCount <= 3` (t 0, 30, 60). Today: 61.
- `test_activityEventScansImmediatelyAndThenDecidesAtOneSecond` — idle, `fire()` once while the loop
  waits 30 s; snapshot then returns a valid Zoom signal; assert a scan happens without advancing 30 s,
  state goes candidate, next wait is 1 s, `.joined` at fake t+1.
- `test_endedStillFiresThirtySecondsAfterLastValidScan` — same as the safety-net test, now with the fake
  source (the 1 s cadence in `.prompted` must give the same instant).
- `test_stopStopsTheActivitySource` — `start` then `stop` → `activity.stopCount == 1`; `fire()` after
  stop causes no scan.
- `test_disabledMonitorDoesNotStartTheActivitySource` — setting off → `startCount == 0`.
- Existing `test_startedMonitorUsesInjectedClockAndSleepToEmitOneJoin` and
  `test_restartIgnoresSnapshotStartedBeforeStop` must stay green; **edit** them only to pass
  `activity: FakeActivitySource()` (otherwise they would register real CoreAudio listeners). Their
  assertions do not change.

New `DidunyTests/CoreAudioProcessActivityObserverTests.swift` with `FakeHAL: AudioHALListening`
(in-memory objects, properties, and a list of registered listeners; `emit(object, selector)` calls the
stored block):
- `addsListenersOnlyForSupportedProcesses` — processes `us.zoom.xos`, `com.spotify.client` → listeners
  only on the Zoom object (IsRunning + Devices/Input + Devices/Output).
- `processListChangeAddsNewAndRemovesGone` — remove Zoom, add `com.google.Chrome.helper` → Zoom
  listeners removed with the same blocks, Chrome helper listeners added.
- `twoNotificationsWithinDebounceCallOnChangeOnce` — use `debounce: 0.05`, emit twice, wait 0.2 s
  (XCTest expectation), `onChange` count == 1.
- `stopRemovesEveryListener` — adds == removes; a block called after stop does not call `onChange`.
- `withoutProcessListUsesDeviceListenersOnly` — `hasProperty(ProcessObjectList) == false` → only
  system Devices/DefaultInput + device IsRunningSomewhere.
- `serviceRestartReRegistersEverything`.
No UI test: no surface changes.

### 6. Manual check (DEV app)
Prereq: Settings → Meetings → meeting suggestions on; Screen Recording granted (for window titles).
1. Probe first (once, to settle the two UNVERIFIED scopes): add a temporary DEBUG log line in the
   observer callback with the selector and scope (`privacy: .public`); run `log stream --predicate
   'subsystem == "ua.com.rmarinsky.diduny" AND eventMessage CONTAINS "[MeetingAudio]"'`; start/stop
   audio in Chrome (YouTube), start/stop the mic in FaceTime/Zoom; note which listeners fire; keep only
   the useful registrations; remove the log line or keep it at `.debug`.
2. Quit all call apps. `measure.sh idle 120` → Diduny samples show no `readCoreAudioActivity` except
   ≤ 1 per 30 s.
3. Join a Zoom test meeting (zoom.us/test). Expected: the meeting suggestion appears within ~2 s of
   joining, as before. Leave: "call ended" stop-offer logic unchanged (only seen while recording).
4. Google Meet in Chrome (meet.new): suggestion within ~2 s of the mic starting.
5. Stress: open and quit Music, Chrome with audio, FaceTime 20 times quickly; app does not hang
   (watch for beachball; `sample` shows no thread blocked in `AudioObjectRemovePropertyListenerBlock`).
6. Bluetooth headset as input (AirPods): join Zoom; suggestion still appears (the per-process path covers
   the reported `IsRunningSomewhere` gap for Bluetooth, research Q1).
7. Turn suggestions off in Settings: `sample` shows no CoreAudio listener callbacks; on again works.

### 7. Measurement
- `idle 300` (suggestions on): Diduny wakeups/s down by ~1; `coreaudiod` %CPU down (expect most of the
  share attributed to Diduny's HAL reads to disappear; audit saw ~10 %, **estimate**).
- `audio-playing 300` (YouTube in Chrome, no call): Diduny %CPU and `WindowServer` %CPU down (IDLE-2).
- `meeting 300` (in a Zoom call): no change expected (1 s cadence kept while `.prompted`).

### 8. Done when
- [ ] Safety-net tests pass on old code and new code.
- [ ] New tests pass; full suite green.
- [ ] Probe done; registered scopes are the ones that fire; UNVERIFIED notes updated in code comments.
- [ ] Manual steps 2–7 pass on macOS 14 **and** the current macOS (27.x) if a 14 machine is available; if not, say so in the PR.
- [ ] `idle` and `audio-playing` numbers before/after in the commit message.

### 9. Risk and rollback
Medium: a missed listener event delays a join prompt by up to 30 s (safety poll). Rollback: revert the
commit; or as a hot fix set `scanInterval(isDeciding: false)` to 1 (old behaviour with listeners still
present but harmless).

---

## IDLE-2 — Call detection reads windows only after a trigger

### 1. Problem
`captureSignals()` (`MeetingJoinMonitor.swift:191-207`) calls `readMeetingWindows()` (`:325-364`) on every
scan in which any supported app (all browsers, Slack, Zoom, Teams, Webex, FaceTime) has audio in or out:
a fresh `SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)` plus
`CGWindowListCopyWindowInfo` (`:374-382`). With music in a browser that is one window-server fetch per
second for hours. The audio gate itself is already there (`:193-199`); the cost comes from the 1 s cadence.

### 2. Behaviour that must not change
- Window reads still happen only when an audio candidate exists (`:193-199`) and only with Screen
  Recording granted (`:326`).
- Browser calls need a call window (`MeetingSignal.isValid`, `:51-59`); native clients are valid with
  in+out audio and no window.
- Frontmost-window preference (`frontmostCallWindowID`, `:366-372`, `preferredSignal`).
- Window titles are matched exactly as today (`isCallWindow`, `browserMeetingClient`, `isNativeCallWindow`).
- `ShareableContentCache` (meeting start path) is not touched.
- **Accepted difference (needs Roman's OK, see open questions):** with audio already running in a browser
  and no audio change, a tab whose title turns into a meeting title is found at the next trigger
  (workspace activation of a supported app, any audio change, or the 30 s safety poll) instead of within
  1 s. Joining a call starts the microphone, which is an audio trigger, so the normal join is not delayed.

### 3. Safety net BEFORE the change
Existing: `test_browserRequiresMeetingWindowAndAudioActivity`, `test_meetingClientMappingUsesEverySupportedBrowserFamily`,
`test_systemWithoutProcessSelectorsRequiresCallWindowAndActiveSystemInput`, `test_multipleCandidatesPreferFrontmostCallWindow`.
Add first — a pure refactor with no behaviour change, then the test:
- Extract `nonisolated static func captureSignals(readAudio: () -> CoreAudioScan, readWindows: () async -> [MeetingWindowSnapshot]) async -> [MeetingSignal]`
  from `:191-207` (make `CoreAudioScan` internal). The default `snapshot` closure calls it with the real readers.
- `test_windowsAreReadOnlyWhenASupportedAppHasAudio` — audio `[spotify output]` → `readWindows` called
  0 times; audio `[chrome output]` → 1 time; fallback `supportsProcessActivity: false, systemInputActive: false` → 0.

### 4. Implementation
Nothing beyond IDLE-1: with the event-driven loop, `.idle` scans (and therefore window reads) happen only
on an audio event, a workspace event, or the 30 s safety poll. While `.candidate`/`.prompted` the 1 s
scans keep reading windows (needed for the dwell and the 30 s end rule; bounded by call length).
Not done (kept out to stay minimal): skipping the window read for native duplex clients (it would change
`isFrontmostCallWindow` ordering), and using `ShareableContentCache` (different `onScreenWindowsOnly`).

### 5. Tests for the fix
- `test_constantBrowserAudioWithoutCallWindowReadsWindowsOnlyOnTriggers` — monitor built with
  `snapshot: { await MeetingJoinMonitor.captureSignals(readAudio: { chromeOutput }, readWindows: countingReader) }`
  and the fake activity source; 120 fake seconds without events → `windowReads <= 5` (t 0, 30, 60, 90,
  120; today 121); one `fire()` → +1.
No UI test.

### 6. Manual check
1. Play a YouTube video in Chrome, suggestions on, no call. `sample` for 60 s: `readMeetingWindows`
   frames appear ≤ 3 times (today ~60).
2. While the video plays, open meet.new in another tab and join: suggestion appears within ~2 s of the
   mic starting.
3. Same with Safari (WebKit audio process `com.apple.WebKit.*` is mapped to Safari, `:537`).

### 7. Measurement
`audio-playing 300`: `WindowServer` %CPU and Diduny %CPU down; expect window reads from ~300 to ≤ 11.

### 8. Done when
- [ ] Refactor commit with the safety-net test passes before the IDLE-1 change.
- [ ] New test passes; manual 1–3 pass; numbers in the commit.
- [ ] Roman confirmed the accepted difference (or the 5 s alternative in the open questions is applied).

### 9. Risk and rollback
Low-medium (up to 30 s later detection in the rare "title changes, audio constant" case). Rollback with IDLE-1.

---

## IDLE-3 — Clipboard history: slower poll when the user is away

### 1. Problem
`ClipboardHistoryService` (`Diduny/Features/Clipboard/ClipboardHistoryService.swift`) polls
`NSPasteboard.changeCount` every `pollInterval = 0.35` s (`:60`, timer `:164-169`, tolerance 0.1) whenever
"Keep the clipboard for" is not Never. Each tick also reads `settings.clipboardRetention` from
UserDefaults (`:182`). macOS has no pasteboard change notification (research Q2, 27.3 SDK header), so
polling stays; only the rate can change. Polling only while history is on is **already true**:
`retentionChanged()` stops the timer for `.never` (`:152-156`).

### 2. Behaviour that must not change
- Every copy the user makes is recorded, one entry per copy; same copy twice in a row is one entry.
- Skip rules: `skippedTypes` (`:64-69`), password managers frontmost (`:72-88`, `clipboardSkipPasswordManagers`),
  blank text, Keep screenshots off.
- What is on the pasteboard at start is not recorded (`retentionChanged` sets `lastChangeCount`, `:158`).
- Diduny's own writes are not recorded: `suspend()/resume()/withoutCapture` (`:224-239`); callers
  `AppDelegate+Hotkeys.swift:38`, `AppDelegate+Recording.swift:255,773`, `AppDelegate+TranslationRecording.swift:606`,
  `InplaceTranslationService.swift:97`, `SelectionActionsController.swift:758` and `:251-253`.
- `recordDelivery` (Diduny entries), `copyToPasteboard`, prune every 60 s and after a capture.
- `start()` only outside unit tests (`AppDelegate.swift:511`), `stop()` at terminate (`:996`);
  `retentionChanged()` from `ClipboardPageModel.swift:194`.
- DEBUG: no polling over the UI-test fixture (`:160-163`).
- Readers of the history: status menu (`MenuBarContentView.swift:399-400`), Clipboard page
  (`ClipboardPageModel`), history palette (`HistoryPaletteModel.swift:22`, ⌘⌥H).
- No pasteboard privacy alert: only `changeCount` is read on a tick (unchanged).

### 3. Safety net BEFORE the change
Existing `DidunyTests/ClipboardHistoryTests.swift` (40 tests; they call `poll()` with injected `now` and a
fake pasteboard), `ClipboardSyntheticEventTests.swift`. Add first (pass today):
- `"a copy made just before a suspension is recorded after resume"` — **this one fails today** (the copy
  is lost); do **not** add it to the safety net; it belongs to section 5.
- `"retention Never stops polling and another value starts it"` — needs a read-only probe
  `var activePollInterval: TimeInterval? { timer?.timeInterval }` (add the getter alone first; no
  behaviour change). Build a service with fake pasteboard and `isActive: false`, call `start()`; assert
  `0.35`; set retention Never + `retentionChanged()` → `nil`; back to a week → `0.35`. Call `stop()` at the end.

### 4. Implementation
1. `ClipboardHistoryService`:
   - Constants: keep `pollInterval` name for the active rate (`0.35`), add
     `static let idlePollInterval: TimeInterval = 2`, `static let idleAfterSeconds: TimeInterval = 30`.
   - `nonisolated static func pollInterval(idleSeconds: TimeInterval) -> TimeInterval`
     → `idleSeconds >= idleAfterSeconds ? idlePollInterval : pollInterval`.
   - New init parameter `secondsSinceInput: @escaping () -> TimeInterval = { CGEventSource.secondsSinceLastEventType(.combinedSessionState, eventType: CGEventType(rawValue: ~0)!) }`
     (same call as `NotesService.idleSeconds`, `NotesService.swift:680-682`; needs no permission —
     **UNVERIFIED** in an Apple source, but the app already calls it without a prompt).
   - Timer: replace the fixed repeating timer by `installTimer(interval:)`; tolerance
     `0.1` for 0.35 s and `0.5` for 2 s (≥ 10 % per Apple timer guidance). At the end of each tick
     compute `Self.pollInterval(idleSeconds: secondsSinceInput())`; if it differs from the running
     timer's interval, invalidate and install a new one. Read the input time only once per tick.
   - Cache retention: `private var retention: ClipboardRetention` updated in `retentionChanged()` and in
     `init`; `poll()` uses it instead of `settings.clipboardRetention`. **Check first** that every
     writer of `clipboardRetention` calls `retentionChanged()` (grep `clipboardRetention =`); if one does
     not, keep reading defaults in `poll()` (skip this sub-step).
   - `suspend()`: when `suspendCount == 0` before increment and `isActive`, call `poll()` first, so a
     user copy made in the last ≤ 2 s is recorded before Diduny writes the pasteboard.
2. Open paths call `ClipboardHistoryService.shared.poll()` once so a fresh copy is visible at once:
   `HistoryPaletteWindowController.showWindow()` (`Diduny/Features/HistoryPalette/HistoryPaletteWindowController.swift:35`),
   `StatusMenuBuilder`/menu delegate `menuNeedsUpdate` (`Diduny/Features/MenuBar/MenuBarContentView.swift:82`),
   `ClipboardPageModel.init` (`Diduny/Features/Clipboard/ClipboardPageModel.swift:64`). `poll()` is cheap
   when nothing changed.
3. No settings change. No new API (NSPasteboard has none). macOS 14 OK.

### 5. Tests for the fix
In `ClipboardHistoryTests.swift`:
- `"poll interval: 0.35 s while the user is active, 2 s after 30 s without input"` — pure function at 0, 29.9, 30, 600.
- `"the timer slows down after 30 s idle and speeds up on input"` — service with
  `secondsSinceInput` closure returning a variable; `start()`; fire the tick by calling the internal
  `tick()` (the timer closure body, made internal for tests) → `activePollInterval` 0.35 → set idle 40 →
  `tick()` → 2 → idle 1 → `tick()` → 0.35.
- `"a copy made just before a suspension is recorded after resume"` — fake pasteboard changeCount++
  with text, then `suspend()`, write, `resume()` → the user's text is an entry, Diduny's is not.
- `"opening the palette records a copy made since the last tick"` — `HistoryPaletteWindowController`
  is UI; test instead that `poll()` is idempotent: two calls with no change add nothing.
Existing tests stay green unchanged.

### 6. Manual check
1. Clipboard history on (default one week). Leave the Mac untouched 40 s, run
   `top -l 2 -s 20 -pid $(pgrep -x "Diduny DEV") -stats idlew` → idle wakeups lower than before.
2. Copy text in Notes, open the status menu immediately → the copy is the first row.
3. Copy, then within 1 s press ⌘⌥D to dictate a short phrase (auto-paste) → both the copy and the
   "Dictated into" row exist; no row for Diduny's own pasteboard write.
4. Copy a password from 1Password → no row.
5. `pbcopy <<< test` from Terminal after 40 s idle → row appears within ~2 s (accepted, final-plan O20).

### 7. Measurement
`idle 300`: wakeups/s down ~2.3 (2.86 → 0.5 attributable to this timer). `--fs`: no change.

### 8. Done when
- [ ] Probe getter commit + safety test green on old behaviour.
- [ ] New tests green; manual 1–5 pass; numbers in the commit.

### 9. Risk and rollback
Low. A copy made by a script while idle can appear up to 2 s late; two script copies within 2 s while idle
record only the last (today: within 0.35 s). Rollback: revert; or set `idlePollInterval = pollInterval`.

---

## IDLE-4 — Edge tab reveal without a global mouse-move monitor

### 1. Problem
While the collapsed edge tab is auto-hidden, `installEdgeRevealMonitors()`
(`Diduny/Features/EdgeCommandPanel/EdgeCommandPanelController.swift:438-451`) installs a global and a local
`.mouseMoved` monitor. Every mouse move anywhere wakes the main thread and creates a `Task`
(`:441-443`, `:446-448`) that runs `revealTabIfPointerAtEdge` (`:398-423`): screen search, `pressedMouseButtons`,
`sharedEdges` over all screen frames (`:338-340`). The tab auto-hides 3 s after use
(`EdgeCommandPanelAutoHidePolicy.delay`, `EdgeCommandPanelPlacement.swift`), so this is the normal state.

### 2. Behaviour that must not change
- Two-step reveal: pointer rests on the docked edge for the dwell (`EdgeCommandPanelRevealPolicy.dwell`:
  0.15 s, 0.3 s when the menu bar is hidden/full screen) → tab slides out (`revealHiddenTab`, `:425-436`);
  retreat after `retreatDelay` 0.45 s.
- No reveal while any mouse button is held (`EdgeRevealDwell.track`, `EdgeCommandPanelPlacement.swift:280-299`).
- Hot zone = the whole docked edge of the display the tab hid on, 2 pt thick (`edgeHotZoneContains`,
  threshold 2, `:190-203`); an edge shared with another display never counts; auto-hide never happens on a
  shared edge (`:361`).
- Fallback when `hiddenTabScreen` is nil: the screen under the pointer (`:400-401`).
- Reveal works over full-screen apps and on every Space (tab panel uses
  `[.canJoinAllSpaces, .fullScreenAuxiliary, .transient]`, `:595`).
- A minimized live tab comes back as the red-dot tab (`refreshTabRootView`, `:431-433`).
- `cancelTabAutoHide()` (`:330-336`) and `hidePanelForNotchMode()` (`:80-83`) remove the sensing.
- No new permission (global mouse-move monitors need none today; tracking areas need none).
- Clicks at the very screen edge (menu bar at the top, Dock, scroll bars of edge windows) keep working.
- UI tests: `--ui-testing-command-panel-pinned` keeps the tab visible (`:358-360`); `CommandPanelUITests`.

### 3. Safety net BEFORE the change
Existing (`DidunyTests/EdgeCommandPanelModelTests.swift`): `"The hot zone is the whole docked edge, on every edge"` (`:531`),
`"An edge shared with another display is skipped, the free edges still count"` (`:543`),
`"The tab appears only after the pointer rests 150 ms in the zone with no mouse button held"` (`:571`),
`"Full screen (menu bar hidden) waits 300 ms, a normal desktop 150 ms"` (`:599`),
`"The tab stays while the pointer is on the edge and retreats after it leaves"` (`:607`),
`"A hidden tab reveals when the pointer touches the docked screen edge"` (`:407`),
`"The collapsed tab auto-hides only when idle and untouched"` (`:359`). UI: `CommandPanelUITests` (3 tests).
Add first: none needed beyond these (the controller wiring has no seam today; section 5 adds it).

### 4. Implementation
Plan A (Apple research Q3): one thin, nearly transparent `NSPanel` per hot zone with an `NSTrackingArea`.
1. **New file** `Diduny/Features/EdgeCommandPanel/EdgeRevealSensor.swift` (SC3):
   ```swift
   enum EdgeRevealStrip {
       /// The strip for a docked edge, or nil on an edge shared with another display.
       /// Every point inside it satisfies `edgeHotZoneContains` (thickness = threshold = 2).
       static func frame(screenFrame: NSRect, edge: EdgeCommandPanelDockEdge,
                         sharedEdges: Set<EdgeCommandPanelDockEdge>, thickness: CGFloat = 2) -> NSRect?
   }
   @MainActor protocol EdgeRevealSensor: AnyObject {
       /// Pointer entered / left a strip. `install` replaces earlier strips.
       func install(strips: [NSRect], onEnter: @escaping () -> Void, onExit: @escaping () -> Void)
       func remove()
       var isInstalled: Bool { get }
   }
   @MainActor final class TrackingStripSensor: EdgeRevealSensor { /* owns EdgeRevealStripPanel instances */ }
   final class EdgeRevealStripPanel: NSPanel   // canBecomeKey/Main false
   ```
   Panel setup: `styleMask [.borderless, .nonactivatingPanel]`, `level = .statusBar` (above the menu bar
   window so the top edge works — **UNVERIFIED** that `.statusBar` is enough over the menu bar of a
   full-screen app; try `.popUpMenu` if not), `collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]`,
   `isOpaque = false`, `hasShadow = false`, `backgroundColor = NSColor(white: 0, alpha: 0.01)` (a fully
   clear window may be click-through in WindowServer so the tracking area would never fire — research Q3,
   **UNVERIFIED** on each OS), `ignoresMouseEvents = false`, `sharingType = .none` (not in screenshots),
   `isReleasedWhenClosed = false`, `hidesOnDeactivate = false`, `animationBehavior = .none`.
   Content view: `NSView` with one `NSTrackingArea(rect: .zero, options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect], owner: view)`.
   Show with `orderFrontRegardless()` (never `makeKey`).
2. Click pass-through: on `mouseEntered` the panel sets `ignoresMouseEvents = true` at once and calls
   `onEnter`. From then on the strip can not see `mouseExited`, so the controller tracks the pointer with
   a short timer (below) and, when the pointer has left the zone, calls `sensor.rearm()` →
   `ignoresMouseEvents = false`. Result: only events in the first instant before `mouseEntered` is
   handled could land on the strip.
3. `EdgeCommandPanelController`:
   - New stored `private let revealSensor: EdgeRevealSensor` (init param, default `TrackingStripSensor()`).
   - `hideTab()` (`:388-394`): replace `installEdgeRevealMonitors()` with `installRevealSensor()`:
     screens = `hiddenTabScreen.map { [$0] } ?? NSScreen.screens`; strips =
     `screens.compactMap { EdgeRevealStrip.frame(screenFrame: $0.frame, edge: dock.edge, sharedEdges: sharedEdges(of: $0)) }`.
   - `onEnter` → start `edgePresenceTimer` (Timer 0.05 s, tolerance 0.01, `.common` mode) whose tick
     calls the existing `revealTabIfPointerAtEdge(NSEvent.mouseLocation)` unchanged (dwell, held buttons,
     dwell task). When `revealDwell.startedAt == nil` and the pointer is outside every strip: stop the
     timer and `revealSensor.rearm()`.
   - `revealHiddenTab` / `cancelTabAutoHide` / `hidePanelForNotchMode`: `removeRevealSensor()` (stop the
     timer, `revealSensor.remove()`) in place of `removeEdgeRevealMonitors()`.
   - Observe `NSApplication.didChangeScreenParametersNotification` while the tab is hidden: reinstall strips.
   - Delete `installEdgeRevealMonitors`, `removeEdgeRevealMonitors`, `edgeRevealGlobalMonitor`,
     `edgeRevealLocalMonitor` (unused after the change; allowed by the "remove what your change made unused" rule).
4. **Plan B** (if a manual check in section 6 fails, e.g. menu-bar clicks at the top 2 pt are swallowed or
   the full-screen menu bar does not reveal): keep the monitors and apply design D10 only — handler inline
   (`MainActor.assumeIsolated`, no `Task`), first line
   `guard revealZone.contains(NSEvent.mouseLocation) || revealDwell.startedAt != nil else { return }` with
   `revealZone` and `sharedEdges` computed in `hideTab()` and on screen-parameter change. Gain: no `Task`
   and no screen math per move; the wakeup per move stays. State in the PR which plan shipped and why.
5. Minimum macOS: `NSTrackingArea` 10.5+, `.fullScreenAuxiliary` 10.7+. No settings change.

### 5. Tests for the fix
`EdgeCommandPanelModelTests.swift`:
- `"The reveal strip lies inside the hot zone on every edge"` (arguments: 4 edges) — sample 50 points of
  the strip frame; each satisfies `edgeHotZoneContains`; strip length = full edge.
- `"No strip on an edge shared with another display"`.
New `EdgeRevealControllerTests.swift` (controller built with `FakeRevealSensor`, recording install/remove/rearm):
- hide → `installCount == 1`, strips count 1 for a known `hiddenTabScreen`; reveal → `isInstalled == false`.
- `cancelTabAutoHide` path (expand) removes the sensor.
- Driving the dwell with real time is UI work; the dwell logic stays covered by the `EdgeRevealDwell` tests.
- Grep check (part of P00 `check_perf_rules.sh` rule `global-monitor`): no `.mouseMoved` in
  `addGlobalMonitorForEvents` under `Features/EdgeCommandPanel` (plan A only).
UI test: `CommandPanelUITests` stay green (tab is pinned there; no new UI test — the reveal needs a real
pointer at the screen edge, which XCUITest cannot do reliably).

### 6. Manual check
For each dock edge (drag the tab to top-center (default), left, right, bottom):
1. Wait 3 s → tab hides. Move the pointer around the screen for 10 s: `sample` shows no
   `revealTabIfPointerAtEdge` frames.
2. Rest the pointer at the docked edge → tab slides out after ~0.15 s; hold a mouse button while
   touching the edge (drag a window) → no reveal.
3. Top edge: click Apple menu and an app menu with the pointer slammed against the top → menus open
   (no swallowed click). Bottom edge with the Dock visible: Dock clicks work. Right edge: drag a
   scroll bar of a maximized window at the edge → works.
4. Full-screen Safari: pointer to the top → macOS menu bar still slides in; tab reveals after ~0.3 s.
5. Two displays side by side: tab docked on the shared edge never hides; on a free edge works on the
   right display only.
6. Unplug/replug an external display while the tab is hidden → reveal still works on the remaining display.
7. Change Space (Ctrl→) while hidden → reveal works on the new Space.
8. Screenshot (⌘⇧3) while hidden → the strip is not in the image.
Any failure of 3 or 4 → switch to plan B.

### 7. Measurement
`idle 120` with the pointer moving continuously (P00 `mouse` scenario if present): Diduny main-thread
samples for `revealTabIfPointerAtEdge` → 0 (plan A) or ≈ 0 except at the edge (plan B); Diduny %CPU down.
Pointer still: no change.

### 8. Done when
- [ ] Manual 1–8 pass (or plan B chosen and documented).
- [ ] Tests green; numbers in the commit.

### 9. Risk and rollback
Medium (window at the screen edge). Rollback: revert; plan B is the fallback.

---

## IDLE-5 — Selection button: monitors only when they can act

### 1. Problem
`SelectionActionsController.start()` (`Diduny/Features/SelectionActions/SelectionActionsController.swift:103-134`),
called once at launch (`AppDelegate.swift:507`), installs for the app life:
a global monitor for `leftMouseDown, leftMouseDragged, leftMouseUp, rightMouseDown, otherMouseDown, scrollWheel` (`:105-110`),
a local monitor for left mouse events (`:111-116`), and a global `keyDown + flagsChanged` monitor (`:117-119`).
Nothing removes them. `selectionActionsEnabled` is only checked inside the handlers (`:142`, `:190`).
So with the feature off every click, drag event, scroll event and key press system-wide still wakes the
main thread; scroll calls `hideAll()` (`:203-204`) on every wheel event.

### 2. Behaviour that must not change
- With the feature on: a drag (> 4 pt) or double-click selection shows the button after 150 ms
  (`:186-201`); a keyboard selection (Shift+arrow/Home/End/PgUp/PgDn, ⌘A) shows it when Shift is released
  or 300 ms after the last key (`:140-169`, `SelectionActionRules.key`); selection in Diduny's own live
  panel via the local monitor (`:111-116`, `showForDidunySelection`).
- With the feature **off**: the "Rewrite?" offer after a paste still shows (`offerRewrite`, `:296-306`,
  called from `DictationOverlayController.swift:221`) and is dismissed by a click elsewhere, scroll,
  right/other click, a key (key tap `startKeyTap`, `:898-930`) and app/Space switch (`:121-132`).
- Dismissal rules while shown: left/right/other mouse down, scroll → `hideAll`; screenshot shortcuts keep
  the button until the next mouse-up (`takingScreenshot`, `:84`, `:172-175`, `:837-847`); UI-test pinning
  (`pinnedForUITesting`).
- PR #146 (Teams/WebView2): `readSelection()` calls `ChromiumAccessibility.prepareFrontmost()` first
  (`:335-337`) — unchanged by this item.
- Hidden apps, secure fields, own app, Accessibility denied → no button (`SelectionActionRules.skipReason`).
- UI-test entry points `showForUITesting`, `showOfferForUITesting` (`:1018-1060`, `UITestStateFixtures.swift:244-248`).
- `selectionActionsEnabled` key `selectionActions.enabled` (`SettingsStorage+SelectionActions.swift:6`),
  written only by `TypingSettingsModel.swift:134` (grep: AgentSettings does not sync it).

### 3. Safety net BEFORE the change
Existing: `DidunyTests/SelectionActionRulesTests.swift` (23 tests, e.g. `"modifiers alone and the screenshot shortcuts keep the button; typing hides it"` `:96`,
`"Shift with an arrow, Home, End, Page Up or Down ... select"` `:116`, `"password fields, hidden apps, Diduny itself, off and no Accessibility skip"` `:156`).
Add first: introduce SC4 with the live implementation only and route the three `NSEvent.add*Monitor`
calls of `start()` through it (pure refactor), then:
- `SelectionActionsMonitorTests.startInstallsTodaysMonitors` — with `FakeEventMonitoring`, `start()` →
  global masks `[leftMouseDown, leftMouseDragged, leftMouseUp, rightMouseDown, otherMouseDown, scrollWheel]` and
  `[keyDown, flagsChanged]`, local `[leftMouseDown, leftMouseDragged, leftMouseUp]`, regardless of the setting.
  (This pins today's behaviour; section 5 changes the expected values in the same commit as the fix.)

### 4. Implementation
1. **SC4** `Diduny/Core/Services/GlobalEventMonitoring.swift`:
   ```swift
   @MainActor protocol GlobalEventMonitoring {
       func addGlobal(_ mask: NSEvent.EventTypeMask, _ handler: @escaping (NSEvent) -> Void) -> Any?
       func addLocal(_ mask: NSEvent.EventTypeMask, _ handler: @escaping (NSEvent) -> NSEvent?) -> Any?
       func remove(_ monitor: Any)
   }
   struct NSEventMonitoring: GlobalEventMonitoring { /* NSEvent.addGlobalMonitorForEvents etc. */ }
   ```
2. `SelectionActionRules` (pure):
   ```swift
   static func globalMouseMask(enabled: Bool, visible: Bool) -> NSEvent.EventTypeMask
   // enabled: [.leftMouseDown, .leftMouseUp]
   // visible: [.leftMouseDown, .leftMouseUp, .rightMouseDown, .otherMouseDown, .scrollWheel]
   // union of both; [] when neither
   static func dragged(from start: NSPoint?, to end: NSPoint) -> Bool   // hypot > 4
   ```
3. `SelectionActionsController`:
   - `init(settings:, monitors: GlobalEventMonitoring = NSEventMonitoring())`.
   - `start()`: set `isStarted = true`, install workspace observers (unchanged), then `updateMonitors()`.
   - `updateMonitors()`: compute `enabled = settings.selectionActionsEnabled`,
     `visible = chipPanel?.isVisible == true || menuPanel?.isVisible == true || selection?.offer != nil`;
     global mouse monitor: if the mask changed, remove the old monitor and add one with the new mask
     (none if empty); local monitor `[leftMouseDown, leftMouseUp]` only when `enabled`; key monitor
     `[keyDown, flagsChanged]` only when `enabled`.
   - Drop `.leftMouseDragged` (design D11, final-plan O19 = yes): in `.leftMouseUp` compute
     `dragged = SelectionActionRules.dragged(from: mouseDownPoint, to: NSEvent.mouseLocation)`; delete the
     `.leftMouseDragged` case. `mouseDownPoint` is still set on `.leftMouseDown`.
   - Call `updateMonitors()` at the end of `showChip(...)` (after the panel is ordered front) and of
     `hideAll(...)` (it runs on every dismissal path), and from a new
     `func selectionSettingChanged()` (`guard isStarted`).
   - `TypingSettingsModel.swift:134`: after `store.selectionActionsEnabled = value`, call
     `SelectionActionsController.shared.selectionSettingChanged()` (no-op under unit tests because
     `start()` never ran there).
4. **AXObserver part — DEFERRED.** Reason: `kAXSelectedTextChangedNotification` is not sent by
   Chromium/Electron/Teams unless their accessibility tree is switched on, and some apps (Outlook, Teams)
   ignore the switches (research Q4); these are exactly the PR #146 apps. It also fires on every caret
   move, so it needs the mouse-up path as fallback anyway. It cannot remove the mouse-up monitor nor the
   key monitor, so it adds an observer and an AX round trip per caret move without removing an idle cost.
   Revisit only if IDLE-6 (one tap) lands and a measurement shows the key path is a cost.
5. Minimum macOS: unchanged APIs. Settings: no new setting; turning the feature off now also removes its
   global monitors.

### 5. Tests for the fix
`SelectionActionsMonitorTests.swift` (FakeEventMonitoring records installs/removes with masks):
- `featureOffInstallsNoGlobalMonitor` — enabled false, `start()` → 0 global, 0 local, 0 key monitors.
- `featureOnInstallsMouseDownUpAndKeys` — mask `[leftMouseDown, leftMouseUp]`, key monitor present, no
  `.scrollWheel`, no `.leftMouseDragged`.
- `offerAddsDismissEventsAndHideRemovesThem` — feature off; `showOfferForUITesting(...)` (DEBUG, tests
  run in Debug) → mask contains `.scrollWheel, .rightMouseDown, .otherMouseDown, .leftMouseUp`; call
  `hideAll(animated: false)` (make it internal) → no global monitor.
- `toggleSettingReinstalls` — on → off via `selectionSettingChanged()` → all removed; off → on → installed.
- Update the safety-net test's expected masks to the new values in this commit.
`SelectionActionRulesTests.swift`:
- `"mouse masks: off and hidden is empty, on is down/up, shown adds right, other and scroll"`.
- `"a drag is more than 4 pt between down and up"` — (0,0)→(10,0) true; (0,0)→(2,2) false; nil start false.
No new UI test (selection in other apps cannot be driven by XCUITest); existing UI fixtures
`--ui-testing-selection` still render.

### 6. Manual check (matrix; record pass/fail in the PR)
Feature on: Teams, Slack, Chrome, VS Code, Notes × (drag select, double-click, Shift+→, ⌘A) → button
appears; scroll / right-click / click elsewhere / typing / app switch → hides. ⌘⇧4 while shown → button
stays for the shot.
Feature off (Settings → Mistyping → Selected text): drag select in Notes → no button; dictate into Notes
with a Rewrite style chosen → "Rewrite?" offer appears; scroll → it hides; a click elsewhere → hides;
→ opens styles. `sample` while scrolling 10 s with the feature off and nothing shown → no
`SelectionActionsController` frames.

### 7. Measurement
`idle 120` with scripted clicks/scrolls (P00 `mouse` scenario with scroll): with the feature off, Diduny
main-thread samples in `handleMouse`/`hideAll` → 0; feature on: no `.scrollWheel` frames while nothing is shown.

### 8. Done when
- [ ] Refactor + safety test commit green; fix commit green.
- [ ] Manual matrix pass, incl. Teams (PR #146) and the offer with the feature off.

### 9. Risk and rollback
Medium: a missed `updateMonitors()` path leaves the button undismissable or not shown. `hideAll` and
`showChip` are the single exits/entries; the offer flag check covers the offer. Rollback: revert.

---

## IDLE-6 — One listen-only CGEventTap for keys — DEFERRED

### 1. Problem
Global key observation is spread over: `NSEventKeySource` (global+local monitor pair, `Diduny/Core/Services/KeyEventSource.swift:43-80`)
used by `PushToTalkService` ×2 (`.flagsChanged`, `PushToTalkService.swift:53`), `InplaceTranslationHotkeyMonitor`
(`.flagsChanged, .keyDown`, `:31`), `TypingConvertMonitor` (`:34`), `EscapeCancelService` (`.keyDown`, `:35`);
`SelectionActionsController` key monitor (`:117`); `PasteMarkController` (`.keyDown`, only while the logo
shows, `:192`); plus active (consuming) taps: PapugaKit `AutoFixEventTap` (`defaultTap`, own thread,
`AutoFixEventTap.swift:65`) and the selection key tap (`defaultTap`, `SelectionActionsController.swift:914`).

### Why deferred (no code in this PR)
1. **No idle gain.** Key and flags events arrive only while the user types; at rest these monitors cost 0.
   This spec's area is idle CPU.
2. **Small typing gain, unmeasured.** All `NSEvent` global monitors of a process share one event
   delivery; consolidation removes per-handler work, not wakeups (**UNVERIFIED** — no Apple source states
   how AppKit multiplexes global monitors). The two active taps must stay (they consume events), so the
   process keeps at least two taps anyway.
3. **Permission model risk.** A listen-only tap is gated by Input Monitoring (`ListenEvent`), NSEvent
   key monitors by Accessibility (research Q5). On macOS 27.3 Apple DTS says Accessibility moves under
   "System & App Protection Override" and behaviour was still changing in betas (forum 857997). The app
   already asks for Input Monitoring (`PermissionManager.swift:14,129-138`, used for modifier shortcuts),
   but a user who granted only Accessibility would lose push-to-talk until they grant Input Monitoring —
   onboarding and the permission navigator would need new checks.
4. **Blast radius.** Push-to-talk is the main trigger; six services and the UI-test key bridge
   (`UITestKeySources`, `KeyEventSource.swift:68-78`, `UITestBridge.swift:46-81`) depend on `NSEventKeySource`.
   That is a feature-sized PR, not an idle fix.

### What to do instead (later PR, only if the gate passes)
Gate: `measure.sh typing 120` (P00) shows Diduny key handlers above ~1 % of main-thread samples while typing.
If it passes, the later design: `KeyEventTapSource: KeyEventSource` (one shared listen-only
`CGEvent.tapCreate(tap: .cgSessionEventTap, place: .tailAppendEventTap, options: .listenOnly, eventsOfInterest: flagsChanged|keyDown)`
on a dedicated thread, re-enable on `tapDisabledByTimeout/ByUserInput`, fan-out to subscribers with
their masks; `keyDown` in the mask only while a subscriber needs it), keep `NSEventKeySource` as the
fallback when `CGPreflightListenEventAccess()` is false, and re-test onboarding on macOS 14, 15, 26, 27.
The cheap related fix "do not resolve `charactersIgnoringModifiers` for every key" is final-plan B19
(network/engines track), not here.

---

## IDLE-7 — Vocabulary evidence written at most every 30 s (defines SC1)

### 1. Problem
Every typed word that passes `TypingEngine.isVocabularyCandidate` and `SecretFilter.looksSecret` ends in
`saveEvidence()` (`Diduny/Core/Vocabulary/VocabularyStore.swift:101-124`, `:123`): prune all counters,
JSON-encode the whole dictionary, `createDirectory`, atomic write of `vocabulary_evidence.json`
(`:233-249`) on the main actor. Same for `observeManualSwitch` (`:98`). Called from the typing engine for
each word (`TypingEngineHost.swift:90`, `:185`).

### 2. Behaviour that must not change
- Learning decisions: same proposals and automatic adds after the same sightings and days
  (`VocabularyRules.count/decideWord/decideReplacement`); counters are pruned in memory exactly as today
  (keep `counters = VocabularyRules.pruned(counters, now: now())` on every call; only the disk write moves).
- Nothing counted while `typingLearnVocabulary` is off or the field is private (`mayLearn`, `:64-66`).
- `clearTypedEvidence()` (`:217-220`, called from `TypingSettingsModel.swift:156` when the switch goes off)
  deletes every counter **and the file at once** (privacy: the user turned learning off).
- Counters survive a normal quit and a sleep; an empty counter set means no file (`:235-236`).
- `vocabulary_extras.json` writes (`saveExtras`, `changed()`) stay synchronous; agent commands
  `acceptWord`/`acceptReplacement` (`AgentCommandCenter.swift:51-52`) unchanged.
- Readers of `vocabulary_evidence.json`: only `VocabularyStore.init` (`:45-48`). No CLI reader (grep of
  `DidunyCLI` finds none). Windows-handoff docs list the file (`docs/windows-handoff/specs/08-data-model.md:54`);
  the format does not change.
- Accepted (final-plan O14 = yes): a crash or a force-kill loses up to 30 s of counters.

### 3. Safety net BEFORE the change
Existing `DidunyTests/VocabularyLearningTests.swift` (19 tests) and `VocabularyDecisionsModelTests.swift`.
Note: `clearDeletesAllCounters` (`:89-103`) asserts the file exists right after typing (`:95-96`); with a
30 s delay that line would fail. Its intent is "clear deletes the file"; the fix commit inserts
`store.flushEvidence()` before that assertion (the only edit to an existing test). Add first (pass today):
- `"counters survive a relaunch"` — type "Supabase" twice; `makeStore()` again; type once more on a
  later day (clock +1 day) → the word is added automatically (proves counters were persisted). In the fix
  commit add `store.flushEvidence()` (or `DebouncedFileWriter.flushAll()`) before the relaunch; the
  assertion stays.
- `"the evidence file holds the counters"` — after 2 sightings, decode the file → count 2. Same flush
  edit later.

### 4. Implementation
1. **SC1** `Diduny/Core/Utilities/DebouncedFileWriter.swift`:
   ```swift
   /// Holds back writes of a file that changes often and writes the newest snapshot `delay` seconds
   /// after the first unsaved change (not after the last: steady typing must still write). Thread-safe.
   final class DebouncedFileWriter: @unchecked Sendable {
       /// nil = the file should not exist.
       typealias Snapshot = @Sendable () throws -> Data?

       init(url: URL, delay: TimeInterval, label: String,          // label is logged publicly
            scheduler: DelayScheduler = TaskDelayScheduler(),
            termination: TerminationGuard = ProcessTerminationGuard(),
            fileSystem: DebouncedFileSystem = .live,
            onFailure: (@Sendable (Error) -> Void)? = nil)

       func schedule(_ snapshot: @escaping Snapshot)   // replaces a waiting snapshot; arms the timer once
       func writeNow(_ snapshot: @escaping Snapshot) throws  // cancels the timer, writes synchronously
       func flush() throws                             // writes the waiting snapshot now; no-op when clean
       var hasPendingWrite: Bool { get }
       static func flushAll()                          // every live writer; logs errors; any thread
   }
   struct DebouncedFileSystem: Sendable {
       var write: @Sendable (Data, URL) throws -> Void   // createDirectory + Data.write(.atomic)
       var remove: @Sendable (URL) throws -> Void        // ignore "no such file"
       static let live: DebouncedFileSystem
   }
   protocol TerminationGuard: Sendable {
       func begin(reason: String) -> AnyObject   // ProcessInfo.beginActivity([.suddenTerminationDisabled, .automaticTerminationDisabled], reason:)
       func end(_ token: AnyObject)              // ProcessInfo.endActivity
   }
   ```
   Rules:
   - State (`pending: Snapshot?`, `timer: ScheduledWork?`, `token: AnyObject?`) behind an `NSLock`; the
     write itself runs on a private serial `DispatchQueue` (`label: "ua.com.rmarinsky.diduny.debounced-writer.<label>"`).
   - `schedule`: under the lock set `pending`; if `token == nil` take `termination.begin(reason: "Saving \(label)")`
     (Info.plist sets `NSSupportsSuddenTermination` and `NSSupportsAutomaticTermination` = true,
     `Diduny/Resources/Info.plist:41-44`, so the system may kill the app at logout without
     `applicationWillTerminate`, Apple `ProcessInfo` docs); if `timer == nil` arm
     `scheduler.schedule(after: delay) { queue.async { performPending() } }`.
   - `performPending`: take `pending` under the lock, clear timer; encode and write/remove outside the
     lock on the queue; then, if no new `pending` arrived, `termination.end(token)`. On error: log
     `Log.app.error("[DebouncedFileWriter] \(label, privacy: .public) write failed")` (no path), call
     `onFailure`, drop the snapshot, release the token (non-critical data must not block logout forever).
   - `flush()`: `dispatchPrecondition(condition: .notOnQueue(queue))`; cancel timer; `queue.sync { performPending() }`; rethrow the error.
   - `writeNow`: set pending, then `flush()`.
   - `flushAll()`: static `NSLock`-guarded array of weak writers registered in `init`; call `try? flush()`
     on each. Safe from the `willSleep` background thread.
   - Snapshots must capture values, not main-actor objects (they run on the writer queue).
2. Hooks (one line each):
   - `AppDelegate.applicationWillTerminate` (`Diduny/App/AppDelegate.swift:980-1006`): add
     `DebouncedFileWriter.flushAll()` right before `RecordingsLibraryStorage.shared.flushPendingWrites()` (`:1005`).
     `applicationShouldTerminate` is not added: the flush is synchronous and small; Sparkle and ⌘Q both end in
     `applicationWillTerminate`.
   - `SleepFlushCoordinator.handleWillSleep` (`Diduny/Core/Services/SleepFlushCoordinator.swift:65-71`):
     add `DebouncedFileWriter.flushAll()` after the recording flush (that handler runs synchronously on the
     power-management thread; the system waits for it, research §4 "up to 30 s").
   - `NSWorkspace.willPowerOffNotification` observer exists (`AppDelegate.swift:316-320`); add
     `DebouncedFileWriter.flushAll()` there too (logout/shutdown with sudden termination disabled ends in
     willTerminate anyway, but this is free).
3. `VocabularyStore`:
   - `@ObservationIgnored private let evidenceWriter: DebouncedFileWriter`, created in `init` with
     `url: evidenceURL, delay: 30, label: "vocabulary evidence"`; new init parameter
     `evidenceScheduler: DelayScheduler = TaskDelayScheduler()` for tests.
   - `saveEvidence()`: keep the in-memory prune; then
     `let snapshot = counters; evidenceWriter.schedule { snapshot.isEmpty ? nil : try JSONEncoder().encode(snapshot) }`.
   - When a decision changed `extras` in `learnWord`/`observeManualSwitch` (`.addAutomatically`, `.propose`):
     after `saveEvidence()` call `try? evidenceWriter.flush()` so counters and extras land together.
   - `clearTypedEvidence()`: `counters = [:]; try? evidenceWriter.writeNow { nil }` (file removed now).
   - `func flushEvidence()` (internal, for tests and callers): `try? evidenceWriter.flush()`.
4. No settings, no API newer than macOS 10.9 (`beginActivity`). macOS 14 OK.

### 5. Tests for the fix
New `DidunyTests/DebouncedFileWriterTests.swift` (temp dir, `ManualScheduler`, `CountingTerminationGuard`):
- `hundredSchedulesWriteOnceAfterTheDelay` — 100 `schedule`; file absent; `advance(by: 29.9)` → absent;
  `advance(by: 0.1)` + wait for the queue (`flush()` is a no-op then) → 1 write with the last snapshot.
- `firstChangeArmsTheTimerLaterChangesDoNotPushItBack` — schedule at t0, again at t20 → write at t30 holds the t20 value.
- `flushWritesNowAndIsANoOpWhenClean`.
- `nilSnapshotRemovesTheFile`.
- `terminationGuardIsHeldOnlyWhileDirty` — begin count 1 after first schedule, end count 1 after the write; schedule during a write → still balanced.
- `flushAllFlushesEveryLiveWriter` and `flushAllFromABackgroundThread` (call from `DispatchQueue.global().sync`).
- `failedWriteCallsOnFailureAndReleasesTheGuard` (fileSystem.write throws).
`VocabularyLearningTests.swift`:
- `"100 typed words write the evidence file at most once"` — counting `DebouncedFileSystem` via a test
  init path, or inspect the file mtime + `ManualScheduler`: before `advance(30)` no file; after → 1 write.
- `"a proposal writes counters and extras together"` — type "Supabase" 3 times (proposal) → evidence
  file exists without advancing time.
- `"turning learning off removes the file at once"` — schedule pending, `clearTypedEvidence()` → no file,
  and nothing is written after `advance(by: 30)`.
- Existing tests pass with the two documented `flushEvidence()` insertions.

### 6. Manual check
1. Settings → Mistyping → "Add words I keep typing to Vocabulary" on. In TextEdit type 50 different words.
2. `sudo fs_usage -w -f filesys $(pgrep -x "Diduny DEV") | grep vocabulary_evidence` during typing →
   ≤ 1 write per 30 s (today 1 per word).
3. Type a word, quit Diduny DEV via the menu within 10 s; relaunch; `cat ~/Library/Application\ Support/ua.com.rmarinsky.diduny.dev/vocabulary_evidence.json` contains it.
4. Type a word, `pmset sleepnow`, wake → file contains it.
5. Turn the switch off → the file is gone at once.

### 7. Measurement
`measure.sh typing 60 --fs` (P00 scenario; else the `fs_usage` command above): writes of
`vocabulary_evidence.json` for 50 words: 50 → ≤ 2. Idle scenarios: no change.

### 8. Done when
- [ ] SC1 with its tests merged first (it is the dependency of C8/C14 work).
- [ ] Vocabulary tests green, manual 2–5 pass.

### 9. Risk and rollback
Low. Data at risk: ≤ 30 s of counters on a crash or `kill -9`. Rollback: `delay: 0` in the
`VocabularyStore` writer (behaves like today), or revert.

---

## IDLE-8 — `agent_status.json` only when the queue changes

### 1. Problem
`AgentCommandCenter.start()` (`Diduny/Core/Agents/AgentCommandCenter.swift:59-68`) runs a 2 s repeating
timer that calls `writeStatus()` (`:174-196`): maps `ProcessingBoard.shared.ordered` (a sort), looks up each
title with a linear `storage.recordings.first`, reads two counters, JSON-encodes a fingerprint, compares;
writes only on change. So the file write is already change-only; the build + encode runs every 2 s forever.

### 2. Behaviour that must not change
- `diduny status` / `status --json` (`DidunyCLI/AppCommands.swift:40-70`) show the same items, stages and
  percents; the CLI decides "running" by the process, not by `updatedAt` (grep: no CLI reader of
  `updatedAt`), so the file may stay untouched while nothing changes.
- Freshness: today ≤ 2 s behind the board; must be ≤ 2 s (new: ≤ 1 s).
- The file is written only when the content (minus `updatedAt`) changes (`lastStatus` fingerprint).
- Inbox processing (`processInbox`, `watch`, `:70-93`, `:224-234`) unchanged; started only outside unit
  tests and isolated UI-test builds (`AppDelegate.swift:310-314`).
- Inputs: `ProcessingBoard` (`@Observable`, `Diduny/Core/Services/ProcessingBoard.swift:5-8,111-113`),
  `RecordingQueueService.queueCount` (`@Observable`, `:3,19`), `NotesService.queuedCount` → `queue`
  (`@Observable`, `NotesService.swift:106-108,150,169`), recording titles (`RecordingsLibraryStorage`,
  `@Observable`, `:36-38`).

### 3. Safety net BEFORE the change
Existing `DidunyTests/AgentCommandsTests.swift` (13 tests; inbox, apply). Add first (pass today), using
`ProcessingBoard.shared` with a fresh UUID and cleanup in `defer`, and an `AgentCommandCenter` built on
a temp-directory `RecordingsLibraryStorage` as the existing tests do:
- `writeStatusListsWorkAndRewritesOnlyOnChange` — `board.start(id, kind: .transcription, lane: .cloud)`;
  `writeStatus()` → file decodes with 1 item; record file modification date; `writeStatus()` again →
  modification date unchanged; `board.finish` → `writeStatus()` → 0 items.

### 4. Implementation
1. `AgentCommandCenter`:
   - New init parameters: `board: ProcessingBoard = .shared`, `queuedRecordings: @escaping () -> Int = { RecordingQueueService.shared.queueCount }`,
     `queuedNotes: @escaping () -> Int = { NotesService.shared.queuedCount }`,
     `scheduler: DelayScheduler = TaskDelayScheduler()`; `writeStatus()` uses them instead of the singletons.
   - Replace the timer in `start()` (`:65-67`) with `observeStatus()`; delete `statusTimer` (`:25`).
   - ```swift
     private var statusWork: ScheduledWork?
     private func observeStatus() {
         withObservationTracking { writeStatus() } onChange: { [weak self] in
             DispatchQueue.main.async { MainActor.assumeIsolated { self?.statusInputsChanged() } }
         }
     }
     private func statusInputsChanged() {
         guard statusWork == nil else { return }
         statusWork = scheduler.schedule(after: 1) { [weak self] in
             self?.statusWork = nil
             self?.observeStatus()    // writes (if changed) and re-registers tracking
         }
     }
     ```
     `withObservationTracking` fires once per registration (research §3), so `observeStatus()` re-registers
     on every run. Titles are read only for entries on the board, so with an empty board the library is not
     tracked.
   - Keep the fingerprint logic in `writeStatus()` unchanged.
2. No CLI change. macOS 14: `withObservationTracking` is macOS 14.0+ (Observation framework).

### 5. Tests for the fix
`AgentCommandsTests.swift` (own `ProcessingBoard()` instance — check its init is internal; else use
`.shared` with cleanup; `ManualScheduler`; counting `queuedRecordings` closures backed by an `@Observable`
test model so tracking works):
- `noChangeMeansNoStatusWork` — `start` (status part only: expose `startStatusUpdates()` called by
  `start()`) → 1 initial write; `advance(by: 60)` → still 1 write, `scheduler.pendingCount == 0`.
- `aBoardChangeWritesOnceWithinOneSecond` — `board.update(id, progress:)` 5 times → 1 pending work;
  `advance(by: 1)` → 2 writes total, file shows the last percent.
- `queueCountChangeIsSeen` — change the test model's count → written after `advance(1)`.
- The safety-net test stays.
No UI test.

### 6. Manual check
1. Idle app: `ls -l ~/Library/Application\ Support/ua.com.rmarinsky.diduny.dev/agent_status.json` time
   does not move; `sample` shows no `writeStatus`.
2. Import an audio file to transcribe; run `diduny status --library ~/Library/Application\ Support/ua.com.rmarinsky.diduny.dev`
   every second → stage/percent move; after finish → "Diduny is idle."
3. Queue notes for a recording → `queuedNotes` shown, then cleared.

### 7. Measurement
`idle 300`: wakeups/s −0.5; no `writeStatus` frames. `library-large` while a transcription runs: ≤ 1
status build per second.

### 8. Done when
- [ ] Safety test green before and after; new tests green; manual 1–3 pass.

### 9. Risk and rollback
Low. A missed observation path leaves the CLI status stale until the next change; mitigated by tests per
input. Rollback: revert (timer back).

---

## IDLE-9 — Browser-calendar timer only while enabled and connected

### 1. Problem
`BrowserCalendarConnection.init` (`Diduny/Core/Calendar/Browser/BrowserCalendarConnection.swift:41-43`)
starts a 2 s repeating timer for the app life, for every user, even when the feature is off or never
connected. Each tick creates a `Task` and calls `read()`, which returns at its first guard (`:91`) unless
enabled and connected. Instantiated at launch by `AppDelegate+Calendar.swift:26`.

### 2. Behaviour that must not change
- After a connect or a restored connection: a read about every minute (`SyncSession.begin` 60 s gate,
  `SyncSession.swift:15-20`); message "Background reading is active · next check in one minute".
- Launch retries: up to 15 quick retries while `successes == 0` (`:108`, `reopenInterval`).
- Read on wake (`:44-46`), forced read at init (`:47`), at `setEnabled(true)` (`:146`).
- `CalendarConnection`'s 15 s loop also calls `refreshBrowserCalendar` once a minute (`CalendarConnection.swift:433-447`,
  `AppDelegate+Calendar.swift:24`) — unchanged.
- Consent rules: off → no read/connect/open and memory cleared (`setEnabled(false)`); disconnect clears
  consent and data (`:84-89`); `meetings(from:to:)` returns `[]` when off (`:154-157`).
- Readers: `BrowserCalendarSettingsView.swift:5`, `RecordingsLibraryView.swift:61`,
  `SystemCalendarSource.swift:289`; `stop()` at terminate (`AppDelegate.swift:985`).

### 3. Safety net BEFORE the change
Existing `BrowserCalendarSyncSessionTests` (3 tests). Add first (pass today) in a new
`DidunyTests/BrowserCalendarConnectionTimerTests.swift`:
- `notConnectedReadDoesNothing` — `BrowserCalendarConnection(directory: tempDir, settings: isolated)` with
  no saved connection → `connected == false`; `read(force: true)` → `busy == false`, `lastAttempt == nil`.
  Call `stop()` in teardown (it invalidates today's timer).

### 4. Implementation
1. Pure policy in the same file:
   ```swift
   enum BrowserCalendarTimerPolicy {
       /// nil = no timer. 2 s during launch retries, 15 s once a read succeeded.
       static func interval(enabled: Bool, connected: Bool, successes: Int) -> TimeInterval? {
           guard enabled, connected else { return nil }
           return successes == 0 ? 2 : 15
       }
   }
   ```
2. `BrowserCalendarConnection`:
   - Remove the timer creation from `init`; add `private func updateTimer()` that compares the policy
     interval with `timer?.timeInterval`; invalidates / creates
     `Timer(timeInterval:repeats:)` with `tolerance = interval * 0.1`, added to `RunLoop.main` `.common`.
   - Call `updateTimer()` at the end of `init`, in `connect` success (`:73-78`) and failure branches, in
     `disconnect()`, in `setEnabled(_:)`, and in `read`'s completion after `successes += 1` and after a failure.
   - Internal `var timerInterval: TimeInterval? { timer?.timeInterval }` for tests.
   - Read cadence after the first success: the 15 s tick lets `session.begin` pass after ≥ 60 s, so reads
     happen every 60–75 s (today 60–62 s; `CalendarConnection` may still trigger at 60 s). State it in the PR.
3. Not done here (owned by final-plan P07/EC7): moving `refreshBrowserCalendar` out of the `if` in
   `CalendarConnection.start` and stopping the timer after the first success.
4. No settings change; macOS 14 OK.

### 5. Tests for the fix
`BrowserCalendarConnectionTimerTests.swift`:
- `policy` — (false, *, *) → nil; (true, false, 0) → nil; (true, true, 0) → 2; (true, true, 3) → 15.
- `noTimerWithoutAConnection` — fresh instance in a temp dir → `timerInterval == nil`.
- `restoredConnectionStartsTheRetryTimer` — write a valid `SavedConnection` with `ConnectionStore(directory:)`
  first, enable via isolated settings → `timerInterval == 2` (the forced read fails in tests: no browser;
  retries keep 2 s). **UNVERIFIED** that `BrowserReader` fails fast without a browser in the test host; if
  it blocks, test only the policy and `noTimerWithoutAConnection`.
- `disconnectStopsTheTimer` — after `disconnect()` → nil. `setEnabled(false)` → nil.

### 6. Manual check
1. Feature off (default): `sample` 10 s → no `BrowserCalendarConnection.read` frames.
2. Settings → Calendar → read a calendar from a browser: connect a Google Calendar tab → reads; after
   the first success the status line keeps updating about once a minute (watch `lastAttempt` in the view).
3. Quit/relaunch with a saved connection → window found within seconds (retry phase).
4. Disconnect → no reads.

### 7. Measurement
`idle 300` with the feature off: wakeups/s −0.5.

### 8. Done when
- [ ] Tests green; manual 1–4 pass; the 60–75 s cadence noted in the PR.

### 9. Risk and rollback
Low. Rollback: revert, or make the policy return 2 for `enabled && connected`.

---

## IDLE-10 — `AgentSettingsSync`: KVO on its keys, folder watch kept

### 1. Problem
`AgentSettingsSync.start()` (`Diduny/Core/Agents/AgentSettingsSync.swift:27-40`) observes
`UserDefaults.didChangeNotification` with no filter (`:35-39`). Any defaults write in the process (selection
button phrase count, clipboard settings, `lastWritten` itself at `:107-110`, …) schedules a check 0.3 s later
(`:161-172`) that builds all 12 values (`currentValues`, `:45-61`; `translationTargetLanguages` decodes JSON
via `translationLanguagePairs`) and **reads the file from disk** to compare (`writeFile`, `:125-132`).

### 2. Behaviour that must not change
- An edit of `~/.config/diduny/settings.dev.json` (DEV) or `settings.json` (release) by an agent, an editor
  or `diduny settings set` (`DidunyCLI/SettingsCommand.swift:47`, atomic write) is applied; invalid values
  are listed under "problems" and the file is rewritten (`applyFile`, `:112-123`).
- A file edit in the same 0.3 s burst as a settings change wins (`pendingFileChange`, `:161-172`).
- A file edited while Diduny was closed is applied at launch (`:29-33`).
- A change in the app to any of the 12 settings reaches the file within ~0.3 s.
- The folder watcher on the parent directory (`watch()`, `:144-156`, mask `.write, .rename, .delete`) stays:
  it is already the DispatchSource the item asks for (research §3: watch the parent dir for atomic saves).
- File content and key set unchanged (`AgentSettings.fileData`); the derived values: `manualSpeechLanguageHints`
  falls back to `favoriteLanguages` (`SettingsStorage.swift:946-952`), `translationTargetLanguages` falls
  back to `translationLanguagePairs` + `manualSpeechLanguageHints` (`:1142-1150`).
- Started only outside unit tests and isolated UI-test builds (`AppDelegate.swift:310-314`).

### 3. Safety net BEFORE the change
Existing `DidunyTests/AgentSettingsTests.swift` (7 tests, static functions). The sync class has no seam
(fixed URL from the bundle id, `SettingsStorage.shared`). Pure refactor first: `init(url: URL = <today's value>, settings: SettingsStorage = .shared, defaults: UserDefaults = .standard, debounce: TimeInterval = 0.3)`;
`currentValues(_ storage: SettingsStorage = .shared)`; `lastWritten` uses the injected `defaults`. Then (pass today):
- `AgentSettingsSyncTests.aSettingChangeReachesTheFile` — temp-dir URL, `IsolatedSettings`; `start()`;
  set `settings.playSoundOnCompletion = false`; post-wait 0.6 s (expectation) → file has `false`.
  **Note:** today the observer listens to `UserDefaults.didChangeNotification` with `object: nil`, so an
  isolated suite change also triggers it.
- `aFileEditIsAppliedAndProblemsListed` — write a file with `whisperLanguage: "uk"` and a bad
  `dictationSilenceAutoStopSeconds: "x"`; wait 0.6 s → setting is `uk`, file lists 1 problem.
- `aDeletedFileIsWrittenAgain` — delete the file while running → after 0.6 s it exists.

### 4. Implementation
1. `SettingsStorage`: `static let agentSyncedDefaultsKeys: [String]` = raw values of `whisperPrompt,
   whisperLanguage, manualSpeechLanguageHints, favoriteLanguages, translationTargetLanguages,
   translationLanguagePairs, fillerWords, messageFormattingMode, dictationSilenceAutoStopEnabled,
   dictationSilenceAutoStopSeconds, meetingSilenceAutoStopEnabled, meetingSilenceAutoStopSeconds,
   speakerIdentificationEnabled, playSoundOnCompletion` (14 keys; `Key` cases at `SettingsStorage.swift:129-189`).
   None contains a dot, so string key paths work with KVO.
2. In `AgentSettingsSync.swift` add a private `final class DefaultsKeysObserver: NSObject` —
   `init(defaults:keys:onChange:)` calls `defaults.addObserver(self, forKeyPath: key, options: [.new], context: &ctx)`
   per key; `observeValue` → `DispatchQueue.main.async { onChange() }` (KVO may call on any thread);
   `invalidate()`/`deinit` remove every observer. One use → not a shared type.
3. `start()`: replace the `didChangeNotification` observer with
   `DefaultsKeysObserver(defaults: settings.defaults, keys: SettingsStorage.agentSyncedDefaultsKeys) { self.scheduleCheck(fileChanged: false) }`.
   Apple: "Key-value observing reports all updates to setting values, regardless of which process made the
   change" (research §3), so `defaults write` from outside is now also seen (today it is not).
4. `writeFile()`: compare with `lastWritten` (in memory, loaded once in `start`) instead of reading the
   file (`:127`); the external-edit path is the folder watcher. Keep the read in `start()` and `applyFile()`.
   Keep `lastWritten` persisted in defaults (launch comparison needs it).
5. Final-plan P22 adds a CI rule `defaults-observer`; `AgentSettingsSync` is on its allowlist — after this
   change it no longer needs the entry; remove it from `scripts/perf_rules_allowlist.txt` if P00 has landed.
6. macOS 14 OK (KVO on `UserDefaults` is old API).

### 5. Tests for the fix
`AgentSettingsSyncTests.swift` (injected temp URL, `IsolatedSettings`, a counting file reader closure
`readFile: (URL) -> Data?` added to init for this test):
- `unrelatedDefaultsWritesDoNothing` — 50 writes of `selectionActions.phraseCount` and `clipboard.*` →
  after 0.6 s: 0 file reads, 0 writes.
- `eachSyncedSettingTriggersAWrite` (parameterized over the 12 names) — change through `SettingsStorage`
  → file updated within 0.6 s. Catches a missing key.
- `favoriteLanguagesChangeUpdatesSpeechLanguagesInTheFile` (derived value).
- `anExternalProcessStyleWriteIsSeen` — write the raw key on a **second** `UserDefaults(suiteName:)` object
  for the same suite → file updated (KVO across instances; **UNVERIFIED** that cfprefsd delivers it inside one process for two instances; if not, drop this test).
- Safety-net tests stay green.

### 6. Manual check
1. `diduny settings set playSoundOnCompletion false --library …dev` → Settings shows it off within 1 s.
2. Toggle "Play sound on completion" in Settings → `cat ~/.config/diduny/settings.dev.json` shows it.
3. Use the selection button 10 times (writes `selectionActions.phraseCount`) → `fs_usage` shows no access
   to `settings.dev.json`.
4. `defaults write ua.com.rmarinsky.diduny.dev whisperLanguage uk` → the file follows within 1 s (new).
5. Delete the file → it is written again.

### 7. Measurement
`idle` has no defaults writes, so little change; `library-large`/`meeting` scenarios (many defaults writes)
→ no `AgentSettingsSync.writeFile` frames; `--fs`: reads of `settings*.json` → 0 except on real changes.

### 8. Done when
- [ ] Refactor + safety tests green on the old observer; new tests green; manual 1–5 pass.

### 9. Risk and rollback
Low. A key missing from the list → that setting stops reaching the file; the parameterized test guards it.
Rollback: revert (notification observer back).

---

## IDLE-11 — Automatic notes on events instead of a 60 s scan

### 1. Problem
`NotesService.start()` (`Diduny/Core/Notes/NotesService.swift:198-214`) runs a 60 s repeating timer that
calls `queueAutomaticNotes()` (`:223-247`): prunes notes of deleted recordings (authoritative library only),
scans **every** recording with `isReady` (trims the whole transcript, `RecordingNote.swift:260-262`) and a
linear `store.note(for:)`, checks `failures.isRetryDue` (decodes JSON from UserDefaults per call,
`:725-732`), queues new jobs, then `runNext()`. A completion observer already exists
(`.recordingTranscriptCompleted`, `:205-211`), posted only by `completeTranscription`
(`RecordingsLibraryStorage.swift:1111`).

### 2. Behaviour that must not change
The four jobs of the tick (design C4) must still happen:
1. **New transcripts** get automatic notes if the writer is set and the transcript finished after the
   feature was turned on (`isCoveredByAutomaticNotes`, meeting timing / voice minimum, `:229-245`) —
   **within a minute** for paths that do not post the notification (final-plan O17: timing stays). Paths
   without the notification: `updateRecording(status: .transcribed/.translated)` (`RecordingsLibraryStorage.swift:1028-1047`)
   from `AppDelegate.swift:852`, `AppDelegate+MeetingRecording.swift:840,919,1031,1069,1094`,
   `AppDelegate+MeetingTranslationRecording.swift:557`; rows added already transcribed; library reloads.
2. **Prune** notes of deleted recordings, only with `hasLoadedLibrary && loadIsComplete` (`:226-228`).
3. **Retry** failed automatic notes: 5, 10, 20 min after the latest failure, max 4 attempts
   (`AutomaticNotesFailures`, `:697-746`).
4. **Blocked jobs** (power adapter, idle 120 s): re-checked by `runNext`'s own 30 s one-shot (`:396-403`) —
   unchanged; the tick's trailing `runNext()` is not needed for them.
Also: nothing is sent when the writer is off; `NotesSettings.startDefaultMeetingNotes()` is still called
before queueing (`:231`); `write(_:)` (manual), backfill, `cancel`, `queuedCount` (IDLE-8 reader), Notes
pages, agent `writeNotes` (`AgentCommandCenter.swift:41,138-142`) unchanged. Started from
`AppDelegate.swift:301`.

### 3. Safety net BEFORE the change
Existing `DidunyTests/NotesQueueTests.swift` (10, incl. `failedAutomaticNotesBackOffAndStop` `:145`,
`automaticNotesCoverARecordingTranscribedAfterTheyWereTurnedOn` `:29`), `NotesTests`, `NotesStoreTests`.
`NotesService` uses `.shared` store and library (`:159-160`), so the scan itself has no seam. Add first:
- `AutomaticNotesFailuresTests.nextRetryDueIsTheEarliestFailurePlusItsDelay` — needs the new pure
  `static func nextRetryDue(_ failures: [UUID: Failure], now: Date) -> Date?` (min over failures with
  `attempts < maxAttempts` of `failedAt + delay(afterAttempts:)`; nil if none). Add the function and
  test together (pure addition, no behaviour change).
- `NotesQueueTests.tickCandidatesMatchToday` — extract the per-recording decision in `:232-244` into
  `nonisolated static func automaticJob(for recording: Recording, hasNote: Bool, state: JobState?, retryDue: Bool,
  meetingTiming:, voiceTiming:, meetingSince:, voiceSince:) -> (waitsForIdle: Bool)?` (pure refactor; the
  loop calls it) and test meeting/voice/too-short/has-note/not-due cases.

### 4. Implementation
1. `NotesService`:
   - New `private var sweepWork: ScheduledWork?`, `private var retryWork: ScheduledWork?`,
     `private let scheduler: DelayScheduler` (internal init param or settable static for tests; the class
     is a singleton — use `init(scheduler: DelayScheduler = TaskDelayScheduler())` and keep `shared`).
   - `start()`: remove `autoTimer` (`:202-204`, property `:153`). Keep the completion observer (immediate
     scan). Then `observeLibrary()` and `scheduleRetry()`; keep the initial `queueAutomaticNotes()`.
   - `observeLibrary()`:
     ```swift
     withObservationTracking {
         _ = library.recordings.count        // registers `recordings` (any element mutation sets the array)
         _ = library.hasLoadedLibrary; _ = library.loadIsComplete
     } onChange: { [weak self] in
         DispatchQueue.main.async { MainActor.assumeIsolated { self?.armSweep(after: 60) } }
     }
     ```
     **UNVERIFIED**: in-place `recordings[i].x = …` mutations trigger observation of `recordings`
     (final-plan U1 asks the same; P16 has the test). The test in section 5 proves it for this use.
   - `armSweep(after delay: TimeInterval)`: if `sweepWork == nil`, schedule; when it fires: `sweepWork = nil`,
     `queueAutomaticNotes()`, `observeLibrary()` (re-register). A library that changes constantly (a meeting
     being recorded) causes at most one scan per 60 s — today's worst case; a library that does not change
     causes none.
   - `scheduleRetry()`: `retryWork?.cancel()`; if `let due = AutomaticNotesFailures.nextRetryDue(failures.all, now: Date())`
     schedule after `max(0, due.timeIntervalSinceNow)` → `queueAutomaticNotes(); scheduleRetry()`.
     Call it in `start()` and right after `failures.record(job.recordingID)` (`:471`).
   - Settings trigger: in `NotesSettings` (`Diduny/Core/Notes/NotesSettings.swift`) post
     `Notification.Name.notesAutomationSettingsChanged` from the private `set(_:_:)` helper (`:214-216`) and
     from the setters of `meetingAutoSince`, `voiceAutoSince`, `waitForPower`. `NotesService` observes it →
     `armSweep(after: 2)`. Grep every `NotesSettings` writer of writer/timing keys and confirm they go
     through these setters (**UNVERIFIED** for all keys).
   - `AutomaticNotesFailures`: keep the decoded dictionary in memory (read once, write-through) — design
     C4 point 3; small and makes `nextRetryDue` cheap.
2. Not done: posting `.recordingTranscriptCompleted` from `updateRecording` (final-plan O17 = no).
   Final-plan P19's "skip an unchanged tick" gate becomes unnecessary (no tick); P19's other points
   (O(1) `note(for:)`, `hasTranscript` without copy, C12e prune of failures) stay with P19.
3. Apple research §5 suggests `NSBackgroundActivityScheduler` for a fallback sweep ≥ 10 min; not needed:
   every source of new work now has an event.
4. No settings change; macOS 14 (`withObservationTracking`).

### 5. Tests for the fix
`NotesQueueTests.swift` / new `NotesTriggerTests.swift` — the sweep/retry logic needs the library seam;
use the existing test pattern for `RecordingsLibraryStorage` with a temp directory if `NotesService` can be
built with an injected library (add `init(library: RecordingsLibraryStorage = .shared, store: NotesStore = .shared, scheduler:)`;
`shared` keeps defaults):
- `noLibraryChangeMeansNoScan` — `start()`; `advance(by: 600)` → `queueAutomaticNotes` ran once (start).
  Count with an internal `scanCount`.
- `aLibraryChangeScansWithinSixtySeconds` — add a transcribed recording via `updateRecording(status: .transcribed)`
  (the path without notification) → `pendingCount == 1`; `advance(by: 60)` → scanCount 2 and the job is queued
  (writer set to a test kind; job will fail fast — assert `states[id] != nil`).
- `manyChangesInAMinuteScanOnce` — 20 mutations → after `advance(60)` scanCount 2.
- `transcriptCompletedScansAtOnce` — post `.recordingTranscriptCompleted` → scan without advancing.
- `aFailureSchedulesTheRetryAtItsDueTime` — record a failure at t0 → retry work at +300 s; `advance(299)` no
  scan; `advance(1)` scan.
- `settingsChangeScansWithinTwoSeconds`.
- Existing `NotesQueueTests`, `NotesTests`, `NotesStoreTests` green.

### 6. Manual check
1. Notes writer set (e.g. a local server), meeting timing "right after".
2. Record a short meeting → notes start right after the transcript (notification path, unchanged).
3. Make a recording that finishes via `updateRecording` (meeting with live transcript kept, the
   `AppDelegate+MeetingRecording.swift:1031` path) → notes start within 60 s.
4. Stop the notes server, record → note fails; restart server → retried ~5 min later without any action.
5. Delete a recording with notes → its note disappears from Notes within 60 s.
6. Idle 10 min: `sample` shows no `queueAutomaticNotes`.

### 7. Measurement
`idle 600`: 0 `queueAutomaticNotes` frames (today 10 scans). `library-large idle 600`: main-thread time
saved ≈ 10 × one whole-library scan (measure one scan with `os_signpost` or `sample` before).

### 8. Done when
- [ ] Pure refactors + safety tests green before; new tests green; manual 2–6 pass.

### 9. Risk and rollback
Medium: a missed trigger = notes start later (next library change, retry, or relaunch). The 60 s
library-change sweep covers every library path, so the only residual gap is a settings change outside the
covered setters. Rollback: restore the 60 s timer line (one line); the rest can stay.

---

## IDLE-12 — Compaction and remote-deletion retries on the system scheduler

### 1. Problem
- `RecordingStorageCompactor.start()` (`Diduny/Core/Services/RecordingStorageCompactor.swift:38-49`): a 15 min
  repeating `Timer` → `schedule()` → `runPass()`, which lists candidates (`storage.compactionCandidates()`,
  directory listing + filter over all rows, design A12) even when nothing changed.
- `AppDelegate+ProviderRouting.swift:243-248` `startRemoteDeletionQueue()`: `process()` at launch and a
  300 s repeating `Timer` for the app life, even with an empty queue (`RemoteDeletionQueue.process()` loops
  over `pending`, `RemoteDeletionQueue.swift:79-85`).

### 2. Behaviour that must not change
- Compactor: work after a transcript completes (observer `:40-44`), 60 s after launch (`:48`), and a
  periodic re-check (~15 min); one file at a time; only while idle and not hot (`mayWork`, `:52-54`);
  `gaveUp` rules (`givesUp`, `:90-96`); started at `AppDelegate.swift:603`, `isIdle` closure `:201-206`.
- Deletion queue: pending deletes survive a restart (file `pending-remote-deletes.json`); retried with
  backoff 5 s · 2^n up to 1 h (`:28-29`, `:97-101`); entries without a key are kept; 401/403 drops and
  notifies once; enqueue call sites already call `process()` at once
  (`AppDelegate+ProviderRouting.swift:235-236`, `RecordingQueueService.swift:657-658`, `BenchmarkEngines.swift:145-146`);
  `resetAuthNotice` on key save (`ElevenLabsKeyModel.swift:254`).
- Retry cadence while something is pending: today ≤ 300 s after `nextAttemptAt`; must stay ≤ 300 s (+ tolerance).

### 3. Safety net BEFORE the change
Existing: `RemoteDeletionQueueTests` (8 tests, e.g. `test_relaunchRetriesPendingDeletes`,
`test_keyRemovalKeepsEntries_savingKeyRetries`), `RecordingsStorageOptimizationTests`
(`test_compactorWaitsWhileTheMacIsBusy_thenCompacts` `:441`, `test_compactorDoesNotWorkWhenTheMacIsHot`,
`test_compactorDoesNotGiveUpWhenWorkStopsTheEncoder`). Add first (pass today):
- `RemoteDeletionQueueTests.test_hasPendingReflectsTheQueue` — needs `var hasPending: Bool { !pending.isEmpty }`
  (pure addition): empty → false; enqueue → true; deleted → false.

### 4. Implementation
1. **SC5** `Diduny/Core/Utilities/BackgroundActivityScheduling.swift`:
   ```swift
   protocol BackgroundActivityScheduling: AnyObject {
       /// Repeats `work` about every `interval` (± tolerance) at the system's choice; `work` calls `done`.
       func start(identifier: String, interval: TimeInterval, tolerance: TimeInterval,
                  qos: QualityOfService, work: @escaping (_ done: @escaping () -> Void) -> Void)
       func stop()
   }
   final class SystemBackgroundActivityScheduler: BackgroundActivityScheduling {
       // NSBackgroundActivityScheduler(identifier:), repeats = true, interval, tolerance, qualityOfService;
       // schedule { completion in work { completion(.finished) } }; stop → invalidate()
   }
   ```
   `NSBackgroundActivityScheduler`: macOS 10.10+, no entitlement, built on XPC Activity (research §5). Timing is
   not guaranteed (may run late on battery) — acceptable for both jobs.
2. Compactor: init param `periodic: BackgroundActivityScheduling = SystemBackgroundActivityScheduler()`;
   in `start()` replace the Timer with
   `periodic.start(identifier: "\(Bundle.main.bundleIdentifier!).storageCompaction", interval: 15 * 60, tolerance: 5 * 60, qos: .utility) { done in DispatchQueue.main.async { MainActor.assumeIsolated { self?.schedule() }; done() } }`.
   The pass keeps its own `mayWork` waiting; `done()` is called at once (the scheduler is only an
   energy-aware clock here). Delete the `timer` property.
3. Deletion:
   - `RemoteDeletionQueue`: add `var hasPending: Bool` and a stored
     `private var onPendingChange: (@Sendable (Bool) -> Void)?` with `func setPendingObserver(_:)`; call it from
     `enqueue` and `apply` after `persist()`.
   - `startRemoteDeletionQueue()`: replace the Timer with a `remoteDeletionRetry: BackgroundActivityScheduling`
     started only while `hasPending`:
     `identifier: "<bundle>.remoteDeletionRetry", interval: 300, tolerance: 60, qos: .utility`, work =
     `Task { await RemoteDeletionQueue.shared.process(); done() }`. Observer: pending true → start (if not
     running); false → `stop()`. At launch: `process()` then start if `hasPending`.
   - Immediate attempt on enqueue: already done by every caller; keep. (Optional: move `process()` into
     `enqueue` — not done, to keep call sites as they are.)
   - Rename `remoteDeletionTimer` (`AppDelegate.swift:250`) to `remoteDeletionRetry` of the protocol type.
   - Apple research proposes 10–15 min for this scheduler; 300 s keeps today's retry cadence. Note: the
     interval is below Apple's "10 minutes or more" guidance; the API accepts it (**UNVERIFIED** how
     strictly the system honours < 10 min).
4. No settings change.

### 5. Tests for the fix
`FakeBackgroundScheduler` (records start/stop, `fire()` runs `work`).
- `RecordingsStorageOptimizationTests.test_compactorUsesTheSystemSchedulerNotATimer` — `start()` →
  `fake.startCount == 1`, interval 900; `fire()` → a pass is scheduled (observable via a counting storage
  or `passCount` internal).
- `RemoteDeletionQueueTests.test_pendingObserverReportsEmptyAndNonEmpty` — enqueue → true; `.deleted` → false.
- `RemoteDeletionRetryTests` (app-level helper extracted from `startRemoteDeletionQueue` into
  `RemoteDeletionRetryController(queue:scheduler:)`): empty queue → scheduler never started; enqueue →
  started; drained → stopped.
- Existing tests green.

### 6. Manual check
1. With no ElevenLabs key: idle 10 min, `sample`/`log stream` → no `RemoteDeletionQueue.process` after launch.
2. With an own ElevenLabs key: transcribe once with ElevenLabs → the remote transcript is deleted at once
   (check `pending-remote-deletes.json` is `[]`).
3. Turn Wi-Fi off, transcribe (fails) / or simulate a 5xx → entry stays; Wi-Fi on → retried within ~5–6 min.
4. Compaction: finish a meeting transcript → `.m4a` appears after the pass as today; launch → backfill after ~60 s.
5. `log show --predicate 'process == "Diduny DEV"' --last 1h | grep -i backgroundactivity` (or `duetd`
   logs) shows the scheduler identifiers registered.

### 7. Measurement
`idle 3600`: Diduny wakeups from these two timers 12 + 4 per hour → 0 (deletion, empty queue) + ~4
(compaction, system-chosen). Too small for `idle 300`; check with `sample` symbols only.

### 8. Done when
- [ ] Tests green; manual 1–5 pass.

### 9. Risk and rollback
Low. The system may delay a run (battery); deletes are privacy work but never block the user. Rollback:
revert (Timers back).

---

## Package plan and conflicts with the final plan

- PR order inside this spec (each is small enough to review alone, but per Roman's "one chat = one PR"
  rule they may ship in one PR as separate commits): SC1 + IDLE-7 → IDLE-8 + IDLE-10 → IDLE-1 + IDLE-2 →
  IDLE-3 → IDLE-4 → IDLE-5 → IDLE-9 → IDLE-11 → IDLE-12.
- Conflicts: IDLE-4 changes `EdgeCommandPanelController.swift`, also touched by P18 (live panels) — land
  IDLE-4 first (final plan: "P03 first"). IDLE-5 touches `SelectionActionsController.swift` and
  `TypingSettingsModel.swift`, also P26/P22 — coordinate. IDLE-9 narrows P07/EC7 (P07 can still stop the
  timer after the first success). IDLE-11 replaces P19's tick gate; P19 keeps C4 points 2–4. IDLE-12 adds
  `hasPending` to `RemoteDeletionQueue` and touches `RecordingStorageCompactor` (A12 in P16 changes
  `runPass` — merge order P16 then IDLE-12, or rebase the small `start()` edit). IDLE-7 is P17's first half
  (SC1 = final-plan S4, with the API above replacing S4's sketch: `schedule` takes a value snapshot that
  may be nil, `writeNow` added for checkpoint writes, `TerminationGuard` injectable).

## Open questions for Roman

1. IDLE-2: accept that, with audio already running in a browser and no audio change, a tab that turns into
   a meeting is found within ≤ 30 s instead of ≤ 1 s? Alternative: a 5 s scan only while a supported app
   has audio and no call is detected (window reads 1/5 of today instead of ~1/30).
2. IDLE-9: after the first successful browser-calendar read, reads come every 60–75 s instead of 60–62 s. OK?
3. IDLE-12: keep the deletion retry at 300 s on `NSBackgroundActivityScheduler` (below Apple's 10 min
   guidance) or move to 10 min (slower provider-side deletion after a failure)?
4. IDLE-6 and the IDLE-5 AXObserver part are deferred with reasons above; confirm.
