# 02 — Calendar and meetings: implementation and verification spec

Scope: the calendar reader, Busy blocks, the browser calendar, the live meeting panel, engine readiness,
the meeting level meter, meeting capture failure paths, live-token coalescing in meetings, and a
measurement of system-audio capture. Read `00-README.md` first (tooling, order, owner decisions D-*,
commit rules). This file is the source of truth for the items below.

All paths are relative to the repository root (`Diduny/…`, `DidunyTests/…`, `DidunyUITests/…`).
Line numbers are from commit `6901b66` and drift; find the code by the quoted names.
"UNVERIFIED" marks a claim that was not proven by reading code or running it. If the code contradicts an
UNVERIFIED claim, follow `00-README.md` 4.3 (stop the item and report).

## Index

| Id | Title | Risk | Phase (README 3.1) | Depends on | Scenario |
|---|---|---|---|---|---|
| CAL-1 | Calendar reads only when something can change; one block pass per change | medium | 7 | CAL-2 shares code; do CAL-1 first | `calendar` (idle 600 s) |
| CAL-2 | Debounce calendar store notifications, no lost refresh, loop guard, linker scope | high (writes to the user's calendars) | 8 | CAL-1; LIB-0 optional | `calendar` |
| CAL-3 | Busy block rewrite loop when a provider drops the URL | high (writes to the user's calendars) | 8 | none (do after CAL-2) | `calendar` |
| CAL-4 | Browser calendar: skip unchanged AX walks, cheaper parsing, bounded memory | medium | 7 | none | `idle` with browser calendar connected |
| MEET-1 | Live meeting panel cost stays flat over a 3-hour meeting | medium | 7 | `LiveTranscriptStore` cache (shared, phase 6), replay tool (T2) | `live-replay`, `meeting --minimized` |
| MEET-2 | `EngineReadinessCache`: no Keychain or Speech probe per view body | medium | 6 (type) + 7 (consumers) | none | `meeting`, `settings-open` |
| MEET-3 | Meeting level meter: one threshold, nothing while minimized | low | 4 | none | `meeting --minimized` |
| MEET-4 | Meeting capture releases everything when start or stop fails | medium (correctness) | 5 | none | none (tests are the gain) |
| MEET-5 | Coalesce live tokens in meeting translation without changing saved text | medium | 7 | MEET-1 | `meeting` (translate variant) |
| MEET-6 | Measure ScreenCaptureKit vs Core Audio process tap (no switch) | low (no app change) | after 7 | none | `audio-playing` + bench |

## Shared components defined here

| Component | File (new or changed) | Used by |
|---|---|---|
| `CalendarRefreshPolicy` (pure struct) | `Diduny/Core/Calendar/CalendarRefreshPolicy.swift` (new) | CAL-1, CAL-2 |
| `CalendarConnection.changeRevision`, `storeChanged()`, `tick()`, `refresh(force:) -> Bool`, injected `clock` | `Diduny/Core/Calendar/CalendarConnection.swift` | CAL-1, CAL-2, week view, Busy blocks settings |
| `CalendarBlockLoopGuard` (pure struct) | `Diduny/Core/Calendar/CalendarBlockLoopGuard.swift` (new) | CAL-2 |
| `CalendarRecordingLinker` moved to its own file with injected closures | `Diduny/Core/Calendar/CalendarRecordingLinker.swift` (new; code moved from `App/AppDelegate+Calendar.swift`) | CAL-1, CAL-2 |
| `CalendarBlocking.needsRewrite(...)` (pure) | `Diduny/Core/Calendar/CalendarBlocking.swift` | CAL-3 |
| `BrowserReadSkipPolicy` (pure) and a generic AX walk seam | `Diduny/Core/Calendar/Browser/BrowserReadSkipPolicy.swift` (new), `BrowserReader.swift` | CAL-4 |
| `CachedDateFormatters` (lock-protected) | `Diduny/Core/Calendar/Browser/CalendarSnapshot.swift` (private type in the same file) | CAL-4 |
| `LiveTranscriptStore` revision + cached final text (`revision`, `finalTextRevision`, `hasFinalText`) | `Diduny/Core/Models/LiveTranscriptStore.swift` | MEET-1, MEET-5 |
| `MeetingTranscriptLines.Row` and a lazy `TranscriptBox` | `Diduny/Features/DictationOverlay/MeetingLiveContent.swift`, `Diduny/Features/DesignSystem/PanelBoxes.swift` | MEET-1 |
| `EngineReadinessCache` (+ `SpeechRecognizerCache`) | `Diduny/Core/Providers/EngineReadinessCache.swift` (new) | MEET-2 and every readiness consumer in all specs (README 3.2) |
| `SystemAudioCapturing` protocol (test seam) | `Diduny/Core/Services/SystemAudioCaptureService.swift` | MEET-4 |
| Overlay-only token coalescer in `MeetingEngineEnvironment` (`flushOverlay`) | `Diduny/App/AppDelegate+MeetingEngineSessions.swift` | MEET-5 |

## Common facts for all items

- Test command (from the repo root, after `./scripts/generate_project.sh` when files were added):

  ```bash
  xcodebuild test -project Diduny.xcodeproj -derivedDataPath build/DerivedData \
    -scheme "Diduny DEV" -destination "platform=macOS,arch=arm64" \
    DEV_APP_NAME="Diduny Tests" DEV_BUNDLE_ID=ua.com.rmarinsky.diduny.dev.testing \
    CODE_SIGN_IDENTITY=- CODE_SIGN_STYLE=Manual DEVELOPMENT_TEAM= ONLY_ACTIVE_ARCH=YES \
    SKIP_REMOTE_MEDIA_RUNTIME=YES -only-testing:DidunyTests/<TestClass>
  ```

  UI tests: same command with `-only-testing:DidunyUITests/<TestClass>`. New Swift files are picked up by
  XcodeGen (`project.yml` uses folder sources); run `./scripts/generate_project.sh` after adding one.
- Unit tests never touch real EventKit, Accessibility, Keychain, `SFSpeechRecognizer`, ScreenCaptureKit
  or Core Audio. Each item below names the closure or protocol that replaces the system API.
- Logs: `Log.<category>` (`Diduny/Core/Utilities/Logger.swift`, subsystem `ua.com.rmarinsky.diduny`).
  New log lines in this spec use only counts, ids, booleans and error codes as `privacy: .public`.
  Event titles, notes, URLs and calendar names stay private. Calendar code today logs with `Log.app`;
  keep that category.
- Log stream for manual checks of the DEV app:

  ```bash
  log stream --style compact --predicate 'subsystem == "ua.com.rmarinsky.diduny" AND (eventMessage CONTAINS "[Calendar" OR eventMessage CONTAINS "[BrowserCalendar")'
  ```

- If `scripts/perf/measure.sh` does not exist yet when an item is done, use the fallback: launch the
  DEV app, wait 60 s, then

  ```bash
  PID=$(pgrep -x "Diduny DEV"); T0=$(ps -o cputime= -p $PID); sleep 600; T1=$(ps -o cputime= -p $PID)
  # CPU % = (T1 - T0 in seconds) / 600 * 100
  footprint -p $PID | grep -i "phys_footprint"
  ```

  and count log lines with the log stream above piped to `grep -c`.
- New tests that need a new API go into the item's own commit; the "safety net" tests go into commit C1
  (README 3.3) and must pass on today's code.
- Guard rules (`scripts/check_perf_rules.sh`, README 2.8) that this spec adds:

  | id | Hit | Message |
  |---|---|---|
  | `calendar-fetchedAt-view` | `fetchedAt` in `Diduny/Features/` on a line with `.task(id:` or `reloadKey` | use `changeRevision` (CAL-1) |
  | `meeting-segments-write` | `\.segments\s*=` or `\.segments\.(append|remove)` outside `LiveTranscriptStore.swift` | segments are private(set) (MEET-1) |
  | `readiness-direct` | as in README 2.8, plus `LiveEngineReadinessSource\(\)` anywhere outside `EngineReadinessCache.swift` and `LiveEngineReadinessSourceTests` | MEET-2 |

---

# CAL-1 — Calendar reads only when something can change; one block pass per change

Old plan ids: P07 EC1, EC2 (part), EC3 (part), C16. Owner decisions: D-26.

## 1. Problem

- `Diduny/Core/Calendar/CalendarConnection.swift:433-449` `start()`: a 15 s loop. Every 60 s
  (`fetchedAt` older than 60 s) it calls `refresh()`, which reads 8 days of events through EventKit
  (`SystemCalendarSource.read`, window now − 1 day … now + 7 days, `SystemCalendarSource.swift:20`).
- `refresh()` (`CalendarConnection.swift:303-327`) then, on **every** read, even when nothing changed:
  assigns `calendars`, `meetings` (both `@Observable`, so every observer re-renders), calls
  `onRefresh?()` (the recording linker scans the whole library, `AppDelegate+Calendar.swift:19-22`), and
  starts `syncBlocksNow()`. One block pass reads every event of all writable calendars for
  `blockWeeks` (1–8 weeks, `SystemCalendarSource.syncBlocks:126`) and plans changes. Idle cost: 60
  EventKit reads and 60 block passes per hour, plus `calaccessd` work.
- `CalendarMeeting.joinURL(in:)` (`CalendarMeeting.swift:164`) creates an `NSDataDetector` per call; it
  runs for the url, location and notes of every event on every read. `cleanedNotes` (`:140`) compiles
  several regular expressions per call through `replacingOccurrences(of:options:.regularExpression)`.
- `Features/Calendar/CalendarWeekView.swift:53` keys `.task(id:)` on `connection.fetchedAt`, so the open
  week view re-reads EventKit (`load()`, possibly weeks beyond the 8-day snapshot) every minute.
  `Features/Calendar/BusyBlocksSettingsView.swift:79` puts `fetchedAt` into `reloadKey` with the same
  effect.

## 2. Behaviour that must not change

User-visible:
1. The 300 s freshness rule: `hasFreshSnapshot` (`:329-332`), `CalendarReminderLedger.dueEarly/due`
   (`CalendarMeeting.swift:83-131`, reject `fetchedAt` older than 300 s), `currentMeetings`,
   `joinFromMenu` (refreshes when stale, `:420`). Reminders, the early reminder and Join keep working
   with no gap during a long idle period.
2. A meeting added, moved, cancelled or declined in any calendar shows in the menu, the reminder and the
   Meetings page within seconds when EventKit posts `EKEventStoreChanged` (today: the observer refreshes
   at once). Without a notification it shows within 60 s while a meeting is near (see 4.1), else within
   240 s (today 60 s; still inside the 300 s rule).
3. Reminders: `deliverReminders()` runs every 15 s tick as today (`start()` calls it each tick).
   `menuClock` updates every 15 s (menu countdowns, `CalendarSettingsSection.swift:385`).
4. `onTick` (stop prompt `offerStopIfLinkedMeetingEnded`) every 15 s as today.
5. "Last read" caption (`CalendarSettingsSection.swift:128`) keeps showing the time of the last
   successful read. A failed read sets `fetchedAt = nil` and `error` as today.
6. The Refresh button (`CalendarSettingsSection.swift:74`) reads at once and runs one block pass, as today.
7. Busy blocks: every setting change keeps its immediate pass (`setMainCalendar`, `setBlocks`,
   `setBlocked`, `setBlocking`, `updateBlocking`: `syncBlocksNow()` at `:508,:514,:610,:634,:658`). A
   change of any source event produces a pass within seconds (store notification). The blocks a pass
   writes for a given request are byte-identical to today (same `CalendarBlocking.plan`, same request).
   After a pass with failures, the next pass comes within 60 s ("Diduny will try again in a minute").
8. Week view (`CalendarWeekView`): shows the same events; reloads when the week changes, on the "reload"
   counter (`reloads`), and when the calendar data changed. The now-line and the fading of past events
   keep moving forward at least once a minute.
9. Busy blocks settings preview (`BusyBlocksSettingsView`): reloads when any rule changes (today's
   `reloadKey` without `fetchedAt`) and when calendar data or placed blocks changed.
10. Linker: a meeting recording that finishes is linked to its calendar event within about 60 s (today:
    next refresh, ≤ 60 s). A selection change re-tries all recordings (today: `selection` key).
11. Calendar disconnect, reconnect, the blocking offer, `removeBlocks` on disconnect: unchanged.
12. Join Next Meeting / Record Current Meeting intents (`AppDelegate+Calendar.swift:220-260`): unchanged
    (they call `refresh()` when `currentMeetings` is empty).
13. Silence auto-stop reads `CalendarConnection.shared.meetings` (`AppDelegate+SilenceAutoStop.swift:69`);
    the meeting list content is the same as today at every moment where a read happened.
14. Browser calendar: `refreshBrowserCalendar?()` still runs at least once a minute (its own 60 s gate in
    `SyncSession`).

Callers and consumers to keep compiling and behaving: `MenuBarContentView.swift:126`,
`CalendarReminderController.swift:42,247,458`, `UITestCalendar.swift` (builds a `CalendarConnection` with
closures; DEBUG sample), all tests in `CalendarConnectionTests`, `CalendarBlockingTests`,
`CalendarMeetingTests`, `MeetingLiveLibraryRowTests` (linker). DidunyCLI: does not use the live
calendar (it reads only `recording.calendarMeeting` in `Render.swift`, `Guide.swift`); no CLI change.

## 3. Safety net before the change (commit C1, must pass on today's code)

New file `DidunyTests/CalendarRefreshCharacterizationTests.swift` (`@MainActor final class`):

1. `testRefreshAssignsMeetingsOfSelectedCalendarsOnly` — fake `read` returns 2 calendars and 3 meetings
   (one in a deselected calendar); after `connect()` and `refresh()`: `meetings.map(\.id)` equals the 2
   selected ids, `fetchedAt` not nil, `error` nil.
2. `testRefreshFailureClearsFetchedAtAndKeepsRows` — second `read` throws; `fetchedAt == nil`, `meetings`
   unchanged, `error` not nil.
3. `testEveryRefreshRunsOneBlockPassWhenBlockingIsOn` — documents today: blocking on (answer the offer),
   count `syncBlocks` calls over 3 `refresh()` with the same snapshot → 3 passes (use the `settle`
   helper of `CalendarBlockingTests`, copy it). Mark the test with a comment "today's behaviour; CAL-1
   changes the count to 1" and delete it in the CAL-1 commit (replaced by 5.3).
4. `testJoinURLAndCleanedNotesGolden` — table of 12 inputs (Zoom, Meet, Teams links in url, location and
   notes; Teams "Join" blocks; long notes; empty) → expected `joinURL(in:)` and `cleanedNotes` outputs,
   captured from today's code. These outputs must not change after the static regex/detector change.

Existing tests that must stay green unchanged: `CalendarMeetingTests` (line 25 already pins the 300 s
rule), `CalendarConnectionTests` (all), `CalendarBlockingTests` (all, including
`testTwoCopiesOfOneInvitationInAnAccountGetOneBlockAndTheExtraBlockIsRemoved`,
`testPlacedBlocksThatMatchAreLeftAloneSoPassesSettle`), `MeetingLiveLibraryRowTests` (linker).

## 4. Implementation

Assumptions: `EKEventStoreChanged` arrives on the main queue in bursts and carries no changed range
(Apple: "refetch"); a commit by this process also posts it — UNVERIFIED for the same process, harmless
either way (one extra idempotent pass). macOS 14 APIs only; nothing new needs a newer macOS.

4.1 New `Diduny/Core/Calendar/CalendarRefreshPolicy.swift`:

```swift
/// When the calendar is read and when Busy blocks are planned again. Pure; times come from the caller.
enum CalendarRefreshPolicy {
    static let nearInterval: TimeInterval = 60      // a meeting is near or running
    static let farInterval: TimeInterval = 240      // < 300 s freshness rule
    static let blockRetry: TimeInterval = 60        // after a pass with failures
    static let blockFallback: TimeInterval = 600    // no notification came (D-26)

    /// A selected meeting runs now or starts within the reminder lead + 2 minutes.
    static func meetingIsNear(_ meetings: [CalendarMeeting], now: Date, reminderMinutes: Int) -> Bool {
        let horizon = now.addingTimeInterval(TimeInterval((reminderMinutes + 2) * 60))
        return meetings.contains { $0.end > now && $0.start <= horizon }
    }
    static func readInterval(_ meetings: [CalendarMeeting], now: Date, reminderMinutes: Int) -> TimeInterval {
        meetingIsNear(meetings, now: now, reminderMinutes: reminderMinutes) ? nearInterval : farInterval
    }
    /// nil fetchedAt, or the clock moved back, also counts as due.
    static func readDue(fetchedAt: Date?, now: Date, interval: TimeInterval) -> Bool {
        guard let fetchedAt else { return true }
        let age = now.timeIntervalSince(fetchedAt)
        return age < 0 || age >= interval
    }
    static func blockPassDue(lastPass: Date?, lastPassFailed: Bool, now: Date) -> Bool {
        guard let lastPass else { return true }
        let age = now.timeIntervalSince(lastPass)
        return age < 0 || age >= (lastPassFailed ? blockRetry : blockFallback)
    }
}
```

`meetings` passed in is `connection.meetings` (already filtered to selected calendars).

4.2 `CalendarConnection` changes:

- Add `private let clock: () -> Date` as a new last init parameter `clock: @escaping () -> Date = Date.init`.
  Replace `Date()` inside `refresh`, `hasFreshSnapshot`, `start`, `deliverReminders`, `syncBlocksNow`,
  `blockRequest` default with `clock()`. Keep every other `Date()` as is.
- Add observable `private(set) var changeRevision = 0` (one counter for "calendar data may differ";
  no second counter). It increments when:
  a read gives a different snapshot (below), `storeChanged()` is called (CAL-2), or a block pass applied
  ≥ 1 change (`CalendarBlockResult.applied`, CAL-2; until CAL-2 lands, use `result.count != blockCount ||
  result.blockedIn != blockedIn`).
- Add `private struct SnapshotKey: Equatable { calendars: [CalendarChoice]; defaultCalendarID: String?;
  meetings: [CalendarMeeting]; selected: Set<String> }` and `private var lastSnapshot: SnapshotKey?`
  (`CalendarChoice` and `CalendarMeeting` are `Equatable`, verified). Set it to nil in `disconnect()` and in
  `stop()`.
- `@discardableResult func refresh(selectInitialCalendars: Bool = false, force: Bool = false) async -> Bool`
  (returns `changed`; `false` on every early return and on failure):
  1. Keep the guard, `generation`, `busy`, the `read` call, the generation check, the
     `selectInitialCalendars` branch, `migrateNoBlockAccountsIfNeeded()`, `keepMainCalendars()` exactly.
  2. Build `let shown = snapshot.meetings.filter { configuration.selected.contains($0.calendarID) }.map(allowedDetails)`
     and `let key = SnapshotKey(...)`. `let changed = force || selectInitialCalendars || key != lastSnapshot`.
  3. Always: `fetchedAt = clock(); error = nil; busy = false`.
  4. If `changed`: assign `calendars` and `defaultCalendarID` only when different, assign `meetings = shown`,
     `lastSnapshot = key`, `changeRevision += 1`, `onRefresh?()`, `Task { await self.syncBlocksNow() }`.
  5. Always: `deliverReminders()`.
  6. Log once per read: `Log.app.info("[Calendar] read changed=\(changed, privacy: .public) meetings=\(shown.count, privacy: .public)")`.
  7. Catch branch unchanged; also set `lastSnapshot = nil` so the next good read counts as a change.
- `CalendarSettingsSection.swift:74` Refresh button: `await connection.refresh(force: true)`.
- Extract the loop body of `start()` into `func tick() async` (internal, for tests):

  ```swift
  func tick() async {
      let now = clock()
      menuClock = now
      let interval = CalendarRefreshPolicy.readInterval(meetings, now: now, reminderMinutes: configuration.reminderMinutes)
      let changed = CalendarRefreshPolicy.readDue(fetchedAt: fetchedAt, now: now, interval: interval) ? await refresh() : false
      refreshBrowserCalendar?()                    // every tick; the browser has its own 60 s gate
      // A changed read already started a pass; do not start a second one in the same tick.
      if !changed, CalendarRefreshPolicy.blockPassDue(lastPass: lastBlockPassAt, lastPassFailed: lastBlockPassFailed, now: clock()) {
          await syncBlocksNow()
      }
      deliverReminders()
      onTick?()
  }
  ```

  `start()` loop: `await self.tick()` then sleep 15 s (unchanged interval).
- `syncBlocksNow()`: add `private var lastBlockPassAt: Date?` and `private var lastBlockPassFailed = false`;
  set at the end of each loop iteration: `lastBlockPassAt = clock()`, `lastBlockPassFailed = result.failures > 0`
  (or `true` in the catch). Add `Log.app.info("[CalendarBlocks] pass failures=\(result.failures, privacy: .public) blocks=\(result.count, privacy: .public)")`.
  Note: `syncBlocksNow` returns early when blocking is off; then `lastBlockPassAt` stays nil and
  `blockPassDue` is true every tick, but the early guard costs nothing. Keep it that way.
- Wake observer (`AppDelegate+Calendar.swift:33-38`): keep `resetReminderSession()`; call
  `await CalendarConnection.shared.refresh(force: true)` so a wake also runs one block pass (the machine
  may have slept across a day change).

4.3 `CalendarMeeting.swift`: replace per-call construction with `private static let` instances:
`static let linkDetector = try? NSDataDetector(types: NSTextCheckingResult.CheckingType.link.rawValue)`
and one `static let` `NSRegularExpression` per pattern now used in `cleanedNotes` (same pattern
strings, same options; use `regex.stringByReplacingMatches(in:range:withTemplate:)` with the same
template strings). `NSDataDetector` and `NSRegularExpression` are thread-safe for matching (Apple docs);
`SystemCalendarSource` is an actor that calls them off the main thread — fine.
Check: test 3.4 stays green.

4.4 Views:
- `CalendarWeekView.swift:53`: replace `connection.fetchedAt?.timeIntervalSince1970 ?? 0` with
  `connection.changeRevision`. To keep the now-line and fading moving (2.8), read `connection.menuClock` in
  `body` where `Date()` is used for the now-line offset (`:214`) and `faded` (`:226`): pass
  `connection.menuClock` instead of `Date()`. UNVERIFIED that no other part of the view depended on the
  minute reload; check the view by hand (section 6).
- `BusyBlocksSettingsView.swift:79`: replace the `fetchedAt` element with `String(connection.changeRevision)`.

4.5 Linker trigger (behaviour 2.10). Move `CalendarRecordingLinker` (code unchanged, same API
`run(storage:connection:)`, `calendarChanged()`) from `App/AppDelegate+Calendar.swift:161-217` to new
`Diduny/Core/Calendar/CalendarRecordingLinker.swift`. In `setupCalendarIntegration()`, keep the
`onRefresh` hook and add to the `onTick` closure a call `self.runLinkerIfDue()`:

```swift
// AppDelegate+Calendar.swift
private static var lastLinkerRun = Date.distantPast
func runLinkerIfDue(now: Date = Date()) {
    guard now.timeIntervalSince(Self.lastLinkerRun) >= 60 || now < Self.lastLinkerRun else { return }
    Self.lastLinkerRun = now
    Task { @MainActor in await calendarRecordingLinker.run(storage: .shared, connection: .shared) }
}
```

If LIB-0 (`04-library-notes-pages.md`) has landed and provides `RecordingsLibraryStorage.libraryRevision`,
run the linker when that revision changed instead of every 60 s (store the last seen revision); else
keep the 60 s rule. (Use a stored property on AppDelegate instead of `static var` if AppDelegate already
has a calendar state block next to `calendarRecordingLinker`, `AppDelegate.swift:226`.)

Settings: none added. No migration.

## 5. Tests for the fix

File `DidunyTests/CalendarRefreshPolicyTests.swift` (pure):
1. `testFarIntervalWhenNoMeetingIsNear` → 240; `testNearIntervalForARunningMeeting` (start −10 min, end
   +20 min) → 60; `testNearIntervalWithinReminderLeadPlusTwoMinutes` (reminderMinutes 5, start +6 min →
   60; +8 min → 240).
2. `testReadDue`: nil → true; age 59 with 60 → false; 60 → true; negative age → true.
3. `testBlockPassDue`: nil → true; failed and age 60 → true; ok and age 599 → false; 600 → true.
4. `testFarIntervalStaysInsideFreshnessRule`: `farInterval + 15 (tick) < 300`.

File `DidunyTests/CalendarConnectionRefreshTests.swift` (`@MainActor`; fake `read`, `syncBlocks`,
counting closures; clock is a `var now` captured by the `clock` closure; drive with `await tick()`; use a
`settle` helper like `CalendarBlockingTests.settle`):
1. `testUnchangedSnapshotDoesNotReassignMeetingsOrRunBlocks` — blocking on; 3 reads of the same
   snapshot → `changeRevision` increments once, `syncBlocks` count 1, `onRefresh` count 1, `fetchedAt`
   updated each time.
2. `testChangedSnapshotRunsOneBlockPassAndOneLinkerHook` — second snapshot adds a meeting → +1 pass,
   +1 `onRefresh`, `meetings` contains the new id.
3. `testDeselectingACalendarCountsAsAChange` — `selectCalendar(id, selected: false)` then `settle` → one
   more pass (the selection is part of `SnapshotKey`).
4. `testTicksReadEvery240sWhenIdleAnd60sNearAMeeting` — advance `now` by 15 s per tick for 600 s with no
   near meeting → reads = 3 (t=0, 240, 480); with a meeting starting at t+300 s and reminderMinutes 5 →
   reads every 60 s from t≈0.
5. `testFreshnessNeverLapsesDuringIdle` — over 3 600 s of ticks with no meeting near, at every tick
   `hasFreshSnapshot == true` after the first read.
6. `testFailedPassRetriesAfter60s` — `syncBlocks` returns `failures: 1` once → next pass at the tick
   ≥ 60 s later; then success → next pass only after 600 s.
7. `testRefreshButtonForcesAPass` — `refresh(force: true)` with an unchanged snapshot → +1 pass.
8. `testReadFailureThenSameSnapshotCountsAsChange` — read ok, read throws, read ok (same snapshot) →
   `changeRevision` +2 total (first and third), `fetchedAt` nil after the second.

No real EventKit: `CalendarConnection` takes `read`, `readRange`, `syncBlocks`, `removeBlocks` closures
(verified) — use them. No UI test needed (no visible surface change); the menu sample (`--ui-testing-calendar=sample`)
keeps working because `UITestCalendar` builds the connection through the same init (new param has a default).

## 6. Manual check in the DEV app

1. Connect calendars, turn Busy blocks on. Open Console with the log stream from "Common facts".
2. Leave the app idle 10 min with no meeting in the next 10 min. Expected: `[Calendar] read changed=false`
   about every 4 min (3 lines), `[CalendarBlocks] pass` 1 line (the fallback), no `[CalendarBlocks]
   applied`.
3. Add an event in Calendar.app 2 hours ahead. Expected within 5 s: `[Calendar] read changed=true`, one
   `[CalendarBlocks] pass`, the Busy block appears in the other account, the menu lists the event.
4. Create an event starting in 6 min (reminder 5 min). Expected: reads every 60 s; early reminder and
   reminder appear at the same times as on today's build.
5. Open Meetings → Calendar week. Watch 3 minutes: the now-line moves; no flicker each minute. Add an
   event in Calendar.app for this week: it appears within seconds.
6. Settings → Calendar → Refresh: "Last read" updates, one block pass logged.
7. Finish a short meeting recording (record-only, 10 s) during a calendar event: it is linked within 60 s.

## 7. Measurement

Scenario `calendar` (= `idle` 600 s with `--log-count '[CalendarBlocks] pass'`), and also count
`[Calendar] read` with a second run. Expected: EventKit reads 10 → ≤ 3; block passes 10 → 1;
`[CalendarBlocks] applied` 0; `cpu_avg_app` lower (expected −30 % or more of the idle calendar share;
UNVERIFIED size); wakeups not higher. Also note `calaccessd` CPU with
`ps -o cputime= -p $(pgrep -x calaccessd)` at start and end (manual addition to `notes=`).

## 8. Done when

- [ ] Tests 3.1, 3.2, 3.4 green before and after; 3.3 removed in this commit and replaced by 5.1–5.8.
- [ ] All existing calendar and linker tests green without edits (except the Refresh call site).
- [ ] `grep -n "fetchedAt" Diduny/Features` shows only the "Last read" caption.
- [ ] Guard rule `calendar-fetchedAt-view` and `formatter` pass for the changed files.
- [ ] `calendar` measurement shows ≤ 3 reads and 1 pass in 600 s idle; compare.sh `verdict=ok`.
- [ ] Manual steps 2–7 pass.

## 9. Risk and rollback

Medium. Risk: a change that EventKit does not notify (rare; for example some CalDAV pushes) shows up to
240 s late instead of 60 s, still inside the 300 s rule; blocks 2–8 weeks ahead may come up to 10 min late
without a notification (D-26). Risk: the week view depended on the minute reload in a way not seen in
code (UNVERIFIED) — manual step 5. Rollback: revert the item commit; no stored data or setting changes.

---

# CAL-2 — Debounce store notifications, no lost refresh, loop guard, linker scope

Old plan ids: P07 EC2, EC3, EC4 (loop guard part). Owner decisions: D-25, D-26. Phase 8 (writes to the
user's calendars).

## 1. Problem

- `App/AppDelegate+Calendar.swift:27-32`: every `EKEventStoreChanged` runs
  `calendarRecordingLinker.calendarChanged()` (clears **all** attempted recordings) and `refresh()` at once.
  EventKit posts bursts of 5–10 notifications for one sync (Apple research). Each one: an 8-day read; the
  linker then re-reads EventKit for **every** unlinked meeting recording of the whole library
  (`CalendarRecordingLinker.run`, one `readMeetings` per window).
- `refresh()` drops a call while `busy` (`guard … !busy else { return }`, `:304`). A notification that
  arrives during a read is lost, so the snapshot may miss the newest change until the next timer read.
- Diduny's own block commits (`SystemCalendarSource.syncBlocks:219`) post `EKEventStoreChanged` too
  (UNVERIFIED for the same process). With CAL-1 a store change triggers a block pass; if a provider
  changes what Diduny wrote (CAL-3), pass → commit → notification → pass… can loop.

## 2. Behaviour that must not change

1. Every external change still produces a read and (if blocking is on) a block pass within about 2 s
   of the last notification of a burst.
2. A notification that arrives during a read is not lost: one more read runs after the current one.
3. Recordings of the last 30 days that matched nothing are tried again after any calendar change (today:
   all recordings). Recordings older than 30 days are tried again once per app launch and on a calendar
   selection change (D-25). Manual linking (`chooseCalendarMeeting`) is unchanged.
4. Busy blocks written for a given request: identical to today. Setting changes keep their immediate pass.
5. Everything in CAL-1 section 2.

## 3. Safety net before the change (C1)

In `DidunyTests/CalendarRefreshCharacterizationTests.swift`:
1. `testRefreshDuringARunningReadIsDroppedToday` — `read` closure suspends on a continuation; call
   `refresh()` twice; resume; count reads = 1. Comment: "today's behaviour; CAL-2 makes it 2". Removed in
   the CAL-2 commit and replaced by 5.2.
2. Linker: existing `MeetingLiveLibraryRowTests.testPastMeetingRecordingsLinkToCalendarEventsWithoutOverridingThePerson`
   pins that a recording that matched nothing is not read again (`ranges.count == 1`). Add
   `testCalendarChangedRetriesUnmatchedRecordings` in `MeetingLiveLibraryRowTests`: after one run with no
   match, `calendarChanged()`, run again → the range is read again (2 reads). Passes today.

## 4. Implementation

4.1 `CalendarConnection.storeChanged()` with a trailing debounce:

```swift
/// EKEventStoreChanged: one read and one block pass after the burst ends.
func storeChanged() {
    changeRevision += 1
    storeChangeTask?.cancel()
    storeChangeTask = Task { [weak self, storeChangeDelay] in
        do { try await Task.sleep(for: storeChangeDelay) } catch { return }
        guard let self else { return }
        await self.refresh()
        if self.blockLoopGuard.allowsStoreTriggeredPass(now: self.clock()) {
            await self.syncBlocksNow()          // also when the 8-day snapshot is equal: the change may be weeks ahead
        }
    }
}
```

New init parameter `storeChangeDelay: Duration = .milliseconds(1500)`; tests pass `.zero`. Store
`private var storeChangeTask: Task<Void, Never>?`; cancel it in `stop()` and `disconnect()`.
Note: if `refresh()` detects a change it already starts a pass; `syncBlocksNow` coalesces
(`blockSyncAgain`), so at most one extra pass runs. Accept that.

4.2 No lost refresh: add `private var refreshAgain = false`. In `refresh`, replace the early `return`
when `busy` with: `if busy { refreshAgain = true; return }` (keep `guard configuration.connected`). At the
end of a successful or failed read (after `busy = false`), `if refreshAgain { refreshAgain = false; await refresh() }`.
Keep `connect()`'s `!busy` guard as is. `disconnect()` and `stop()` set `refreshAgain = false`.

4.3 Loop guard, new `Diduny/Core/Calendar/CalendarBlockLoopGuard.swift`:

```swift
/// Stops store-triggered block passes for 30 min when passes keep writing (a provider rewrites blocks).
struct CalendarBlockLoopGuard {
    static let window: TimeInterval = 300, limit = 5, pause: TimeInterval = 1800
    private(set) var writingPasses: [Date] = []
    private(set) var pausedUntil: Date?
    /// Returns true when this record turned the pause on (log it once).
    mutating func record(applied: Int, at now: Date) -> Bool {
        writingPasses.removeAll { now.timeIntervalSince($0) > Self.window }
        guard applied > 0 else { return false }
        writingPasses.append(now)
        guard writingPasses.count >= Self.limit, pausedUntil.map({ now >= $0 }) ?? true else { return false }
        pausedUntil = now.addingTimeInterval(Self.pause); writingPasses = []
        return true
    }
    func allowsStoreTriggeredPass(now: Date) -> Bool { pausedUntil.map { now >= $0 } ?? true }
}
```

- `CalendarBlockResult` (`CalendarBlocking.swift:286`) gains `var applied = 0`. In
  `SystemCalendarSource.syncBlocks`, set `result.applied = changes.count - result.failures(changes part) + noteChanges`
  — simplest correct form: count successful saves/removes in the change loop (`applied += 1` after each
  successful `save`/`remove`) plus `noteChanges`. Change the existing log to
  `"[CalendarBlocks] applied \(result.applied) changes, \(result.count) blocks"` (same prefix).
  `CalendarBlockResult` is `Equatable`; the new field with default 0 keeps `CalendarBlockResult()` and
  tests that compare results compiling (check `CalendarBlockingTests` for `==` on results).
- `CalendarConnection` holds `private var blockLoopGuard = CalendarBlockLoopGuard()`; `syncBlocksNow`
  calls `if blockLoopGuard.record(applied: result.applied, at: clock()) { Log.app.notice("[CalendarBlocks] loop guard: store-triggered passes paused 30 min") }`.
- Only `storeChanged()` checks the guard. Setting changes, Refresh, wake, the 60 s retry and the 600 s
  fallback still run, so blocks still converge at most every 10 min even while paused.

4.4 Observer in `setupCalendarIntegration()`:

```swift
calendarStoreObserver = NotificationCenter.default.addObserver(forName: .EKEventStoreChanged, object: nil, queue: .main) { [weak self] _ in
    MainActor.assumeIsolated {
        self?.calendarRecordingLinker.calendarChanged(since: Date().addingTimeInterval(-30 * 86400))
        CalendarConnection.shared.storeChanged()
    }
}
```

(`queue: .main` makes `assumeIsolated` valid.) The linker itself runs from the CAL-1 trigger (≤ 60 s) and
from `onRefresh` when the snapshot changed.

4.5 Linker scope (`Core/Calendar/CalendarRecordingLinker.swift`, moved in CAL-1):
- `attempted: Set<UUID>` → `attempted: [UUID: Date]` (id → recording start).
- In `run`, `attempted.merge(pending.map { ($0.id, $0.start) }) { $1 }` where it now does `formUnion`;
  the filter uses `attempted[$0.id] == nil`.
- New `func calendarChanged(since: Date) { attempted = attempted.filter { $0.value < since } }`. Keep
  `calendarChanged()` (clears all) for the selection-change path inside `run` (it already resets on a new
  selection key) and for tests.

Settings: none. Data: none.

## 5. Tests for the fix

`DidunyTests/CalendarConnectionRefreshTests.swift` (add):
1. `testBurstOfStoreChangesGivesOneReadAndOnePass` — `storeChangeDelay: .milliseconds(20)`; call
   `storeChanged()` 8 times in a row; wait 200 ms + settle → reads +1, passes +1, `changeRevision` +8 or
   more (each call bumps).
2. `testRefreshDuringARunningReadRunsOnceMore` — continuation-gated `read`; two `refresh()` calls → 2 reads.
3. `testStoreChangeWithEqualSnapshotStillRunsAPass` — same 8-day snapshot → 1 pass (the change may be
   weeks ahead).
4. `testLoopGuardPausesStoreTriggeredPasses` — `syncBlocks` returns `applied: 1` every time; 5 store
   changes 10 s apart (advance the fake clock) → 5 passes; the 6th store change → no pass; a setting
   change (`updateBlocking { $0.skipFree.toggle() }`) → a pass; after +1 800 s a store change → a pass.

`DidunyTests/CalendarBlockLoopGuardTests.swift` (pure): `record` returns true exactly once at the 5th
writing pass in 300 s; passes with `applied == 0` never count; entries older than 300 s drop; pause ends
at +1 800 s.

`DidunyTests/MeetingLiveLibraryRowTests.swift` (add): `testCalendarChangedSinceRetriesOnlyRecentRecordings`
— two unmatched recordings, 5 and 40 days old; run (2 windows read); `calendarChanged(since: now − 30 d)`;
run → only the recent window is read (1 more read); a new `CalendarRecordingLinker()` (relaunch) reads both.

No real EventKit: closures as in CAL-1. `EKEventStoreChanged` is not posted in tests; tests call
`storeChanged()` directly.

## 6. Manual check in the DEV app

1. Blocking on. In Calendar.app, drag one event 30 min later. Expected in the log within ~2 s: one
   `[Calendar] read changed=true`, one or two `[CalendarBlocks] pass`, one `[CalendarBlocks] applied 1 …`
   (the block moved), then a pass with no `applied` line (own commit settled).
2. Add 5 events quickly with copy-paste. Expected: 1–2 reads, not 5–10.
3. Record a 10 s meeting during an event that you then create in Calendar.app (event created after the
   recording): the recording links within ~60 s.

## 7. Measurement

`calendar` 600 s with a script that touches the calendar once per minute (AppleScript
`tell application "Calendar" to set summary of (first event of calendar "<test calendar>") to "perf " & (random number)`;
create a test calendar for this, never touch real events). Count `[Calendar] read` and
`[CalendarBlocks] pass`: expected about 10 each (one per touch), not 50–100; `[CalendarBlocks] loop guard`
0. Without touches: as CAL-1.

## 8. Done when

- [ ] Tests 5.x green; 3.1 replaced; all calendar tests green.
- [ ] Manual steps 1–3 pass; no duplicate Busy blocks in the target account after step 2.
- [ ] Measurement shows one read per burst; compare.sh ok.

## 9. Risk and rollback

High only because it changes when Diduny writes to calendars; it does not change what it writes.
Risk: a provider that rewrites blocks makes passes pause for 30 min (blocks still converge on the 10 min
fallback). Rollback: revert the commit; the debounce and guard have no stored state.

---

# CAL-3 — Busy block rewrite loop when a provider drops the URL

Old plan id: P07 EC4. Owner decisions: D-22 (marker line in notes when the note is off), D-23 (owner
check on real Exchange and Google accounts). Keep commit `6901b66` (one block per invitation that is in
a calendar twice) and its test `testTwoCopiesOfOneInvitationInAnAccountGetOneBlockAndTheExtraBlockIsRemoved`.

## 1. Problem

`Diduny/Core/Calendar/SystemCalendarSource.swift:149-158`, in `syncBlocks`, for each block owned by this
Mac:

```swift
let differs = event.url != marker || (request.rewriteNotes
    ? CalendarBlocking.noteText(in: event.notes) != CalendarBlocking.noteText(in: wanted)
    : (event.notes ?? "").isEmpty != (wanted ?? "").isEmpty)
```

- If the account's server drops or rewrites the event URL (UNVERIFIED which providers do; Exchange
  is suspected, D-23), `event.url != marker` is true on **every** pass: the block is saved again each
  pass, the commit posts `EKEventStoreChanged`, and with CAL-1/CAL-2 that would start another pass.
- If the note is off (`request.note == false`), `notes(marker)` returns nil, so the marker lives only in
  the URL. When the URL is dropped, `blockSourceKey` (`CalendarBlocking.swift:230`) can no longer find the
  marker: the block is not recognised, `plan` creates a **new** block on every pass, and the old ones stay
  (orphans).

## 2. Behaviour that must not change

1. Block title "Busy", times, availability, target calendars, delete and move rules: unchanged
   (`CalendarBlocking.plan`, all `CalendarBlockingTests`).
2. With the note on: notes are `text + "\n\n" + marker` (`CalendarBlocking.notes(text:url:)`). The user's
   note text is rewritten only when `rewriteNotes` (`blockNotePending`) is set — once — or when the note is
   turned on/off (emptiness of the readable text changes), as today.
3. A block placed by another Mac (other `by` owner) is never rewritten by this Mac (`owner == request.owner`
   guard).
4. The marker format `diduny://block?source=<key>&by=<owner>` and `noteText(in:)` (marker tokens are not
   readable text) are unchanged. `owner(url:notes:)` and `blockSourceKey(...)` still accept a marker in the
   URL **or** the notes.
5. `removeAllBlocks(owner:)` still finds every Diduny block (URL or notes marker).
6. The dedup of commit `6901b66` and its test stay.

Behaviour that changes (approved by D-22 default "yes"): with the note turned off, a block's notes hold one
line, the marker URL. People who open the block see that line. If the owner answers D-22 "no": do not
ship 4.3; ship only 4.1–4.2 (stops the rewrite loop when the note is on), write "note-off blocks can still
duplicate when a provider drops the URL" in `results.md` → "Held items", and do not build a mapping table
in this PR.

## 3. Safety net before the change (C1)

`DidunyTests/CalendarBlockingTests.swift` — existing tests that pin the format:
`testMarkerIsFoundInTheURLOrInTheNotes`, `testOwnNoteReachesTheRequestAndPlacedBlocksAreRewrittenOnce`,
`testNoteTextIgnoresTheMarkerAndRewrapping`, `testTheMarkerCarriesTheOwner`. Add (pass today):
1. `testNotesFormatIsTextBlankLineMarker` — `CalendarBlocking.notes(text: "Focus", url: marker)` ==
   `"Focus\n\n" + marker.absoluteString`.
2. `testBlockIsRecognisedByANotesMarkerWithoutURL` — `blockSourceKey(title: "Busy", hasGuests: false,
   writable: true, url: nil, notes: "x\n\n" + marker)` == source key.
3. `testNoteTextOfAMarkerOnlyNoteIsEmpty` — `noteText(in: marker.absoluteString) == ""`.

## 4. Implementation

4.1 New pure function in `CalendarBlocking` (`CalendarBlocking.swift`, next to `noteText`):

```swift
/// Whether a placed block's notes must be written. The URL alone never triggers a write:
/// some servers drop or rewrite it, and rewriting on every pass loops.
static func needsRewrite(notes: String?, marker: URL?, wanted: String?, rewriteNotes: Bool) -> Bool {
    // The marker (same source and owner) must be in the notes, where servers keep it.
    let markerInNotes = marker.map { m in (notes ?? "").split(whereSeparator: \.isWhitespace).contains { $0 == m.absoluteString } } ?? true
    if !markerInNotes { return true }
    let have = noteText(in: notes), want = noteText(in: wanted)
    return rewriteNotes ? have != want : have.isEmpty != want.isEmpty
}
```

Exact token comparison is enough because Diduny writes the marker as one whitespace-free token and
`markerURL` is deterministic for the same `sourceKey` and `owner` (verified: built with `URLComponents`,
fixed query order).

4.2 `SystemCalendarSource.syncBlocks` (`:149-158`): replace `differs` with
`CalendarBlocking.needsRewrite(notes: event.notes, marker: marker, wanted: wanted, rewriteNotes: request.rewriteNotes)`.
When it is true, set both `event.url = marker` and `event.notes = wanted` (as today). When it is false, do
not touch the event even if `event.url != marker`.

4.3 Marker always in the notes. Change the `notes` closure (`:131`):

```swift
let notes = { (url: URL?) in request.note ? CalendarBlocking.notes(text: request.noteText, url: url) : url?.absoluteString }
```

Effects, all intended: new blocks with the note off get the marker line; existing blocks with the note
off and the marker only in the URL get one rewrite each on the first pass after the update (marker missing
in notes), then never again. Count of those writes = number of placed blocks of this Mac in the window
(expected tens). With the note on nothing changes for blocks whose notes already hold the marker.
`needsRewrite` with note off: `want` is empty, so a block whose note text the user typed is cleared only
when `rewriteNotes` or when it was written with the note on — same as today's emptiness rule.

4.4 Orphans already created by the old bug (duplicates with no marker anywhere) cannot be identified
safely; do not try to delete them. Write in `results.md` → "Found bugs" how the owner can find them
(Busy events with no Diduny marker in the block calendars) — no code.

Not done (deferred): a SQLite mapping table block id ↔ source key. It would not help blocks already
orphaned, and Exchange event ids differ between devices (Apple research). Only consider it if the owner
check (D-23) shows a provider that strips the notes too.

## 5. Tests for the fix

`DidunyTests/CalendarBlockingTests.swift` (pure, no EventKit):
1. `testURLDroppedButMarkerInNotesNeedsNoRewrite` — notes = `notes(text: "Focus", url: m)`, wanted same,
   rewriteNotes false → false; same with `rewriteNotes` true → false.
2. `testMarkerMissingFromNotesNeedsRewrite` — notes "Focus" (no marker) → true.
3. `testMarkerOfAnotherSourceNeedsRewrite` — notes hold a marker with another `source` → true.
4. `testNoteOffMarkerOnlyNotesAreStable` — notes = `m.absoluteString`, wanted = `m.absoluteString` → false.
5. `testNoteTurnedOffClearsTextOnce` — notes "Focus\n\n"+m, wanted m only, rewriteNotes false → true;
   after the rewrite (notes = m) → false.
6. `testNoteTextChangeRewritesOnlyWhenPending` — "Old\n\n"+m vs wanted "New\n\n"+m: rewriteNotes false →
   false; true → true.
7. `testRewrapByProviderIsNotAChange` — notes with the text rewrapped (newlines instead of spaces) and the
   marker → false (uses `noteText` whitespace folding).
8. Simulated loop: a tiny in-test model of a provider that sets `url = nil` after each save; run 5 passes
   of "if needsRewrite { save }" → exactly 1 save (first pass, notes had no marker), 0 after.

Seam: `needsRewrite` is pure; `syncBlocks` itself stays untested in unit tests (real EventKit). No UI test
(no UI change).

## 6. Manual check in the DEV app

1. Note on: turn Busy blocks on with a test account pair. Wait for blocks. In the log: one `applied`
   line, then passes with no `applied`.
2. Note off: turn the block note off. Expected: one `applied N` line (N = placed blocks, the marker line
   is added), then none. Open a block in Calendar.app: notes show only `diduny://block?...`.
3. D-23 owner check (write in `results.md` → "Owner checks"): on a real Exchange and a real Google account,
   place a block, wait 5 min for server sync, open it on the Mac and check the URL field and the notes.
   Report: URL kept yes/no, notes kept yes/no. If notes are not kept, stop and report (mapping table needed).

## 7. Measurement

`calendar` 600 s with the note on and off: `[CalendarBlocks] applied` count after the first pass = 0
(today on a provider that drops the URL: one per pass). Without such a provider the number is already 0
today; the gain shows only on affected accounts (UNVERIFIED which ones).

## 8. Done when

- [ ] 3.x and 5.x green; `testTwoCopiesOfOneInvitationInAnAccountGetOneBlockAndTheExtraBlockIsRemoved` green.
- [ ] Manual steps 1–2 pass; step 3 listed under "Owner checks".
- [ ] D-22 answer applied (default: 4.3 shipped).

## 9. Risk and rollback

High (writes to user calendars). The first pass after the update writes once per block of this Mac when
the note is off. Rollback: revert the commit; blocks keep a marker line in their notes, which the old code
also understands (`marker(url:notes:)` reads the notes), so no cleanup is needed.

---

# CAL-4 — Browser calendar: skip unchanged AX walks, cheaper parsing, bounded memory

Old plan ids: P07 EC5, EC6, EC7 (2 s timer: out of scope, see 9). Owner decisions: D-24, D-27. The
request for this spec says **30 days** for the retention; D-27 in `00-README.md` says 90. This sibling
spec wins (README rule): use 30 days unless the owner wrote another value on D-27's answer line. 30 days
matches the linker window (CAL-2 4.5), so no linking is lost.

## 1. Problem

- `Core/Calendar/Browser/BrowserCalendarConnection.swift:41-43`: a 2 s `Timer` calls `read()`;
  `SyncSession.begin` lets one read through every 60 s. Each read
  (`BrowserReader.read`, `BrowserReader.swift:35-125`) walks up to 12 000 Accessibility nodes of the
  browser page on a detached task, and for **every** button and link it reads the page URL again
  (`pageURL(page)`, `:95-97`) — one extra cross-process AX call per element.
- `CalendarSnapshot.swift`: `CalendarExtraction.groups` (`:81`) compiles an `NSRegularExpression` per
  label; `BrowserCalendarMeetings.day` (`:111-125`) creates up to 9 `DateFormatter`s per event;
  `clock` (`:127`) compiles a regex per event.
- `remember()` (`BrowserCalendarConnection.swift:159-166`) rewrites `meetings.json` on every successful
  read, also when nothing changed. `BrowserEventMemory.byDay` (`:156-187`) only grows (every day ever seen
  stays in memory and in the file).

## 2. Behaviour that must not change

1. The events read from a page are the same (same `VisibleEvent`s, same `CalendarMeeting` ids
   `browser:<window>:<start>:<title>`, same times).
2. A read throws `.changed` when the page URL changes during the walk; a nil page URL during the walk
   (budget ran out) keeps the rows collected so far and marks the read incomplete; `incomplete` reads
   `add`, complete reads `replace` the shown days (as today).
3. Wake forces a read (`read(force: true)`). Connect, reconnect, disconnect, `setEnabled`, launch retries
   (15), the consent model (`SavedConnection`, `SyncSession`): unchanged. Messages shown in Settings →
   Browser calendar unchanged, except no message change on a skipped read (it keeps "Background reading is
   active · next check in one minute").
4. While the browser is frontmost, reads happen every 60 s as today. In the background, after 3 identical
   full reads in a row, full reads happen every 5 min until the page title or URL changes, a full read
   differs, or the browser comes to the front (D-24).
5. `meetings(from:to:)` returns the same rows for any range within the last 30 days and the future.
6. `meetings.json` content for the kept days is the same format (`[CalendarMeeting]` JSON).
7. Consumers: `CalendarConnection.browserMeetings` (`SystemCalendarSource.swift:289`) used by
   `readMeetings` (linker) and `agendaMeetings`; `RecordingsLibraryView.swift:61`,
   `BrowserCalendarSettingsView.swift:5`. Tests: `BrowserCalendar*Tests` (6 files) stay green.

## 3. Safety net before the change (C1)

1. `DidunyTests/BrowserCalendarCalendarExtractionTests.swift` — add `testParsingGoldenTable`: 20 labels
   (Google uk/en, Outlook, 12/24 h, AM/PM, overnight, cancelled prefixes, garbage) → expected
   `VisibleEvent`s and `BrowserCalendarMeetings.range` start/end in a fixed `Calendar`
   (`Calendar(identifier: .gregorian)`, `TimeZone(identifier: "Europe/Kyiv")`, locale `uk_UA` and
   `en_US`). Captured from today's code.
2. `DidunyTests/BrowserEventMemoryTests.swift` (new): `replace`, `add`, `restore`, `overlapping`, `stored`
   golden behaviour (rows sorted by start then title; `replace` replaces only the days present).

## 4. Implementation

4.1 Parsing (`CalendarSnapshot.swift`):
- `CalendarExtraction`: two `private static let` regexes for the Google and Microsoft patterns (same
  strings); `groups` takes an `NSRegularExpression` instead of a pattern string.
- `BrowserCalendarMeetings.clock`: `private static let clockRegex`.
- `BrowserCalendarMeetings.day`: a private `CachedDateFormatters` with
  `static func formatter(format: String, locale: Locale, calendar: Calendar) -> DateFormatter`, cache key
  `"\(format)|\(locale.identifier)|\(calendar.identifier)|\(calendar.timeZone.identifier)"`, an
  `NSLock`-protected `[String: DateFormatter]`. `DateFormatter` is thread-safe for parsing on macOS 10.9+
  (Apple docs); the lock protects only the dictionary. Same loop order (formats × locales) so the first
  match is the same.

4.2 Walk cost (`BrowserReader.swift:84-108`): check the page URL every 32nd button/link instead of every
one, and keep the final check (`:111-112`) when the walk did not stop early:

```swift
var checks = 0
...
if role == kAXButtonRole || role == "AXLink" {
    checks += 1
    if checks % 32 == 1 {                      // first element, then every 32nd
        guard let live = pageURL(page) else { incomplete = true; stoppedEarly = true; break }
        guard live == url else { throw Failure.changed }
    }
    ...
}
```

Trade-off (accepted): a navigation in the middle of a walk is detected up to 31 elements later; those
elements are discarded because the read then throws `.changed`, or caught by the final check. Rows are
never mixed from two pages, because both checks throw.

4.3 Skip unchanged background walks. New `Core/Calendar/Browser/BrowserReadSkipPolicy.swift`:

```swift
struct BrowserReadSkipPolicy {
    static let maxSkipAge: TimeInterval = 300, stableReads = 3
    private(set) var lastProbe: Probe?
    private(set) var sameFullReads = 0
    private(set) var lastFullRead: TimeInterval?       // systemUptime
    struct Probe: Equatable { let title: String; let url: URL }
    func shouldSkip(probe: Probe, frontmost: Bool, forced: Bool, now: TimeInterval) -> Bool {
        guard !forced, !frontmost, probe == lastProbe, sameFullReads >= Self.stableReads,
              let last = lastFullRead, now - last < Self.maxSkipAge else { return false }
        return true
    }
    mutating func recordFullRead(probe: Probe, eventsChanged: Bool, now: TimeInterval) {
        sameFullReads = (probe == lastProbe && !eventsChanged) ? sameFullReads + 1 : 1
        lastProbe = probe; lastFullRead = now
    }
}
```

- `BrowserReader.read` gets a new parameter `skip: ((_ title: String, _ url: URL, _ frontmost: Bool) -> Bool)? = nil`.
  After the URL checks (`:79-82`) and before the walk, compute
  `frontmost = NSWorkspace.shared.frontmostApplication?.processIdentifier == app.processIdentifier` and
  the window title; if `skip?(title, url, frontmost) == true`, throw a new `Failure.unchanged`
  (no `errorDescription` shown: handle it before the message code).
- `BrowserReadResult` gains `title: String` so the connection can record the probe.
- `BrowserCalendarConnection.read(force:)`: keep a `private var skipPolicy = BrowserReadSkipPolicy()`
  (main actor). Pass `skip: { [policy = skipPolicy, force] title, url, front in policy.shouldSkip(probe: .init(title: title, url: url), frontmost: front, forced: force, now: ProcessInfo.processInfo.systemUptime) }`
  (copy of the struct; the reader runs detached). On `.failure(Failure.unchanged)`: `busy = false`, keep
  `result`, `target`, `message`; no `remember`. On success: `let changed = memory.apply(value)` (4.4) and
  `skipPolicy.recordFullRead(probe: .init(title: value.title, url: value.target.url), eventsChanged: changed, now: …)`.
  `force` (wake, launch, setEnabled) never skips; reset `skipPolicy` on connect/disconnect/setEnabled(false).
- Log: `Log.app.debug("[BrowserCalendar] read skipped")` and `Log.app.info("[BrowserCalendar] full read nodes=\(count, privacy: .public) changed=\(changed, privacy: .public)")`.
- UNVERIFIED: that Google Calendar and Outlook web change the window title when the shown week or day
  changes. If they do not, the URL still changes (both put the date in the URL — UNVERIFIED); if neither
  changes, the 5 min cap still bounds staleness (D-24).

4.4 Memory and file (`CalendarSnapshot.swift` `BrowserEventMemory`, `BrowserCalendarConnection.remember`):
- `mutating func prune(before cutoff: Date)` removes `byDay` keys `< cutoff`.
- `remember` becomes:

  ```swift
  private func remember(_ value: BrowserReadResult) -> Bool {
      guard let saved else { return false }
      ... parsed as today ...
      let before = memory
      if value.incomplete { memory.add(parsed) } else { memory.replace(parsed) }
      memory.prune(before: Calendar.current.startOfDay(for: Date().addingTimeInterval(-31 * 86400)))
      guard memory != before else { return false }
      try? store.saveMeetings(memory.stored())
      return true
  }
  ```

  (`BrowserEventMemory` is `Equatable`, verified.) 31 days back from the start of today keeps every event
  that the 30-day linker window can ask for. Also prune once after `restore` at init and in `setEnabled(true)`;
  if pruning removed days there, save once.

## 5. Tests for the fix

1. `BrowserReadSkipPolicyTests` (pure): no skip when forced, frontmost, probe differs, fewer than 3 equal
   reads, or last full read ≥ 300 s; skip otherwise; `recordFullRead` with `eventsChanged` resets to 1.
2. Walk seam: extract the walk loop into
   `static func walk<Node>(root: Node, children: (Node) -> [Node]?, role: (Node) -> String, label: (Node) -> String,
   link: (Node) -> URL?, pageURL: () -> URL?, expected: URL, isOtherWebArea: (Node) -> Bool,
   check: () throws -> Void) throws -> (nodes: [PageNode], count: Int, incomplete: Bool, stoppedEarly: Bool)`
   in `BrowserReader` (same logic, generic over the node type). `BrowserReader.read` calls it with AX
   closures. Test `BrowserReaderWalkTests` with a fake tree of 5 000 nodes (1 000 buttons): (a) `pageURL`
   is called ≤ 1 000/32 + 2 times; (b) a URL change at element 500 throws `.changed`; (c) `pageURL` nil at
   element 500 returns incomplete with the rows before it; (d) same `PageNode`s as a reference walk that
   checks every element, for an unchanged page.
3. `BrowserEventMemoryTests`: `prune(before:)` drops older days only; `remember` returns false and does not
   write when the same read repeats (use a temp directory `ConnectionStore(directory:)` and compare the
   file modification date, or inject a counting `saveMeetings` — `ConnectionStore` is a struct with a
   `meetingsFile` URL; check the file's `contentModificationDate` is unchanged).
4. 3.1 golden table green with the cached formatters and static regexes.

No real Accessibility in unit tests (generic walk with closures).

## 6. Manual check in the DEV app

1. Connect a browser calendar (Settings → Meetings → Browser calendar). Keep the browser in the
   background 10 min. Log: `full read` at about 0, 1, 2, 3 min, then about every 5 min; `read skipped` in
   between.
2. Bring the browser to front: a full read within 60 s. Move the calendar to next week: full read at the
   next minute.
3. Add an event in the web calendar while the browser is in the background: it appears in the Diduny menu
   within 5 min (D-24).
4. `ls -l ~/Library/Application\ Support/ua.com.rmarinsky.diduny.dev/CalendarBrowser/meetings.json`
   twice 3 min apart with no calendar change: modification time unchanged.

## 7. Measurement

`idle` 600 s with the browser calendar connected and the browser in the background (add
`--log-count '[BrowserCalendar] full read'`). Expected: full reads 10 → 4–5 (3 at the start, then every
5 min; a longer window shows ~12/h instead of 60/h); `cpu_avg_app` lower; browser process CPU (add its pid
by hand) lower. Disk: `meetings.json` writes 10 → 0–1 (`--fs` if sudo works).

## 8. Done when

- [ ] 3.x and 5.x green; all `BrowserCalendar*Tests` green.
- [ ] Manual steps 1–4 pass.
- [ ] Guard rule `formatter` passes for `CalendarSnapshot.swift`.
- [ ] Measurement shows fewer full reads; compare.sh ok.

## 9. Risk and rollback

Medium. A new event may appear up to 5 min late while the browser is in the background (D-24). Remembered
browser events older than 30 days are dropped from memory and `meetings.json` (D-27 — data delete of a
cache of what the web page showed; the web calendar keeps the data). If the owner answers D-27 "no", ship
without 4.4's prune. Out of scope: the 2 s timer itself (EC7); `SyncSession.begin` makes 29 of 30 ticks a
no-op, and replacing the timer changes the retry logic of launch reads. Rollback: revert the commit; the
file format is unchanged.

---

# MEET-1 — Live meeting panel cost stays flat over a 3-hour meeting

Old plan ids: P15 (S2: `LiveTranscriptStore` revision and cached text), P18 (D1, D3, D5: live panels),
C9. Depends on: replay tool T2 (`00-README.md` 2.6); MEET-2 is independent but lands in the same phase.

## 1. Problem

Per token batch (up to 10 per second while people speak, `RealtimeTokenCoalescer` 100 ms):

- `Core/Models/LiveTranscriptStore.swift:21-35` `finalTranscriptText` rebuilds the whole transcript string
  from every segment on every read: O(total text).
- `Features/DictationOverlay/LiveDictationOverlayStore.swift`: `panelState` (`:95`) reads `hasText`
  (`:191`) → `displayText` (`:161-171`) → `meetingTranscript.finalTranscriptText`; `hasNewSinceCopy`
  (`:427`) → `textSinceCopy` → `displayText` again; `settledDisplayText` (`:431`) reads
  `finalTranscriptText` up to twice. Each panel render therefore builds the full transcript 2–4 times.
- `Features/DictationOverlay/LiveMeetingInputs.swift:31-39` `meetingLines` maps every segment to a `Turn`
  and builds every `Line` on every access.
- `Features/DictationOverlay/MeetingLiveContent.swift:331` renders every line in a non-lazy `VStack`
  (`TranscriptBox`, `Features/DesignSystem/PanelBoxes.swift:38-49`) with `id: \.offset`, so SwiftUI
  lays out and diffs all lines (≈ 3 600 rows after 3 hours) on every batch.
- While the panel is minimized to the edge tab (`EdgeCommandPanelController.minimizeLiveFeedback`,
  `:218`), `EdgeCommandExpandedView.swift:96` keeps `LivePanelView` in the tree whenever
  `isShowingLiveFeedback` is true (UNVERIFIED whether the hidden expanded view still renders; the
  measurement `meeting --minimized` decides; see 4.5).

## 2. Behaviour that must not change

1. Saved transcript text: `finalTranscriptText` is **byte-identical** for every sequence of
   `processTokens`, `markSegmentBoundary`, `commitProvisional`, `reset`, and `speakerLabels` changes.
   Readers: `AppDelegate+MeetingEngineSessions.swift:194` (`finalText` env), 
   `AppDelegate+MeetingTranslationRecording.swift:482`, `AppDelegate+MeetingRecording.swift:856, :888`,
   `LiveDictationOverlayStore.swift:163, :433`, `UITestStateFixtures.swift:285`, and
   `LiveTranscriptStorePerformanceTests`.
2. `displayText`, `textSinceCopy`, `hasNewSinceCopy`, `hasText`, `panelState`, Copy and Copy new results:
   identical strings and booleans at every step.
3. The meeting panel shows the same lines in the same order: speaker labels only when the speaker changes,
   markers and gap notes where the switch happened (`MeetingTranscriptLines.make`), provisional text last.
   Accessibility identifiers `livePanel.marker`, `livePanel.gapNote`, `livePanel.transcript` stay. Text
   selection inside a line works. The view stays pinned to the newest line (macOS 15 pin logic and the
   macOS 14 default bottom anchor).
4. Minimize and restore: the edge tab appears; on restore the panel shows the full current transcript,
   scrolled to the newest line.
5. `MeetingTranscriptLines.make(turns:speakerLabels:markers:translateMeeting:)` keeps its signature and
   output (used by tests and by Translate meeting code).
6. `LiveTranscriptStore.wordCount`, `provisionalText`, `provisionalSpeaker`, `segments` (read access),
   `isActive`, `connectionStatus`, `createdAt`: unchanged semantics.
7. Dictation and Translate meeting panels (`DictationLiveContent`, `TranslateMeetingPanelContent`) that
   use `TranscriptBox`: unchanged look and scroll behaviour.

## 3. Safety net before the change (C1)

1. `DidunyTests/LiveTranscriptStoreGoldenTests.swift` (new): a deterministic generator (seed 42) feeds a
   30-minute synthetic meeting (≈ 4 500 words, 300 turns, 3 speakers, nil speakers in 5 % of turns,
   boundaries every 20–40 batches, `commitProvisional` 3 times, `speakerLabels` toggled once at the end,
   tokens with leading/trailing spaces and whitespace-only tokens). After each batch it records
   `finalTranscriptText` into a SHA-256; the test asserts the final hash equals a constant captured on
   today's code, and asserts 6 spot strings (first 200 chars, last 200 chars, after the toggle).
2. Same file: `testOverlayCopyStringsGolden` — a `LiveDictationOverlayStore` in `.meeting` mode fed the
   same stream; at 10 fixed points record `displayText`, `hasText`, `textSinceCopy`, `hasNewSinceCopy`
   (call `markCopied()` at points 3 and 7); assert a captured hash. (Construct the store as the existing
   `LiveDictationOverlayStoreHintTests` do; check that file for the init.)
3. `DidunyTests/MeetingTranscriptLinesTests.swift` (new, if not present; check first with
   `grep -rn "MeetingTranscriptLines.make" DidunyTests`): golden outputs of `make` for: same speaker
   twice in a row (one label), nil speaker, `speakerLabels` false, markers at index 0, middle, end, a gap
   note, whitespace-only turn skipped.
4. Existing: `LiveTranscriptStorePerformanceTests`, `MeetingSwitchingTests.LiveTranscriptCommitTests`,
   UI tests `MeetingLivePanelUITests` (all), `TranslateMeetingPanelUITests`, `LiveDictationPanelUITests`.

## 4. Implementation

4.1 `LiveTranscriptStore` (`Core/Models/LiveTranscriptStore.swift`):

- `var segments` → `private(set) var segments` (no writer outside the file: verified by grep; tests only
  read it).
- Add `private(set) var revision = 0` (observed) incremented by a single private `func touch()` called at
  the end of `processTokens` (when anything changed), `markSegmentBoundary` (no text change → no bump
  needed; do not bump), `commitProvisional` (when it appended), `reset`, and in `speakerLabels.didSet`
  (only when the value changed). `provisionalText`/`provisionalSpeaker` are set only inside the class, so
  bumping in those methods covers them; keep their `var` access level as is (check with grep that no one
  outside writes them; if someone does, make them `private(set)` too or bump in `didSet`).
- Add `private(set) var finalTextRevision = 0`, bumped only when `segments` changed or `speakerLabels`
  changed (not for provisional-only batches).
- Cached final text, built from the same block function as today:

  ```swift
  @ObservationIgnored private var closedBlocks = ""        // blocks of segments[0..<closedCount]
  @ObservationIgnored private var closedCount = 0
  @ObservationIgnored private var memo: (revision: Int, text: String)?

  private func block(_ segment: TranscriptSegment) -> String {   // today's loop body, verbatim
      let text = segment.text.trimmingCharacters(in: .whitespaces)
      guard !text.isEmpty else { return "" }
      guard speakerLabels else { return "[\(segment.timestamp)] \(text)\n\n" }
      let speakerLabel = segment.speaker.map { "Speaker \($0)" } ?? "Unknown"
      return "[\(segment.timestamp)] \(speakerLabel): \(text)\n\n"
  }

  var finalTranscriptText: String {
      if let memo, memo.revision == finalTextRevision { return memo.text }
      let closedEnd = max(0, segments.count - 1)             // only the last segment can still grow
      if closedCount > closedEnd { closedBlocks = ""; closedCount = 0 }
      while closedCount < closedEnd { closedBlocks += block(segments[closedCount]); closedCount += 1 }
      let text = (closedBlocks + (segments.last.map(block) ?? "")).trimmingCharacters(in: .whitespacesAndNewlines)
      memo = (finalTextRevision, text)
      return text
  }
  ```

  `speakerLabels.didSet` and `reset()` set `closedBlocks = ""`, `closedCount = 0`, `memo = nil`.
  Byte-identity argument: today's result is `trim(Σ block(s))` over all segments; the cache is
  `trim(Σ block(closed) + block(last))`, the same sum because closed segments never change after a later
  segment exists (`appendFinalToken` mutates only `segments[lastIndex]` or appends; verified), `speaker`
  and `startMs` of a segment are set once at creation (verified), and `speakerLabels` invalidates all.
  Keep today's implementation as `func referenceFinalTranscriptText() -> String` under `#if DEBUG` for
  tests only.
- Add `var hasFinalText: Bool` O(1): `closedHasText || lastSegmentHasText`, where `closedHasText` is a
  stored flag set when a closed block is non-empty (update it in the closing loop above **and** in
  `appendFinalToken` when a new segment is appended: the previous last segment closes — compute its
  emptiness then) and `lastSegmentHasText = !(segments.last?.text.trimmingCharacters(in: .whitespaces).isEmpty ?? true)`.
  Equivalent to `!finalTranscriptText.isEmpty` (a non-empty block always contains `[mm:ss]`).
- DEBUG work counter: `#if DEBUG static var blockBuilds = 0 #endif`, incremented in `block(_:)`.

4.2 `LiveDictationOverlayStore`:

- `hasText` (`:191`): `if mode == .meeting, meetingTranscript.hasFinalText { return true }` first, then
  today's expression. Same result: in meeting mode with final text, `displayText` is non-empty.
- `hasNewSinceCopy` (`:427`): memoize `(meetingTranscript.revision, copyMark, mode, phase)` → Bool in an
  `@ObservationIgnored` stored property for `.meeting` mode; other modes unchanged. (`copyMark` is a tuple
  of Strings; compare `copiedAt` instead as the copy-mark identity: it changes on every `markCopied()`.)
  Read `meetingTranscript.revision` in the getter so observation still tracks it.
- `displayText` stays as is; with the memo in 4.1 it costs one string concat per revision.

4.3 Lines with stable ids (`MeetingLiveContent.swift`, `LiveMeetingInputs.swift`):

- `MeetingTranscriptLines.Turn` gains `var id: String? = nil` (memberwise init with default; existing
  `Turn(speaker:text:)` calls compile unchanged).
- Add `struct Row: Identifiable, Equatable { let id: String; let line: Line }` and
  `static func rows(turns:speakerLabels:markers:translateMeeting:) -> [Row]` holding today's logic; ids:
  `speaker-<turn id or index>`, `text-<turn id or index>`, `marker-<marker index>`,
  `note-<marker index>`. `make(...)` becomes `rows(...).map(\.line)` (same output → 3.3 stays green).
- `meetingLines` → `meetingRows: [MeetingTranscriptLines.Row]`, turns built with
  `id: segment.id.uuidString` and `"provisional"` for the provisional turn; memoize per
  `(meetingTranscript.revision, meetingSwitch.markers, meetingTranscript.speakerLabels)` in a stored
  `@ObservationIgnored private var meetingRowsMemo` declared in `LiveDictationOverlayStore` (extensions
  cannot hold stored properties). `MeetingSwitchMarker` is `Equatable` (verified,
  `MeetingSwitchMachine.swift:52`), so the markers array can be part of the key.
- Keep `meetingLines` as a computed property `meetingRows.map(\.line)`: `RunningMeetingPanelTests.swift:77, 92, 94`
  compare it (verified). The view call site is `MeetingLiveSection` in
  `TranslateMeetingLiveContent.swift:34-36` (`lines: store.meetingLines` → `lines: store.meetingRows`).
- `MeetingLiveContent`: `let lines: [MeetingTranscriptLines.Row]`; `ForEach(lines) { row in lineView(row.line) }`
  (id = `row.id`). `showsCalmBox(hasText: !lines.isEmpty)` unchanged in meaning.
  Make `lineView` content an `Equatable` subview `MeetingLineView(line:)` with `.equatable()` so unchanged
  rows skip body evaluation.

4.4 Lazy box: `TranscriptBox` gains `var lazy = false`. When `true`, the inner stack is `LazyVStack(alignment: .leading, spacing: 6)`
instead of `VStack`; everything else identical (bottom anchor view stays the last child). Only
`MeetingLiveContent` passes `lazy: true`. macOS 14: `LazyVStack` and `defaultScrollAnchor(.bottom)` are
both available (macOS 11 / 14). Risk: lazy rows have estimated heights; the bottom anchor may jump
(UNVERIFIED). Fallback if the UI test 5.4 or manual step 6.3 shows a jump: keep `VStack` (do not pass
`lazy`), keep 4.1–4.3 — the stable ids and Equatable rows still remove most of the cost. Record which
variant shipped in `results.md`.

4.5 Minimized panel: in `EdgeCommandExpandedView.swift` (the `else if model.isShowingLiveFeedback`
branch, `:96`), render `Color.clear` instead of `LivePanelView` while `model.isLiveFeedbackMinimized` is
true. The store keeps receiving tokens (it is the model, not the view); on restore
(`restoreMinimizedLiveFeedback`, `EdgeCommandPanelController.swift:241`) `isLiveFeedbackMinimized`
becomes false and the panel is built again from the store (full transcript, bottom anchor). Check first
that the collapsed presentation does not show any part of the expanded view (it shows the tab:
`position(panel, presentation: .collapsed)`); if the expanded view is already not rendered while
collapsed (measure `meeting --minimized` before the change: busy main samples close to the
not-recording idle value), skip 4.5 and say so in `results.md`.

Settings: none. Data: none.

## 5. Tests for the fix

1. `DidunyTests/LiveTranscriptReplayTests.swift` — 3-hour synthetic replay. Use the replay generator
   of T2 (`00-README.md` 2.6) if it exists as a type visible to tests; otherwise add
   `DidunyTests/Support/MeetingReplayGenerator.swift` with: seed, 3 h, ≈ 27 000 words, ≈ 1 800 turns,
   2–4 speakers plus nil, each turn sent as 3–6 provisional batches then 1–3 final batches (snapshot
   semantics like the proxy), boundaries between 30 % of turns, 3 `commitProvisional`, 10 % of turns
   with Ukrainian words, whitespace-only tokens. Assertions:
   - after **every** batch: `store.finalTranscriptText == store.referenceFinalTranscriptText()` and
     `store.hasFinalText == !store.referenceFinalTranscriptText().isEmpty` (≈ 9 000 batches; keep the test
     under 60 s by comparing hashes every batch and full strings every 100 batches);
   - one `speakerLabels` toggle at 2 h and back at 2.5 h; equality holds after each;
   - overlay store fed the same stream: `displayText`, `hasText`, `hasNewSinceCopy` equal to a reference
     computed from `referenceFinalTranscriptText()` with today's formulas.
2. Work counter (deterministic, not time): over the replay, `LiveTranscriptStore.blockBuilds` ≤
   segments × 2 + batches (today ≈ segments × reads ≈ 10⁷). Reading `finalTranscriptText` twice without a
   change adds 0 block builds.
3. `MeetingTranscriptLinesTests`: `rows` ids are unique; the ids of the first 100 rows do not change when
   1 000 more turns arrive; `make` output equals `rows(...).map(\.line)`.
4. UI test `MeetingLivePanelUITests.test_longTranscriptStaysPinnedAndRestores` with
   `--ui-testing-transcript-emit=600` (fixture flag exists, `UITestStateFixtures.swift:193`): wait for
   the last emitted line to be hittable inside `livePanel.transcript`; click `livePanel.minimize`
   (identifier verified, `LivePanelView.swift:167`); restore by the tab (find its identifier in
   `EdgeCommandTabView`; UNVERIFIED name, e.g. `commandPanel.tab`); assert the last line is hittable again
   and the first line is not (scrolled to bottom).
5. Existing UI tests in 3.4 green.

## 6. Manual check in the DEV app

1. Start a meeting (local engine, see README "Cloud cost") with a 30-minute podcast playing. Watch the
   panel: lines appear as before, speaker labels as before, the view follows the newest line.
2. Scroll up during the meeting: on macOS 15+ the view stays where you scrolled; scroll to bottom: it
   follows again.
3. Minimize to the tab for 2 minutes, restore: full text, at the bottom, no jump on the next batch.
4. Copy, then Copy new after 1 minute: Copy new gives only the new lines (same as today's build on the
   same audio — compare by hand).
5. Stop: the saved transcript in Recordings matches the panel text.

## 7. Measurement

`replay_meeting_tokens.sh 3 60` (live-replay, README 2.6): p95 `handle_ms` for turns 1 600–1 800 within
1.5× of turns 0–100 (today it grows with length; expected today ≥ 5×, UNVERIFIED). `footprint_end_mb` not
higher. `meeting --minimized` 600 s: `busy_main_samples` and `cpu_avg_app` lower than baseline
`meeting --minimized` (expected −50 % of the panel share; UNVERIFIED).

## 8. Done when

- [ ] 3.x green before and after; 5.1–5.4 green.
- [ ] Guard rule `meeting-segments-write` passes.
- [ ] Replay p95 flat (≤ 1.5× first vs last range); compare.sh ok for `meeting`.
- [ ] Manual steps 1–5 pass; `results.md` says whether `lazy` and 4.5 shipped.

## 9. Risk and rollback

Medium. The saved text is protected by the byte-identity tests after every batch. UI risk: lazy rows and
bottom anchoring (fallback in 4.4). Rollback: revert the commit; nothing stored changes.

---

# MEET-2 — `EngineReadinessCache`: no Keychain or Speech probe per view body

Old plan ids: P14 (S1), P18 D2. This type is used by other specs (README 3.2: provider routing, library
page readiness, SET benchmark page). Build the type and its tests in phase 6; switch consumers in phase 7.

## 1. Problem

`LiveEngineReadinessSource` (`Core/Providers/LiveEngineReadinessSource.swift`) answers by probing the
system on every call: `ProviderKeyStore.shared.hasKey(for:)` (a Keychain query per key provider),
`ParakeetModelStore.isDownloaded` (file system), and for Apple speech `AppleBenchmarkEngine().availability()`
which creates an `SFSpeechRecognizer` (`BenchmarkEngines.swift:318`; ≈ 6.5 ms per instance, Apple
research). It is created inside view bodies and per access:

- `Features/DictationOverlay/LiveMeetingInputs.swift:24` (`meetingPanelState`, read on every panel render),
  `:42` (`translateMeetingPanelModel`), `:120-121` (two more per access).
- `Features/EdgeCommandPanel/EdgeCommandPanelController+Actions.swift:86`,
  `EdgeCommandMeetingSuggestionView.swift:92`, `Features/Settings/ModesSettingsView.swift:17`.
- `App/AppDelegate+ProviderRouting.swift:20, :37-44` (`providerRoutingContext`: one Keychain read per key
  provider per access), `AppDelegate+CloudLimit.swift:13`, `AppDelegate+MeetingEngineSessions.swift:132`
  (`MeetingEngineReadiness.live` base), `Core/Services/FileTranscriptionBatchService.swift:83`,
  `Core/Services/RecordingQueueService.swift:761`.
- `AppleBenchmarkEngine().availability()` directly: `OfflineModelsSettingsView.swift:9`,
  `TranscribeChooserView.swift:43`, `TranscriptionBatchesView.swift:562`; `engine.availability()` in
  `BenchmarkView.swift:40, 41, 92` (per body, per engine), `EnginePicker.swift:37`,
  `BenchmarkEngines.swift:417`.

## 2. Behaviour that must not change

1. Every place shows the same readiness as today: `.ready`, `.needsKey`, `.notDownloaded(bytes:)`,
   `.unsupportedHardware`, `.unavailable`, and the Benchmark `BenchmarkAvailability` values.
2. A change becomes visible without restarting: adding or removing a provider key (Settings → Engines),
   downloading or deleting Parakeet, changing the favorite languages (Apple speech locale =
   `BenchmarkRunner.defaultLanguage`), turning on Siri/Dictation assets in System Settings (visible at the
   latest when Diduny becomes active again or after 60 s).
3. Start paths (dictation, voice translation, meeting, meeting translation, queue enqueue, batch, mid-meeting
   switch) decide on **fresh** readiness: the cache is invalidated at the top of each.
4. UI-test flags keep working: `--ui-testing-apple-speech=available|…`, `--ui-testing-whisper-models`,
   fake key store (`ProviderUITesting.swift`).
5. `LiveEngineReadinessSource` and its tests (`DidunyTests/LiveEngineReadinessSourceTests.swift`) stay
   unchanged; `MeetingEngineReadiness` behaviour (Whisper model, signed in, quota) unchanged.
6. Keys are never cached (only the Bool "has a key"). `ProviderKeyStore.key(for:)` keeps reading the
   Keychain at use time.
7. DidunyCLI: does not use these types (verified: CLI does not touch the Keychain); no change.

## 3. Safety net before the change (C1)

1. `LiveEngineReadinessSourceTests` (existing) green.
2. `DidunyTests/EngineReadinessMatrixTests.swift` (new): with a fake `LiveEngineReadinessSource` (its
   closures are injectable: `hasKey`, `isAppleSilicon`, `isParakeetDownloaded`, `appleSpeechOnThisMac` —
   verified) assert `readiness(of:)` for every `EngineID` × {key yes/no} × {Apple Silicon yes/no} ×
   {Parakeet downloaded yes/no} × {Apple speech yes/no}. Golden table from today's code. The same table
   is later run through the cache (5.1).

## 4. Implementation

New `Diduny/Core/Providers/EngineReadinessCache.swift`:

```swift
/// Readiness without a Keychain, file or Speech probe per view body. Probes once per engine and invalidates
/// on key, model and language changes, when Diduny becomes active, before each start, and after 60 s.
@MainActor @Observable
final class EngineReadinessCache: EngineReadinessSource {
    static let shared = EngineReadinessCache()
    static let maxAge: TimeInterval = 60

    private(set) var revision = 0                                   // observed by views
    @ObservationIgnored private let base: () -> any EngineReadinessSource
    @ObservationIgnored private let hasKeyProbe: (String) -> Bool
    @ObservationIgnored private let now: () -> Date
    @ObservationIgnored private var table: [EngineID: EngineReadiness] = [:]
    @ObservationIgnored private var keys: [String: Bool] = [:]
    @ObservationIgnored private var appleLanguage: String?          // table[.appleSpeech] is valid for this language
    @ObservationIgnored private var filledAt: Date?
    @ObservationIgnored private var observers: [NSObjectProtocol] = []

    init(base: @escaping () -> any EngineReadinessSource = { LiveEngineReadinessSource() },
         hasKey: @escaping (String) -> Bool = { ProviderKeyStore.shared.hasKey(for: $0) },
         now: @escaping () -> Date = Date.init,
         observe: Bool = true) { … register observers when observe }

    func readiness(of engine: EngineID) -> EngineReadiness {
        _ = revision                                               // track for views; never written here
        expireIfOld()
        if engine == .appleSpeech, appleLanguage != BenchmarkRunner.defaultLanguage {
            table[.appleSpeech] = nil; appleLanguage = BenchmarkRunner.defaultLanguage
        }
        if let cached = table[engine] { return cached }
        let value = base().readiness(of: engine)
        table[engine] = value
        return value
    }
    func hasKey(for providerID: String) -> Bool { … same pattern with `keys` … }
    /// Drops every cached answer; views re-read on the next body.
    func invalidate() { table = [:]; keys = [:]; filledAt = nil; revision += 1 }
}
```

- `expireIfOld()`: if `filledAt` is nil set it to `now()`; if older than `maxAge`, clear `table` and `keys`
  **without** bumping `revision` (a bump during a view body would loop; expiry only affects the next read).
- Observers (`observe: true`): `ProviderKeyStore.didChange` (new notification, below),
  `NSApplication.didBecomeActiveNotification`, `ParakeetModelController.didChange` (or explicit calls,
  below). Each calls `invalidate()` on the main queue.
- `ProviderKeyStore` (`Core/Providers/ProviderKeyStore.swift`): add
  `static let didChange = Notification.Name("ProviderKeyStore.didChange")` and post it at the end of
  `save(_:for:)`, `remove(for:defaults:)` and `delete(for:)` (`NotificationCenter.default.post`; the store
  is not main-actor, the observer uses `queue: .main`).
- Parakeet: call `EngineReadinessCache.shared.invalidate()` at the end of
  `ParakeetModelController.download()` (success and failure, `Core/Benchmark/ParakeetModelController.swift:76`)
  and `delete()` (`:103`). Whisper and the speaker model are not part of `readiness(of:)` (verified:
  `LiveEngineReadinessSource` does not read them); `MeetingEngineReadiness.hasWhisperModel` stays live.
- Start paths: call `EngineReadinessCache.shared.invalidate()` first in `toggleRecording`/`startRecording`
  (`AppDelegate+Recording.swift:106, :303`), `startTranslationRecording` (`AppDelegate+TranslationRecording.swift:189`),
  `startMeeting`/`startMeetingRecording` (`AppDelegate+MeetingRecording.swift:25, :283`),
  `startMeetingTranslationRecording` (`AppDelegate+MeetingTranslationRecording.swift:149`),
  `RecordingQueueService.enqueue` (`:128`) — line numbers from the inputs; confirm each is the entry of a
  start (UNVERIFIED for the exact lines).

`SpeechRecognizerCache` (same file, `@MainActor enum`):

```swift
@MainActor enum SpeechRecognizerCache {
    private static var onDevice: [String: Bool] = [:]
    /// Whether on-device recognition works for the language. One SFSpeechRecognizer per language per invalidation.
    static func supportsOnDevice(_ language: String) -> Bool {
        if let known = onDevice[language] { return known }
        let value = SFSpeechRecognizer(locale: Locale(identifier: language))?.supportsOnDeviceRecognition == true
        onDevice[language] = value
        return value
    }
    static func invalidate() { onDevice = [:] }
}
```

`EngineReadinessCache.invalidate()` also calls `SpeechRecognizerCache.invalidate()`.
`AppleBenchmarkEngine.availability()` (`BenchmarkEngines.swift:317-322`) becomes
`SpeechRecognizerCache.supportsOnDevice(BenchmarkRunner.defaultLanguage) ? .ready : .notOnThisMac`. The
transcribe paths (`BenchmarkEngines.swift:367`, `AppleLiveTranscriptionService.swift:275`) keep creating
their own recognizer (they need an instance to run). `SFSpeechRecognizer(locale:)` and
`supportsOnDeviceRecognition`: macOS 10.15+.

Consumers (phase 7, one commit):
- Replace `LiveEngineReadinessSource()` with `EngineReadinessCache.shared` at every site listed in 1,
  including `MeetingEngineReadiness.live` (`base: EngineReadinessCache.shared`).
- `providerRoutingContext`: `EngineReadinessCache.shared.hasKey(for: $0.id)`.
- `OfflineModelsSettingsView.swift:9`, `TranscribeChooserView.swift:43`, `TranscriptionBatchesView.swift:562`:
  `EngineReadinessCache.shared.readiness(of: .appleSpeech) == .ready`. Note
  `TranscriptionBatchesView.swift:562` is a `private let` (computed once per view init) — keep it a `let`.
  `TranscribeChooserView.swift:44` reads a key: use `EngineReadinessCache.shared.hasKey(for:)`.
- `BenchmarkView.swift:40-41, 92`, `EnginePicker.swift:37`: unchanged code; they get the cache through
  `AppleBenchmarkEngine.availability()`. Other engines' `availability()` (Parakeet file check, key checks)
  stay as they are unless the `readiness-direct` guard flags them.
- Views that show readiness read `EngineReadinessCache.shared.revision` implicitly (through
  `readiness(of:)`), so they re-render after `invalidate()`.

## 5. Tests for the fix

`DidunyTests/EngineReadinessCacheTests.swift` (`@MainActor`, `observe: false`, counting fake base and
`hasKey`, fake `now`):
1. 100 calls of `readiness(of: .elevenLabs)` → base probed once.
2. `invalidate()` → next call probes again; `revision` +1.
3. Posting `ProviderKeyStore.didChange` with a cache built with `observe: true` (use a private
   `NotificationCenter`? The type uses `NotificationCenter.default` — post on default and wait one run loop
   turn) → next call probes again.
4. Age: `now` +59 s → no probe; +61 s → probe; `revision` unchanged by expiry.
5. Apple language change: `BenchmarkRunner.defaultLanguage` comes from settings — inject it through a
   closure parameter `appleLanguage: () -> String = { BenchmarkRunner.defaultLanguage }` (add it to the
   init) and flip it → `.appleSpeech` probed again, other engines not.
6. Matrix 3.2 run through the cache: identical results.
7. `ProviderKeyStore` posts `didChange` on save/remove/delete (use its injectable backend — verified
   that the backend is injectable; check the init).
8. `SpeechRecognizerCache` is not unit-tested with real Speech; test `AppleBenchmarkEngine.availability()`
   only through the UI-test flag path, or skip (document).

Guard: `readiness-direct` rule passes (no `LiveEngineReadinessSource()` outside the cache and its test;
no `AppleBenchmarkEngine().availability()` in `Features/`).

## 6. Manual check in the DEV app

1. Open the meeting panel: engines show the same readiness as before.
2. Settings → Engines: add an ElevenLabs key → ElevenLabs shows ready in the meeting panel menu at once;
   remove it → "needs key" at once.
3. Download Parakeet → ready; delete → not downloaded.
4. Change favorite languages to one Apple does not support on-device → Apple shows unavailable after
   reopening the page (≤ 60 s or on reactivation).

## 7. Measurement

`meeting` 600 s: `busy_main_samples` lower; with `sample` output, frames of `SecItemCopyMatching`,
`SFSpeechRecognizer init` on the main thread near 0 (today: per render, UNVERIFIED count).
`settings-open` for Engines and Benchmark pages: `cpu_avg_app` lower. Counter: in a DEBUG build log the
base probe count per minute during a meeting: expected ≤ engines count per minute (TTL), not per batch.

## 8. Done when

- [ ] 5.x green; `LiveEngineReadinessSourceTests` unchanged and green.
- [ ] `readiness-direct` guard passes; allowlist lines removed.
- [ ] Manual 1–4 pass.
- [ ] compare.sh ok for `meeting`.

## 9. Risk and rollback

Medium. Risk: a readiness change that none of the invalidation triggers covers shows up to 60 s late
(start paths always invalidate, so no wrong start). Rollback: revert the consumer commit (the type can
stay unused) or both commits.

---

# MEET-3 — Meeting level meter: one threshold, nothing while minimized

Old plan ids: P11 A7, D8 (K2: threshold only in the pump, 0.01; the UI only skips while minimized).
Owner note U18: after restore the meter shows the current level at once.

## 1. Problem

- `Core/Services/MeetingAudioFanOut.swift:46-57` `startLevelPump` calls `sink(fanOut.level)` every 50 ms
  (20/s) for the whole meeting, also in silence (the same 0 again and again).
- The sink (`AppDelegate+MeetingRecording.swift:600`, `AppDelegate+MeetingTranslationRecording.swift:348`)
  is `DictationOverlayController.shared.updateAudioLevel` (`DictationOverlayController.swift:488-495`),
  which writes `store.audioLevel` (or `NotchManager.audioLevel`) every time. `@Observable` notifies on
  every write, also of an equal value (Observation has no equality check), so the panel re-renders 20
  times per second, also while it is minimized (the edge tab shows no meter).

## 2. Behaviour that must not change

1. The meter moves as today when sound changes (any change > 0.01 of the 0…1 scale passes; the dictation
   meter already uses the same 0.01 rule, `AudioRecorderService.swift:541`).
2. The meter goes to 0 when sound stops, and to 0 when the meeting ends (final `sink(0)`).
3. The notch meter (`NotchManager.audioLevel`) behaves the same.
4. After restoring a minimized panel, the meter shows the current level at once (U18).
5. Test `MeetingSwitchingTests.levelPumpReachesSink` stays green (it checks a value > 0.5 arrives and the
   last value is 0).
6. Dictation level path (`AppDelegate.swift:1302` → `updateAudioLevel`) unchanged in effect.

## 3. Safety net before the change (C1)

`MeetingSwitchingTests.levelPumpReachesSink` (existing). Add in the same suite
`levelPumpDeliversSilenceAsZero`: deliver a tone, then silence; the sink sees a value > 0.5 and later 0;
the last value after cancel is 0. Passes today.

## 4. Implementation

4.1 `startLevelPump` (only threshold in the codebase for this path):

```swift
return Task { @MainActor in
    var last: Float?
    while !Task.isCancelled, let fanOut = weakFanOut {
        let level = fanOut.level
        if last == nil || abs(level - last!) > 0.01 || (level == 0 && last != 0) {
            sink(level); last = level
        }
        try? await Task.sleep(for: interval)
    }
    sink(0)
}
```

4.2 `DictationOverlayController.updateAudioLevel`: no threshold here (K2). Keep
`@ObservationIgnored`-free design: add `private var latestLevel: Float = 0` (plain stored property; the
controller is not `@Observable` — check; if it is, mark it `@ObservationIgnored`).

```swift
func updateAudioLevel(_ level: Float) {
    let clamped = max(0, min(level, 1))
    latestLevel = clamped
    if usesNotch { NotchManager.shared.audioLevel = clamped; return }
    if EdgeCommandPanelController.shared.isLiveFeedbackMinimized {
        if store.audioLevel != 0 { store.audioLevel = 0 }
        return
    }
    store.audioLevel = clamped
}
func restoreAudioLevel() { if !usesNotch { store.audioLevel = latestLevel } }
```

Reset `latestLevel = 0` wherever the controller sets `store.audioLevel = 0` today (`:106, :134, :171, :202,
:335, :356, :380`) — or simply in the same lines.
4.3 `EdgeCommandPanelController.restoreMinimizedLiveFeedback()` (`:241`): after
`model?.isLiveFeedbackMinimized = false`, call `DictationOverlayController.shared.restoreAudioLevel()`.

Settings: none.

## 5. Tests for the fix

1. `MeetingSwitchingTests.levelPumpSkipsUnchangedLevels`: fan-out at a steady tone for 50 ticks (5 ms
   interval) → sink called ≤ 3 times; then silence → exactly one 0; then cancel → final 0.
2. `levelPumpPassesSmallChangesAboveThreshold`: levels 0.30 → 0.305 (not sent) → 0.32 (sent).
3. `DictationOverlayControllerLevelTests` (new, `@MainActor`): minimized → `store.audioLevel` stays 0
   while levels arrive; `restoreAudioLevel()` → equals the latest level. The minimized flag comes from
   `EdgeCommandPanelController.shared`; if it cannot be set in a unit test, inject
   `isMinimized: () -> Bool` into the controller (default reads the shared panel) — UNVERIFIED which is
   easier; choose the one that needs fewer lines.

## 6. Manual check in the DEV app

1. Meeting with audio: meter moves as before. Pause the audio: meter drops to 0.
2. Minimize for 30 s, play audio, restore: meter shows the level at once.
3. Notch surface: meter as before.

## 7. Measurement

`meeting --minimized` 600 s and `meeting` with silent audio (no `afplay`): `cpu_avg_app`,
`wakeups_per_s_app` and `busy_main_samples` lower. Expected: panel renders from the meter 20/s → ≈ 0 in
silence and while minimized.

## 8. Done when

- [ ] 3 and 5.x green; `levelPumpReachesSink` green.
- [ ] Manual 1–3 pass. compare.sh ok.

## 9. Risk and rollback

Low. Rollback: revert the commit.

---

# MEET-4 — Meeting capture releases everything when start or stop fails

Old plan ids: P06 A4, A5, A6. Owner decision: D-4 (delete the in-progress folder only when it holds zero
audio frames). Correctness item: no CPU gain needed (README 4.3).

## 1. Problem

- `Core/Services/SystemAudioCaptureService.swift:158-224` `startCapture`: opens the WAV
  (`setupAudioFile`) and the tracks writer before `createAndStartSystemStream()`. If the stream does not
  start (no Screen Recording permission, display gone, SCK error), the function throws and leaves the open
  `AVAudioFile`, the tracks writer, and any partly built state; nothing tears down.
- `Core/Services/MeetingRecorderService.swift:68-200` `startRecording`: creates the in-progress folder
  first, sets `currentRecordingId`, `inProgressDirectoryURL`, `chunkURLs`, `outputURL`,
  `systemAudioService`, then `try await service.startCapture(to:)`. On a throw these stay set; the folder
  stays with a header-only `chunk_001.wav` and no manifest. At the next launch
  `AppDelegate.promoteOrphanedInProgressMeetings` (`AppDelegate.swift:632`) synthesizes a "needs recovery"
  library row for it with `startedAt = Date()` — a phantom recording.
- `stopRecording` (`:205`): `_ = try await systemAudioService?.stopCapture()` rethrows before
  `isRecording = false`. `SystemAudioCaptureService.stopCapture` (`:511-538`) rethrows
  `stream.stopCapture()` before `stream = nil; isCapturing = false; synchronizedTeardown`. After such an
  error the recorder still says `isRecording == true`, so the next `startRecording` returns at once with
  "Already recording" (the user cannot start a meeting until relaunch) and the file is not closed.
- `synchronousFlushForSleep` (`:497`) sets `isCapturing = false` but leaves `stream` running; a later
  `stopCapture` returns at `guard isCapturing` and never stops the SCK stream (A5).
- `MeetingRecorderService` creates `SystemAudioCaptureService()` directly (`:116`): no seam for tests.

## 2. Behaviour that must not change

1. A successful meeting records, rotates chunks, writes the manifest, stitches and returns the same file
   as today. Sleep flush keeps the file closed and the manifest flag as today.
2. A meeting that fails to start shows the same error to the user (the AppDelegate catch path,
   `AppDelegate+MeetingRecording.swift:442-580`, stops live transcription and sets `.error`) and creates no
   library row (as today: the row is created only after a successful start).
3. A folder that holds **any** audio frame is never deleted (D-4); it is recovered as "needs recovery"
   as today.
4. A stop whose `stream.stopCapture()` throws still returns the recorded file (the audio on disk is
   complete up to the last buffer) and leaves the recorder ready for the next meeting.
5. `cancelRecording` (`:350`), `releaseForRecovery` (`:331`), recovery at launch: unchanged.
6. Public API of `MeetingRecorderService` used by AppDelegate (`startRecording`, `stopRecording`,
   `currentRecordingId`, `writtenFrames`, callbacks) unchanged.

## 3. Safety net before the change (C1)

`DidunyTests/MeetingRecorderFailureTests.swift` can only be written with the seam (4.1). In C1 add the
seam-free parts:
1. `InProgressRecordingStoreTests` (if missing): `directoryURL(for:)` creates the folder; `cleanup(recordingId:)`
   removes it; `allInProgressRecordingIDs()` lists it (temp `baseDirectory`; `init(baseDirectory:fileManager:)`
   verified).
2. Existing tests that touch `promoteOrphanedInProgressMeetings(store:storage:)` stay green (grep
   `promoteOrphanedInProgressMeetings` in DidunyTests).

## 4. Implementation

4.1 Seam (`SystemAudioCaptureService.swift`):

```swift
/// What MeetingRecorderService needs from capture; a fake replaces it in tests.
protocol SystemAudioCapturing: AnyObject {
    var captureMicrophone: Bool { get set }
    var microphoneDevice: AudioDevice? { get set }   // use the real property types
    var micGain: Float { get set }
    var systemGain: Float { get set }
    var onRawAudioData: (@Sendable (Data) -> Void)? { get set }   // copy exact types from the class
    var onMixedSamples: … { get set }
    var onStatusMessage: ((String) -> Void)? { get set }
    var tracksURL: URL? { get set }
    var chunkDurationSeconds: TimeInterval { get set }
    var chunkURLProvider: ((Int) -> URL)? { get set }
    var onChunkRotated: … { get set }
    var onError: ((Error) -> Void)? { get set }
    var onCaptureStarted: (() -> Void)? { get set }
    var onMicrophoneSilent: (() -> Void)? { get set }
    var onSystemAudioSilent: (() -> Void)? { get set }
    var writtenFrames: Int { get }
    func startCapture(to outputURL: URL) async throws
    func stopCapture() async throws -> URL?
    func synchronousFlushForSleep() -> URL?
}
extension SystemAudioCaptureService: SystemAudioCapturing {}
```

Copy the exact property types from the class; include every member `MeetingRecorderService` uses
(grep `systemAudioService?.` and `service.` in the file) and no more.
`MeetingRecorderService` gets `var makeCapture: () -> SystemAudioCapturing = { SystemAudioCaptureService() }`
and `var makeStore: () throws -> InProgressRecordingStore = { try InProgressRecordingStore.sharedStore() }`;
`systemAudioService` becomes `SystemAudioCapturing?`. Replace the three `InProgressRecordingStore.sharedStore()`
calls in the file with `makeStore()`.

4.2 `SystemAudioCaptureService.startCapture`: wrap everything after `self.outputURL = outputURL` in
`do { … } catch { teardownAfterFailedStart(); throw error }` with

```swift
private func teardownAfterFailedStart() {
    stopMicrophoneCapture()
    stream = nil
    isCapturing = false
    synchronizedTeardown(flushPendingAudio: false)   // closes audioFile and tracksWriter (same as failCapture)
}
```

Check that `synchronizedTeardown` closes `tracksWriter` too; if not, also set it to nil there.

4.3 `SystemAudioCaptureService.stopCapture`:
- guard becomes `guard isCapturing || stream != nil else { … return nil }` (A5: after a sleep flush the
  stream is still running and must be stopped).
- `if let stream { do { try await stream.stopCapture() } catch { Log.audio.error("SCStream stop failed: \((error as NSError).domain, privacy: .public) \((error as NSError).code, privacy: .public)") } }`
- Then always `stream = nil; isCapturing = false; synchronizedTeardown(flushPendingAudio: true)` — after a
  sleep flush the file is already closed; check that `synchronizedTeardown` is safe to call twice (it is
  called after `synchronousFlushForSleep` today only via this path? verify; make the second call a no-op
  if `audioFile == nil`).
- Return the URL. The function no longer throws for a stop error; keep `throws` in the signature (other
  callers and the protocol).

4.4 `MeetingRecorderService.startRecording`: wrap `try await service.startCapture(to: outputURL)`:

```swift
do {
    try await service.startCapture(to: outputURL)
} catch {
    let frames = service.writtenFrames
    systemAudioService = nil
    currentRecordingId = nil; inProgressDirectoryURL = nil; chunkURLs = []; self.outputURL = nil
    if frames == 0, Self.chunksHoldNoAudio(in: directoryURL) {        // D-4
        try? await makeStore().cleanup(recordingId: recordingId)
        Log.recording.notice("Removed in-progress folder of a meeting that did not start \(recordingId, privacy: .public)")
    }
    throw error
}
```

`chunksHoldNoAudio(in:)`: every `chunk_*.wav` in the folder opens as `AVAudioFile` with `length == 0`, or
has a size ≤ 44 bytes (header only); a file that cannot be opened counts as "holds audio" (keep it). If the
owner answered D-4 "no", skip the delete and keep the rest.
Also reset the same fields if the folder creation succeeded but a later step before capture throws (there
is none today besides `startCapture`; keep it simple).

4.5 `MeetingRecorderService.stopRecording`: `_ = try? await systemAudioService?.stopCapture()` is not
enough (a thrown error would be silent); after 4.3 `stopCapture` does not throw for a stream error, so keep
`try await` and add `do/catch` that logs and continues the teardown (so `isRecording = false` always runs).

Settings: none. Data: deletes only an empty in-progress folder of a failed start (D-4).

## 5. Tests for the fix

`DidunyTests/MeetingRecorderFailureTests.swift` (`@MainActor` if the service is main-actor; fake
`SystemAudioCapturing` that records calls and can throw on start/stop and can "write" N frames; temp
`InProgressRecordingStore(baseDirectory:)`):
1. `testFailedStartWithNoFramesRemovesFolderAndResetsState` — start throws → folder gone, `currentRecordingId`
   nil, `isRecording` false; a second `startRecording` with a fake that succeeds → starts (no "Already recording").
2. `testFailedStartWithFramesKeepsFolder` — fake reports `writtenFrames = 16000` before throwing → folder kept.
3. `testHeaderOnlyChunkCountsAsEmpty` — write a 44-byte WAV header file into the folder → removed; write a
   WAV with 1 frame → kept (use `AVAudioFile` to write a real one).
4. `testStopErrorStillStopsAndAllowsNextStart` — fake `stopCapture` throws → `stopRecording` returns,
   `isRecording` false; next start works.
5. `SystemAudioCaptureService` itself: no unit test with real SCK. Test `teardownAfterFailedStart`
   indirectly is not possible without SCK; cover by manual step 6.2 and log check.

## 6. Manual check in the DEV app

1. Normal meeting 1 min: same as before; file in Recordings plays.
2. Revoke Screen Recording for Diduny DEV (System Settings), start a meeting: error shown as today; then
   `ls ~/Library/Application\ Support/ua.com.rmarinsky.diduny.dev/InProgressRecordings/` shows no new folder
   (find the exact path in `InProgressRecordingStore.sharedStore()`); relaunch: no phantom "needs recovery"
   row. Re-grant the permission.
3. Start a meeting, sleep the Mac 1 min, wake, stop: recording saved; `log stream` shows no "Not capturing"
   warning and the SCK stream stopped (`[Sleep]` line then a stop line).

## 7. Measurement

None (correctness). Optional: `meeting --heap SystemAudioCaptureService` after 5 failed starts → 0
instances alive (today ≥ 0; UNVERIFIED).

## 8. Done when

- [ ] 5.1–5.4 green; all meeting tests green.
- [ ] Manual 1–3 pass.

## 9. Risk and rollback

Medium (touches the meeting start/stop path; must never lose audio). The delete is guarded by two checks
(frames 0 and every chunk empty). Rollback: revert the commit.

---

# MEET-5 — Coalesce live tokens in meeting translation without changing saved text

Old plan id: P10 B7 (meeting half; the voice-translation half is out of scope). Owner question U4.

## 1. Problem

`App/AppDelegate+MeetingEngineSessions.swift:417` builds every cloud session with
`RealtimeEngineSession(service:, coalesce: translationPair == nil, …)`. For a Translate meeting and for a
meeting with the Translate field on, `translationPair != nil`, so each WebSocket message becomes its own
main-actor task (`Task { @MainActor in onTokens([.tokens(tokens)]) }`, `:31`) and its own store and
panel update — up to tens per second, versus ≤ 10/s for a plain meeting.

Why it was off (found in code, no comment says it): in a Translate meeting, `applyTokens` runs
`filterMeetingTranslatedTokens(tokens)` (`AppDelegate+MeetingTranslationRecording.swift:355-400`) on each
batch before the saved store. That filter has per-batch fallbacks (no translation status in the batch →
keep all tokens; status present but nothing translated → keep target-language tokens). Merging two
messages before the filter can change which fallback applies, so the **saved** text could change.

## 2. Behaviour that must not change

1. Saved Translate-meeting text (`appState` store → `finalTranscriptText`,
   `AppDelegate+MeetingTranslationRecording.swift:482`): byte-identical to today for the same message
   stream.
2. Saved meeting text with the Translate field on: byte-identical (the filter there is
   `TranslateMeetingTranscript.isTranslated` per message in `preprocess`, which runs before the
   coalescer, per message, on the socket thread — verified).
3. Panel final state after each flush equals today's state after the same messages (committed turns,
   translations, provisional), except a transient ≤ 100 ms difference in one edge case: a message whose
   only non-final token has empty text after a message with finals (TranslateMeetingTranscript ignores
   empty tokens; the merged run can clear the provisional row 100 ms earlier). Display only.
4. Boundaries (`.segmentBoundary`) keep their order relative to tokens; `closeTurn` at a switch still sees
   all text of the old engine; Stop still has all text before the store is read (`finish` flushes).
5. Plain meetings: unchanged (already coalesced).

## 3. Safety net before the change (C1)

`DidunyTests/MeetingTranslationTokenTests.swift` (new):
1. `testFilterPerMessageGolden` — 200 synthetic messages (mixed: original-only, translated-only, mixed,
   no status, status "none", target-language tokens) fed one by one through
   `filterMeetingTranslatedTokens` (make it callable from tests: it is an AppDelegate method; if it uses no
   AppDelegate state, extract the body into `static func filterMeetingTranslatedTokens(_:pair:)` in the same
   file with the instance method calling it — check its dependencies first) into a `LiveTranscriptStore`;
   assert the hash of `finalTranscriptText`.
2. `testMergingBeforeTheFilterChangesTheText` — documents the reason: the same messages merged in pairs
   before the filter give a different hash for at least one crafted pair (one message with no status
   followed by one with status). Keep this test: it guards against a future "coalesce everything".

## 4. Implementation

4.1 Translate field on a plain meeting (`translating == false`, `pair != nil`): pass `coalesce: true`.
Change `realtimeSession(_:translationPair:preprocess:callbacks:)` to take `coalesce: Bool`, and in
`makeMeetingEngineSession` pass `coalesce: !translating` (thread `translating` through from
`makeMeetingEngineController.makeSession`, where it is known). Equivalence: `preprocess` filters per
message before `coalescer.add`; `RealtimeTokenCoalescer` merges finals by concatenation and keeps the
latest message's non-finals (snapshot semantics), `add([])` is ignored like the uncoalesced
`!tokens.isEmpty` check (verified); `LiveTranscriptStore.processTokens` applied to the merged run gives
the same segments, provisional text and word count as applying the messages one by one (finals append in
order; the last non-final set wins; an all-final last message clears).

4.2 Translate meeting (`translating == true`): the session stays uncoalesced (saved text path unchanged).
Coalesce only the overlay update, as dictation already does (`AppDelegate+Recording.swift:1002-1017`):
- In `makeMeetingEngineController`, create
  `let overlayCoalescer = translating ? RealtimeTokenCoalescer { events in for case let .tokens(t) in events { self?.updateRecordingFeedbackTokens(t, mode: .meetingTranslation) } } : nil`
  (weak self).
- In `applyTokens` (translating branch) replace `updateRecordingFeedbackTokens(tokens, mode: .meetingTranslation)`
  with `overlayCoalescer?.add(tokens)`.
- `MeetingEngineController.Environment` gains `var flushOverlay: () async -> Void = {}` and
  `var dropOverlay: () -> Void = {}` (defaults keep the other `.init` sites compiling:
  `UITestStateFixtures.swift:281, :319`, `RunningMeetingPanelTests.swift:173`; `DictationEngineSwitcher`
  uses another type — check).
- Call `await env.flushOverlay()` in `shutdown(finalize: true)` after `session.finish` and in the tail task
  of `retire` before `self?.tailFinished(id)` (so `closeTurn` runs after the overlay has every token of the
  old engine). Call `env.dropOverlay()` in `cancelEverything()`.
- `RealtimeTokenCoalescer` gains `func discard()` (lock; cancel `flushTask`; clear `events`, `runFinals`,
  `runLatestNonFinals`, `hasOpenRun`). `dropOverlay` calls it.
- The ordering of `flushOverlay` against the overlay reset on Stop (`AppDelegate+MeetingTranslationRecording`
  stop path) is UNVERIFIED: check that the stop path awaits `shutdown(finalize:)` before it resets the
  overlay; if not, call `await` on the flush right before the reset.

## 5. Tests for the fix

1. `MeetingTranslationTokenTests.testTranslateFieldCoalescedEqualsPerMessage` — 500 messages through
   `preprocess` (isTranslated filter) then (a) per message into store A, (b) through a real
   `RealtimeTokenCoalescer` with `interval: .milliseconds(1)` and `flushNow()` at random points into store
   B: `A.finalTranscriptText == B.finalTranscriptText`, `A.wordCount == B.wordCount`, and provisional equal
   after the final flush.
2. `testOverlayCoalescedEqualsPerMessageAtFlushPoints` — `TranslateMeetingTranscript` fed per message vs
   merged runs: `committed` equal at every flush point; `provisional` equal when the last message of the
   run has a non-empty token (the documented edge in 2.3 excluded).
3. `testSavedTranslateMeetingTextUnchanged` — the 3.1 hash still holds with the new `applyTokens`
   (the saved path is not coalesced).
4. `testFlushCount` — 200 messages within 1 s through the overlay coalescer → ≤ 12 overlay updates.
5. `RealtimeTokenCoalescerTests.testDiscardDropsPending` — add, discard, wait 2× interval → no flush.

No real network: feed tokens directly.

## 6. Manual check in the DEV app

1. Translate meeting (cloud; only with a test account and a short 2-minute run — README "Cloud cost"):
   panel shows original and translation as before; Stop saves the same kind of text.
2. Meeting with the Translate field on: translated lines as before.
3. Switch engine mid-meeting: no lost or duplicated line at the switch.

## 7. Measurement

`meeting` 600 s with Translate meeting (only if the cloud cost rule allows; else skip and write "held for
owner run" in `results.md`): `busy_main_samples` and `cpu_avg_app` lower than the translate baseline;
expected overlay updates from ≈ messages/s to ≤ 10/s.

## 8. Done when

- [ ] 3.x and 5.x green.
- [ ] Manual 1–3 pass (1 may be an owner check).

## 9. Risk and rollback

Medium. The saved Translate-meeting path is untouched by design; only the overlay and the Translate-field
path are coalesced. Rollback: revert the commit.

---

# MEET-6 — Measure ScreenCaptureKit vs Core Audio process tap (no switch in this PR)

New item (not in the merged plan). Measurement-only.

## 1. Problem

Meeting capture uses ScreenCaptureKit (`SystemAudioCaptureService.startSystemStream`,
`SystemAudioCaptureService.swift:244-266`). The stream is already configured as cheaply as SCK allows
(verified in `makeStreamConfiguration`, `:269-281`): `sampleRate = 16000`, `channelCount = 1`, a 2×2
video size, `minimumFrameInterval` 1 s, and a `.screen` output that is required to keep the stream alive.
The saved format is 16 kHz mono 16-bit WAV (`setupAudioFile`, `:717`). So there is no config change to
make. Open question: would a Core Audio process tap (`AudioHardwareCreateProcessTap`, `CATapDescription`,
macOS 14.2+) cost less CPU in Diduny, `WindowServer`, `replayd` (UNVERIFIED that SCK audio uses replayd)
and `coreaudiod`?

## 2. Behaviour that must not change

No app code changes in this PR. The permission model (Screen Recording), onboarding and capture stay.

## 3. Safety net before the change

None (no app change). The bench must not touch the Diduny app folders or settings.

## 4. Implementation (measurement tool only)

Folder `scripts/perf/system-audio-bench/`:
- `Package.swift` or a single-file Swift app built with `swiftc`, wrapped in a minimal `.app` bundle by
  `build.sh` (Info.plist with `NSAudioCaptureUsageDescription` and `NSScreenCaptureUsageDescription`,
  bundle id `ua.com.rmarinsky.diduny.perfbench`, ad-hoc signed `codesign -s -`).
- Modes: `sck` — the same `SCStreamConfiguration` values and outputs as `makeStreamConfiguration`, audio
  converted to 16 kHz mono Int16 and written to a WAV; `tap` — `CATapDescription(monoGlobalTapButExcludeProcesses: [own pid])`,
  `AudioHardwareCreateProcessTap`, an aggregate device with the tap
  (`kAudioAggregateDeviceTapListKey`), an IOProc that copies into a ring buffer, a writer thread with
  `AVAudioConverter` to 16 kHz mono Int16 WAV. macOS 14.2+; on older macOS the `tap` mode exits 2.
- Args: `--mode sck|tap --seconds 1800 --out <wav>`; prints `frames`, `dropouts` (IOProc/sample-buffer
  gaps > 2× buffer duration), `drift_pct` (frames vs wall time).
- `run_bench.sh`: plays the speech fixture with `afplay` in a loop, runs each mode 30 min (or `--seconds`),
  samples CPU with `ps -o cputime=` for the bench, `WindowServer`, `replayd`, `coreaudiod` at start and
  end, footprint of the bench at end, and writes `build/perf/system-audio-bench-<mode>.txt` in the
  `key=value` format of README 2.3.

The tap needs the "System Audio Recording Only" permission at first run (no status API; first run shows
the prompt) — run it by hand once.

## 5. Tests for the fix

None in the app. `run_bench.sh --seconds 10` in both modes produces a non-empty WAV with drift ≤ 1 %
(smoke check, manual).

## 6. Manual check

Run `scripts/perf/system-audio-bench/run_bench.sh --seconds 1800` once per mode while the
`audio-playing` fixture plays; listen to 10 s of each WAV.

## 7. Measurement and decision rule

Compare total CPU (bench + WindowServer + replayd + coreaudiod). Recommend a switch only if `tap` gives
≥ 30 % relative and ≥ 0.5 percentage-point absolute lower total CPU, 0 dropouts, drift ≤ 0.1 %. Even then
do **not** switch in this PR: write the numbers and the recommendation in `results.md` → "Held items" as a
question to the owner (a switch changes the permission prompt, onboarding and the macOS 14.0–14.1 fallback).

## 8. Done when

- [ ] Bench builds and runs both modes; numbers in `results.md`.

## 9. Risk and rollback

None for the app. The bench app must be removed from `/Applications` (if copied there) after the run.

---

## Open questions (for the owner; defaults apply per `00-README.md` section 6)

1. D-22: marker line in Busy block notes when the note is off (default yes; CAL-3 4.3).
2. D-23: real Exchange and Google check of URL and notes after sync (owner check).
3. D-27 vs this spec: browser memory retention 30 days (this spec, per request) or 90 days (README text).
4. D-24: browser events may be up to 5 min late in the background.
5. D-25: recordings older than 30 days relink to late-added events only after relaunch.
6. MEET-6: if the tap wins clearly, switch in a later PR? (changes the permission UX).
