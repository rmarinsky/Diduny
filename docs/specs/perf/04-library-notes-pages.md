# 04 — Recordings library, notes, clipboard and settings pages

Implementation and verification spec. Read `00-README.md` first: its hard rules, tooling (perf
bridge, `measure.sh`, fixture generator, guard script), commit format and owner decisions apply
here. Where this file and `00-README.md` disagree about one item, this file wins (README §0); about
order across specs, the README wins.

Status of this file: written from the code at `6901b66` (branch `fix/calendar-duplicate-invites`).
Every `file:line` below was opened. A claim marked **UNVERIFIED** was not proven in code or on a
machine; the item says what checks it first. Paths are relative to the repo root.

---

## 0. Index

### Items

| Id | Title | Risk | Writes a new on-disk thing? | Commit |
|---|---|---|---|---|
| LIB-0 | Library caching layer: `libraryRevision`, memoized `libraryRecordings` / `usageStatRows`, id index, `RecordingDerivedCache` | low–medium (views that stop updating) | no | own |
| LIB-2 | Cheap "has a transcript" | low | no | own |
| LIB-3 | Stored word counts (`recording_stats`), backfill once; usage archive upsert by id | medium (schema) | yes: 2 tables + 5 triggers in `library.sqlite` (additive) | own |
| LIB-1a | Search: one filter per query over cached keys, debounce | low | no | own |
| LIB-1b | Search: SQLite FTS5 trigram index as an accelerator (gated by measurement) | medium (schema) | yes: FTS5 table + 1 table (additive) | own, only if gate passes |
| NOTE-1 | Notes index by recording id; checkbox writes through `DebouncedFileWriter` | low / medium | no | A: own; B: own, needs decision P-04-2 |
| LIB-4 | Row edits sync only the changed row (hint + DEBUG full-diff check) | medium | no | own (README phase 8) |
| LIB-6 | Long transcripts in a read-only TextKit 2 `NSTextView` | medium (visible) | no | own |
| CLIP-1 | Clipboard and palette: cached search keys, one filter per query, hover and image preview | low | no | own |
| SET-1 | Settings and library views: no work in `init`/`body` | low–medium | no | own (may split per file group) |
| SET-2 | Permission guide tracking loop | low | no | own |
| SET-3 | Audio settings mic test: stored task, 30 s limit, no start race | low–medium | no | own |
| SET-4 | Typing test timer runs only during a test | low | no | own |
| LIB-5 | Delete journal format 2 under new file names | **high** | yes: new journal file names | **last app commit of the PR, alone** |

Order inside this spec (each arrow = "committed before"):
`LIB-0 → LIB-2 → LIB-3 → LIB-1a → NOTE-1(A) → NOTE-1(B) → LIB-4 → LIB-6 → CLIP-1 → SET-1 → SET-2 → SET-3 → SET-4 → [LIB-1b] → LIB-5`.
LIB-4 and LIB-5 also follow README §3.2 (storage chain; LIB-5 last). SET items have no dependency on
the LIB chain except `OverviewView.swift` / `BillingSettingsSection.swift` (SET-1 after LIB-0/LIB-3).

### Shared components defined here

| Component | File | Defined in | Used by |
|---|---|---|---|
| `LibraryFixture` extensions (adversarial text, other-build rows, notes) | `DidunyTests/Support/LibraryFixture.swift` (README §2.5 owns the base) | §1 | all LIB tests, NOTE-1, `library-large` |
| `libraryRevision`, memoized `libraryRecordings`, `usageStatRows`, `recording(id:)`, `isOtherBuildRecording` O(1) | `Diduny/Core/Storage/RecordingsLibraryStorage.swift` | LIB-0 | LIB-1..4, NOTE-1, CAL linker (02) |
| `RecordingDerivedCache` | new `Diduny/Core/Storage/RecordingDerivedCache.swift` | LIB-0 | LIB-1a, LIB-3 |
| `Recording.hasDisplayTranscript` | `Diduny/Core/Models/Recording.swift` | LIB-2 | rows, day view, inspector, notes |
| `LibraryDerivedStore` (side tables `derived_dirty`, `recording_stats`, triggers; optional FTS) | new `Diduny/Core/Storage/LibraryDerivedStore.swift` (app target only) | LIB-3, LIB-1b | storage |
| `SelectableTextView` | new `Diduny/Features/DesignSystem/SelectableTextView.swift` | LIB-6 | 5 transcript sites, palette preview |
| `ImageThumbnailLoader` | new `Diduny/Features/HistoryPalette/ImageThumbnailLoader.swift` | CLIP-1 | palette preview |
| `DefaultsChangeBus` | new `Diduny/Core/Utilities/DefaultsChangeBus.swift` | SET-1 | 5 view sites |
| `AppNameCache` | new `Diduny/Core/Utilities/AppNameCache.swift` | SET-1 | typing settings |
| `DS.Format` | new `Diduny/Features/DesignSystem/DSFormat.swift` | SET-1 | 17 formatter sites |

### Components used from sibling specs (interfaces assumed; the sibling spec wins if it differs)

- `DebouncedFileWriter` — `01-idle.md` IDLE-7. Assumed: `init(url:delay:queue:write:onFailure:)`,
  `schedule(_ makeData: @escaping () throws -> Data)`, `flush() throws`, `static flushAll()` called at
  terminate and `willSleep`, sudden termination disabled while a write waits.
- `EngineReadinessCache` — `02-calendar-meetings.md` MEET-2. Assumed: `@MainActor @Observable`,
  `shared`, `appleSpeechReady`, `hasKey(_ providerID:)`, `parakeetDownloaded`,
  `whisperDownloaded(_:)`, `speakerModelReady`, `refresh()`.

### Decisions this spec needs that `00-README.md` §6 does not list

Rule 5 of the README allows a timing change only with a "yes" in §6. These are not there. Until the
owner adds them, implement the **fallback** column and record the item under "Held items".

| Id | Question | Recommended | Fallback without an answer |
|---|---|---|---|
| P-04-1 | Library search results may appear up to 180 ms after the last keystroke (debounce). | yes | LIB-1a ships with no debounce (one filter per keystroke, still 3× less work). |
| P-04-2 | Ticking a notes checkbox may reach `notes.json` up to 0.5 s later (crash in that window loses the tick; sudden termination is disabled meanwhile). | yes | NOTE-1 part B is held; part A ships. |
| P-04-3 | Hovering a row in the clipboard history window selects it after the pointer rests 80 ms (today: at once). | yes | CLIP-1 keeps immediate hover selection; only the image load changes. |
| P-04-4 | The permission guide closes by itself after 10 minutes without a visible System Settings window. | yes | SET-2 ships rates only; no timeout. |
| P-04-5 | LIB-1b adds an FTS5 trigram index to `library.sqlite` (disk use grows by about 2–4× the transcript text, **UNVERIFIED** ratio). | only if the LIB-1b gate passes | LIB-1b not built. |

---

## 1. Shared test fixture and the safety-net pattern

### 1.1 `LibraryFixture` (extends `00-README.md` §2.5)

The base generator (`LibraryFixture.write(into:recordings:seed:)`, 70 % dictations / 25 % meetings /
5 % translations, 60/40 Ukrainian/English, 30 % with notes, 10 batches, 10 % with a 1 s WAV) is built
by README task T2. This spec adds, in the same file, pure in-memory builders the unit tests need:

```swift
enum LibraryFixture {
    // README §2.5
    static func write(into appDirectory: URL, recordings: Int = 3000, seed: UInt64 = 42) throws
    // added here
    static func recordings(count: Int = 3000, seed: UInt64 = 42, scale: Double = 0.1) -> [Recording]
    static func otherBuildRecordings(count: Int = 200, seed: UInt64 = 7) -> [Recording]
    static func notes(for recordings: [Recording], fraction: Double = 0.3, seed: UInt64 = 42) -> [RecordingNote]
    static func queries(seed: UInt64 = 42, count: Int = 1000, from recordings: [Recording]) -> [String]
    static let adversarialStrings: [String]
}
```

- `recordings(count:seed:scale:)` uses SplitMix64 (no `SystemRandomNumberGenerator`). `scale`
  multiplies transcript lengths so unit tests stay fast (`0.1` in unit tests: about 12 MB of text for
  3 000 rows; `1.0` for `write` and `library-large`).
- Mix (on top of README §2.5): 3 % `transcriptionText == nil`; 2 % `""`; 1 % whitespace only
  (`"  \n "`); 20 % of meetings with 2–4 `transcriptHistory` versions where the last version text equals
  `transcriptionText` and earlier ones differ; 10 % rows with a translation version; 30 % of meetings
  with `calendarMeeting` (title, notes, location, calendar title, 1–6 attendees with name and email);
  20 % with tags, 10 % with `people`, 10 % with `speakerNames`; 5 % `fileTranscription` with
  `sourceFileName` and 2 % with `remoteSource` (YouTube); statuses: 85 % transcribed/translated, 5 %
  unprocessed, 3 % failed, 2 % processing, 2 % needsRecovery, 3 % partiallyRecovered.
- `adversarialStrings` is inserted into 5 % of transcripts and titles: `"Café"` (precomposed),
  `"Cafe\u{301}"` (decomposed), `"İstanbul"`, `"STRASSE straße"`, `"ΣΟΦΟΣ"`, `"й"`, `"и\u{306}"`
  (decomposed й), `"ї ґ є"`, `"Ґанок"`, `"пʼять"` (U+02BC), `"п'ять"`, `"👩‍👩‍👧 test"`,
  `"🇺🇦🇺🇦"`, `"a\u{0}b"` only inside a title (to pin today's NUL rule), `"x\ty"`, `"line\r\nbreak"`.
- `queries(...)`: 40 % substrings cut from random rows (random start, length 1–12 Characters, in
  random case), 20 % from titles/tags/attendee emails, 10 % that span two fields (end of one field +
  start of the next, joined with a space — must not match), 10 % from `adversarialStrings` in both
  normalization forms, 10 % random words not in the corpus, 10 % 1–2 Character queries.

### 1.2 Pattern for every "old vs new" test

Keep today's function as the reference inside the test target, copied verbatim with a `Reference`
prefix, before changing app code (README §3.3, commit C1). Example:

```swift
enum ReferenceLibrary {   // DidunyTests/Support/ReferenceLibrary.swift — copied from 6901b66
    static func libraryRecordings(own: [Recording], other: [Recording]) -> [Recording]   // RecordingsLibraryStorage.swift:74-79
    static func usageStatRows(own: [Recording], archived: [UsageStatRow]) -> [UsageStatRow] // :90-93
    static func matches(_ r: Recording, _ q: String) -> Bool { r.matchesSearch(q) }      // Recording.swift:446-468 (kept in app)
    static func primaryAction(_ r: Recording) -> String?                                // RecordingRowView.swift:335-339 → copy text or nil
}
```

The reference copies never change after C1. Every new implementation is asserted equal to them on
`LibraryFixture.recordings(count: 3000)` plus the 200 other-build rows.

---

## LIB-0 — Library caching layer

### 1. Problem

`Diduny/Core/Storage/RecordingsLibraryStorage.swift`:
- `libraryRecordings` (`:74-79`) builds a `Set` of own ids, concatenates, filters and **sorts the
  whole library on every read**. `RecordingsLibraryView` reads it in `onAppear`, in
  `onChange(of: storage.libraryRecordings)` (which also compares two whole arrays per update,
  `Features/RecordingsLibrary/RecordingsLibraryView.swift:242`), in `calendarOptions` (`:170`), in
  `mainContent` (`:314`), and through `matchingRecordings` (`:138`).
- `usageStatRows` (`:90-93`) maps every recording through `UsageStatRow.init(recording:)`, which
  splits the whole transcript into words (`Diduny/Core/Models/Recording.swift:498-508`), on every read.
  Readers: `Features/Overview/OverviewView.swift:51,115,154`, `Features/Settings/AccountSettingsView.swift:214`
  (inside `body`).
- `isOtherBuildRecording` (`:82-84`) does `recordings.contains` (linear) and is called per row
  (`RecordingsLibraryView.swift:350,727`, `RecordingRowView.swift:152`, `RecordingDetailView.swift:75`,
  `RecordingsLibraryView+Actions.swift:149,325`) → O(rows²) per list render.
- 30+ `recordings.firstIndex(where:)` / `first(where:)` lookups in the mutators.

### 2. Behaviour that must not change

- Row set and order of `libraryRecordings`: own rows plus other-build rows whose id is not an own
  id; sorted by `createdAt` descending; when there are no other-build rows, exactly `recordings` in
  stored order (no sort — note today's code returns `recordings` unsorted in that case; keep it).
  Ties in `createdAt`: today's `sorted` is not stable-guaranteed (**UNVERIFIED** whether ties occur
  in real data); the memo must call the same `sorted { $0.createdAt > $1.createdAt }` on the same
  input order so output is identical.
- `usageStatRows`: own rows mapped in stored order, then archived rows whose id is not saved, in
  archive order. Overview and Account numbers identical.
- `isOtherBuildRecording(id)`: true iff id is in `otherBuildIDs` and not an own id.
- Every SwiftUI view that reads `recordings`, `libraryRecordings`, `usageStatRows`,
  `otherBuildRecordings` or `archivedUsageStats` still updates after any mutation path (95 in-place
  `recordings[…]` writes, whole-array assignments, `reloadOtherBuildLibrary`, `archiveUsageStats`).
- Consumers (grep `libraryRecordings|usageStatRows|isOtherBuildRecording`): `RecordingsLibraryView`,
  `RecordingsLibraryView+Actions`, `RecordingRowView`, `RecordingDetailView`, `OverviewView`,
  `AccountSettingsView`, tests `OtherBuildLibraryTests`, `RecordingsLibraryFilterTests`,
  `UsageStatsArchiveTests`. The CLI does not use these (it reads `LibraryDatabase.readLibrary`).
- Nothing on disk changes.

### 3. Safety net before the change (commit C1, passes on today's code)

New `DidunyTests/LibraryCachingCharacterizationTests.swift` (XCTest, `@MainActor`):
- `test_libraryRecordings_equalsReference_onFixture` — storage in a temp dir with
  `otherBuildDirectory:` pointing at a second temp dir holding `otherBuildRecordings()` written through
  `LibraryDatabase.sync`; wait for the reload (pattern of `OtherBuildLibraryTests.swift:25`); assert
  `storage.libraryRecordings == ReferenceLibrary.libraryRecordings(own:other:)`.
- `test_usageStatRows_equalsReference_afterDeleteAndNeverRetention` — fixture of 300 rows, delete 20,
  save 5 with retention "Never"; compare with the reference.
- `test_isOtherBuildRecording_matchesDefinition` — every id of both sets.
- `test_viewsSeeEveryMutationKind` — for each of: `updateDetails`, `updateOrganization`,
  `updateStatusDetail`, `completeTranscription`, `deleteRecordings`, `saveRecording(audioData:)`,
  `reloadOtherBuildLibrary` (other dir changed), `archiveUsageStats` via never-retention save: run
  `withObservationTracking({ _ = storage.libraryRecordings; _ = storage.usageStatRows }, onChange: { fired = true })`,
  perform the mutation, assert `fired`. On today's code these pass because the getters read the
  tracked arrays.
Existing coverage: `OtherBuildLibraryTests` (3), `UsageStatsArchiveTests` (8),
`RecordingsLibraryFilterTests.test_usageDurationsPartitionEveryRecordingExactlyOnce`, `…timeSaved…`.

### 4. Implementation

`RecordingsLibraryStorage.swift`:
1. Add observable counter and invalidation:
   ```swift
   /// +1 on every change of own or other-build rows. Observable: views may `onChange(of:)` it.
   private(set) var libraryRevision = 0
   private(set) var recordings: [Recording] = [] {
       didSet { libraryRevision &+= 1; cachedLibrary = nil; cachedUsageRows = nil; cachedIDIndex = nil }
   }
   private(set) var otherBuildRecordings: [Recording] = [] {
       didSet { libraryRevision &+= 1; cachedLibrary = nil }
   }
   private(set) var archivedUsageStats: [UsageStatRow] = [] { didSet { cachedUsageRows = nil } }
   @ObservationIgnored private var cachedLibrary: [Recording]?
   @ObservationIgnored private var cachedUsageRows: [UsageStatRow]?
   @ObservationIgnored private var cachedIDIndex: [UUID: Int]?
   @ObservationIgnored let derived = RecordingDerivedCache()
   ```
   Precedent for `didSet` inside `@Observable`: `Diduny/Core/Services/AudioDeviceManager.swift:8-9`.
2. Memoized getters **read the tracked property first** (this registers observation; plan U1):
   ```swift
   var libraryRecordings: [Recording] {
       let own = recordings; let other = otherBuildRecordings      // tracked reads
       if let cachedLibrary { return cachedLibrary }
       let merged: [Recording] = other.isEmpty ? own : {
           let ownIDs = Set(own.map(\.id))
           return (own + other.filter { !ownIDs.contains($0.id) }).sorted { $0.createdAt > $1.createdAt }
       }()
       cachedLibrary = merged
       return merged
   }
   var usageStatRows: [UsageStatRow] {
       let own = recordings; let archived = archivedUsageStats
       if let cachedUsageRows { return cachedUsageRows }
       let savedIDs = Set(own.map(\.id))
       let rows = own.map { UsageStatRow(recording: $0, textStats: derived.textStats(for: $0)) }
           + archived.filter { !savedIDs.contains($0.id) }
       cachedUsageRows = rows
       return rows
   }
   func recording(id: UUID) -> Recording? { idIndex[id].map { recordings[$0] } }
   func isOtherBuildRecording(_ id: UUID) -> Bool { otherBuildIDs.contains(id) && idIndex[id] == nil }
   private var idIndex: [UUID: Int] { /* reads `recordings`, builds once per revision; first index wins */ }
   ```
   Writing `cachedLibrary` inside a getter mutates an `@ObservationIgnored` property — allowed on the
   main actor; it must not be written from a `didSet` of a tracked property other than to `nil`.
3. `Recording.swift`: add `UsageStatRow.init(recording:textStats:)` and
   `static func textStats(_ text: String?) -> RecordingDerivedCache.TextStats` that contains the exact
   current word-count and readable-text expressions (`:505-508`); `init(recording:)` and
   `init(id:…transcriptionText:…)` call it, so there is one definition.
4. New `Diduny/Core/Storage/RecordingDerivedCache.swift`:
   ```swift
   @MainActor final class RecordingDerivedCache {
       struct TextStats: Equatable, Sendable { let wordCount: Int; let hasReadableTranscript: Bool }
       func textStats(for r: Recording) -> TextStats        // valid while entry.text == r.transcriptionText
       func searchKey(for r: Recording) -> String           // valid while entry.row == r; value = r.searchableText
       func seed(textStats: [UUID: (text: String?, stats: TextStats)])   // LIB-3
       func releaseSearchKeys()                             // Recordings page closed
       func prune(keeping ids: Set<UUID>)                   // after deletes; called lazily on revision change
       #if DEBUG
       private(set) var builds = (stats: 0, keys: 0)        // counters for tests
       #endif
   }
   ```
   Entries store the source value; validity is `==` on the stored `String?` / `Recording`. Swift
   `String` and `Array` equality check buffer identity first, so an unchanged row costs O(1); a row
   rebuilt from disk costs one full comparison once (plan U11, measured in §7).
5. Replace `firstIndex(where: { $0.id == id })` in the single-row mutators with `idIndex[id]`
   **only** where the result is used immediately before any other mutation of `recordings` (each
   mutator here does that). `applyCalendarMatches` (`:884-906`) uses the index built once before the
   loop (the loop only assigns fields, never inserts/removes).
6. `RecordingsLibraryView.swift:242`: `onChange(of: storage.libraryRecordings)` →
   `onChange(of: storage.libraryRevision)` (one Int compared instead of two arrays).
7. `Features/Settings/AccountSettingsView.swift:214`: unchanged call, now O(1) after the first read.

### 5. Tests for the fix

In `DidunyTests/LibraryCachingTests.swift` (DEBUG counters):
- `test_usageStatRows_readHundredTimes_buildsOnce` — after load, 100 reads → `derived.builds.stats`
  == row count once; after `updateDetails` on one row → +0 stats builds (text unchanged) and one
  rebuild of the array; after `completeTranscription` on one row → +1 stats build.
- `test_libraryRecordings_cachedUntilRevisionChanges` — two reads return the same buffer
  (`withUnsafeBufferPointer` base address equal); after `updateStatusDetail` a new array that equals
  the reference.
- `test_libraryRevision_bumpsOnInPlaceRowMutation` and on `otherBuildRecordings` reload.
- The C1 tests stay green (equality and observation).
- `RecordingsLibraryPerfTests` (README §2.7, not a gate): `measure` of 100 reads of
  `libraryRecordings` and `usageStatRows` on 3 000 rows.

### 6. Manual check (DEV app)

1. Open Recordings. Rename a recording in the inspector → the row title changes at once.
2. Open Overview, note "words transcribed"; transcribe a new dictation → the number grows by its words.
3. Delete one recording → it leaves the list; Overview totals unchanged (stats archived).
4. With the production app having recordings: rows from it show, read-only, in date order.

### 7. Measurement

`measure.sh library-large 0 --label LIB-0` vs baseline. Expected: main-thread samples in
`libraryRecordings.getter`, `usageStatRows.getter` and `isOtherBuildRecording` drop to ~0 in the
`sample` summary; average CPU over the window down (estimate 20–40 %, **UNVERIFIED**); footprint
equal ±5 MB.

### 8. Done when

- [ ] C1 tests green before and after; new tests green; full suite green.
- [ ] Guard clean; no allowlist line added.
- [ ] `library-large` compare recorded in `results.md`.
- [ ] Manual check 1–4 done.

### 9. Risk and rollback

Risk: a view that stops updating (observation) or a stale memo. The observation test covers every
mutation kind. Rollback: revert the commit; nothing on disk changed.

---

## LIB-2 — Cheap "has a transcript"

### 1. Problem

`displayTranscriptText` (`Diduny/Core/Models/Recording.swift:301-307`) renders all timed segments
into one string (`TimedTranscriptRenderer.render`, `:74-80`). Many places call it only to test
`!= nil`:
- `Features/RecordingsLibrary/RecordingRowView.swift:338` — `primaryAction` builds the full text for
  every visible row on every row render (`PrimaryAction.copy(String)` carries the text).
- `Features/RecordingsLibrary/RecordingsDay.swift:557` (`needsTranscript`, used when the day is built).
- `Features/RecordingsLibrary/RecordingsInspectorParts.swift:140,167`.
- `Features/RecordingsLibrary/RecordingsLibraryView+Actions.swift:445,455`.
- `Features/RecordingsLibrary/RecordingDetailView.swift:265,456`.
- `Features/RecordingsLibrary/RecordingsDayView.swift:714`.

### 2. Behaviour that must not change

- `displayTranscriptText != nil` ⟺ `transcriptionText` is non-nil and non-empty (the renderer returns a
  non-optional `String`; verified `:74-80`, `:301-307`). Whitespace-only text counts as a transcript.
- Row button: `.hidden` for processing/recording/needsRecovery; `.copy` when a transcript exists;
  else `.transcribe`. Copy puts exactly `displayTranscriptText` **at press time** on the clipboard with
  `recording.type.clipboardCopyBehavior` (`RecordingRowView.swift:279-292`), "Copied" feedback 1.2 s.
- Context menus copy the same text (`RecordingsLibraryView.swift:730,760`), unchanged.
- `MeetingLiveLibraryRowTests.swift:93-101` (button kinds and that the copied text is the rendered
  one with `[01:05] Speaker 1:`).
- The CLI (`DidunyCLI/Render.swift:134`) keeps using `displayTranscriptText`.

### 3. Safety net before the change

- Existing: `MeetingLiveLibraryRowTests.test…primaryAction…` (lines 85-101).
- Add (C1) `DidunyTests/HasTranscriptCharacterizationTests.swift`:
  `test_hasTranscript_definition_onFixture` — for every fixture row,
  `(r.displayTranscriptText != nil) == !(r.transcriptionText?.isEmpty ?? true)`;
  `test_rowCopyText_isDisplayText` — `ReferenceLibrary.primaryAction(r)` equals
  `r.displayTranscriptText` for non-hidden statuses.

### 4. Implementation

1. `Recording.swift` (extension near `:301`):
   ```swift
   /// Same answer as `displayTranscriptText != nil`, without building the text.
   var hasDisplayTranscript: Bool { !(transcriptionText?.isEmpty ?? true) }
   ```
   (Compiled into the CLI too; it is unused there and harmless.)
2. `RecordingRowView.swift:328-339`: `enum PrimaryAction: Equatable { case hidden, transcribe, copy }`;
   `primaryAction` uses `hasDisplayTranscript`. The button action (`:280-292`) reads
   `recording.displayTranscriptText` when pressed; if it is nil at that moment (row changed), do
   nothing (today the button would not exist).
3. Replace the `!= nil` / `== nil` tests at the sites in §1 with `hasDisplayTranscript`. Sites that
   **show** the text (`RecordingsInspectorParts.swift:165`, `+Actions.swift:453`) keep
   `displayTranscriptText` (LIB-6 handles them).
4. `MeetingLiveLibraryRowTests.swift:93-95`: assert `.copy` plus
   `RecordingRowView.copyText(for:) == "Ship it"` / `"[01:05] Speaker 1: Ship it"`, where
   `static func copyText(for:) -> String?` is the function the button calls. This changes the form
   of the assertion, not the behaviour; say so in the commit body.

### 5. Tests for the fix

- C1 tests still green; `MeetingLiveLibraryRowTests` green with the new form.
- `test_primaryAction_buildsNoText` — a `Recording` with 5 000 segments: `measure` shows
  `primaryAction` under 1 µs per call; counter-based alternative: `TimedTranscriptRenderer` gets a
  DEBUG `renderCount`; 1 000 `primaryAction` calls → 0 renders.

### 6. Manual check

Recordings list: a transcribed row shows the copy button; press it → pasting gives the text with
timestamps/speakers as shown in the inspector. An unprocessed row shows the transcribe button.

### 7. Measurement

`library-large`: `TimedTranscriptRenderer.render` disappears from the main-thread sample while
scrolling/selecting (30–50 s window). Expected CPU in that window down (**UNVERIFIED** size).

### 8. Done when

- [ ] Tests green; `transcript-access` count for the touched files lower or equal (README §2.8).
- [ ] Manual check done.

### 9. Risk and rollback

Low. Revert the commit.

---

## LIB-3 — Stored word counts; usage archive upsert by id

### 1. Problem

- Word counts: `UsageStatRow.init` splits every transcript (`Recording.swift:505`) every time
  `usageStatRows` is read (LIB-0 removes the per-read repeat; the first read after each launch still
  splits every transcript of the library on the main actor).
- `archiveUsageStats` (`RecordingsLibraryStorage.swift:817-830`) does `firstIndex(where:)` per row in
  a loop (O(rows × archive)) and rewrites the whole JSON file. Callers: `deleteRecordings` (`:612`),
  `deleteBatch` (`:625`), never-retention saves (`:223`, `:311`), and through `deleteRecordings` the
  retention prune (`:796`).

### 2. Behaviour that must not change

- Overview, Account and `RecordingStatistics` numbers identical (word count = split on
  `Character.isWhitespace`; `hasReadableTranscript` = text non-empty after trimming
  `.whitespacesAndNewlines`; both on `transcriptionText` only, not on history versions).
- `usage_stats_archive.json`: same format (JSON array of `UsageStatRow`, ISO dates, atomic write),
  same order rules (an existing id is replaced in place, a new id appended), same failure rules: a
  failed write keeps the recording (`test_failedArchiveWriteKeepsTheRecording`), an unreadable archive
  is moved aside, never overwritten (`:837-854`).
- `library.sqlite`: the existing tables, columns and `user_version = 1` unchanged; the other build and
  the CLI (`LibraryDatabase.readLibrary`, `DidunyCLI/Library.swift:54`) read exactly what they read
  today. A build without LIB-3 can still write this file.
- The decision to **not** change the archive to an append-only format: the task asked for "appended";
  an append-only file needs a new file name and a second reader for one write per delete. The upsert
  by id removes the quadratic part; the file stays as it is.

### 3. Safety net before the change

- Existing: `UsageStatsArchiveTests` (8), `RecordingsLibraryFilterTests` (statistics),
  `RecordingsStorageOptimizationTests.test_aReaderSeesTheLibraryWhileTheAppHoldsItOpen_andAfter`,
  `test_aTitleChangeRewritesOnlyItsRow_notTheTranscripts`, `OtherBuildLibraryTests.test_reader_*`.
- Add (C1): `test_usageStatRows_wordCounts_equalReference_onFixture` (3 000 rows incl. adversarial
  whitespace: `\u{00A0}`, `\u{2028}`, tabs); `test_archiveUpsert_orderAndReplace` (archive [a,b,c],
  upsert [b',d] → [a,b',c,d]); `test_oldReaderOpensLibraryWithExtraTables` — create a DB with
  `LibraryDatabase.sync`, then add an unknown table and a trigger by raw SQL, then
  `LibraryDatabase.readLibrary` returns the same rows and `LibraryDatabase(url:).sync` of a changed row
  still succeeds. (Passes today: SQLite ignores unknown tables; this pins it.)

### 4. Implementation

**Schema (additive, created by the app only, never by `LibraryDatabase`/the CLI):**

```sql
-- in library.sqlite, one transaction, IF NOT EXISTS everywhere
CREATE TABLE IF NOT EXISTS derived_dirty (id TEXT PRIMARY KEY NOT NULL);
CREATE TABLE IF NOT EXISTS recording_stats (
    id TEXT PRIMARY KEY NOT NULL,
    word_count INTEGER NOT NULL,
    has_readable INTEGER NOT NULL
);
CREATE TRIGGER IF NOT EXISTS derived_dirty_rec_ins AFTER INSERT ON recordings
    BEGIN INSERT OR IGNORE INTO derived_dirty(id) VALUES (NEW.id); END;
CREATE TRIGGER IF NOT EXISTS derived_dirty_rec_del AFTER DELETE ON recordings
    BEGIN INSERT OR IGNORE INTO derived_dirty(id) VALUES (OLD.id); END;
CREATE TRIGGER IF NOT EXISTS derived_dirty_tr_ins AFTER INSERT ON transcripts
    BEGIN INSERT OR IGNORE INTO derived_dirty(id) VALUES (NEW.recording_id); END;
CREATE TRIGGER IF NOT EXISTS derived_dirty_tr_upd AFTER UPDATE ON transcripts
    BEGIN INSERT OR IGNORE INTO derived_dirty(id) VALUES (NEW.recording_id); END;
CREATE TRIGGER IF NOT EXISTS derived_dirty_tr_del AFTER DELETE ON transcripts
    BEGIN INSERT OR IGNORE INTO derived_dirty(id) VALUES (OLD.recording_id); END;
-- first creation only (when recording_stats did not exist before this transaction):
INSERT OR IGNORE INTO derived_dirty(id) SELECT id FROM recordings;
```

Why triggers: any writer of this file — this build, or an older build of the same identity after a
downgrade — marks changed rows, so a stored count is never trusted for a row whose transcript changed
outside this code. `INSERT OR REPLACE INTO transcripts` (`LibraryDatabase.swift:121`) fires DELETE+INSERT
triggers; both mark the id. Word counts depend only on `transcriptionText`, which lives in
`transcripts.body`; meta-only updates (`recordings` UPDATE) need no mark, so there is no
`recordings` UPDATE trigger (title edits stay one row write + nothing else).

**New `Diduny/Core/Storage/LibraryDerivedStore.swift`** (app target only; not in `project.yml`'s CLI
source list):

```swift
/// Side tables in library.sqlite that only this app writes. Own connection; used only on
/// RecordingsLibraryStorage.metadataWriteQueue, except `loadStats()` (main, read-only, once).
final class LibraryDerivedStore {
    init(url: URL)
    func prepareSchema() throws                                   // SQL above; idempotent
    func loadStats() throws -> [UUID: RecordingDerivedCache.TextStats]   // rows NOT IN derived_dirty
    /// Recomputes stats for dirty ids from `rows` (the snapshot the queue just wrote); deletes
    /// stats of ids not in rows; clears those dirty marks. Batches of 500 ids per transaction.
    func catchUp(rows: [UUID: Recording], limit: Int = .max) throws -> (done: Int, remaining: Int)
}
```

**Storage wiring (`RecordingsLibraryStorage.swift`):**
1. `init`: after `loadAndPrune()`, `metadataWriteQueue.async { try? derived.prepareSchema() }`. If
   `prepareSchema` fails (read-only volume, locked file), log once and run without stored stats (the
   cache computes counts in memory as in LIB-0). Never fail the library load for it.
2. First read of `usageStatRows`: `loadStats()` once (one query, ~3 000 small rows), then
   `derived.seed(textStats:)` with `(text: row.transcriptionText, stats:)` for each own row whose id has
   a stored value. Seeded entries are valid only while the row's `transcriptionText` is `==` to the
   seeded text — the same validity rule as computed entries, so a later in-memory change is never
   answered from disk.
3. After every successful `persist` on the queue (`:1661-1675`): `try? derived.catchUp(rows:)` with
   a dictionary of the snapshot built on the queue (not main). A failure here is logged and ignored:
   it never fails or rolls back the library write, which committed already.
4. Backfill: the first-creation `INSERT … SELECT` marks every row; the first `catchUp` after launch
   (queued after load with the loaded snapshot, `.utility`, in batches of 500 per transaction, each
   batch a separate `metadataWriteQueue.async` block so user writes interleave) fills the table once.
5. `archiveUsageStats`: build `var indexByID = Dictionary(updated.enumerated().map { ($1.id, $0) }, uniquingKeysWith: { first, _ in first })`
   once; replace in place or append; same equality check, same write, same failure path.

**How the other build / CLI / an older build read the result:** they open `library.sqlite` and read
`recordings` + `transcripts` only; the side tables are invisible to them. An older build of the same
identity that writes rows fires the triggers (plain SQL, no app code needed), so the next launch of
this build recomputes those rows. The other build never writes this file.

### 5. Tests for the fix

`DidunyTests/LibraryDerivedStoreTests.swift`:
- `test_backfillOnce_thenStatsLoadWithoutSplitting` — fixture 3 000 → first launch backfills (catchUp
  until `remaining == 0`); new storage instance: first `usageStatRows` → `derived.builds.stats == 0`
  and rows equal the reference.
- `test_transcriptChangedByAnotherWriter_isRecounted` — write a changed transcript for one id through a
  plain `LibraryDatabase(url:).sync` (simulates an older build); new storage: that row's count equals
  the reference; `builds.stats == 1`.
- `test_titleEdit_marksNothingDirty` — `updateDetails` → `SELECT count(*) FROM derived_dirty` == 0
  after catch-up and `lastSyncStats.transcriptWrites == 0` (existing guarantee kept).
- `test_derivedFailureNeverFailsLibraryWrite` — make `derived_dirty` read-only by opening the store on
  a copy? Practical form: inject `LibraryDerivedStore` with a failing `catchUp` (protocol
  `LibraryDerivedStoring`) → `updateDetails` returns true and the row is on disk.
- `test_readerWithoutSideTablesKnowledge` — `LibraryDatabase.readLibrary` and
  `readCompleteRecordings` on a DB with side tables → same rows, `skipped == 0`.
- `test_archiveUpsert_isLinear` — 20 000 archived rows, upsert 2 000 → `measure` (not a gate) and
  result equal to the reference loop.
- C1 statistics tests green.

### 6. Manual check

1. Quit DEV, note Overview numbers on the old build (baseline). Install the LIB-3 build, open
   Overview → same numbers. `sqlite3 ~/Library/Application\ Support/ua.com.rmarinsky.diduny.dev/library.sqlite "select count(*) from recording_stats; select count(*) from derived_dirty;"`
   → stats count = recordings count, dirty 0 (after a minute).
2. Production app open on its own library at the same time: its Recordings page still lists the DEV
   rows (other-build read works).
3. `diduny list` (CLI shipped in the DEV app) still lists recordings.

### 7. Measurement

`library-large --disk`: `library.sqlite` grows by about 60 bytes × rows (~0.2 MB). First Overview open
after relaunch: add bridge `perf.open overview` in the scenario's still window — the main-thread
sample shows no `UsageStatRow.init` split. Expected first-open time down by the split cost
(**UNVERIFIED**, estimate 100–500 ms on 3 000 rows at scale 1.0).

### 8. Done when

- [ ] Tests green; CLI target builds (`xcodebuild -scheme DidunyCLI build` or the CLI scheme name in
      `project.yml`) and does not include `LibraryDerivedStore.swift`.
- [ ] Manual checks 1–3; numbers identical.
- [ ] `results.md` has the disk delta.

### 9. Risk and rollback

Risk: a trigger makes a write fail (only when the disk is full, where the main write fails too); a
stale count (prevented by triggers + text-identity validity). **Rollback without data loss:** revert
the commit. The tables and triggers stay in the file and are harmless to every build: an older build's
writes keep inserting ids into `derived_dirty` (bounded: one row per recording id, `INSERT OR IGNORE`).
To remove them, a later build runs, in one transaction: `DROP TRIGGER IF EXISTS` ×5, then
`DROP TABLE IF EXISTS recording_stats; DROP TABLE IF EXISTS derived_dirty;`. Never drop the tables
before the triggers (a trigger on a missing table makes every write fail).

---

## LIB-1a — Search: one filter per query over cached keys

### 1. Problem

`Features/RecordingsLibrary/RecordingsLibraryView.swift`:
- `matchingRecordings` (`:137-143`) is a computed property. Per keystroke it runs three times:
  `refreshDay()` via `onChange(of: searchText)` (`:232`, `:159`), `mainContent` (`:318`
  `matchingRecordings.isEmpty`), and `recordingsCard` (`:550`). Each run calls `libraryRecordings`
  (merge+sort, fixed by LIB-0) and `contains` over every row's key.
- `rebuildSearchIndex()` (`:164-167`) lowercases **every** row (`Recording.searchableText`, all
  transcript versions) on appear and on every library change (`:223`, `:244`) — e.g. on each
  `updateStatusDetail` during processing.

### 2. Behaviour that must not change

- Match rule, exactly `Recording.matchesSearch` (`Recording.swift:446-468`): query trimmed of
  `.whitespacesAndNewlines`, Swift `lowercased()`; empty → everything matches; otherwise
  `searchableText.contains(query)` where `searchableText` = these fields, each `lowercased()`, nil
  ones dropped, joined with `"\u{0}"`: `displayTitle, libraryDisplayName, description,
  sourceFileName, remoteSource?.channelName, remoteSource?.description, calendarMeeting?.title, .notes,
  .location, .calendarTitle, project`, every attendee `name` and `email`, `tags`, `people`,
  `speakerNames.values` (dictionary order — order matters only for cross-field matches, which NUL
  prevents), and `resolvedTranscriptHistory.map(\.text)`. `String.contains` is the Swift
  Character-level, canonical-equivalence comparison.
- Other-build rows are searchable; search combines with segment, list filter, calendar filter; the
  list is in `libraryRecordings` order; search shows matches across days (`showsList`).
- Batches page search (`TranscriptionBatch.matches`, `Core/Storage/TranscriptionBatchStorage.swift:61-85`)
  uses a different rule (`localizedCaseInsensitiveContains`) — out of scope, unchanged.
- `Recording.matchesSearch`, `searchableText` and `searchableText(_:matches:)` stay (tests and
  `AgentCommandsTests.swift:76` use them).
- Notes page search (`Features/Notes/NotesViews.swift:268`) unchanged.

### 3. Safety net before the change

- Existing: `RecordingsLibraryFilterTests.test_meetingSearchMatchesPeopleEmailsAgendaAndWordsSaid`,
  `test_calendarFilterListsCalendarsOfLinkedRecordingsAndNarrowsResults`, `RecordingsDayTests`,
  `AgentCommandsTests` line 76.
- Add (C1) `DidunyTests/LibrarySearchCharacterizationTests.swift`:
  `test_matchesSearch_isStable_onFixtureQueries` — for the 1 000 generated queries + adversarial set,
  store `Set(ids)` of `filter { $0.matchesSearch(q) }` (own + other rows); assert stable across two
  runs and against hand-checked expectations for 12 adversarial queries (e.g. `"café"` matches both
  `Café` and `Cafe\u{301}`; `"и"` does **not** match decomposed `и\u{306}` as a whole Character
  — record whatever today's code returns; the test pins today, it does not judge it).
  Save the results as the oracle in memory (recomputed from `matchesSearch` in the new tests, so no
  golden file is needed).

### 4. Implementation

1. Storage (`RecordingsLibraryStorage.swift`):
   ```swift
   /// nil = no filter (blank query). Same rule as Recording.matchesSearch, over libraryRecordings.
   func search(_ query: String) -> Set<UUID>? {
       let q = query.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
       guard !q.isEmpty else { return nil }
       var hits = Set<UUID>()
       for r in libraryRecordings where derived.searchKey(for: r).contains(q) { hits.insert(r.id) }
       return hits
   }
   func releaseSearchKeys() { derived.releaseSearchKeys() }
   ```
   Keys are built lazily per row, reused while the row is `==`; a status-detail change rebuilds one key.
2. View (`RecordingsLibraryView.swift`):
   - Delete `searchIndex` (`:58`) and `rebuildSearchIndex()` (`:164-167`) and its two calls (they
     become unused by this change; name them in the commit body).
   - `@State private var matchingRecordings: [Recording] = []` and
     ```swift
     private func refreshMatches() {
         let hits = storage.search(searchText)
         matchingRecordings = storage.libraryRecordings.filter { r in
             segment.matches(r) && (listFilter?.matches(r) ?? true) && r.matchesCalendars(selectedCalendarIDs)
                 && (hits?.contains(r.id) ?? true)
         }
         refreshDay()
     }
     ```
     `refreshDay()` uses the stored array. Call `refreshMatches()` from `onAppear`, and
     `onChange` of `segment`, `listFilter`, `selectedCalendarIDs`, `storage.libraryRevision`,
     `batchStorage.batches` (as today), and from the debounced search task below. Keep
     `onChange(of: selectedDay/zoom/dayEvents)` → `refreshDay()` only.
   - Debounce (P-04-1): `.task(id: searchText) { if !searchText.isEmpty { try? await Task.sleep(for: .milliseconds(180)); guard !Task.isCancelled else { return } }; refreshMatches() }`.
     An empty query applies at once. Without P-04-1: call `refreshMatches()` in `onChange(of: searchText)`.
   - `.onDisappear { storage.releaseSearchKeys() }` (frees the lowercased copies; next open rebuilds).
3. Do not change `RecordingsListRow.rows(...)` or the day view.

### 5. Tests for the fix

`DidunyTests/LibrarySearchTests.swift`:
- `test_search_equalsMatchesSearch_onFixture` — for every generated and adversarial query:
  `storage.search(q) ?? allIDs == Set(libraryRecordings.filter { $0.matchesSearch(q) }.map(\.id))`.
- `test_blankQuery_isNil` for `""`, `"  "`, `"\n"`.
- `test_oneRowChange_rebuildsOneKey` — search once (3 200 key builds), `updateStatusDetail` on one row,
  search again → `builds.keys` +1.
- `test_otherBuildRowsSearchable`.
- `RecordingsLibraryFilterTests`, `RecordingsDayTests` green.
- View logic: extract `static func filtered(_ rows:[Recording], hits:Set<UUID>?, segment:…, listFilter:…, calendars:…) -> [Recording]`
  and test it against the old computed property's expression on the fixture.

### 6. Manual check

Recordings → type `зуст` letter by letter: the list updates once after typing stops (≤ 0.2 s);
results equal the old build for the same query (compare counts with the old build on the same
library: the production app shows the same DEV rows). Search a word that only appears in an older
transcript version → the row is found. Clear the field → day view returns at once.

### 7. Measurement

`library-large` 10–30 s window (search typing): main-thread samples in `matchingRecordings` /
`String.contains` / `lowercased` drop; average CPU in the window down by > 50 % (**UNVERIFIED**
estimate); footprint: +1× transcript text while the page is open (keys), released on close — record
`footprint_end_mb` with the page open.

### 8. Done when

- [ ] Equivalence test green on fixture + adversarial queries.
- [ ] Unused `searchIndex` code removed in this commit only.
- [ ] Measurement recorded; if CPU in the search window is still > 16 ms per query at scale 1.0
      (signpost or `measure`), open LIB-1b; else mark LIB-1b "not needed" in `results.md`.

### 9. Risk and rollback

Low. Revert the commit.

---

## LIB-1b — FTS5 trigram index as an accelerator (gated)

Build only if LIB-1a's gate (§8 above) shows a per-query cost over 16 ms at scale 1.0 **and** P-04-5 is
yes. Otherwise record "not needed" and skip. The Apple research recommends FTS5 in `library.sqlite`;
it fits, but its value here is limited because Stage A already holds every transcript in memory
(plan D-13), so LIB-1a already avoids disk reads.

### 1. Problem

Even with cached keys, a query scans every row's key (O(total text)). With a large library this can
exceed a frame.

### 2. Behaviour that must not change

Everything in LIB-1a §2. Results must be **identical** to `matchesSearch` for every query, including
queries shorter than 3 characters, queries with combining marks, and rows changed a moment ago.
Other build and CLI as in LIB-3 §2.

### 3. Safety net before the change

LIB-1a tests (they become the oracle). Add: `test_ftsAvailability_probe` that records whether the
running SQLite has FTS5 + trigram + `contentless_delete` (information; CI runs on macOS 15+ runners).
Owner check: run the same probe on a macOS 14 machine (**UNVERIFIED**: FTS5 trigram needs SQLite
3.34, `contentless_delete` needs 3.43; macOS 14.0's SQLite version not verified).

### 4. Implementation

1. Runtime probe (once, on the write queue): open `:memory:`, run
   `CREATE VIRTUAL TABLE t USING fts5(b, tokenize='trigram case_sensitive 1', content='', contentless_delete=1)`.
   Failure → FTS off for this run (`Log.storage.notice`), LIB-1a path only.
2. Schema (in `LibraryDerivedStore.prepareSchema`, only when the probe passed):
   ```sql
   CREATE TABLE IF NOT EXISTS search_doc (fts_rowid INTEGER PRIMARY KEY, id TEXT UNIQUE NOT NULL);
   CREATE VIRTUAL TABLE IF NOT EXISTS recording_search USING fts5(
       body, tokenize='trigram case_sensitive 1', content='', contentless_delete=1);
   ```
   Dirty tracking reuses LIB-3's `derived_dirty` + triggers, plus one more trigger, because search
   keys depend on meta fields (title, tags, meeting):
   `CREATE TRIGGER IF NOT EXISTS derived_dirty_rec_upd AFTER UPDATE ON recordings BEGIN INSERT OR IGNORE INTO derived_dirty(id) VALUES (NEW.id); END;`
   LIB-3's `catchUp` then also recomputes the stats of meta-only changes (cheap; same result).
3. Indexed text per row: `NFC(searchableText)` with `"\u{0}"` replaced by `"\u{1F}"` (no NUL inside
   SQLite text). `catchUp` deletes the old doc (`DELETE FROM recording_search WHERE rowid = ?`) and
   inserts the new one in the same transaction as the stats.
4. Query path in `search(_:)` (main actor, own read-only connection, opened lazily):
   - Use FTS only when all hold: FTS ready; `derived_dirty` empty at the last catch-up **and**
     `ftsIndexedRevision == ownRevision` (the queue reports the own-rows revision of the snapshot it
     indexed; any later mutation makes them differ until the next catch-up); the normalized query has
     ≥ 3 Unicode scalars; every Character of the query is a single scalar with no combining mark
     (`properties.generalCategory` not `Mn/Mc/Me`) and no control character (U+0000–U+001F).
   - Otherwise: LIB-1a scan.
   - FTS route: candidates = `SELECT d.id FROM recording_search s JOIN search_doc d ON d.fts_rowid = s.rowid WHERE recording_search MATCH ?`
     with the query as one FTS5 string (`"` + query with `"` doubled + `"`). Final own hits =
     candidates whose `derived.searchKey(for:)` `contains(q)` (exact rule; removes false positives).
     Other-build rows: always the LIB-1a scan (they are not in this file).
   - Superset argument (why no false negatives): under the conditions above, a Swift match of
     single-scalar Characters implies the NFC scalar sequence occurs in the NFC text. The equivalence
     test proves it on the fixture; any counter-example found later goes into the conditions.
5. Rollback switch: `SettingsStorage` DEBUG-only flag is **not** added; the probe failing or a thrown
   error turns FTS off for the session.

### 5. Tests for the fix

- `test_fts_equalsMatchesSearch_onFixture` (all generated + adversarial queries; FTS route forced on
  where the conditions allow; assert route counter > 0 for ≥ 50 % of queries).
- `test_editThenSearchImmediately_findsRow` — rename a row to `"zzqx unique"`, search at once (before
  catch-up) → found (scan route), and after catch-up → found (FTS route).
- `test_olderWriterChange_isIndexedAfterRelaunch` — change a title via plain `LibraryDatabase.sync`,
  relaunch storage, catch-up, search the new title → found.
- `test_readersUnaffected` as in LIB-3.

### 6. Manual check

As LIB-1a §6, plus: `sqlite3 …/library.sqlite "select count(*) from search_doc"` equals the row
count after a minute; the production app still lists DEV rows; `diduny list` works.

### 7. Measurement

`library-large --disk`: report `library.sqlite` size before/after (P-04-5 asks for this number);
search-window CPU vs LIB-1a. Keep only if CPU in the search window drops by ≥ 30 % vs LIB-1a;
otherwise revert (README rule: no gain + medium risk → drop).

### 8. Done when

- [ ] Gate and P-04-5 satisfied; equivalence tests green; disk size recorded.

### 9. Risk and rollback

Risk: disk growth; a stale index (guarded by revision + dirty table + exact post-filter). Rollback:
revert; then a later build drops in one transaction `derived_dirty_rec_upd`, `recording_search`,
`search_doc`. Leaving them is harmless except disk space.

---

## NOTE-1 — Notes: index by recording id; debounced checkbox write

### 1. Problem

`Diduny/Core/Notes/NotesService.swift` (`NotesStore`):
- `note(for:)` (`:41-43`) is a linear `first(where:)`. Called in loops:
  `queueAutomaticNotes` (`:231`, every recording each 60 s tick), `recordingsWithoutNotes` (`:263-265`,
  called up to 3× per body in `Features/Notes/NotesSettingsView.swift:807,834,835` and
  `Features/Notes/NotesViews.swift:446`), `NotesViews.swift:284` (per recording), and per row
  `NotesViews.swift:13,18,42` → O(recordings × notes).
- `setDone` (`:67-74`): ticking one action-item checkbox encodes **all** notes and writes `notes.json`
  atomically on the main actor (`:84-102`).

### 2. Behaviour that must not change

- At most one note per recording; `note(for:)` returns the **first** note with that id if the file
  holds duplicates (from an old or edited file).
- `save`, `append`, `delete`, `prune` write first, then change memory; a failed write throws, sets
  `lastError`, memory unchanged (`NotesStoreTests.failedSaveThrowsAndKeepsNotes`).
- Unreadable file moved aside or store read-only (`unreadableFileIsMovedAsideNotOverwritten`).
- `notes.json` format (JSON array of `RecordingNote`, ISO dates). The CLI reads it directly
  (`DidunyCLI/AppCommands.swift:105-111`, shows `done` flags in `notes show`), and
  `AgentCommandsTests.swift:47` reads it through a fresh `NotesStore` right after `append` → `append`
  must be on disk when it returns.
- Checkbox: toggling shows the new state; if saving fails, the checkbox snaps back and the notes
  view shows `lastError` (`NotesViews.swift:165`).
- Consumers: `NotesService` (`:231,265,325,457,558,569`), `AgentCommandCenter.swift:125,130`,
  `NotesViews`, `NotesSettingsView`, `RecordingsInspectorParts` (via service), tests `NotesStoreTests`,
  `NotesQueueTests`, `AgentCommandsTests`.

### 3. Safety net before the change

- Existing: `NotesStoreTests` (4), `NotesQueueTests`, `AgentCommandsTests` (addToNotes, notes show).
- Add (C1) `DidunyTests/NotesStoreCharacterizationTests.swift`:
  `noteForReturnsFirstOfDuplicates` (write a file with two notes for one id by hand);
  `setDoneWritesFileBeforeReturning` (fresh `NotesStore(directory:)` sees the tick);
  `setDoneFailureKeepsMemory` (directory made read-only → `done` unchanged, `lastError` set);
  `recordingsWithoutNotes_equalsReference_onFixture` (3 000 recordings × 900 notes vs a copied
  reference implementation).

### 4. Implementation

**Part A — index (no decision needed):**
```swift
private(set) var notes: [RecordingNote] = [] {
    didSet { byRecordingID = Dictionary(notes.enumerated().map { ($1.recordingID, $0) }, uniquingKeysWith: { first, _ in first }) }
}
@ObservationIgnored private var byRecordingID: [UUID: Int] = [:]
func note(for id: UUID) -> RecordingNote? { _ = notes; return byRecordingID[id].map { notes[$0] } }
```
(`_ = notes` keeps observation: views that call `note(for:)` still update.) `init` assigns `notes`
after decode, so `didSet` runs (assignment inside `init` of a class does **not** call `didSet` —
build the index explicitly at the end of `init` too). `setDone` and `append` use `byRecordingID` /
a `noteID` lookup on `notes.firstIndex` (keep; one call).

`NotesService.recordingsWithoutNotes` callers in one `body` (`NotesSettingsView.swift:807,834,835`):
compute once into a `let` per body (plan EL11), pass down.

**Part B — debounced checkbox write (needs P-04-2):**
1. `NotesStore` gets `@ObservationIgnored private let tickWriter: DebouncedFileWriter` (delay 0.5 s,
   `url: fileURL`, the store's encoder) and `@ObservationIgnored private var lastWritten: [RecordingNote]`.
2. `setDone`: guard `isWritable`; update `notes` in memory first; `tickWriter.schedule { encode(self.notesSnapshot) }`
   (snapshot captured on main at schedule time). `onFailure`: `notes = lastWritten`;
   `lastError = …same string as today…`. On success (writer's completion on main): `lastWritten = snapshot`.
3. Every other mutation (`save`, `append`, `delete`, `prune`) first calls `try tickWriter.flush()`;
   if that throws → set `lastError`, `notes = lastWritten`, rethrow (the caller's change is not made).
   Then today's write-first path, which also sets `lastWritten`.
4. `DebouncedFileWriter.flushAll()` (01-idle) covers terminate and sleep. `NotesStore.shared` registers
   like any writer.
5. The CLI may see a tick up to 0.5 s late; `append`/`add` from the CLI path stays synchronous.

### 5. Tests for the fix

- Part A: `noteFor_isConstantTime` (counter-free: 100 000 lookups on 5 000 notes under 50 ms, not a
  gate; plus result equality with the reference on the fixture); `noteFor_keepsObservation`
  (`withObservationTracking({ _ = store.note(for: id) })` fires after `save`); C1 tests green.
- Part B (injected clock or `delay: 0.05` in tests): `tenTicksInOneSecond_writeOnce` (count writes via
  injected `write` closure); `appendAfterTick_flushesTickFirst` (file contains both, in order);
  `failedTickWrite_revertsMemoryAndSetsError`; `crashBeforeFlush_losesOnlyThatTick` (drop the writer
  without flush, reload → previous state, other notes intact).

### 6. Manual check

Notes page: tick 5 action items quickly → each shows ticked; `diduny notes show <id>` within 1 s
shows `[x]`. Quit Diduny right after a tick (⌘Q) → relaunch, the tick is kept. Make `notes.json`
read-only (`chmod 444`), tick → checkbox snaps back within ~0.5 s and the error text appears; restore
permissions (`chmod 644`).

### 7. Measurement

`library-large --fs` (add to the still window: bridge-less, by hand under "Owner checks" if the bridge
has no notes command): writes of `notes.json` for 10 quick ticks: today 10, after part B 1–2. Main
thread: `NotesStore.write` / `JSONEncoder` samples gone from the 60 s idle notes tick (part A removes
the O(R×N) loop; see `idle` scenario of 01 for the timer itself).

### 8. Done when

- [ ] Part A merged with tests; part B merged only with P-04-2 = yes, else "Held items".
- [ ] `NotesStoreTests`, `NotesQueueTests`, `AgentCommandsTests` green.

### 9. Risk and rollback

A: low. B: medium (a tick may be lost in a crash within 0.5 s; never a note). Revert either commit;
format unchanged.

---

## LIB-4 — Row edits sync only the changed row

### 1. Problem

Every mutator ends in `saveMetadataSynchronously()` or `saveMetadata()`
(`RecordingsLibraryStorage.swift:1634-1660`), which passes the **whole** array to
`LibraryDatabase.sync` (`Diduny/Core/Storage/LibraryDatabase.swift:99-178`). `sync` builds a dictionary
of all rows and compares each with `persisted` (O(library), including transcript arrays when buffers
differ). For a title edit (`updateDetails`, `:960-973`, called on submit/focus loss from
`RecordingDetailView.swift:290-309`) or a tag edit (`updateOrganization`, `:978-994`, from
`RecordingOrganizeSection.swift:83-89` and `AgentCommandCenter.swift:117`) the main actor waits for
that diff plus the commit fsync (`synchronous = FULL`, `LibraryDatabase.swift:423`).

### 2. Behaviour that must not change

- Durability: `PRAGMA synchronous = FULL`; synchronous mutators still return only after the commit;
  "write first, then keep memory": on failure memory is restored (`recordings[index] = previous`).
- A title change writes one row and no transcript (`test_aTitleChangeRewritesOnlyItsRow_notTheTranscripts`).
- Row order / sequences (`test_newRowsLoadNewestFirst…`, `test_restoringADeletedRowKeepsItsPlace`,
  `test_aFailedWriteDoesNotKeepASequenceForTheUnwrittenRow`, lines 84-179).
- A failed write is retried by the next write (today: `persisted` unchanged → next diff includes it).
- Multi-row paths (delete, restore, load reset, `applyCalendarMatches`, `pruneExpiredRecordings`)
  keep the full diff.
- No mutator moves off the main actor: user edits stay synchronous because the UI shows "left
  unchanged" on failure (`RecordingDetailView.swift:295`). "Write off main where safe" means the
  paths that already use async `saveMetadata()` (`updateStatusDetail`, `updateRecording`,
  `updateRemoteArtifacts`, `replaceStoredAudioFile`, save without force) get the hint too; no
  synchronous path is made asynchronous.

### 3. Safety net before the change

- Existing: `RecordingsStorageOptimizationTests` 84–179 (6 tests), `MeetingLiveLibraryRowTests`
  (save failures), `ProcessingReliabilityTests`.
- Add (C1) `DidunyTests/LibrarySyncCharacterizationTests.swift`: after each of the 14 single-row
  mutators on a 300-row fixture, reload a new storage and assert the reloaded rows equal memory
  (`==`) and `lastSyncStats` (`rowWrites`, `transcriptWrites`) values (record today's numbers).
  `test_failedWriteIsRetriedByNextWrite` — `metadataWriteFails` true once for `updateDetails(A)`
  (returns false, memory restored), then `updateDetails(B)` succeeds → reload shows A unchanged and B
  changed; and with async: `updateStatusDetail(A)` while the next write fails, then `updateDetails(B)`
  succeeds → reload shows A's detail (today's retry-by-diff behaviour).

### 4. Implementation

1. `LibraryDatabase.swift` (shared with the CLI; the CLI never calls `sync`):
   ```swift
   /// `changed`: ids whose rows may differ. nil = full diff (today). With a hint, rows not in
   /// `persisted` or a count mismatch fall back to the full diff.
   func sync(_ snapshot: [Recording], changed: Set<UUID>? = nil) throws
   private var retryIDs: Set<UUID> = []      // hinted ids of a sync that threw
   struct SyncStats { …; var rowsCompared = 0 }
   ```
   Hinted path: `ids = changed ∪ retryIDs`; if any id is not in `persisted`, or
   `snapshot.count != persisted.count`, or `ids.count > 64` → full diff. Else look up each id's row in
   the snapshot (the caller passes `snapshotIndex: [UUID: Int]`, see 2), compare with `persisted`,
   write differing rows in one transaction exactly as the full path does (same upsert, same transcript
   rule, same sequence rule), update `persisted[id]` in place. On throw: `retryIDs.formUnion(ids)`,
   rethrow. On success: `retryIDs.subtract(ids)`. The full path clears `retryIDs` on success.
   `rowsCompared` = number of rows compared.
2. `RecordingsLibraryStorage`: `saveMetadata(changed: UUID? = nil)` and
   `saveMetadataSynchronously(changed: UUID? = nil)`; they capture `recordings` and the LIB-0
   `idIndex` (value copy) on main and call `database.sync(snapshot, changed: changed.map { [$0] }, snapshotIndex:)`.
3. Pass `changed: id` from: `updateStatusDetail`, `updateDetails`, `updateOrganization`,
   `updateTrimRange`, `updateRecording`, `updateRemoteArtifacts`, `completeTranscription`,
   `linkCalendarMeeting`, `chooseCalendarMeeting`, `setCalendarLink`, `setCalendarCandidates`,
   `markNeedsRecovery`, `replaceStoredAudioFile`, `compactStoredAudio` (`:1254`; check it changes one
   row — **UNVERIFIED**, read before passing the id). Also pass it on their **failure-restore** writes?
   No: restore paths only change memory, not disk. Everything else: no argument (full diff).
4. DEBUG verification (plan U14): `#if DEBUG` after a hinted sync, if
   `LibraryDatabase.verifiesHintedSyncs` (default true; `--perf-bridge` sets false so measurements are
   not distorted), run the full comparison read-only and `assertionFailure` with the differing ids if
   any row differs or a deleted id exists. Tests run with it on.
5. Guard rule `sync-hint` (README §2.8): allowlist the multi-row call sites by exact line text.

### 5. Tests for the fix

- `test_titleEdit_compares1Row_on5000` (`lastSyncStats.rowsCompared == 1`, `rowWrites == 1`,
  `transcriptWrites == 0`).
- `test_hintedFailure_isRetriedByNextHintedWrite` and by the next full write.
- `test_hintWithInsertOrDelete_fallsBackToFullDiff` (count mismatch).
- `test_debugVerifier_catchesAWrongHint` — call `sync(snapshot, changed: [A])` after changing B
  directly → `XCTExpectFailure` around the assertion (or test the verifier function returning ids).
- C1 characterization tests green with identical `lastSyncStats` row/transcript numbers.

### 6. Manual check

Rename a recording, add a tag, link a calendar event; quit and relaunch → all kept. Production app
shows the renamed DEV row. `diduny show <id>` shows the new title.

### 7. Measurement

`XCTClockMetric` on `updateDetails` with 3 000 rows (scale 1.0), before/after; `library-large --fs`:
bytes written to `library.sqlite-wal` per rename unchanged (one row). Expected: rename main-thread
time down from O(library) to ~fsync time (**UNVERIFIED** numbers; record both).

### 8. Done when

- [ ] All tests green with the DEBUG verifier on; no verifier assertion in a full suite run.
- [ ] Guard `sync-hint` clean.

### 9. Risk and rollback

Medium: a wrong hint = a row written late (next full diff) or, worse, never if no full diff follows.
The verifier + retry set + count fallback guard it. Revert the commit; no format change.

---

## LIB-6 — Long transcripts in a read-only TextKit 2 text view

### 1. Problem

Whole transcripts are one SwiftUI `Text` with `.textSelection(.enabled)` (no viewport layout, full
re-layout when the view is rebuilt):
- `Features/RecordingsLibrary/RecordingResultView.swift:108-113` (`shown.displayText`, the main
  result view in the inspector).
- `Features/RecordingsLibrary/RecordingDetailView.swift:389-394` (text kept during processing),
  `:546-547` (YouTube captions, inside a 190 pt `ScrollView`).
- `Features/RecordingsLibrary/RecordingsLibraryView+Actions.swift:453-456` (group parts).
- `Features/RecordingsLibrary/RecordingsInspectorParts.swift:165-167` (notes group).
- `Features/HistoryPalette/HistoryPaletteView.swift:431-439` (clipboard entry text up to 100 000
  characters, inside its own `ScrollView`).

### 2. Behaviour that must not change

- Exact text (the `[mm:ss] Speaker N:` lines from `TimedTranscriptRenderer`), fonts
  (`DS.Font.body`, `DS.Font.content` in the palette), colours (`DS.Palette.text`, `.secondary` for the
  processing and "Not transcribed yet." cases), `lineSpacing(3)` / `DS.Font.LineSpacing.content`,
  leading alignment, full width.
- Selection across paragraphs with the mouse, ⌘A inside the text, ⌘C copies the selected plain text;
  the context menu offers Copy (and Look Up / Share as NSTextView gives — additions, acceptable).
- Light and dark mode switch live; Increase Contrast.
- Accessibility identifiers `recordings.result.text`, `recordings.detail.previousText` stay findable
  by UI tests (grep `DidunyUITests` for them before the change and keep them on the representable).
- The text cannot be edited.
- Find: **today no transcript view has find** (SwiftUI `Text`; grep found no `usesFindBar` /
  `findNavigator`). This item adds the standard find bar only where the text view has its own scroll
  view (palette preview, captions box); elsewhere it does not add find. (If the owner wants ⌘F in the
  inspector, that is a follow-up.)
- Layout: the inspector scrolls the whole detail as today (`RecordingDetailView.swift:71`); the text
  view grows to its full height there (no nested scrolling introduced).

### 3. Safety net before the change

- Existing: `ComponentRenderTests`, `StaticComponentMetricsTests` (render checks of DS components);
  UI tests that read `recordings.result.text` (grep `DidunyUITests`).
- Add (C1): screenshot baselines of the 5 sites in light and dark with a 3-hour fixture transcript,
  taken with the existing `RetinaHostingWindow` support (`DidunyTests/Support/RetinaHostingWindow.swift`)
  into `TEST_RUNNER_SCREENSHOT_DIR` (attached to CI artifacts, compared by a person, not pixel-gated).

### 4. Implementation

New `Diduny/Features/DesignSystem/SelectableTextView.swift`:
```swift
struct SelectableTextView: NSViewRepresentable {
    enum Sizing { case fitsContent, scrolls }
    let text: String
    var font: NSFont = DS.Font.bodyNSFont            // add NS equivalents to DS if missing
    var color: NSColor = DS.Palette.textNSColor
    var lineSpacing: CGFloat = 3
    var sizing: Sizing = .fitsContent
    var accessibilityIdentifier: String? = nil
    func makeNSView(context:) -> NSView          // NSTextView(usingTextLayoutManager: true) — TextKit 2
    func updateNSView(_:context:)                // replaces text storage only if text/font/color changed
    func sizeThatFits(_ proposal: ProposedViewSize, nsView: NSView, context:) -> CGSize?   // macOS 13+
}
```
Rules:
- Create with `NSTextView(usingTextLayoutManager: true)` (macOS 12+). **Never read
  `textView.layoutManager`** (it switches the view to TextKit 1 for good; Apple WWDC22 "What's new in
  TextKit"). Use `textLayoutManager` / `textContentStorage` only. Add a guard rule
  `textkit1-access` (§SET-1 guard list).
- `isEditable = false`, `isSelectable = true`, `drawsBackground = false`, `isRichText = false`,
  `textContainerInset = .zero`, `textContainer.lineFragmentPadding = 0`, `widthTracksTextView = true`.
- Attributes: one `NSParagraphStyle` with `lineSpacing`; `.foregroundColor` with a dynamic
  `NSColor` (so dark mode updates without a rebuild).
- `.fitsContent`: `sizeThatFits` sets the container width to `proposal.width`, calls
  `textLayoutManager.ensureLayout(for: textLayoutManager.documentRange)` once per (text, width) pair
  (memoized in the coordinator), and returns `usageBoundsForTextContainer.height`.
- `.scrolls`: wrap in `NSScrollView` (vertical scroller, autohiding), `usesFindBar = true`,
  `isIncrementalSearchingEnabled = true`.
- `updateNSView` compares the new `text` with the coordinator's last string (`==`, identity fast
  path) and does nothing when equal — this is the main saving when SwiftUI rebuilds the inspector.
- Selection survives updates that do not change the text.

Sites: `RecordingResultView` (fitsContent), `RecordingDetailView` processing text (fitsContent,
secondary colour), captions (scrolls, inside the existing 190 pt frame — remove the SwiftUI
`ScrollView` there since the representable scrolls), `+Actions.swift:453` and
`RecordingsInspectorParts.swift:165` (fitsContent; short texts are fine too), palette preview
(scrolls, `DS.Font.content`, replaces its `ScrollView`).

The task's "keep timestamps" is satisfied by passing the same rendered string.

### 5. Tests for the fix

- `SelectableTextViewTests`: the view's `textView.string == text`; `isEditable == false`;
  after `updateNSView` with an equal string the text storage is not replaced (identity of
  `textContentStorage.textStorage` content unchanged, or a coordinator counter); a fake check that
  the code path never touched `layoutManager`: assert `textView.textLayoutManager != nil` after
  layout (it becomes nil when the view fell back to TextKit 1).
- Height: `sizeThatFits` for 1 line ≈ font line height; for 10 lines ≈ 10× + spacing.
- Screenshot pairs from C1 re-rendered for review.
- UI tests that read the identifiers pass.

### 6. Manual check

With a 3-hour fixture transcript (Perf identity, or a long real meeting in DEV): open it in the
inspector; drag-select across 3 paragraphs, ⌘C, paste → identical text; switch dark mode → colours
update; resize the window → no visible stall; palette (⌘⌥H) on a long text entry → ⌘F shows the
find bar and finds a word.

### 7. Measurement

`library-large --footprint` with a scale-1.0 3-hour transcript selected in the 30–50 s window:
footprint and main-thread time during selection changes vs LIB-4. **Gate:** keep only if main-thread
time while selecting rows with long transcripts goes down or the peak footprint goes down; otherwise
revert (the gain of `.fitsContent` inside an outer scroll view is **UNVERIFIED**; TextKit 2 must still
lay out the full height there).

### 8. Done when

- [ ] Each of the 5 sites checked in light and dark; screenshots in the PR.
- [ ] Guard `textkit1-access` clean; measurement gate passed.

### 9. Risk and rollback

Medium (visible). Revert the commit.

---

## CLIP-1 — Clipboard page and history palette

### 1. Problem

- `Features/Clipboard/ClipboardPageModel.swift:85-87,94-105`: `days` is computed on every read; each
  read lowercases `text + caption` of **every** entry (`searchText(for:)`, `:108-110`) and regroups by
  day. `ClipboardView.swift:19` reads it in `body`; any observed change (the "Copied" flash, a new
  capture) re-runs it over up to `entryCap = 20000` entries of up to `textCharacterCap = 100_000`
  characters (`ClipboardHistoryStore.swift:15,19`).
- `Features/HistoryPalette/HistoryPaletteModel.swift:34-38` (`entries`), `:41-44` (`selected`),
  `:60-65` (`moveSelection`) each recompute the filtered list; the view reads them per render.
- `HistoryPaletteView.swift:317-322`: hovering a row selects it at once, and the preview
  (`:422-428`) decodes the **full image** with `NSImage(contentsOf:)` in a `Task.detached` that is not
  cancelled when the selection moves on.

### 2. Behaviour that must not change

- Search: query trimmed and lowercased; an entry matches when
  `((entry.text ?? title(for:)) + " " + caption(for:)).lowercased()` contains it — so an app name
  finds every copy from that app, a query may span the end of the text and the caption (keep it).
  Combined with the kind filter. Order: days newest first, entries newest first in a day; day titles
  "Today", "Yesterday", date.
- `caption` and `title` are localized (`String(localized:)`); the app's localization is fixed for the
  life of the process (bundle localization at launch), so a per-process cache is exact. Do **not**
  store the key on disk (a language change at relaunch would make it wrong; it would also double the
  index file). This deviates from the task's "stored with the entry"; the in-memory key gives the same
  speed-up with no format change.
- Palette: new search selects the first row; Up/Down move and stop at the ends; Return picks;
  hover selects (immediately unless P-04-3); preview shows the whole image scaled to fit, with the
  pixel size line.
- Store format (`index.jsonl`), retention, prune, caps — unchanged. `rewriteIndex` stays as is
  (its background write is plan EL9 / D-28, owned by the `DebouncedFileWriter` consumer list in
  README §3.2 — implement it here only if no other spec claims it; **UNVERIFIED** which spec does).
- Tests: `ClipboardHistoryTests` (search lines 555, 760; navigation 774; Return 792; day grouping
  496), `HistoryPaletteWindowTests`.

### 3. Safety net before the change

Existing tests above. Add (C1) in `ClipboardHistoryTests`: `searchEquivalence_onGeneratedEntries` —
5 000 generated entries (text, image, files, diduny translated/dictated, with and without app names,
Ukrainian/English, adversarial strings) × 300 queries (including `"copied in"`, app names, a text tail
+ `" "` + caption head) → record `days(...)` output (ids per day) as the oracle from the static
function `ClipboardPageModel.days(entries:filter:query:calendar:now:)` (kept as the reference).

### 4. Implementation

1. `ClipboardHistoryStore`:
   ```swift
   private(set) var entriesRevision = 0          // +1 in didSet of entries (observable)
   @ObservationIgnored private var searchKeys: [UUID: String] = [:]
   func searchKey(for entry: ClipboardEntry) -> String   // lazy; computed with ClipboardPageModel.searchText(for:)
   ```
   `entries` `didSet`: bump revision; drop keys whose id is gone only when `entries.count <
   searchKeys.count` (cheap check), else keep. Entries are never mutated in place (verified: only
   `insert`, `remove(at:)`, whole assignment in `prune`/`clear`/`init`).
2. `ClipboardPageModel`: `days` becomes a memo keyed by
   `(store.entriesRevision, filter, needle, calendar.startOfDay(for: now()))`; the getter reads
   `service.store.entriesRevision`, `filter`, `query` first (observation), returns the memo when the key
   is equal. The static `days(...)` gains an optional `key: (ClipboardEntry) -> String` parameter
   (default `searchText(for:)`), so the reference and the new path are the same function.
3. `HistoryPaletteModel`: `entries` memo keyed by `(entriesRevision, needle)`; `selected` and
   `moveSelection` read the memo.
4. Hover (P-04-3): in `HistoryPaletteRow` keep `isHovered` immediate (highlight), but call
   `onHoverSelect()` from a `Task` that sleeps 80 ms and is cancelled when hover ends; store the task
   in `@State`. Without P-04-3: unchanged.
5. New `ImageThumbnailLoader` (`Features/HistoryPalette/ImageThumbnailLoader.swift`):
   ```swift
   enum ImageThumbnailLoader {
       /// Decodes at most `maxPixelSize` on the longer side; nil on failure. Runs off main.
       static func load(_ url: URL, maxPixelSize: Int) async -> NSImage?
   }
   ```
   `CGImageSourceCreateWithURL(url, [kCGImageSourceShouldCache: false])`, then
   `CGImageSourceCreateThumbnailAtIndex(src, 0, [kCGImageSourceCreateThumbnailFromImageAlways: true,
   kCGImageSourceCreateThumbnailWithTransform: true, kCGImageSourceShouldCacheImmediately: true,
   kCGImageSourceThumbnailMaxPixelSize: maxPixelSize])`. The preview passes
   `Int(max(previewSize.width, previewSize.height) * backingScaleFactor)` (read with a
   `GeometryReader`; fallback 1200). Use plain `Task` inside `.task(id: entry.id)` (structured, so the
   SwiftUI cancellation reaches it) with `Task.detached` replaced by an `await` on a nonisolated
   function; check `Task.isCancelled` before assigning. A decode already running finishes but its
   result is dropped.

### 5. Tests for the fix

- C1 equivalence test green through the memo path (model API, not only the static function).
- `daysComputedOncePerQueryChange` — DEBUG counter: 10 reads of `days` → 1 computation; a `copiedID`
  change → 0 new computations; a new capture → 1.
- `paletteSelectionUsesMemo` — `moveSelection` 100 times → 1 filter.
- `thumbnailLoaderRespectsMaxPixelSize` — 4000×3000 PNG fixture generated in the test → result ≤ 1200
  px on the long side; non-image file → nil.
- Existing clipboard and palette tests green.

### 6. Manual check

Clipboard page with a few hundred entries (Perf identity, `clipboard` scenario seeds 200): type a
query letter by letter → smooth; an app name finds its copies. History palette (⌘⌥H): sweep the
pointer over 20 image rows → memory in Activity Monitor stays about flat; rest on a row → it selects
and shows the image; arrow keys work as before.

### 7. Measurement

`measure.sh clipboard` (README secondary scenario): main-thread samples in `searchText(for:)` /
`lowercased` while typing gone except the first query; `footprint` max while sweeping image rows (by
hand, "Owner checks") lower.

### 8. Done when

- [ ] Equivalence and counter tests green; manual check done; numbers recorded.

### 9. Risk and rollback

Low. Revert the commit; no format change.

---

## SET-1 — Settings and library views do no work in `init` / `body`

### 1. Problem

SwiftUI re-creates view structs on every parent update; `@State private var x = expr` and
`private let x = expr` evaluate `expr` on **every** `init` (the value is then discarded after the
first). Sites found by grep (verified lines):

| # | Site | Work |
|---|---|---|
| a | `Features/Calendar/CalendarSettingsSection.swift:12` | `InstalledBrowser.discover()` (file system scan). Also in 02 (CAL, plan EC1): do it here only if 02 does not. |
| b | `Features/Transcription/TranscriptionBatchesView.swift:67` (init) and `:572` (init) | `BrowserSessionStore.discover()` |
| c | `Features/Transcription/TranscriptionBatchesView.swift:562` | `AppleBenchmarkEngine().availability()` (creates `SFSpeechRecognizer`) |
| d | `Features/Settings/OfflineModelsSettingsView.swift:6-12` | builds `LocalModelsModel` (+ `AppleBenchmarkEngine().availability()`, `ParakeetVocabulary.terms()`) per init |
| e | `Features/Settings/ProvidersSettingsView.swift:13` | Keychain read `ProviderKeyStore.shared.hasKey` as a default argument; `AddKeyState(...)` per init (`:8`) |
| f | `Features/RecordingsLibrary/TranscribeChooserView.swift:25` (init) and `:55` (body, per download tick) | `readFacts()`: Keychain read, `SFSpeechRecognizer`, model directory checks |
| g | `Features/Overview/OverviewLaunchCard.swift:17` | `ReleaseHighlights.bundled()` (bundle JSON decode) |
| h | `Features/Settings/SpeakerLabelsSection.swift:10,121` | `VoiceProfileStore.shared.load()` (file read) |
| i | `Features/Settings/AboutSettingsView.swift:442-443` | `AgentCommandLineTool.isInstalled`, `AgentSkillInstaller.isEnabled` (file checks, **UNVERIFIED** cost) |
| j | `Features/Settings/Typing/TypingSettingsModel.swift:211-214` via `appName(_:)` (`:172`) per row in `TypingSettingsView.swift:275` | LaunchServices lookup per row per render |
| k | `DateFormatter()` in render paths: `RecordingRowView.swift:348,411,418,422`; `RecordingDetailView.swift:618,630`; `OverviewView.swift:131,209,236,737,758,763,764`; `ClipboardMenuList.swift:45`; `BillingSettingsSection.swift:281,283` (`ISO8601DateFormatter`) | formatter creation per row/render |
| l | `UserDefaults.didChangeNotification` in 5 views: `GeneralSettingsView.swift:46`, `Modes/ModeRow.swift:60,207`, `Shortcuts/ShortcutsSettingsView.swift:31`, `Main/SidebarView.swift:118` | every defaults write in the process (window frames, sliders, clipboard counters) re-renders every mode row and shortcut field |
| m | `Features/Settings/ModesSettingsView.swift:17`, `DictationOverlay/*`, `EdgeCommandPanel/*` `LiveEngineReadinessSource()` | readiness without cache — the Settings site only; overlay/panel sites belong to 02/MEET |

Not changed here: `BatchTranscriptionProgressViews.swift:154` (user-pressed refresh button; fine);
`PasteMark/PasteMarkTrace.swift:8` (debug trace, stream D); `TypingSettingsView.swift:9`
`Timer.publish` (1 s accessibility poll — allowlist it with a reason).

### 2. Behaviour that must not change

- (a,b) Browser list and profile list show the same entries; the default selection follows today's
  rule (`BrowserSessionStore.selected(from:selectionID:legacyChromeProfileID:)`); the list may appear
  one frame later (it is empty for one frame) — the picker must not write an empty selection to
  settings during that frame.
- (c,d,f,m) Engine availability answers equal today's, refreshed when a key is saved/removed, a model
  download ends or is deleted (EngineReadinessCache contract); the chooser enables an option as soon as
  its download ends (`TranscribeChoiceTests`, `ModelTableModelTests`).
- (e) Providers page shows "add key" only when no key is saved; reflects a key added in the popup.
- (g) What's New card content.
- (h) The voice profile row updates right after enrol and delete (`SpeakerLabelsSection.swift:39,49,145,155`).
- (j) Same app names.
- (k) Exact date strings in English and Ukrainian, including after the user changes the system
  locale or time zone while the app runs.
- (l) A shortcut changed in one place shows in Sidebar, Modes and Shortcuts at once; an agent change
  of message formatting / completion sound shows on General while it is open
  (`GeneralSettingsView.swift:45-49`).

### 3. Safety net before the change

- Existing: `TranscribeChoiceTests`, `ModelTableModelTests`, `GeneralSettingsTests`,
  `ShortcutsSettingsModelTests`, `MainSectionSidebarTests`, `SpeakerLabelsTests`,
  `TypingSettingsModelTests`, `OverviewTypingAndUpdateTests`, `BillingServiceTests`,
  `ClipboardHistoryTests` (menu rows line 708: date line).
- Add (C1) `DidunyTests/DateStringCharacterizationTests.swift`: for each formatter site extract the
  current formatting into a `static func` **without changing it** (pure move inside the same file),
  then assert outputs for 40 dates (DST edges, year change, today/yesterday) × locales `en_US`,
  `uk_UA` × time zones `Europe/Kyiv`, `America/New_York`. Formatters take `locale`/`timeZone`
  parameters in the test seam only (production calls pass `.current`).

### 4. Implementation

1. **(a,b)** `@State private var browsers: [InstalledBrowser] = []` + `.task { browsers = await Task.detached(priority: .userInitiated) { InstalledBrowser.discover() }.value }`
   (same as `BrowserCalendarSettingsView.swift:110`). Batches views: move discovery from `init` to
   `.task`; set `selectedBrowserSessionID` there only if it is still `""`.
2. **(c,d,f,m)** Read from `EngineReadinessCache.shared` (02 MEET-2): `appleSpeechReady`,
   `hasKey(STTProviderID.elevenLabs)`, `parakeetDownloaded`, `whisperDownloaded(_:)`,
   `speakerModelReady`. `TranscribeChooserView`: `@State facts` set in `init` from the cache (cheap
   dictionary reads) and refreshed by `.onChange` of the cache's observed properties; delete the
   `readFacts()` call from `body`. `OfflineModelsSettingsView`: `@State private var model: LocalModelsModel?`
   created in `.onAppear` when nil. `ModesSettingsView.liveModel()` keeps `LiveEngineReadinessSource()`
   if MEET-2 routes its default closures through the cache (then no change here); else pass the cache.
3. **(e)** `init(hasKey: Bool? = nil)`; `@State private var hasKey = false`; in `.onAppear`:
   `hasKey = hasKeyOverride ?? EngineReadinessCache.shared.hasKey(…)`. `AddKeyState` built once in
   `.onAppear` into `@State var addKey: AddKeyState?` (**UNVERIFIED**: `AddKeyState` init cost; if it
   is trivial, leave it).
4. **(g)** `private static let releaseHighlights = ReleaseHighlights.bundled()`.
5. **(h)** `VoiceProfileStore` keeps the decoded profile in memory after the first `load()`; `save` and
   `delete` update it. Views keep calling `load()` (now cheap).
6. **(i)** Move both into `.task` (or `.onAppear`) assignments.
7. **(j)** New `AppNameCache` (`Core/Utilities/AppNameCache.swift`):
   `@MainActor enum AppNameCache { static func name(for bundleID: String) -> String? }` — dictionary
   memo of `TypingSettingsModel.installedAppName`; cleared on
   `NSWorkspace.didLaunchApplicationNotification`/`didTerminate…` is **not** needed (names do not
   change while installed); cleared when the typing page appears.
8. **(k)** New `DS.Format` (`Features/DesignSystem/DSFormat.swift`):
   ```swift
   extension DS { @MainActor enum Format {
       static func hourMinute(_ date: Date) -> String          // "HH:mm" fixed format, as today
       static func weekdayShort(_ date: Date) -> String        // "EEE"
       static func shortDate(_ date: Date) -> String           // dateStyle .short, timeStyle .none
       static func iso8601(_ s: String) -> Date?               // BillingSettingsSection's two-step parse
       // one function per remaining site, named after its pattern
   } }
   ```
   Formatters are `static var` lazily created and reset to nil on
   `NSLocale.currentLocaleDidChangeNotification` and `.NSSystemTimeZoneDidChange` (observer installed
   once). Each formatter keeps today's settings (dateFormat / styles / locale default). Replace each site
   with the matching function; outputs pinned by the C1 test.
9. **(l)** New `DefaultsChangeBus` (`Core/Utilities/DefaultsChangeBus.swift`):
   ```swift
   @MainActor @Observable final class DefaultsChangeBus {
       static let shared: DefaultsChangeBus
       private(set) var shortcutsVersion = 0       // KeyboardShortcuts values, push-to-talk, mode keys
       private(set) var generalVersion = 0         // messageFormattingMode, playSoundOnCompletion
       init(defaults: UserDefaults = .standard, center: NotificationCenter = .default)
   }
   ```
   One `didChangeNotification` observer for the app. On a notification it schedules one check on the
   next main run-loop turn (coalesces bursts), computes a cheap snapshot of the watched values (the
   same accessors the views read: `KeyboardShortcuts.getShortcut(for:)` for every `KeyboardShortcuts.Name`
   the views show, `SettingsStorage.shared` push-to-talk and mode values, `messageFormattingMode`,
   `playSoundOnCompletion`) and bumps a version only when its part of the snapshot changed. The five
   views replace `.onReceive(…didChangeNotification…)` with `.onChange(of: bus.shortcutsVersion)` /
   `generalVersion` running the same body as today. Per-key KVO (Apple: works across processes) is not
   needed: all writers are in-process (`AgentSettingsSync` writes through `SettingsStorage`).
   `AgentSettingsSync` keeps its own observer (01-idle owns it).

**Guard rules for `scripts/check_perf_rules.sh`** (README §2.8 format `id|path ERE|line ERE|message`;
start in ratchet mode):

```
view-init-work|^Diduny/Features/|(@State (private )?var|private (static )?let|let) [A-Za-z_]+ *(:[^=]+)?= .*(\.discover\(\)|\.load\(\)|\.bundled\(\)|\.availability\(\)|Data\(contentsOf|FileManager\.default\.|SecItem|ProviderKeyStore\.shared|readFacts\(\))|work in a view property initializer; load in .task
view-init-default-arg|^Diduny/Features/|init\([^)]*= *(ProviderKeyStore\.shared|KeychainManager|SettingsStorage\.shared\.[a-z]+\(|[A-Z][A-Za-z]+\.shared\.[a-z]+\(for)|I/O in a view init default argument
readiness-direct|^Diduny/Features/|LiveEngineReadinessSource\(\)|SFSpeechRecognizer\(|AppleBenchmarkEngine\(\)\.availability\(\)|ProviderKeyStore\.shared\.(hasKey|key\(for)|use EngineReadinessCache
formatter|^Diduny/(Features|Core)/|(DateFormatter|ISO8601DateFormatter|NumberFormatter|DateComponentsFormatter|ByteCountFormatter)\(\)|NSRegularExpression\(|NSDataDetector\(|formatter created outside a static; use DS.Format
defaults-observer|^Diduny/|UserDefaults\.didChangeNotification|use DefaultsChangeBus (allowed: DefaultsChangeBus.swift, AgentSettingsSync.swift)
launchservices-in-view|^Diduny/Features/|urlForApplication\(withBundleIdentifier|NSWorkspace\.shared\.urlForApplication|use AppNameCache
view-timer|^Diduny/Features/|Timer\.publish\(|timer in a view; run it only while needed (TimelineView or .task)
textkit1-access|^Diduny/|\.layoutManager\b|TextKit 1 fallback; use textLayoutManager
image-full-decode|^Diduny/Features/(HistoryPalette|Clipboard)/|NSImage\(contentsOf:|decode a thumbnail with ImageThumbnailLoader
```
The `formatter` rule excludes lines matching `static (let|var)`; `defaults-observer` excludes the two
allowed files by path; `readiness-direct` excludes `Core/Providers/EngineReadinessCache.swift` (02).
`launchservices-in-view` allowlists `AccountSignInView.swift:295` (user-pressed mail button) and
`AppNameCache.swift`. `textkit1-access` may hit unrelated `layoutManager` uses — allowlist each with a
reason after reading it.

### 5. Tests for the fix

- C1 date tests green through `DS.Format`; plus `formatterCacheResetsOnLocaleChange` (post the
  notification, next call uses a new formatter).
- `DefaultsChangeBusTests`: unrelated key write → no bump; 10 shortcut writes in one run-loop turn →
  `shortcutsVersion` +1; `messageFormattingMode` write → `generalVersion` +1 only.
- `AppNameCacheTests`: 2 calls → 1 lookup (injected resolver).
- `VoiceProfileStoreTests` (new): second `load()` reads no file (injected reader counter); save then
  load returns the new value; delete then load returns nil.
- `TranscribeChoiceTests` green; `TranscribeChooserView` facts from a fake readiness source.
- Guard self-test (README `scripts/test_check_perf_rules.sh`): one positive and one negative sample per
  rule above.

### 6. Manual check

1. Settings → Modes: change the dictation shortcut in Shortcuts → Sidebar and Modes show it at once.
2. Drag a slider on Audio → no stutter; General → change "message formatting" via
   `diduny settings set …` (agent path) while General is open → the control updates.
3. Settings → Engines: add an ElevenLabs key → the "add key" row goes away; delete it → back.
4. Local models: download a small Whisper model with Recordings → Transcribe chooser open → the option
   enables when the download ends.
5. Recordings list and Overview: dates/times read as before in English; switch the app to Ukrainian
   (relaunch) → same strings as the old build in Ukrainian.

### 7. Measurement

`measure.sh settings-open` with sections Modes, Engines, Local models (README secondary scenario):
average CPU while the page is open and idle, and while a slider is dragged (by hand, Owner checks):
expected down; `sample` shows no `discover`, `SecItemCopyMatching`, `SFSpeechRecognizer init`,
`DateFormatter init` frames on the main thread. `library-large`: `DateFormatter init` frames gone from
row rendering.

### 8. Done when

- [ ] Every site in the table handled or allowlisted with a reason; guard clean.
- [ ] Tests green; manual checks 1–5.

### 9. Risk and rollback

Low–medium (a missed refresh leaves a label stale). Split into commits per row group (a–f, g–j, k, l)
so each can be reverted alone.

---

## SET-2 — Permission guide tracking loop

### 1. Problem

`Features/Permissions/PermissionNavigatorController.swift:119-149`: `startTracking` polls
`CGWindowListCopyWindowInfo` (`SystemSettingsWindowTracker.currentSettingsFrame()`) every 40 ms
(25 Hz) for as long as the guide exists. When System Settings is minimized or on another Space the
panel is hidden (`:133-135`) and the loop keeps running at 25 Hz with no end. When another app is
frontmost (`handleActivatedApp`, `:100-117`) the panel is hidden and the loop also continues.

### 2. Behaviour that must not change

- The panel follows a dragged System Settings window smoothly.
- Shown beside Settings when Settings (or the allowed agents `SecurityAgent`, `CoreServicesUIAgent`,
  `LocalAuthentication.UIAgent`) is frontmost; hidden when another app is; re-shown when Settings comes
  back (`:110-116`).
- Allows about 3 s for System Settings to launch (75 × 40 ms) and closes about 0.2 s after Settings
  quits (5 × 40 ms) (`:141-143`).
- Grant detection every 350 ms (`:191-201`), celebration, dismiss after 750 ms and activate Diduny.
- Arrow edge and placement logic (`SystemSettingsWindowTracker.placement`), tested by
  `SystemSettingsNavigatorPlacementTests`, `PermissionPromptTests`.

### 3. Safety net before the change

Existing: `SystemSettingsNavigatorPlacementTests`, `PermissionPromptTests`. Add (C1): extract the
tick decision into a pure function **with today's constants** and test it:
```swift
struct GuideTrackingState { var missingSince: Date?; var everFoundSettings: Bool; var lastFrame: CGRect?; var lastMoveAt: Date?; var hiddenSince: Date? }
enum GuideTick { case keepPolling(after: Duration), dismiss }
static func nextTick(state: inout GuideTrackingState, frame: CGRect?, settingsRunning: Bool,
                     panelVisible: Bool, allowedAppFrontmost: Bool, now: Date) -> GuideTick
```
Today's behaviour as tests: always `after: .milliseconds(40)`; dismiss after 3 s without ever finding
Settings, after 0.2 s once found and Settings not running.

### 4. Implementation

New rates inside `nextTick` (the loop only sleeps for the returned duration):
- 40 ms while the frame changed within the last 1 s (dragging) — keeps the follow behaviour.
- 250 ms (4 Hz) while the panel is visible and still.
- 1 s while the panel is hidden because Settings is minimized/other Space.
- Paused while another (not allowed) app is frontmost: the loop `await`s an `AsyncStream` fed by the
  existing `didActivateApplicationNotification` observer (`:64-75`); `handleActivatedApp` for an
  allowed bundle resumes it. (Today the observer already re-shows the panel.)
- Launch allowance and quit detection become time-based (3 s, 0.2 s measured with `now`), not tick
  counts, so they keep their meaning at any rate. Quit detection at 250 ms ticks: closes ≤ 0.45 s after
  quit (was ~0.2 s) — acceptable; if not, check `settingsRunning` via
  `NSWorkspace.didTerminateApplicationNotification` for the Settings bundle id and dismiss at once
  (preferred; implement it).
- Overall timeout (P-04-4): `dismiss()` when `hiddenSince` is older than 10 minutes, or the guide has
  existed 30 minutes. Without P-04-4: no timeout.

### 5. Tests for the fix

`nextTick` table tests: moving frame → 40 ms; still visible → 250 ms; hidden minimized → 1 s; 3 s
without Settings → dismiss; found then not running 0.2 s → dismiss; (P-04-4) hidden 10 min → dismiss.
`SystemSettingsNavigatorPlacementTests` green.

### 6. Manual check

Onboarding or Settings → a permission's "Open System Settings": the guide appears beside Settings;
drag the Settings window → the guide follows smoothly; minimize Settings → guide hides; restore from
the Dock → guide returns within 1 s; switch to Safari → guide hides; back → shows; grant → celebration
and Diduny comes to the front; quit Settings → guide closes.

### 7. Measurement

`permission-guide` (Owner check, README): Activity Monitor CPU of Diduny DEV with Settings minimized
for 60 s: today ~25 wakeups/s from this loop; expected ~1/s; `WindowServer` CPU down.

### 8. Done when

- [ ] Table tests green; manual check done; Owner-check numbers recorded.

### 9. Risk and rollback

Low. Revert.

---

## SET-3 — Audio settings mic test

### 1. Problem

`Features/Settings/AudioSettingsView.swift`:
- `startMicTest` (`:195-205`) starts `micRecorder.startRecording` in an unstored `Task`. If the person
  leaves the page while the start is in flight, `onDisappear` → `cleanUpMicTest` (`:247-252`) calls
  `cancelRecording()` **before** the recorder is recording; the start then completes and the microphone
  stays on with nothing to stop it. A second click during the start can start twice (the button label
  reads `micRecorder.isRecording`, still false).
- No time limit: a test left running records until Stop.
- `@StateObject private var micRecorder` (`:9`) publishes `audioLevel` ~20×/s; the whole page
  (`meetingSound` / `page`) re-renders per level update (**UNVERIFIED** count; the level bar is read
  in `gainRow`'s `meter` closure `:71`).

### 2. Behaviour that must not change

- Meetings page "Microphone level" row: **Test** records from the preferred device; button reads
  **Stop** while recording; Stop saves a WAV in the temp folder and shows "Recording saved. Press Play
  to listen."; **Play** plays it, "Playing recording...", "Playback finished"; errors as "Error: …".
- Test is disabled while playing; Play shown only with a clip and not recording.
- Leaving the page stops recording and playback and deletes the clip (`:247-252`).
- Same strings (localized), same identifiers `audio.mic.record`, `audio.mic.play`, `audio.mic.level`
  (`AudioSettingsRenderTests`, `AudioSettingsTextTests`).
- `GeneralMicrophoneGroup` (`GeneralSettingsView.swift:281-361`) unchanged.

### 3. Safety net before the change

Existing: `AudioSettingsRenderTests`, `AudioSettingsTextTests`, `AudioStartTimeoutTests`. Add (C1)
UI-free test with a fake recorder (protocol extracted in the fix commit, so C1 covers only the
render tests). The race test is written in the fix commit (needs the seam).

### 4. Implementation

Copy the `GeneralMicrophoneGroup` pattern (stored task, `defer { testTask = nil }`, cancel on
disappear) into a new child view `MeetingMicTestRow` that owns `@StateObject micRecorder`,
`micPlayback`, `micClipURL`, `micStatus` and `@State testTask` (so level updates re-render only this
row):
```swift
private static let limit: Duration = .seconds(30)          // D-29
private func start() {
    guard testTask == nil else { return }                    // no double start
    testTask = Task { @MainActor in
        defer { testTask = nil }
        do {
            try await micRecorder.startRecording(device: device)
            try Task.checkCancellation()                     // left during start → stop below
            try await withTaskCancellationHandler {          // record until Stop or 30 s
                try await Task.sleep(for: Self.limit)
            } onCancel: { }
            try await finishAndSave()                        // same as today's stopMicTest body
        } catch is CancellationError {
            if stopRequested { try? await finishAndSave() } else { micRecorder.cancelRecording(); micStatus = "" }
        } catch { micRecorder.cancelRecording(); micStatus = String(localized: "Error: \(error.localizedDescription)") }
    }
}
```
- **Stop** sets `stopRequested = true` and cancels the task → the clip is saved exactly as today.
- Reaching 30 s saves the clip as if Stop was pressed, status "Recording saved. Press Play to listen."
- `onDisappear`: `stopRequested = false`, cancel the task, `cancelRecording()`, stop playback, delete
  the clip (today's `cleanUpMicTest`). Because cancellation is checked right after `startRecording`
  returns, a start that finishes after the page closed cancels the recorder.
- Button label: `isTesting = testTask != nil` (not `isRecording`), so the button reads Stop during the
  start phase too.
- `AudioTestPlayers.swift:71-118` (system test) has a similar shape (**UNVERIFIED** race); leave it,
  list it in `results.md` "Found bugs" if the same race is confirmed by reading.

### 5. Tests for the fix

With a fake `MicTestRecording` protocol (`startRecording(device:) async throws`, `stopRecording() async throws -> Data`,
`cancelRecording()`) and an injected short limit (0.1 s):
- `leaveDuringStart_turnsMicOff` — fake start suspends; disappear; resume start → `cancelRecording`
  called, `isRecording == false`.
- `doubleClick_startsOnce`.
- `limitReached_savesClip` — after 0.1 s a clip URL exists and status is the saved text.
- `stop_savesClip`, `stopDuringPlaybackDisabled` (render).
- Existing audio settings tests green.

### 6. Manual check

Settings → Meetings → Microphone level → Test: speak, Stop, Play → hear it. Test, then switch to
another page within 0.5 s → the orange microphone indicator in the menu bar goes off within 1 s.
Test and wait 30 s → it stops and Play appears.

### 7. Measurement

`settings-open` Meetings page during a test: CPU of the page while recording (level updates) lower
(only the row re-renders). Correctness item; the number is secondary.

### 8. Done when

- [ ] Fake-recorder tests green; manual check (mic indicator) done.

### 9. Risk and rollback

Low–medium (mic start/stop). Revert.

---

## SET-4 — Typing test timer only while a test runs

### 1. Problem

`Features/TypingTest/TypingTestView.swift:45,112-114`: `Timer.publish(every: 0.25)` autoconnects for
the life of the view and sets `now` 4×/s, which re-evaluates the whole page `body` (metrics, the
reference panel with per-character colouring, the input) even when no test runs.

### 2. Behaviour that must not change

- Elapsed time and net WPM update live (≈ 4×/s) from the first typed character until the text is
  complete (`startedAt` set at `:345-347`, `completedAt` at `:360-361`).
- "Fix time" (`displayedCorrectionTimeSeconds`, `:56-59`) updates live while a mistake is active
  (`activeMistakeStartedAt != nil`).
- After completion the numbers freeze (they use `completedAt`). Reset (`:448-452`) sets `now = Date()`.
- Saved baseline logic and `TypingSpeedMeasurementTests` unchanged.

### 3. Safety net before the change

Existing: `TypingSpeedMeasurementTests`. Add (C1): extract
`static func isClockRunning(startedAt:completedAt:activeMistakeStartedAt:) -> Bool` =
`(startedAt != nil && completedAt == nil) || activeMistakeStartedAt != nil` with a table test (pure; it
does not exist in today's code, so write it in the fix commit; C1 only records the existing tests).

### 4. Implementation

Delete `timer` (`:45`) and `.onReceive(timer)` (`:112-114`) (unused after the change; name them in the
commit). Add:
```swift
.task(id: isClockRunning) {
    guard isClockRunning else { now = Date(); return }
    while !Task.isCancelled {
        now = Date()
        try? await Task.sleep(for: .milliseconds(250))
    }
}
```
(`TimelineView` would also work but needs the metrics split out of `body`; the task form changes one
place.) The task stops when the page is left (view disappears) and restarts when it returns during a
test.

### 5. Tests for the fix

`isClockRunning` table: not started → false; started → true; completed → false; completed with an
active mistake → true (pins today's formula). `TypingSpeedMeasurementTests` green. Guard `view-timer`
loses the allowlist line for this file.

### 6. Manual check

Open Typing Speed Test, do nothing 10 s → Elapsed stays 0:00. Type → Elapsed and WPM tick; make a
mistake → Fix time ticks; complete → numbers freeze; Reset → zeros.

### 7. Measurement

`typing` is an Owner check (README). With the page open and idle 60 s: Diduny CPU ≈ idle baseline;
`sample` shows no `TypingTestView.body` frames.

### 8. Done when

- [ ] Test green; manual check; guard line removed.

### 9. Risk and rollback

Low. Revert.

---

## LIB-5 — Delete journal format 2 under new file names (last commit, alone)

### 1. Problem

`Diduny/Core/Storage/RecordingsLibraryStorage.swift`, `deleteStoredRecordings` (`:643-794`):
- Writes `RecordingDeletionRecovery(recordings: previousRecordings, batches: previousBatches, stagedFiles:)`
  — the **whole library with every transcript** — to `recordings_delete_recovery.json` (`:689-696`),
  again to `recordings_delete_commit.json` (`:767-774`), and again on rollback with
  `rollbackApplied: true` (`:698-707`). `finishCommittedDeletion` (`:1449-1483`) reads and decodes the
  commit file; `allowsMutations(in:)` (`:1548-1566`) decodes whichever file exists **on every
  mutation** (`allowsLibraryMutation`, `:1568-1574`) and from `TranscriptionBatchStorage.swift:479`.
  Retention prune (`:796-814`) uses the same path.
- With 3 000 rows at scale 1.0 (~120 MB of text) one delete writes ~2–3× that (**UNVERIFIED** real
  size; measured in §7).

### 2. Behaviour that must not change

- Delete is atomic across a crash at any step: the end state after relaunch is "all deleted" (commit
  file present) or "all restored" (recovery file present, no commit), never half.
- A failed step in-process restores rows, batches and staged files (`finishRollback`, `:698-707`).
- Staged files are never removed while a recovery is pending; a file still staged keeps the recovery
  pending (`ProcessingReliabilityTests.deletionRecoveryWaitsForFilesStillStaged`); missing files do not
  hide the library (`deletionRecoveryWithLostFilesStillLoadsTheLibrary`).
- Usage rows archived before the delete (`:612-615`, `:625-627`).
- A pending unresolved journal blocks all library and batch mutations
  (`test_unresolvedDeletionJournalBlocksNewRecordingSave`, `TranscriptionBatchStorage.swift:479`).
- A committed delete survives a recovery file that cannot be removed
  (`test_deleteRemainsCommittedWhenRecoveryJournalCannotBeRemoved`).
- Recovered order: deleted rows go back to their place (`test_aCrashRecoveryRestoreKeepsTheDeletedRowsPlace`,
  `test_restoringADeletedRowKeepsItsPlace`, `test_aRestoreKeepsNewRowsAboveARowThisBuildCannotRead`).
- Cleanup list `recordings_delete_cleanup.json` semantics and path validation
  (`isOwnedStagedDeletionPath`, `:1525-1546`; `test_startupRejectsPendingDeletionOutsideOwnedDirectories`).
- **Old builds**: a format-1 journal written by today's code (or by an older or the other build of the
  same identity) recovers under the new code exactly as today. A build **without** LIB-5 that runs on a
  folder with a format-2 journal pending must not lose or hide any row that is not part of that delete,
  and must not delete staged files of an uncommitted format-2 delete.
- The other build never reads these files (it reads only `library.sqlite`); the CLI reads none of them
  (grep `DidunyCLI`: no hit).

### 3. Safety net before the change (C1 — must pass on today's code)

Existing: `ProcessingReliabilityTests` (2 recovery tests), `TranscriptionBatchStorageTests` (lines
389, 557, 590-598, 648, 740-754, 782, 817), `MeetingLiveLibraryRowTests` (681-920),
`UsageStatsArchiveTests`, `RecordingsStorageOptimizationTests` 117-157.

Add `DidunyTests/DeleteJournalCrashMatrixTests.swift`:
1. A test-only step hook. Today's code has no seam, so C1 adds **one** internal init parameter
   `deletionStepHook: ((DeletionStep) -> DeletionHookAction)? = nil` with
   `enum DeletionStep { case recoveryWritten, fileStaged(Int), cleanupWritten, rowsSynced, batchesUpdated, commitWritten, commitCleanupWritten, recoveryRemoved, stagedRemoved, commitRemoved }`
   and `enum DeletionHookAction { case proceed, crash }`. `crash` makes the function return
   immediately **without running any rollback** (simulated process death). This is a test seam with no
   behaviour change (default nil); it lands in C1 with a comment. The README allows seams in C1.
2. Fixture: 200 rows (scale 0.1, some with transcripts and history), 3 batches referencing 5 rows, 4 rows
   with audio files and 1 with a tracks file, 1 in-progress row with an `InProgressRecordings` folder.
3. Matrix: for each delete shape (1 row; 5 rows incl. batch members; retention prune of 10 rows; the
   in-progress row via `deleteCancelledInProgressRecording`) × each `DeletionStep` (and each `fileStaged(k)`):
   crash there; create a **new** `RecordingsLibraryStorage` on the same folder (relaunch); assert the end
   state is exactly one of: (A) all deleted — rows absent from memory and from `LibraryDatabase.readLibrary`,
   audio files gone or staged-and-listed for cleanup, batches without references, archive has the rows;
   or (B) all restored — rows present with `==` content and the same order as before the delete, files at
   their original paths, batches `==` before; and that every other row is unchanged and in order, and
   `allowsMutations` is true after the relaunch completes. Record which of A/B each step gives today (a
   table in the test); the new code must give the **same** letter per step.
4. `formatOneJournalRecovers` — write a journal with today's encoder (current struct) for a mid-delete
   state (rows removed from the DB, files staged) → relaunch → B.

### 4. Implementation

1. **Files.** New names, written only by the new code:
   `recordings_delete_recovery.v2.json`, `recordings_delete_commit.v2.json`,
   `recordings_delete_cleanup.v2.json`. The old names are never written by the new code (not even for
   rollback marking), only read, so an old build sees exactly the files an old build would have left.
2. **Struct.** Add optional fields to `RecordingDeletionRecovery` (decoding old files: nil):
   ```swift
   let format: Int?                    // 2 in v2 files
   let deletedRecordings: [Recording]? // v2: only the rows being deleted, full content
   let orderedIDs: [UUID]?             // v2: library order (own rows) before the delete
   ```
   v2 recovery file: `recordings: []`, `deletedRecordings`, `orderedIDs`, `batches` (whole batch
   snapshot, unchanged rule), `stagedFiles`. v2 commit file: `recordings: []`, `stagedFiles`,
   `deferredBatchArtifactPaths`, no rows. Rollback marking writes `rollbackApplied: true` to the v2
   recovery file.
3. **Why the cleanup list also gets a new name.** Today `loadAndPrune` runs
   `retryPendingDeletionCleanup()` (deletes every path in `recordings_delete_cleanup.json`) when no
   commit and no `recordings_delete_recovery.json` exist (`:1435-1437`). An old build that finds a
   pending v2 delete sees no old-name recovery file, so it would delete the staged audio of an
   **uncommitted** delete if the paths were in the old cleanup file. With `…cleanup.v2.json` the old build
   never touches them.
4. **Write path** (`deleteStoredRecordings`): replace the recovery construction by
   `RecordingDeletionRecovery(recordings: [], batches: previousBatches, stagedFiles:, format: 2, deletedRecordings: targets, orderedIDs: previousRecordings.map(\.id))`;
   write to the v2 recovery URL; cleanup to the v2 cleanup URL; commit to the v2 commit URL (through
   `deletionCommitWriter`, same injection). In-process rollback paths are unchanged (they use
   `previousRecordings` from memory, not the journal).
5. **Load path** (`loadAndPrune`), order:
   1. `finishCommittedDeletion()` for v1, then for v2 (each independent; each removes only its own
      recovery and cleans only its own cleanup list).
   2. If a v1 recovery is pending → today's code path, unchanged.
   3. Then if a v2 recovery is pending and not `rollbackApplied`: move staged files back (same loop and
      same "keep pending if still staged" rule); restore `batches` if present (same rule); rows =
      `stored` rows (after step 2) ∪ `deletedRecordings` whose id is not in `stored`; order: rows whose
      id is in `orderedIDs` in that order; rows not in `orderedIDs` (added later, e.g. by an older build)
      keep their stored order and go **above** all of them; then `database.restore(rows)`; mark
      `rollbackApplied` in the v2 file; remove it. If `stored` is nil (no database) → return nil (library
      not loaded, journal kept, logged); never restore only the deleted rows as the whole library.
   4. Cleanup retry: run the v1 list when no v1 commit/recovery is pending; run the v2 list when no v2
      commit/recovery is pending.
6. **`allowsMutations(in:)`**: check v1 commit, v1 recovery, v2 commit, v2 recovery with today's rules
   for each. Because v2 files hold no library rows, decoding them on every mutation is cheap. (v1 files
   decode as today.)
7. **`isOwnedStagedDeletionPath`** unchanged (staged names stay `.NAME.deleting-UUID`).
8. **Rollback-friendly reader**: the code that reads v2 must stay in the app even if the v2 writer is
   later reverted (see §9).

### 5. Tests for the fix

- The C1 crash matrix passes with the same A/B letter per step.
- `formatOneJournalRecovers` green (old format still read).
- `v2JournalIsSmall` — delete 1 row of 3 000 (scale 0.1): v2 recovery file size < 50 KB +
  the deleted row's encoded size + 40 bytes × 3 000 (orderedIDs); commit file < 5 KB.
- `oldBuildSeesNoJournal_andDeletesNothing` — after a crash at each v2 step, run a **frozen copy of
  today's load logic** (`DidunyTests/Support/LegacyDeletionJournal.swift`: verbatim copies of today's
  `allowsMutations(in:)`, the recovery branch of `loadAndPrune`, `finishCommittedDeletion`,
  `retryPendingDeletionCleanup`, operating on file names only) against the folder: it finds no
  journal, deletes no file listed in `…cleanup.v2.json`, and the rows it would load (`readLibrary`) are
  a superset of the rows not being deleted.
- `v1AndV2BothPending_recoverInOrder` — v1 recovery (old build's later delete) and v2 recovery both
  present → all rows of both restored, order rule holds.
- `rowAddedAfterJournal_staysOnTop` — write v2 journal, add a row via plain `LibraryDatabase.sync`
  (older build), relaunch → the new row first, the deleted rows back in their old places.
- `noDatabase_keepsJournalAndDoesNotLoad`.
- All existing journal/cleanup tests green; tests that write old-name files by hand (list in §3) keep
  testing the v1 reader.

**Two-build check (scripted, Owner may run; also run by the implementer):**
`scripts/perf/crash_matrix_old_build.sh`:
1. Build today's base commit (`6901b66`, or `origin/main` at the PR's merge-base) with
   `DEV_APP_NAME="Diduny Crash Old" DEV_BUNDLE_ID=ua.com.rmarinsky.diduny.dev.crashold` into
   `build/crash-old/`; build the PR head with `…crashnew`.
2. For 4 chosen steps (`recoveryWritten`, `rowsSynced`, `batchesUpdated`, `commitWritten`) produce a
   crash folder with a DEBUG-only launch argument `--perf-delete-crash-at=<step>` on the **new** build
   (Perf-style guard: refuses unless the bundle id ends with `.crashnew` and the folder holds the
   fixture marker), using the README fixture with 300 rows.
3. Copy each folder to the old build's app folder (`…crashold`, marker required), launch the old build
   with `--perf-bridge`, wait 10 s, quit; read `library.sqlite` with `sqlite3` and list files; then copy
   back to the new build's folder, launch, quit, read again.
4. Expected: the old build shows every row not being deleted and deletes no staged file; the new build
   then ends in the same A/B state as the matrix.
Never run this on the real DEV or production folders: the script refuses any bundle id not ending in
`.crashold`/`.crashnew`.

### 6. Manual check (DEV app)

1. Delete one recording, then a batch of 3, then let retention prune (set a short retention on voice
   notes): each disappears; Overview totals unchanged.
2. `ls ~/Library/Application\ Support/ua.com.rmarinsky.diduny.dev/recordings_delete*` → no files left
   after each delete (v2 files removed on success).
3. Kill test: delete a recording and `kill -9` Diduny DEV within 50 ms (loop:
   `osascript` delete via the bridge if available, else by hand) several times; after relaunch the row is
   either gone with its audio, or fully back with audio and transcript. Never "row without audio" or
   "audio without row".

### 7. Measurement

`library-large --fs --disk` plus one delete in the still window (bridge command if added, else by
hand): bytes written to journal files per single delete: today ≈ 2–3 × encoded library size (record
the exact number); expected after: size of the deleted row(s) + ~40 bytes × rows. Main-thread time of
the delete (signpost around `deleteStoredRecordings`) down accordingly.

### 8. Done when

- [ ] It is the last app commit of the PR, alone (README §3.2).
- [ ] Crash matrix: same A/B per step; v1 reader tests green; old-build simulation green; two-build
      script run with results in `results.md`.
- [ ] Manual checks 1–3; measurement recorded.

### 9. Risk and rollback

High: this path protects recordings. Mitigations above. **Rollback without data loss:** do not
simply revert. A pure revert would make the next build ignore a pending v2 journal (same as the
old-build case: no row outside that delete is lost, but the delete stays half done and its staged
audio stays in hidden `.…deleting-…` files). Roll back with a commit that switches the **writer**
back to v1 names and format while **keeping the v2 reader and cleanup** for at least two releases.
Only after that may the v2 reader be removed.

---

## Appendix A — What each item reads from other specs

| Item | Needs | From |
|---|---|---|
| LIB-0 | — | — |
| NOTE-1 B | `DebouncedFileWriter` | 01-idle IDLE-7 |
| SET-1 (c,d,e,f,m) | `EngineReadinessCache` | 02 MEET-2 |
| CLIP-1 (index write, if claimed here) | `DebouncedFileWriter` | 01-idle IDLE-7 |
| CAL linker (02) | `libraryRevision` | LIB-0 |
| measurements | `measure.sh`, bridge, fixture | 00-README §2 |

## Appendix B — Not in this spec (seen while reading)

- `hasPlayableAudio` cached per revision (plan U21) — not requested; `fileExists` per row remains
  (`RecordingRowView.swift:180`, `NotesViews.swift:210`).
- Notes 60 s timer gating (plan C4/P19). `00-README.md` §3.2 names it under NOTE-1; this spec's
  NOTE-1 follows the task (index + debounced tick write). The timer gate needs its own item; flagged
  in the open questions.
- `TranscriptionBatch.matches` uses `localizedCaseInsensitiveContains` (different rule from library
  search) — unchanged.
- `finalizeInProgressRecording` removes the destination before copying (plan U12) — report only.
