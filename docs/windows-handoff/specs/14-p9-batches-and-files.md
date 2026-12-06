# 14. P9 Batches, files, URLs, YouTube and grouping

Status: draft written by an agent from the Mac code; Roman to confirm.
Phase: P9 (`specs/00-plan.md`, "P9 Batches, files, URLs, YouTube and grouping"). Base: branch `claude/windows-p5`, P0-P4 implemented in `windows/`. P9 ships after P5-P8 (DECISIONS #8), so section 0.2 lists what it takes from them.
Source of truth: the Mac code at this commit, plus Mac PR #128 on `main` (commit `29abbf7`, engine picker in the batch window), which is newer than the base. Mac paths are relative to `Diduny/`, Windows paths to `windows/src/`.
Binding: `../DECISIONS.md`, `windows/AGENTS.md`, `../OPEN-QUESTIONS.md` (defaults apply until Roman answers).

This spec covers only the gap. It names the Windows types that already exist and must be extended, not rewritten. Specs 05 (Recordings), 07 (API), 08 (data), 09 (P9 map) and 10 (engines contract) stay valid. Where this spec changes one of them, it says so.

Conventions (as in specs 01 and 10):

- "Mac:" gives the Mac fact and the Swift source. "Win:" gives the Windows rule.
- [unverified] marks a fact this author could not confirm.
- [no UK string] marks a Mac string with no entry in `Resources/uk.lproj/Localizable.strings`. A proposed UK text follows; Roman approves it.
- [Win text] marks a string changed for Windows ("Mac" → "PC", ⌘ → Ctrl, macOS-only advice removed). The Mac string is given next to it.
- Ukrainian keeps the form of the Mac string as found; Q16 (one form for Windows) still applies.

**The main finding.** On the Mac, files and URLs are transcribed **on this Mac only** (Mac commit `d57bf23`, WP-60; comment "Files and URLs run on this Mac only (decision 3)... Audio never leaves the Mac"). `FileTranscriptionSettingsSnapshot.resolve` always returns `provider: .local`; a stored cloud engine for the Files job runs Whisper. The cloud branch (`AsyncTranscriptionJobService`, `POST /api/v1/jobs`) is still in `LiveFileTranscriptionBatchTranscriber` but no setting reaches it. Spec 09 says "reuse `POST /api/v1/jobs`". This spec follows the Mac (DECISIONS parity rule) and asks Roman in Q90.

---

## 0. Scope and what already exists

### 0.1 Features and status in `windows/src` at the base commit

| Feature id | Status at base | Gap that P9 fills | Section |
|---|---|---|---|
| recordings-add-files-links | Data only. `Library/Recording.cs` has typed `SourceFileName`, `SourceFileSizeBytes`, `RemoteSource` (`RemoteMediaSourceMetadata`), `SourceCaptionArtifacts` (`TranscriptArtifact`), `GeneratedTranscriptProvenance`, `IsYouTubeVideo`; `RecordingType.FileTranscription`; `NewRecording` carries the P9 fields; `RecordingsLibrary.AddFromFileAsync`; row kind `RecordingRowKind.FileTranscription` with resources `Type_File`, `RowTitle_File`, brush `TypeFileBrush` | "Add files and links" button, composer, Ctrl+Shift+B, file drop | 2, 3 |
| batch-files | Missing. No decoder for imported media, no batch service, no `transcription_batches.json`. `Library/DeletionJournal.cs` keeps `Batches` and `DeferredBatchArtifactPaths` as raw JSON; `RecordingsLibraryStorage.cs` lines 989 and 1038 carry `OPEN-QUESTION` notes that P9 closes | Batch model and storage, batch service, media preparation, engine routing for files, inspector | 1, 4, 5, 6, 8, 13 |
| batch-from-recordings | Missing | "Add from Recordings" in the composer and the inspector | 3, 8, 11 |
| batch-youtube-urls | Missing. Overview stats already split `YoutubeDurationSeconds` (`Recording.cs` line 475) | URL rules, rights step, browser sessions, yt-dlp runtime and its update channel, captions, download, recovery | 7 |
| copy-captions | Missing (type `TranscriptArtifact` exists) | YouTube source box and caption boxes in the recording detail | 9 |
| recordings-grouping | Missing. `Main/Pages/RecordingsPage.xaml` has `SelectionMode="Single"` | Group storage ops, selection actions, group row, group inspector | 10 |
| tray-batch-entry | Missing. `Services/AppHost.BuildTrayMenu` has no batch item; the edge panel has no batch link (spec 04 §5.2 item 5: hidden in v1) | Tray item, panel link | 2 |
| (spec 09) jobs client | Missing. `Library/QueueJournal.cs` (`processing_queue.json`, `QueueJournalEntry.CloudJobId`) exists but nothing uses it. `Meetings/MeetingAdapters.cs` `CloudMeetingTranscriptionQueue`: `OPEN-QUESTION`, one `POST /api/v1/transcriptions`, not journaled | Port `AsyncTranscriptionJobService` (submit, SSE, poll, resume) and use it for the meeting queue (Q91). Files use it only if Q90 is answered "cloud" | 12 |

### 0.2 What P9 takes from earlier phases

P9 is last. If a phase below has not shipped its part when P9 starts, the P9 stream that needs it adds only the minimum named in the last column, and says so in its PR.

| From | What P9 uses | If missing |
|---|---|---|
| P5 (spec 10 §17.3) | `Engines/EngineContracts.cs`: `SttJob.File`, `ITranscriptionEngines`, `IBatchTranscriber`, `EngineChoice`, `EngineReadiness`; Whisper models and their download; `EffectiveEngineResolver` and `ModeDefaults` with `sttJobDefault.file`; Parakeet only if Q20 shipped it | Blocker. P9 cannot transcribe a file without a local engine (Q90 default) |
| P5 S3 (spec 10 §19.4) | `WavSlice` (cut a 16 kHz WAV by time) | S1 adds a 20-line sample-offset cut |
| P6 | Trim (`TrimRange` on a row, `AudioTrimRange` exists in `Recording.cs`) | Batch ignores trim: every row is a full source |
| P7 | Recordings list filter menu (its "Batches" entry), selection mode with multi-select, day list with group rows, transcript versions | S3 adds: a "Batches" toggle in the Recordings header (Q102), `SelectionMode="Extended"` with a selection inspector, a group row in the plain list |
| P5 | `playSoundOnCompletion` and the completion sound | already in v1 (General "Play a sound when done") |

### 0.3 Not in P9

- Cloud transcription of files and URLs (Q90 default). Speaker labels for files (the Mac files path has none).
- "Transcribe Again…" for a YouTube row with a confirm (`RecordingsLibraryView.transcribe`) belongs to P7 recording-retranscribe; P7 adds the YouTube confirm when it ships, P9 does not.
- Calendar names in group names (`RecordingsGroupName` uses `calendarMeeting.title` first): works when P7 is in, ignored otherwise.
- Apple Speech as a files engine: dropped (DECISIONS #7). Safari as a browser session: no Windows build.
- macOS privacy prompts for browser data (`BrowserDataAccess`, "Full Disk Access"): no Windows equivalent; dropped.
- YouTube playlists, livestreams, DRM videos, other sites: refused, as on the Mac.

---

## 1. Data: `transcription_batches.json`

Mac: `Core/Storage/TranscriptionBatchStorage.swift` (29 tests in `TranscriptionBatchStorageTests`), `BatchTranscriptionItem` in `Core/Services/FileTranscriptionBatchService.swift`, `Core/Models/RemoteMediaModels.swift`, `YouTubeRemoteMediaSource` and `RemoteMediaMetadata` in `Core/Services/RemoteMediaService.swift`.

Win: `Diduny.Win.Core/Batches/TranscriptionBatchStorage.cs`, file `<app data>\transcription_batches.json` (per channel, next to `recordings_metadata.json`, spec 08 §2). Atomic write as every library file. Use the Mac key names so a library copied from a Mac reads unchanged.

### 1.1 Shape

Top level: a JSON array of `TranscriptionBatch`, sorted by `createdAt` descending on load. Dates: ISO 8601 (`JSONEncoder.dateEncodingStrategy = .iso8601`, no fractional seconds). URLs: absolute strings (`file:///...` for files, `https://www.youtube.com/watch?v=<id>` for YouTube).

`TranscriptionBatch`: `{id, name, description, createdAt, isProcessingClosed, recordingIDs[], workItems[]?, isRecordingGroup?}`. `isRecordingGroup` is absent on batches and `true` on groups (section 10).

`BatchTranscriptionItem`:

| Key | Type | Notes |
|---|---|---|
| `id` | uuid | |
| `sourceURL` | url | File URL of the picked file, or the canonical YouTube URL |
| `sourceIdentity` | `{fileName, fileSizeBytes?}` | `ImportedMediaIdentity`: last path part and size at pick time |
| `remoteSource` | `{mediaID, canonicalURL}`? | `YouTubeRemoteMediaSource`, null for files |
| `remoteMetadata` | object? | `{source: RemoteMediaSourceMetadata, durationSeconds, audioFormatID, estimatedAudioBytes?, preferredCaption?: {languageCode, displayName, kind: "authored"|"automatic"}}` |
| `durationSeconds` | double? | |
| `status` | Swift enum, see 1.2 | |
| `transcriptionText`, `errorMessage`, `captionErrorMessage` | string? | `errorMessage` holds the localized text shown at the time (Mac parity) |
| `recordingID` | uuid? | The library row made for this item |
| `progressFraction` | double? | 0...1 |
| `downloadedBytes`, `totalDownloadBytes` | int64? | |
| `sourceCaptionArtifacts` | `TranscriptArtifact[]` | default `[]`; `provenance` `youtubeAuthored` / `youtubeAutomatic` |
| `remoteArtifactWork` | Swift enum `all` / `captionsOnly` / `transcriptOnly` | default `all` |
| `downloadedAudioURL` | url? | Checkpoint of a downloaded YouTube file in the temp folder, so a retry skips the download |
| `cloudJobID`, `cloudJobTrimRange` | string?, `{startSeconds, endSeconds}`? | Only for the cloud branch (Q90) |
| `startedAt`, `finishedAt` | date? | |

### 1.2 Swift enum encoding

`BatchTranscriptionItem.Status` and `RemoteArtifactWork` are Swift enums with no raw type. Swift's synthesized `Codable` (SE-0295) writes a case with no payload as an object with one empty member: `"status": {"queued": {}}`, `"remoteArtifactWork": {"all": {}}`. [unverified against a real Mac file; S1 asks Roman for one exported `transcription_batches.json` and adds it as a test fixture.] Win: a `SwiftCaseEnumConverter<T>` registered in `LibraryJson` options reads and writes this form. Unknown case → the item loads as `failed` with no message (never drop the batch).

Status cases (camelCase): `queued`, `checkingLink`, `checkingDuplicate`, `retrievingCaptions`, `downloading`, `preparing`, `uploading`, `processing`, `finalizing`, `completed`, `partialResult`, `duplicate`, `authorizationPaused`, `failed`, `cancelled`. Terminal: `completed`, `partialResult`, `duplicate`, `failed`, `cancelled`. Shown in the inspector: all except `completed` and `duplicate`.

### 1.3 Batch status (shown, not stored)

`TranscriptionBatch.status(in:)`: not `isProcessingClosed` → Processing. Any work item not `completed`/`duplicate` → Completed with Issues. Else Completed when every `recordingIDs` row is `transcribed` or `translated`, otherwise Completed with Issues. The Mac shows the raw English values ("Processing", "Completed", "Completed with Issues"); Q101 localizes them.

### 1.4 Storage operations (port 1:1)

`create(name, description, recordingIDs)` (empty name → "Batch — MMM d, yyyy, HH:mm" in the current locale, ids made unique, inserted first), `createRecordingGroup`, `addToRecordingGroup` (skips ids that are in another group), `ungroup` (groups only), `restoreGroup`, `update(name, description)`, `addRecordingIDs` (refused when `isProcessingClosed`: "Completed batch membership cannot be changed."), `replaceRecordingIDs`, `replaceWorkItems`, `reopen`, `close`, `removeRecordingReferences`, `restoreSnapshot`, `delete(batchID)` (removes the batch and the work items of its rows in other batches; returns the affected row ids), `removeDownloadedArtifacts`.

Rules:

- Every mutation saves at once; a failed save puts the old list back and throws.
- A mutation is refused while the library has an unfinished delete journal (`RecordingsLibraryStorage.allowsMutations`), except calls marked "during recovery".
- Load failure: empty list, the file is left untouched, `loadErrorMessage` set, and every later save throws "Batch data could not be loaded, so it was left unchanged." / «Не вдалося завантажити дані пакета, тому їх залишено без змін.» The Recordings page shows the alert "Batches Couldn't Be Loaded" [no UK string; proposed «Не вдалося завантажити пакети»].
- A downloaded artifact may be deleted only when its path is inside the temp root. Win: `Path.GetTempPath()` resolved with `Path.GetFullPath`, compared case-insensitively, plus `\` at the end. After the file, remove its parent folder if it is empty and inside the temp root.

---

## 2. Entry points

Mac: `App/AppDelegate+FileTranscription.swift` `batchFilesAndURLs()` opens the main window on Recordings with the composer (`MainWindowController.requestBatchComposer`). Callers: menu bar item "Batch Files and URLs…" (⇧⌘B), app menu command (⇧⌘B), edge panel link "Batch files & URLs" (`EdgeCommandExpandedView`, id `commandPanel.batch`), Recordings header button "Add files and links (⇧⌘B)".

| Entry | Windows | EN / UK |
|---|---|---|
| Tray menu | Item after Recordings (and after Notes, Clipboard when P6/P7 added them), before the separator. Access key B [new]. No shortcut hint | "Batch Files and URLs…" / «Пакет файлів і посилань…» |
| Edge panel | Centred header link under the tiles, spec 04 §5.2 item 5; `AutomationId` `commandPanel.batch`; opens the composer and collapses the panel. Accepts a file drop (Q99) | "Batch files & URLs" / «Пакет файлів і посилань» |
| Recordings header | Icon button (Fluent `DocumentAdd`), tooltip and name below; hidden while the list shows Batches | "Add files and links (Ctrl+Shift+B)" [Win text; Mac "(⇧⌘B)"] / «Додати файли й посилання» |
| Main window accelerator | Ctrl+Shift+B as a `KeyboardAccelerator` of the main window only, not global (Q103). Not the Ctrl+Shift double tap: that gesture fires only with no other key | |
| File drop | Drop of files on the Recordings page or on the composer adds them to the composer (Q99). Folders are refused | |

`AppHost` gets one method `OpenBatchComposer(IReadOnlyList<string>? files = null)`: show the main window, select Recordings, open the composer in the detail column, add `files`.

---

## 3. Composer: "New Transcription Batch"

Mac: `NewTranscriptionBatchPanel` (`Features/Transcription/TranscriptionBatchesView.swift`) plus the ENGINE section of PR #128. It opens in the Recordings inspector column (`RecordingsInspectorSelection.batchComposer`).

Win: `Diduny.Win/Main/Pages/Batches/BatchComposerView` in `RecordingsPage`'s detail column (the same column as `RecordingDetailView`, width `RecordingDetailRules.InspectorWidth`).

### 3.1 Layout, top to bottom

| # | Element | EN | UK |
|---|---|---|---|
| 1 | Title + close (X, name "Close batch composer") | New Transcription Batch | Новий пакет транскрипцій |
| 2 | Text field | Batch name (optional) | Назва пакета (необов’язково) |
| 3 | Multi-line field, 2-4 lines | Description (optional) | Опис (необов’язково) |
| 4 | Buttons (small): Add Files… (icon plus), Add from Recordings (icon waveform) | Add Files… / Add from Recordings | Додати файли… / Додати із записів |
| 5 | Caption ENGINE (from #128, see 3.3) | ENGINE | РУШІЙ |
| 6 | Caption BROWSER SESSION; picker of sessions (7.4); note; rights checkbox (shown only while `remoteMediaRightsAcknowledged` is false) | BROWSER SESSION / "Diduny uses this browser's YouTube session and does not store your credentials." / "I own this content or have permission to transcribe it." | СЕАНС БРАУЗЕРА / «Diduny використовує сеанс YouTube цього браузера й не зберігає ваші дані для входу.» / «Я володію цим вмістом або маю дозвіл на його транскрипцію.» |
| 6a | No session found (orange) | No supported browser sessions were found. Open a browser once, then try again. | Не знайдено підтримуваних сеансів браузера. Відкрийте браузер і повторіть спробу. |
| 7 | Caption YOUTUBE URLS; monospaced multi-line box, 64 epx high | YOUTUBE URLS | ПОСИЛАННЯ YOUTUBE |
| 8 | Caption SELECTED SOURCES; list, min 160 max 260 epx; rows: file name (icon Document), URL line (icon Video), recording title (its type icon), each with a remove button "Remove %@" | SELECTED SOURCES; empty: "Add files, YouTube URLs, or existing recordings." | ВИБРАНІ ДЖЕРЕЛА; «Додайте файли, посилання YouTube або наявні записи.» |
| 8a | After "Add from Recordings": caption RECORDINGS and a checkbox per library row not yet picked | RECORDINGS [no UK string; proposed «ЗАПИСИ»] | |
| 9 | Error line (red) | the service error or the text in 3.4 | |
| 10 | Buttons: **Create and Transcribe** (primary, left, DECISIONS #11), Cancel | Create and Transcribe / Cancel | Створити й транскрибувати / Скасувати |

Win: section captions are upper case in the Mac strings; spec 06 type scale for captions applies. The file picker: `FileOpenPicker` (unpackaged: initialize with the main window handle), multi-select, title "Select Audio or Video Files to Transcribe" / «Виберіть аудіо- чи відеофайли для транскрипції», commit button "Transcribe" / «Транскрибувати» [unverified: `FileOpenPicker` has no title; if not settable use `IFileOpenDialog` through CsWin32]. Filter: `.mp3 .m4a .aac .wav .aif .aiff .flac .ogg .oga .opus .wma .mp4 .m4v .mov .mkv .webm .avi .wmv .3gp`, plus "All files".

### 3.2 Create

**Create and Transcribe** is enabled when there is at least one source, and: URLs present → rights checked and a session picked (7.4), and files or URLs present → an engine is selected (3.3).

On press (`createBatch`):

1. `YouTubeRemoteMediaSource.normalizeBatch(urlText)` (7.1). The first bad line throws; its message goes to the error line and nothing is created.
2. If there are URLs: save `selectedBrowserSessionID` and set `remoteMediaRightsAcknowledged = true`.
3. `beginBatch(files, remoteSources, name, description, existingRecordingIDs (library order), engine snapshot)`.
4. Refused → error line = `batchError` or "Another transcription batch is active. Finish or retry it before creating a new batch." [no UK string; proposed «Інший пакет транскрипцій уже активний. Заверши або повтори його, перш ніж створювати новий.»].
5. Accepted → the detail column shows the batch inspector of `lastCreatedBatchID`. If that id is missing: "The transcription batch was created but could not be opened." [no UK string; proposed «Пакет транскрипцій створено, але не вдалося його відкрити.»].

### 3.3 Engine section (Mac PR #128)

- Options: Parakeet V3 when shipped and downloaded (Q20), then each downloaded Whisper model in catalog order. No Apple Speech. No cloud (Q90).
- Selected: the user's pick for this batch, else the option that matches the Files engine in Modes (`sttJobDefault.file`), else the first option. The pick never writes settings.
- Under the picker: link "Download more models…" / «Завантажити інші моделі…» (opens Engines → Local models), and the caption "Audio stays on this PC. The default is in Settings › Modes." [Win text; Mac "...on this Mac..."; UK «Аудіо лишається на цьому ПК. Типовий рушій — у Налаштуваннях › Режими.»].
- No option: a box with "No transcription model on this PC yet." [Win text; UK «На цьому ПК ще немає моделі для транскрипції.»], a button "Download %@, %@" / «Завантажити %@, %@» (model name, size in decimal units) for Parakeet if supported, else the recommended Whisper model (large-v3-turbo), and link "Other models…" / «Інші моделі…». While it downloads: a progress bar and "Downloading %@… You can create the batch when it finishes." / «Завантажується %@… Пакет можна створити, коли завантаження завершиться.». A finished download appears in the picker at once.

### 3.4 Acceptance

- Two files, no name → batch "Batch — Dec 7, 2026, 10:00" (en-US) is created and selected; the list shows it under Batches.
- URL box with `https://youtube.com/playlist?list=x` → error "YouTube playlists are not supported. Add individual video URLs instead." and no batch.
- Rights unchecked with a URL → button disabled.
- No local model → the box offers the download; after it finishes the button enables without reopening.

---

## 4. Batch service (`FileTranscriptionBatchService`)

Mac: `Core/Services/FileTranscriptionBatchService.swift` (76 tests in `FileTranscriptionBatchServiceTests`, plus PR #128 tests). Win: `Diduny.Win.Core/Batches/FileTranscriptionBatchService.cs`, one instance, all state changes on one thread (the UI dispatcher, as the Mac `@MainActor`). Port the logic 1:1; the list below is what it does.

### 4.1 One batch at a time

- Only one batch is current (`currentBatchID`). `beginBatch` is refused while processing, or while another batch is current with unfinished items.
- `beginBatch(files, remoteSources, name, description, existingRecordingIDs, settings?)`:
  1. Refuse when there is nothing.
  2. Clear `batchError`.
  3. URLs present: refuse without rights ("Confirm that you own this content or have permission to transcribe it." [no UK string; proposed «Підтверди, що ти володієш цим вмістом або маєш дозвіл на його транскрипцію.»]) or without a session (7.4; Mac "Select a browser session to transcribe YouTube URLs." [no UK string]; Win: see Q96).
  4. Reset a finished batch (all items terminal): clear items, snapshot, sound flag, current id.
  5. Files or URLs present: run the transcriber preflight (6.2) **before** the batch exists (#128: a refused batch must not stay open and block new ones).
  6. Create the batch in storage with `existingRecordingIDs`; set `currentBatchID`, `lastCreatedBatchID`.
  7. Add files (4.3), add URLs (4.3), start (4.4), finalize when already finished (4.6).
- `append(to batch, ...)`: same rights checks. If that batch is current: add ids to storage, add work, start. If none is current: reopen the stored batch, add ids, load its work items, add work, start. Another current batch → refused, inspector shows "Another transcription batch is active. Finish it before updating this batch." / «Інший пакет транскрипцій уже активний. Завершіть його, перш ніж оновлювати цей пакет.»
- `resume(batch, retrying ids)`: only when not processing, no other current batch, and the batch has work items. Reopen it; load items; `authorizationPaused` items lose `remoteMetadata`; every non-terminal or paused item becomes `failed`; then `retry(ids ∩ retryable)`.

### 4.2 Per-item states

```
queued → (file)    preparing → processing → completed | failed | cancelled
queued → (YouTube) checkingLink → checkingDuplicate → [duplicate]
                   → retrievingCaptions → downloading → preparing → processing
                   → completed | partialResult | failed | cancelled | authorizationPaused
```

`uploading`, `finalizing` and server `progress` come only from the cloud branch (Q90). Local engines report `processing` with the engine's progress when it gives one.

### 4.3 Adding work and duplicates

- Files: standardized full path; skip a path already in the batch or twice in the input. A completed library row of type `fileTranscription` with the same `sourceFileName` (case-insensitive) and `sourceFileSizeBytes`, no trim on the row or on its last version, status `transcribed`/`translated` and non-empty text → item `duplicate` with that row's id, duration and text; the row id joins the batch at once. No size known → never a duplicate.
- YouTube: skip a `mediaID` already in the batch or repeated. A library row with the same provider and `mediaID` (full source) that has text or captions:
  - text and captions → `duplicate`, nothing to do;
  - text only → `queued` with `captionsOnly`;
  - captions only and its audio file exists → `queued` with `transcriptOnly`;
  - else not reusable (normal work).
- After metadata (7.5) a second check (`RemoteRecordingDuplicateMatcher`): same provider and `mediaID`, or, for an older row with no `remoteSource`, the same title (extension, case, diacritics and repeated spaces ignored) and a duration within 2 s. A match without `remoteSource` gets it written.

### 4.4 Scheduler and limits (port the constants)

| Limit | Value |
|---|---|
| Local transcriptions at once | 1 (`localTranscriptionPermits`) |
| Items in work at once | 1 for files only; 3 when the batch has YouTube work (download and captions overlap with the one transcription) |
| YouTube metadata checks at once | 3 |
| YouTube downloads or caption fetches at once | 2 |
| Cloud transcriptions at once | 3 (only if Q90 = cloud) |

- `startIfNeeded`: nothing queued or a task running → no-op. Snapshot the engine settings once per batch (`activeSettingsSnapshot`; a retry uses the same snapshot). YouTube work: refuse with the runtime error when the extractor cannot run (7.3). Preflight error → `batchError`, nothing starts.
- While processing: keep the PC awake (`Native/Shell/KeepAwake`, as Mac `idleSystemSleepDisabled`). Released when processing ends.
- Before taking queued YouTube items without metadata, run the metadata preflight for all of them (7.5). An item that needs browser recovery pauses the whole batch (7.8).
- A failed item never stops the others.
- End of a run: when every item is terminal and the run was not cancelled, play the completion sound once per batch if "Play a sound when done" is on; if items were queued meanwhile, start again; finalize (4.6).

### 4.5 One file item (`processLocal`)

1. Mark started (`startedAt`, clear finish, progress, error).
2. Row exists and its audio file exists → use it, mark the row `processing`. Else `preparing`: prepare the file (section 5), set duration, save a new `fileTranscription` row (`sourceFileName`, `sourceFileSizeBytes`), record its id on the item and in the batch, mark it `processing`.
3. Trim (when P6 is in): cut the audio to the row's `trimRange`; the cut copy is temporary.
4. `processing`; transcribe with the snapshot engine (6.1).
5. Row: `completeTranscription(status transcribed, text, segments, provenance {provider: "local"}, kind local, provider "local", engine label)`. Item: `completed`, progress 1, text.
6. Cancel → row `unprocessed`, item `cancelled`, no message. Other error → row `failed` with the message, item `failed` with the message.
7. Always delete the temporary WAV and the cut copy.

Engine label (analytics only, never shown): Mac `engineLabel` = the on-device engine id, or `local-whisper:<model>`. Windows: `parakeet-v3` or `local-whisper:<model>` (`MeetingEngineIds` constants).

### 4.6 Persistence of a running batch

- Every status change saves the work items (`replaceWorkItems`). A new row id is added to the batch at once.
- Finalize when nothing runs and all items are terminal: save items, set `recordingIDs` = the initial ids + every item's row id, close the batch, clear the current id.
- Save failures set `batchError`: "Could not create the transcription batch.", "Could not update the transcription batch.", "Could not reopen the transcription batch.", "Could not save the transcription batch.", "Could not finish saving the transcription batch." [no UK strings; proposed «Не вдалося створити / оновити / знову відкрити / зберегти / завершити збереження пакета транскрипцій.» as five strings].
- After an app restart nothing resumes by itself (Mac parity). The stored batch shows its items; non-terminal items read as interrupted and **Retry Failed Items** resumes them (4.1 `resume`).

### 4.7 Retry and stop

- `retry(ids)`: only `failed`, `partialResult`, `cancelled`, `authorizationPaused`. A caption-only retry (status `partialResult` or work `captionsOnly`, text present, caption error present) keeps the text and sets `captionsOnly`; any other retry clears the text. Reset error, progress, bytes, start and finish; `queued`; start.
- `retryFailed`: `failed` and `partialResult` items.
- `retryAuthorization`: paused items → `queued`, metadata cleared, error cleared; start.
- `cancelAll` ("Stop Batch"): every non-terminal item → `cancelled` with a finish time; cancel the run; kill running yt-dlp processes (7.6) and engine work through the cancellation token.

### 4.8 Acceptance (port the tests)

- Ported `FileTranscriptionBatchServiceTests`: every test except the Mac-only ones (`test_browserDataIsBlocked…`, `test_jsRuntimeRunsWithoutFileWritesOrChildProcesses` is replaced by the Windows sandbox test in 7.6, `test_examplePublicURLsRetrieveAudio…` becomes a manual network test, Apple Speech fallbacks dropped). The PR lists the count and each drop.
- `test_beginBatchRejectsOverlapWhileFirstBatchIsPreflightBlocked` and the #128 tests: a refused preflight leaves no open batch.
- Ported `TranscriptionBatchStorageTests` (29).

---

## 5. Media preparation (`ImportedMediaAudioPreparer`)

Mac: `Core/Services/ImportedMediaAudioPreparer.swift` (6 tests): AVFoundation reads the first audio track, sums the real decoded sample durations (a live recorder can write a container timeline much longer than the audio), refuses over 300 minutes, exports an AAC `.m4a` to the temp folder.

Win: `Diduny.Win.Native/Media/ImportedMediaDecoder.cs` (Media Foundation) behind `IImportedMediaPreparer` (contract, 17.3), and `Diduny.Win.Core/Batches/ImportedMediaRules.cs` (limits, validation, error mapping; pure, tested on all OS).

### 5.1 Output

A temporary 16 kHz mono 16-bit WAV in `%TEMP%\Diduny\import-<uuid>.wav` and its duration. The library keeps the row's audio as `Recordings\<uuid>.flac` made from that WAV with `FlacWriter.EncodeWav` (Q98: the Mac keeps AAC at source quality). The engine (`IBatchTranscriber`) reads the WAV. Retry of a stored row decodes the row's FLAC through the same decoder.

### 5.2 Decode

1. `MFStartup` once (`MF_VERSION`). Failure, or `mfplat.dll` missing (Windows N without the Media Feature Pack) → `MediaFoundationMissing` (Q97).
2. `MFCreateSourceReaderFromURL(path)`, attribute `MF_SOURCE_READER_ENABLE_AUDIO_PROCESSING = TRUE`. Select only `MF_SOURCE_READER_FIRST_AUDIO_STREAM`. No audio stream → `NoAudioTrack`.
3. Set the output type to `MFAudioFormat_Float` at the native rate and channel count. Feed samples to `Core/Audio/Mono16kResampler` (downmix and resample exist) and write s16 to the WAV with `Pcm16WavWriter`.
4. Count output frames; duration = frames / 16000. Stop and fail with `DurationLimitExceeded` as soon as it passes 300 minutes (`maximumDurationSeconds = 300 * 60`). After the end: duration not finite or 0 → `InvalidDuration`.
5. Check the cancellation token between samples. On cancel or error delete the WAV.
6. MF cannot open the file (`MF_E_UNSUPPORTED_BYTESTREAM_TYPE`, `MF_E_TOPO_CODEC_NOT_FOUND`, `MF_E_INVALIDMEDIATYPE`) → try the managed readers (5.3) by file signature, else `UnsupportedFormat`.
7. Run on a worker thread (MTA). Never on the UI thread.

### 5.3 Formats

| Format | Path | Notes |
|---|---|---|
| WAV PCM / float, MP3, AAC (`.m4a`, `.mp4`, `.mov`, ADTS), WMA/WMV/ASF, FLAC, ALAC, 3GP | Media Foundation | Windows 10 and 11, not N without the pack |
| MKV, WebM (Opus or Vorbis audio) | Media Foundation when the system has the decoders | [unverified per Windows image: "Web Media Extensions" is preinstalled on most Windows 11 images] |
| Ogg Vorbis, Ogg Opus (`.ogg`, `.oga`, `.opus`) | Managed fallback: NVorbis (MIT) and Concentus + Concentus.Oggfile (BSD-3) | The 00-plan exit check includes `.ogg` |
| AIFF PCM (`.aif`, `.aiff`) | Own 60-line big-endian PCM reader | AIFC compressed → `UnsupportedFormat` |
| Anything else | `UnsupportedFormat` | No FFmpeg (Q97) |

YouTube audio is `m4a` (AAC) by the format choice in 7.5, so it needs only Media Foundation.

### 5.4 Errors (strings)

| Failure | EN | UK |
|---|---|---|
| `NoAudioTrack` | The selected file does not contain an audio track. | Вибраний файл не містить звукової доріжки. |
| `InvalidDuration` | The selected file has an invalid duration. | Вибраний файл має некоректну тривалість. |
| `DurationLimitExceeded` | The selected file is longer than the %d-minute transcription limit. | Вибраний файл перевищує ліміт транскрипції у %d хв. |
| `UnsupportedFormat` [Win text; Mac "Could not extract audio: %@" with the system message] | Could not extract audio: this file format is not supported. | Не вдалося видобути аудіо: цей формат файлу не підтримується. [no UK string] |
| `MediaFoundationMissing` [new] | Windows media features are missing on this PC. Install the Media Feature Pack, then try again. | На цьому ПК бракує медіакомпонентів Windows. Встанови Media Feature Pack і спробуй ще раз. [no UK string] |
| `ExtractionFailed` | Could not extract audio: %@ (Win: the HRESULT in hex only, never system text, which can hold the path) | Не вдалося видобути аудіо: %@ |

### 5.5 Acceptance

- Ported `ImportedMediaAudioPreparerTests` (6) on fixtures in `tests/assets/media/` (short wav, mp3, m4a, mp4 with audio, mp4 with no audio, ogg vorbis, ogg opus, aiff, a truncated file).
- A 3-minute mp4 whose container claims 6 hours → duration within 1 s of 3 minutes.
- A file of 301 minutes (generated silence) → `DurationLimitExceeded` before it is fully decoded.
- Cancel during a long decode → no WAV left in `%TEMP%\Diduny\`.

---

## 6. Engines for files

### 6.1 Routing (Q90 default: on this PC only)

Port `FileTranscriptionSettingsSnapshot.resolve` and `availableOptions` / `defaultOption` / `snapshot(for:)` (#128):

- Stored Files engine (`sttJobDefault.file`, P5 key format) on this PC (Whisper, Parakeet) → kept. Stored cloud engine (Diduny Cloud, ElevenLabs) → replaced by Whisper with the selected model.
- `EffectiveEngineResolver.resolve(job: File)` gives the engine or its fallback. Fallback order on the Mac: Parakeet V3 → large-v3-turbo → the selected Whisper model → Apple Speech → none. Windows: Parakeet (if shipped) → large-v3-turbo → selected model → none.
- None → `unavailableMessage` "No on-device engine is ready for files. Download Parakeet V3 or a Whisper model in Settings › Local models." Win: when Parakeet is not shipped, drop "Parakeet V3 or " [Win text]; path "Settings › Engines › Local models" [Win text]. UK «Жоден локальний рушій не готовий для файлів. Завантаж Parakeet V3 або модель Whisper у Налаштуваннях › Локальні моделі.» (same edits).
- Transcription: `ITranscriptionEngines.Batch(choice).TranscribeAsync(wavPath, EngineRequest(language from the user hints as the Mac `OnDeviceLanguage.engineArgument`, TranslateToEnglish false, Prompt = P5 vocabulary prompt), progress, ct)`.
- Default Files engine on a new install: Parakeet when shipped, else large-v3-turbo (the "Files P9" row of spec 10 §8.4 is decided here).

### 6.2 Preflight (`LiveFileTranscriptionBatchTranscriber.preflightError`)

Order, as on the Mac:

1. `unavailableMessage` set → that message.
2. Engine is Parakeet → not ready → "On-device engine not ready" message of P5 (`OnDeviceEngines.notReadyMessage`).
3. No stored session → "Sign in to use Diduny transcription." / «Увійдіть, щоб користуватися транскрипцією Diduny.» (Mac asks for sign-in also for local Whisper files; Q100).
4. Whisper model not downloaded → "Download a local Whisper model in Settings to transcribe files and YouTube." / «Завантажте локальну модель Whisper у налаштуваннях для транскрипції файлів і YouTube.»

### 6.3 Acceptance

Port the routing tests: `test_importedMediaSettingsAlwaysUseLocalProvider`, `test_filesDefaultToParakeetV3OnANewInstall` (only if Parakeet ships), `test_filesFallBackToLargeV3TurboWhenParakeetIsNotDownloaded`, `test_filesFallBackToSelectedWhisperModelWhenTurboIsAbsent`, `test_filesRefuseWhenNothingOnThisMacCanRun`, `test_storedCloudEnginesRunWhisperForFiles`, `test_storedOnDeviceFilesEngineIsKept`, `test_localBatchProcessesOneFileAtATime`, `test_resumedLocalBatchMarksTranscriptAsLocal`.

---

## 7. YouTube URLs

Mac: `Core/Services/RemoteMediaService.swift`, `Features/Transcription/BatchTranscriptionProgressViews.swift`, `scripts/prepare-remote-media-runtime.sh`.

### 7.1 URL rules (`YouTubeRemoteMediaSource`, port 1:1)

- Scheme must be `https`. Hosts: `youtu.be`, `www.youtu.be` (id = first path part); `youtube.com`, `www.youtube.com`, `m.youtube.com`, `music.youtube.com` with `/watch?v=` or an empty path with `v=`, or `/shorts/<id>`, `/embed/<id>`, `/live/<id>`. `/playlist` → playlist error. Other host → provider error.
- Id: exactly 11 characters of letters, digits, `_`, `-`.
- Canonical URL: `https://www.youtube.com/watch?v=<id>`.
- `normalizeBatch` (composer): split on any whitespace; throws on the first bad value; drops repeats silently.
- `validateBatch` (inspector, 8.3): one URL per line; counts valid, duplicates (also against the batch's own and member ids) and invalid lines.

| Error | EN | UK |
|---|---|---|
| malformed | Enter a valid HTTPS YouTube URL. | Введіть коректне HTTPS-посилання YouTube. |
| other provider | Only YouTube URLs are supported. | Підтримуються лише посилання YouTube. |
| playlist | YouTube playlists are not supported. Add individual video URLs instead. | Списки відтворення YouTube не підтримуються. Додайте посилання на окремі відео. |
| no video id | This YouTube URL does not identify a supported video. | Це посилання YouTube не вказує на підтримуване відео. |

### 7.2 Rights step

Settings key `remoteMediaRightsAcknowledged` (bool, default false; spec 08 §9 "not in v1" list moves to P9). The composer and the inspector's URL editor show the checkbox while it is false; it is set to true when a batch with URLs is created or URLs are added. No other place clears it.

### 7.3 The yt-dlp runtime on Windows (Q92-Q95, Q104)

Mac: yt-dlp (`yt-dlp_macos`, version and SHA-256 pinned in the build script) and QuickJS-NG `qjs` (pinned, both arches) are bundled in the app, signed, and updated **only with app releases**. QuickJS runs under `sandbox-exec` (no file writes, no child processes, no network, no reads under `/Users`, `/Volumes`).

Win (defaults):

- **Not in the installer.** Downloaded on the first YouTube use (Q92) into a fixed folder `%LOCALAPPDATA%\Diduny\tools\remote-media\<ytdlpVersion>-qjs-<qjsVersion>\` shared by all channels (Q104), like the Whisper models.
- **What:** the yt-dlp Windows build for the CPU (x64 or arm64) and QuickJS-NG for Windows (Q94), plus their licence files. Prefer the yt-dlp one-folder zip over the one-file exe: no self-extraction into `%TEMP%` at each start, faster start, fewer antivirus hits [unverified: asset names `yt-dlp_win.zip` / `yt-dlp_win_arm64.zip`, and a QuickJS-NG arm64 Windows build].
- **Hash check:** each file is downloaded to `.partial`, hashed with SHA-256 while written (as the Whisper models, spec 10 §9.4), checked against the manifest, then moved. Mismatch → deleted, error. The zip is unpacked into a new folder, then renamed into place (no half-installed folder).
- **Own update channel (Q93):** a manifest `remote-media-runtime.json` on the repo's `gh-pages` branch under `windows/`:

  ```json
  { "schema": 1,
    "ytdlp": { "version": "2026.10.26",
               "x64":   { "url": "https://github.com/yt-dlp/yt-dlp/releases/download/...", "sha256": "..." },
               "arm64": { "url": "...", "sha256": "..." },
               "licenses": [ { "name": "LICENSE", "url": "...", "sha256": "..." } ] },
    "qjs":   { "version": "0.18.0", "x64": { ... }, "arm64": { ... }, "licenses": [ ... ] } }
  ```

  The app reads it at a batch start with YouTube work when the last read is older than 24 hours, and at once after an `ExtractorOutdated` failure (then retries that item once with the new runtime). The app has a compiled-in pin (version + hashes) used when the manifest cannot be read; a manifest version lower than the pin is ignored. Older runtime folders are deleted after a new one passes its smoke check (`--version`, `qjs -e "print(6*7)"` = 42).
  A CI workflow `.github/workflows/remote-media-runtime.yml` (weekly and manual) looks for a new yt-dlp release, downloads it, computes the hashes, runs a smoke test on a public test video on a Windows runner, and opens a PR that changes the manifest. Roman merges it; no app release is needed.
- **Signing (DECISIONS #3):** Diduny does not sign third-party files it does not ship. Files fetched with `HttpClient` get no Mark of the Web, so SmartScreen does not prompt [unverified for Smart App Control on Windows 11, which can still block unsigned or unknown exes: test it; if it blocks, Q92 option B applies].
- **Sandbox (Q95):** yt-dlp runs in a Job object (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`, `JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION`, `JOB_OBJECT_LIMIT_ACTIVE_PROCESS` = 4) at **low integrity** (duplicate the process token, set `TokenIntegrityLevel` to `S-1-16-4096`, `CreateProcessAsUser`; allowed for a restricted copy of the caller's token). A low-integrity process can read the user's files but cannot write outside low-labelled folders, so the work folder gets a low label (`SetNamedSecurityInfo` with a `S:(ML;OICI;NW;;;LW)` SACL). QuickJS is a child of yt-dlp and inherits the job and the integrity level. Unlike the Mac, this does not block network or reads [accept, or AppContainer in Q95]. Environment: only `SystemRoot`, `TEMP` = `TMP` = the work folder, `PYTHONUTF8=1`, `PATH=%SystemRoot%\System32`. Window: `CREATE_NO_WINDOW`. Arguments through `ProcessStartInfo.ArgumentList`-style quoting, never a shell.
- Missing or broken runtime and the download failed → `RuntimeUnavailable`, Win text "Diduny could not download the YouTube tools. Check your connection and try again." [no UK string; proposed «Diduny не вдалося завантажити інструменти для YouTube. Перевір з'єднання й спробуй ще раз.»] (Mac: "Remote media support is unavailable in this Diduny build. Update Diduny and try again.").
- First use shows under the URL box: "Diduny downloads the YouTube tools (about %@) the first time." [new, no UK string; proposed «Першого разу Diduny завантажить інструменти для YouTube (близько %@).»]. While they download, the items show "Checking link…".

### 7.4 Browser sessions on Windows (Q96)

Mac: `BrowserKind` brave, chrome, edge, firefox, safari, zen; profiles from Chromium `Local State` → `profile.info_cache` (folder must exist; `Default` first, then natural order) and from Firefox/Zen `profiles.ini` (`Path`, `IsRelative`, `Name`); a browser with no profiles gives one session without a profile. `selectionID` = `"<browser>|<profileID or empty>"`; settings `selectedBrowserSessionID`, legacy `selectedChromeProfileID` (read only). yt-dlp argument `--cookies-from-browser <browser>[:<profile>]` (Zen uses `firefox`).

Win:

| Browser | Installed when | Profile list | yt-dlp cookies on Windows |
|---|---|---|---|
| Google Chrome | `App Paths\chrome.exe` (HKCU or HKLM) | `%LOCALAPPDATA%\Google\Chrome\User Data\Local State` | Fails since Chrome 127 app-bound encryption [unverified per version]; falls back to public access (7.7) |
| Microsoft Edge | `App Paths\msedge.exe` | `%LOCALAPPDATA%\Microsoft\Edge\User Data\Local State` | [unverified]; same fallback |
| Brave | `App Paths\brave.exe` | `%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data\Local State` | [unverified]; same fallback |
| Firefox | `App Paths\firefox.exe` | `%APPDATA%\Mozilla\Firefox\profiles.ini` | Works |
| Zen | `App Paths\zen.exe` [unverified] | `%APPDATA%\zen\profiles.ini` [unverified] | Works (as Firefox) |

- Q96 default: the picker lists a first option "No browser (public videos only)" [new; proposed UK «Без браузера (лише публічні відео)»], selected when no Firefox-family session exists. With it, yt-dlp runs without `--cookies-from-browser`. A batch with URLs then needs only the rights step. Sign-in-only videos fail with `AuthorizationRequired` and the recovery box (7.8) asks to pick a browser.
- `openYouTube`: start the browser exe with the Mac arguments (`--profile-directory=<id> --new-window <url>` for Chromium; `--no-remote --profile <path> --new-tab <url>` for Firefox/Zen). Firefox or Zen running with a profile requested → "Close Firefox or Zen before opening a specific profile, then try Open YouTube again." [no UK string]. Browser gone → "This browser is no longer available. Select another browser profile." [no UK string]. "No browser" → the system default browser opens the URL.
- Display name: `"<Browser> — <profile name>"`, browser names "Brave", "Google Chrome", "Microsoft Edge", "Firefox", "Zen".

### 7.5 Metadata, format and captions (port `RemoteMediaMetadata.decodeYTDLPJSON`)

- Common arguments: `--no-config --no-playlist --no-warnings --js-runtimes quickjs:<qjs.exe path> [--cookies-from-browser <arg>]`.
- Metadata: `--skip-download --dump-single-json <url>`. Decode: `id` must equal the requested id (else `SourceIdentityMismatch`); `is_live` true → `UnsupportedLiveStream`; `availability` `premium_only`/`subscriber_only` or any format with `has_drm` → `UnsupportedDrm`; `duration` must be finite and > 0; audio format: `acodec` set and not `none`, `vcodec` null or `none`, `ext` in `m4a`, `mp4`, `mp3`, no DRM, highest `abr` (else `tbr`) → `audioFormatID`; none → `NoAudioOnlyStream`. Estimated bytes `filesize` or `filesize_approx`. Metadata source: title, `uploader` as channel, description.
- Then `ImportedMediaRules.validate(duration)` (300 minutes). Fail → item `failed` with the preparer message.
- Caption choice: authored tracks first, else automatic; a track matches when its language equals `original_language` or starts with it plus `-`; no `original_language` → no caption. Skip `live_chat`; prefer the `vtt` entry.
- Captions: `--skip-download --write-subs|--write-auto-subs --sub-langs <lang> --sub-format vtt --output <dir>\caption.%(ext)s <url>`; parse the first `.vtt` with `WebVTTTranscriptParser` (drop empty, `WEBVTT`, `-->` lines, cue numbers, `NOTE`, `STYLE`; strip `<...>`; decode `&amp; &lt; &gt;`; drop a line equal to the previous one; join with `\n`). Empty → no caption. Artifact `{text, languageCode, provenance youtubeAuthored|youtubeAutomatic}`.
- Download: free space at the temp root must exceed max(estimate, 100 MB) (`DriveInfo`), else `InsufficientDiskSpace`. `--newline --progress --progress-template "download:diduny-progress:%(progress.downloaded_bytes)s:%(progress.total_bytes)s:%(progress.total_bytes_estimate)s" --format <id> --output <dir>\source.%(ext)s <url>`. Progress lines parse into bytes and total (total, else estimate). The audio file is the one file in the folder not ending in `json`, `vtt`, `part`, `ytdl`. Folders: `%TEMP%\Diduny\youtube-audio-<uuid>\`, `youtube-caption-<uuid>\`, `extractor-<uuid>\` (the yt-dlp work folder, deleted after each run).

### 7.6 One YouTube item (`processRemote`, port 1:1)

1. Captions-only work with metadata → fetch the caption (download permit), write it on the row, item `completed`; caption error (not a browser one) → `partialResult` with "Source captions could not be retrieved." / «Не вдалося отримати вихідні субтитри.».
2. No stored audio: metadata if missing (`checkingLink`), duration check, `checkingDuplicate` (4.3 second check; reuse ends here). Use the checkpoint `downloadedAudioURL` when the file still exists. Else, inside one download permit: captions first unless `transcriptOnly` (`retrievingCaptions`; a non-browser failure only sets `captionErrorMessage`), then `downloading` with progress. Save the checkpoint; `preparing`; section 5; save the row (`sourceFileName` = video title, `remoteSource`, caption artifacts); `processing`.
3. Trim and transcribe as 4.5.
4. Done: `completed`, or `partialResult` when the caption attempt failed (error = caption message).
5. Browser-recovery error anywhere → pause the batch (7.8). Cancel → row `unprocessed`, item `cancelled` (unless paused). Other error → row `failed`; item `failed`, or `partialResult` when it has captions.
6. Cleanup: the downloaded folder is deleted once a row exists; the prepared WAV and cut copy always.

Process runner (`Diduny.Win.Native/RemoteMedia/SandboxedProcess.cs`): read stdout and stderr on two tasks in 64 KB chunks, feed progress lines from both, wait for exit; cancel → `TerminateJobObject`. Exit code ≠ 0 → classify stderr (7.7). Never log stdout or stderr (they hold titles and URLs); log exit code and the failure category only.

### 7.7 Failure classes (`classifyFailure`, `isBrowserCookieDatabaseFailure`, port 1:1)

Lower-cased stderr:

1. Cookie database failure (`no such table: meta`, `no such table: cookies`, `could not copy chrome cookie database`, `failed to load cookies`, `could not find` + `cookies database`, or `cookie` + one of `failed to decrypt`, `permission denied`, `operation not permitted`, `database is locked`) and the call used a browser → run once more without `--cookies-from-browser` (public access). If that one needs browser recovery → `BrowserCookiesUnavailable`.
2. `private video`, `video unavailable`, `not available in your country`, `has been removed` → `SourceUnavailable`.
3. Cookie failure → `BrowserCookiesUnavailable`. `not a bot` or `confirm you’re not` → `BotVerificationRequired`. `sign in` or `login required` → `AuthorizationRequired`. `unsupported url`, or `extractor` + `update` → `ExtractorOutdated`. Else `AcquisitionFailed`.

Browser recovery is needed for `AuthorizationRequired`, `BrowserCookiesUnavailable`, `BotVerificationRequired`.

| Class | EN | UK |
|---|---|---|
| MalformedMetadata, SourceIdentityMismatch | Diduny could not verify this YouTube video. | Не вдалося перевірити це відео YouTube. |
| UnsupportedLiveStream | Active YouTube livestreams are not supported. | Поточні прямі трансляції YouTube не підтримуються. |
| UnsupportedDrm | This rental or DRM-protected video is not supported. | Орендовані або захищені DRM відео не підтримуються. |
| NoAudioOnlyStream | Unsupported — no audio-only stream available. | Не підтримується: окремий аудіопотік недоступний. |
| AuthorizationRequired | YouTube requires sign-in. Open the video in the selected browser profile, sign in, then check access. | YouTube вимагає входу. Відкрийте відео у вибраному профілі браузера, увійдіть і перевірте доступ. |
| BrowserCookiesUnavailable | Diduny cannot read this browser profile’s cookies. Choose another profile, or close the browser and check access again. | Diduny не може прочитати cookies цього профілю браузера. Виберіть інший профіль або закрийте браузер і перевірте доступ знову. |
| BotVerificationRequired | YouTube requires a verification check. Open the video in the selected browser profile, complete the check, then check access again. | YouTube вимагає перевірки. Відкрийте відео у вибраному профілі браузера, пройдіть перевірку й повторно перевірте доступ. |
| SourceUnavailable | This video is private, removed, or unavailable in your region. Open YouTube to check whether the selected profile can play it. | Це відео приватне, видалене або недоступне у вашому регіоні. Відкрийте YouTube і перевірте, чи відтворюється воно у вибраному профілі. |
| ExtractorOutdated | YouTube compatibility requires a Diduny update. (Win: shown only after the runtime update in 7.3 found nothing newer) | Для сумісності з YouTube потрібно оновити Diduny. |
| InsufficientDiskSpace | There is not enough free disk space to prepare this audio. | Недостатньо вільного місця для підготовки аудіо. |
| AcquisitionFailed | Diduny could not retrieve audio from this video. | Не вдалося отримати аудіо з цього відео. |

### 7.8 Authorization pause and recovery

- Pause (`pauseForAuthorization`): `batchError` = the message; every non-terminal YouTube item → `authorizationPaused` keeping its own message; save; cancel the run.
- Recovery box under a YouTube item that is `authorizationPaused`, `failed` or `partialResult` (`BatchTranscriptionStatusView.browserRecovery`): label "Browser and profile" / «Браузер і профіль»; session picker (changing it saves `selectedBrowserSessionID`; disabled while processing); buttons **Open YouTube** / «Відкрити YouTube», **Check access** / «Перевірити доступ» (paused item of the running batch → `retryAuthorization`, else retry this item), refresh icon "Refresh browser profiles" / «Оновити профілі браузерів». No browser at all → "No supported browser was found. Install or open a browser, then refresh the list." / «Підтримуваних браузерів не знайдено. Встановіть або відкрийте браузер, а потім оновіть список.». The macOS "Full Disk Access" line and button are dropped.

### 7.9 Acceptance

- Ported URL, caption choice, metadata decoder, WebVTT, failure classification, session discovery (with Windows paths in temp folders), session selection, launch arguments, runtime arguments, public fallback, duplicate matcher, authorization pause and resume, acquisition limit tests. The PR lists drops.
- Sandbox test (replaces `test_jsRuntimeRunsWithoutFileWritesOrChildProcesses`): a script run through the job tries to write `%USERPROFILE%\Desktop\x.txt` and to start `cmd.exe` → both fail; the work folder write succeeds.
- Manifest tests: hash mismatch deletes the partial and keeps the old runtime; a lower manifest version than the pin is ignored; `ExtractorOutdated` triggers one manifest read and one retry.
- Manual: a public video with captions → row with captions and transcript; an age-restricted video with "No browser" → `AuthorizationRequired` and the recovery box; with a signed-in Firefox profile → transcribed.

---

## 8. Batch inspector

Mac: `TranscriptionBatchInspectorView` and `BatchTranscriptionStatusView`. Win: `Diduny.Win/Main/Pages/Batches/BatchInspectorView` in the Recordings detail column.

### 8.1 Layout

1. Header: caption "Batch" / «Пакет», the batch name; **Close** / «Закрити».
2. DETAILS / ДЕТАЛІ: "Batch title" / «Назва пакета», "Description" / «Опис», **Save Details** / «Зберегти деталі» (empty title → default name; save error → alert with OK).
3. ATTACHED RECORDINGS / ДОДАНІ ЗАПИСИ with toolbar: Stop Batch (stop icon, only while this batch processes) "Stop Batch" / «Зупинити пакет»; Retry (only when `canResume` and retryable items exist) "Retry Failed Items" / «Повторити невдалі елементи»; **Copy All** / «Копіювати все» (tooltip "Copy All Transcriptions" / «Копіювати всі транскрипції»); Add menu (Add / Додати): "Choose Files…" / «Вибрати файли…», "Paste YouTube URLs…" / «Вставити посилання YouTube…», "Add from Recordings…" / «Додати із записів…».
4. Member rows: title, type name, **Copy** / «Копіювати» when it has text, open on click ("Open %@"). A row with a shown work item (not completed, not duplicate) shows the status view (8.2) under it.
5. Work items with no row yet (preparing, failed before a row, YouTube before download): display name and status view.
6. Empty: "No attached recordings" / «Немає доданих записів».
7. **Delete Batch and %d Recordings** / «Видалити пакет і записи (%d)» (destructive) → dialog "Delete Batch and Recordings?" / «Видалити пакет і записи?», primary destructive button left (DECISIONS #11), Cancel. Uses the library delete with batch metadata (13). Failure → "The batch and its recordings were left unchanged." [no UK string].

Copy All text = `TranscriptionBatch.markdown(recordings:)` (port 1:1: `# name`, description, `Created: <ISO 8601>`, per row `## title` with Type, Duration (`m:ss` or `h:mm:ss`), Date, Description, Source URL, then each transcript version `### Cloud|Local|Translation[ · src → dst]` with Processed, Provider, Model and text; an item with no row: `## name`, `Type: File Transcription|YouTube`, `[Transcript unavailable — <error or "Not completed">]`). Copied as a normal copy (spec 03 §1.2), English section words as on the Mac.

### 8.2 Status view per item

Spinner while active; status name (table below); `NN%` when progress is known; a linear bar while active with progress; error text in red (item error, else the service error when the item belongs to the running batch); **Retry** / «Повторити» for `failed`, `cancelled`, `partialResult` file items (YouTube items use the recovery box, 7.8). Colors: paused and partial → warning (orange token), failed → error token, others → secondary.

| Status | EN | UK |
|---|---|---|
| queued | Queued | У черзі |
| checkingLink | Checking link… | Перевірка посилання… |
| checkingDuplicate | Checking duplicate… | Перевірка повторів… |
| retrievingCaptions | Retrieving captions… | Отримання субтитрів… |
| downloading | Downloading audio… | Завантаження аудіо… |
| preparing | Preparing audio… | Підготовка аудіо… |
| uploading | Uploading… | Надсилання… |
| processing | Transcribing… | Транскрибуємо… |
| finalizing | Finishing… | Завершення… |
| completed | Completed | Завершено |
| partialResult | Partial result | Частковий результат |
| duplicate | Transcript reused | Використано наявну транскрипцію |
| authorizationPaused | Authorization paused | Очікування авторизації |
| failed | Failed | Помилка |
| cancelled | Cancelled | Скасовано |

Accessibility names: "Processing %@", "Progress for %@", value "%d percent".

### 8.3 Add sources to an existing batch

- Files: picker → `append`.
- YouTube editor: title "Add YouTube URLs", close "Close YouTube URL editor", note "Paste one video URL per line. Duplicates are ignored." / «Вставте кожне посилання на відео в окремому рядку. Повторні посилання ігноруються.», session picker, rights checkbox, live counts "%d valid" / «Дійсні: %d», "Duplicates: %d" / «Повторів: %d», "%d invalid" / «Недійсні: %d», **Paste** / «Вставити» (clipboard text), **Add URLs (%d)** / «Додати посилання (%d)» (enabled with ≥1 valid, rights and session).
- Recordings picker: title "Add from Recordings", checkboxes of library rows not in the batch, **Add recordings (%d)** / «Додати записи (%d)».

### 8.4 Batches list

Mac: the Recordings list filter "Batches" / «Пакети» shows batch rows (icon stack on an accent tile; name; description or "No description" / «Без опису»; right: "%d recordings" / «Записів: %d» and the status 1.3); search placeholder "Search batches" / «Пошук пакетів» with `TranscriptionBatch.matches` (name, description, member titles, file names, YouTube title, channel, description, URL, type name, transcripts and versions, work item names and errors). A group row opens the group inspector (10), a batch row the batch inspector. Win: in P7's filter menu; Q102 when it is missing.

---

## 9. Recording detail: YouTube source and captions (copy-captions)

Mac: `RecordingDetailView.youtubeSourceSection` and `captionsSection`. Win: two blocks in `Main/Pages/RecordingDetailView.cs`, in the Mac order (source box near the top, captions after the transcript).

- Source box (only with `RemoteSource`): title (2 lines), the canonical URL as a hyperlink (opens the default browser; middle ellipsis), channel name. Box fill and radius tokens of spec 06.
- One caption box per artifact: heading "YouTube Captions · Authored" / «Субтитри YouTube · Авторські» or "YouTube Captions · Automatic" / «Субтитри YouTube · Автоматичні»; buttons **Export…** / «Експортувати…» (save picker, `.txt`, UTF-8, suggested name = row title [unverified: the Mac `exportCaption` file type; check before shipping]) and **Copy Captions** / «Копіювати субтитри» (raw text, normal copy); the text, selectable, max 190 epx high with scroll.
- File rows show `sourceFileName` in the title (`RowTitle_File` exists) and the description field defaults to the YouTube description when the row has none.

Acceptance: a YouTube row with automatic captions → the box shows "YouTube Captions · Automatic"; Copy Captions puts the exact caption text on the clipboard.

---

## 10. Groups (recordings-grouping)

Mac: `TranscriptionBatchStorage` group calls, `Features/RecordingsLibrary/RecordingsGroups.swift` (8 tests in `RecordingsGroupsTests`), `RecordingsLibraryView+Actions.swift`, `RecordingGroupRowView.swift`. A group is a `TranscriptionBatch` with `isRecordingGroup: true` and `isProcessingClosed: true`: grouping only, the rows stay unchanged.

### 10.1 Selection actions (`RecordingsGroupAction.make`, port with tests)

- No selected row in a group → `create`: **Create group** / «Створити групу», enabled with ≥2 selected. Caption "Group: one item on the day. The recordings stay as they are, and you can ungroup at any time." / «Група: один елемент на дні. Записи лишаються як є, розгрупувати можна будь-коли.»
- All in one group → `show`: **Show group** / «Показати групу» and **Ungroup** / «Розгрупувати». Caption "Already in the group “%@”." / «Уже в групі «%@».»
- Some in one group, others in none → `add`: **Add to group** / «Додати до групи». Caption "Some are already in the group “%@”. The others will be added to it." / «Деякі вже в групі «%@». Інші додамо до неї.»
- Rows of two or more groups → disabled Create group. Caption "These recordings are in different groups." / «Ці записи в різних групах.» Groups are never merged.
- The selection inspector also has "%d selected", a **Remove** link per row and **Delete…**.

### 10.2 Operations and undo flash

| Action | Result | Flash (with Undo) |
|---|---|---|
| Create | group named by `RecordingsGroupName.defaultName` (calendar title of a part, else `<type name>, <d MMM>, <HH:mm>` of the first part, current locale); selection ends; group inspector opens with its title focused | "Grouped %d recordings." / «Згруповано записів: %d.»; Undo = ungroup |
| Add | members added (not those in another group) | "Added %d recordings to the group." / «Додано до групи записів: %d.»; Undo removes only what this step added |
| Ungroup | group entry removed; rows unchanged | "Ungrouped. The recordings are kept." / «Розгруповано. Записи лишились.»; Undo = `restoreGroup` |
| Rename (inspector title) | empty keeps the old name | |
| Delete all | rows deleted (13), then the empty group removed | |

Errors: "The group could not be saved." / «Не вдалося зберегти групу.»; "The group could not be removed." [no UK string]; "The recordings were deleted, but the empty group could not be removed." [no UK string].

### 10.3 Group row and group inspector

- Row (`RecordingGroupRowView`): chevron (Show parts / Hide parts), name, "%d parts, %@ in total" / «Частин: %d, разом %@» (effective durations), the total duration, day of the first part; in selection mode a tri-state check ("Select all parts" / "Deselect all parts"). Expanded: the parts indented, titled "Part %d" / «Частина %d». It sits at the time of its first part. Expand animation: spec 06 ease-out 180 ms, none with reduce motion.
- Inspector: title = name (rename in place), subtitle "%d recordings, %@ in total" [unverified UK key; the Mac uses a format string with a duration]; menu: "Ungroup, keep recordings" / «Розгрупувати, записи лишаться», "Delete all %d recordings…" / «Видалити всі записи (%d)…»; parts list "Part %d"; buttons "Transcribe all again" / «Транскрибувати всі знову» (or "Transcribe %d without transcript" / «Транскрибувати без транскрипту: %d» when some have none; queues them on the normal queue) and **Copy all** / «Копіювати все» (each part's text under its time, time order); section "Transcript" with each part "Part %d, <time>" and its text or "Not transcribed yet." / «Ще без транскрипту.»; foot "The recordings stay as they are. Ungroup at any time; nothing is lost." / «Записи лишаються як є. Розгрупувати можна будь-коли, нічого не втрачається.»
- Win: needs list multi-select (`SelectionMode="Extended"`, Ctrl/Shift click) and a selection inspector. If P7 already gave them, reuse; else S3 adds the minimum (0.2).

### 10.4 Acceptance

- Ported `RecordingsGroupsTests` (8) and the group cases of `TranscriptionBatchStorageTests`.
- 00-plan check: select 3 recordings, Create group, then Ungroup → all 3 rows remain with unchanged files and metadata (byte compare of their `recordings_metadata.json` entries before and after).
- Undo after Add removes only the added ids.

---

## 11. Batch from recordings (batch-from-recordings)

Existing rows join a batch as members only: they are **not** transcribed again (Mac `existingRecordingIDs` go straight to `recordingIDs`). They appear in the inspector, in Copy All and in Markdown. A batch with only existing rows is created and closed at once. The composer and the inspector both offer it (3.1 row 4, 8.3).

Acceptance: a batch of 2 existing dictations → closed at once, status Completed when both are transcribed, Copy All holds both texts.

---

## 12. Jobs client and the meeting queue (Q91)

Mac: `Core/Services/AsyncTranscriptionJobService.swift` (tests `AsyncJobWaitTests` 6, `AsyncTranscriptionJobFileUploadTests` 2), `RecordingQueueService.transcribeViaJobs`. Contract: spec 07 §6.3, fixtures `shared/api/jobs.submit.response.json`, `jobs.status.response.json`, `jobs.events.frames.json`.

Win: `Diduny.Win.Core/Net/AsyncTranscriptionJobService.cs`.

- Submit: `POST /api/v1/jobs`, file-backed multipart (`MultipartFormDataFile.Create`, file name and type by extension: flac `audio/flac`, mp3 `audio/mpeg`, wav `audio/wav`, ogg/oga `audio/ogg`, aac `audio/aac`, else `recording.m4a` `audio/mp4`), upload progress, bearer through `AuthService` with refresh-and-retry on 401. Needs a streaming variant of `PerformWithAuthAsync` (today it buffers the whole body). HttpClient timeout 20 minutes per request, 2 hours overall.
- Speech pre-check for files ≤ 25 MB: no speech → empty-transcription error, no upload (the P5 Silero VAD gives `hasSpeech`).
- Wait loop (`waitLoop`, port 1:1 with its 6 tests): SSE first; on a stream error poll `GET /jobs/{id}` up to 3 times (delay `min(attempt, 3)` s); a status answer resets the unreachable count; 10 rounds with no answer → `JobWaitInterrupted.Unreachable`; sleep `min(max(failures,1) × 2, 30)` s between rounds; deadline 2 hours, then one last status read, then `JobWaitInterrupted.TimedOut`. 404/410 → `JobGone`. `completed` with `result` → transcript; `error` → error.
- SSE parser: `event:`/`data:` blocks, `:` keep-alive, status data as a bare word or `{status, progress}` (contract test on `jobs.events.frames.json`).
- Retry rule: a failed job is not resumed; an interrupted one (`JobWaitInterrupted`, network error) keeps its id and resumes.
- Meeting queue: `CloudMeetingTranscriptionQueue` uses the service for `TranscribeDiarize`, writes `QueueJournalEntry` with `CloudJobId` to `processing_queue.json` after submit, and at app start resumes journaled jobs (wait for the same job, never upload again unless the job is gone). Removes the `OPEN-QUESTION` in `MeetingAdapters.cs`.
- Strings: "The transcription server no longer has this job. Transcribe the recording again." / «Сервер транскрипції більше не має цього завдання. Транскрибуйте запис ще раз.»; "The transcription server could not be reached. Try again to pick up the same job." / «Не вдалося зв'язатися із сервером транскрипції. Спробуйте ще раз, щоб продовжити те саме завдання.»; "The transcription is taking too long. Try again to pick up the same job." / «Транскрипція триває задовго. Спробуйте ще раз, щоб продовжити те саме завдання.»

Acceptance: contract tests on the three fixtures pass; kill the app during a 30-minute meeting job → on the next start the row finishes from the same job id (server log shows one upload).

---

## 13. Delete journal, retention and the library

- Library delete (`RecordingsLibraryStorage.DeleteRecordings`): before step 4 write the batch snapshot into `recordings_delete_recovery.json` `batches`; after the library save call `removeRecordingReferences(ids, deferDownloadedArtifactRemoval: true)` and put the returned items' `downloadedAudioURL` paths into the commit's `deferredBatchArtifactPaths`; on failure restore the snapshot. Commit cleanup deletes those paths only when each is inside the temp root (1.4). Recovery at launch restores `batches` from the journal. Remove the two `OPEN-QUESTION` notes (lines 989 and 1038).
- `deleteBatch(batch)`: archive the usage stats of its rows, then the same delete with `TranscriptionBatchStorage.delete`.
- Retention removes rows through the same path, so batches and groups lose the ids.
- Usage stats: `UsageStatRow.isYouTube` already exists; no change.

Acceptance: delete one member of a batch → the batch keeps the others; kill the app between the journal write and the commit → next launch restores both files.

---

## 14. Privacy and logs

- Never log: file names or paths, URLs or video ids, titles, channel names, caption text, yt-dlp output, browser profile names or paths. Log: batch id, item id, counts, statuses, failure class, HRESULT, exit codes, durations, byte counts, engine id.
- Diagnostics export test: run a batch with a file named `secret-name.mp3` and a YouTube URL; the export has neither string.
- The rights flag and the session id are settings, not secrets.

---

## 15. Settings, files and resources

### 15.1 Settings keys (add to spec 08 §9 when accepted)

| Key | Type | Default | Notes |
|---|---|---|---|
| `remoteMediaRightsAcknowledged` | bool | false | 7.2 |
| `selectedBrowserSessionID` | string? | none | `"<browser>|<profile>"`; Windows adds `"none|"` for "No browser" (Q96) |
| `selectedChromeProfileID` | string? | none | read only (Mac legacy) |
| `sttJobDefault.file` | JSON `{providerID, modelID?}` | Parakeet if shipped, else `local-whisper` + `ggml-large-v3-turbo` | P5 format |
| `remoteMediaRuntimeCheckedAt` | ISO date | none | [new, Windows only] last manifest read |

### 15.2 Files

| Path | Owner | Notes |
|---|---|---|
| `<app data>\transcription_batches.json` | `TranscriptionBatchStorage` | per channel |
| `<app data>\Recordings\<uuid>.flac` | library | imported audio (Q98) |
| `%LOCALAPPDATA%\Diduny\tools\remote-media\<versions>\` | `RemoteMediaRuntime` | fixed folder, all channels (Q104) |
| `%TEMP%\Diduny\import-*.wav`, `youtube-audio-*`, `youtube-caption-*`, `extractor-*` | batch service | deleted after use; startup deletes leftovers older than 24 h that no work item points to |
| `.github/workflows/remote-media-runtime.yml`, `gh-pages:windows/remote-media-runtime.json` | CI | 7.3 |

### 15.3 Third-party notices

About → licences lists yt-dlp (Unlicense, plus its THIRD_PARTY_LICENSES), QuickJS-NG (MIT), NVorbis (MIT), Concentus (BSD-3) [unverified: exact licence names at the pinned versions]. The runtime licences are downloaded with the runtime; About links to the local copies when present.

---

## 16. P9 exit checks (replaces the 00-plan list when accepted)

- Drag 10 mixed files (mp4, m4a, wav, ogg, one broken) onto the panel link or the Recordings page → the composer lists 10; Create → 9 rows transcribed with the local engine; the broken one is Failed with Retry; Stop during the run keeps the finished rows, the others Cancelled; Retry Failed Items finishes them.
- Paste 3 YouTube URLs with one duplicate into the inspector's editor → "Duplicates: 1"; after the run one video with captions has the caption box and a transcript, one with no captions has only the transcript.
- A URL already transcribed → "Transcript reused", no download.
- Select 3 recordings, Create group, then Ungroup → all 3 rows remain unchanged.
- Tray "Batch Files and URLs…" and Ctrl+Shift+B in the main window → open the composer.
- First YouTube use on a clean VM → runtime downloaded, hashes checked, no SmartScreen prompt; Smart App Control on → result written down (7.3).
- Windows 11 N without the Media Feature Pack → mp4 gives the Media Feature Pack message; ogg and wav still work.
- Network off with a downloaded model → files transcribe; YouTube items fail with a clear message, files in the same batch finish.
- Logs and diagnostics → no file names, URLs or titles.
- Windows 10 22H2 → the same file batch passes; differences written down.

---

## 17. Shared contract (file shared by S1, S2 and S3)

All three streams add this file **byte-identical**, so the merge is clean. Nobody edits it in the streams; a change after merge is its own PR. Path: `windows/src/Diduny.Win.Core/Batches/BatchContracts.cs`. It uses `RemoteMediaSourceMetadata`, `TranscriptArtifact`, `AudioTrimRange` from `Library/Recording.cs` and `EngineChoice` from P5's `Engines/EngineContracts.cs`.

```csharp
using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Batches;

// Port of: BatchTranscriptionItem.Status (Diduny/Core/Services/FileTranscriptionBatchService.swift)
public enum BatchItemStatus
{
    Queued, CheckingLink, CheckingDuplicate, RetrievingCaptions, Downloading, Preparing, Uploading, Processing,
    Finalizing, Completed, PartialResult, Duplicate, AuthorizationPaused, Failed, Cancelled,
}

// Port of: BatchTranscriptionItem.RemoteArtifactWork
public enum RemoteArtifactWork { All, CaptionsOnly, TranscriptOnly }

// Port of: ImportedMediaIdentity
public sealed record ImportedMediaIdentity(string FileName, long? FileSizeBytes);

// Port of: YouTubeRemoteMediaSource (Diduny/Core/Services/RemoteMediaService.swift)
public sealed record YouTubeRemoteMediaSource(string MediaId, Uri CanonicalUrl)
{
    public const string Provider = "youtube";
}

public enum RemoteCaptionKind { Authored, Automatic }

// Port of: RemoteCaptionTrack
public sealed record RemoteCaptionTrack(string LanguageCode, string DisplayName, RemoteCaptionKind Kind);

// Port of: RemoteMediaMetadata
public sealed record RemoteMediaMetadata(
    RemoteMediaSourceMetadata Source, double DurationSeconds, string AudioFormatId, long? EstimatedAudioBytes,
    RemoteCaptionTrack? PreferredCaption);

// Port of: BatchTranscriptionItem. JSON names and the Swift enum form: spec 14 section 1.
public sealed record BatchTranscriptionItem
{
    public required Guid Id { get; init; }
    public required Uri SourceUrl { get; init; }
    public required ImportedMediaIdentity SourceIdentity { get; init; }
    public YouTubeRemoteMediaSource? RemoteSource { get; init; }
    public RemoteMediaMetadata? RemoteMetadata { get; init; }
    public double? DurationSeconds { get; init; }
    public BatchItemStatus Status { get; init; }
    public string? TranscriptionText { get; init; }
    public Guid? RecordingId { get; init; }
    public string? ErrorMessage { get; init; }
    public double? ProgressFraction { get; init; }
    public long? DownloadedBytes { get; init; }
    public long? TotalDownloadBytes { get; init; }
    public IReadOnlyList<TranscriptArtifact> SourceCaptionArtifacts { get; init; } = [];
    public string? CaptionErrorMessage { get; init; }
    public RemoteArtifactWork RemoteArtifactWork { get; init; }
    public Uri? DownloadedAudioUrl { get; init; }
    public string? CloudJobId { get; init; }
    public AudioTrimRange? CloudJobTrimRange { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
}

// Port of: TranscriptionBatch (Diduny/Core/Storage/TranscriptionBatchStorage.swift)
public sealed record TranscriptionBatch
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public required DateTimeOffset CreatedAt { get; init; }
    public bool IsProcessingClosed { get; init; }
    public IReadOnlyList<Guid> RecordingIds { get; init; } = [];
    public IReadOnlyList<BatchTranscriptionItem>? WorkItems { get; init; }
    public bool? IsRecordingGroup { get; init; }
}

public sealed record PreparedAudio(string WavPath, double DurationSeconds);

public enum MediaPreparationFailure { NoAudioTrack, InvalidDuration, DurationLimitExceeded, UnsupportedFormat, MediaFoundationMissing, ExtractionFailed }

public sealed class MediaPreparationException(MediaPreparationFailure failure, string? detail = null) : Exception(failure.ToString())
{
    public MediaPreparationFailure Failure { get; } = failure;

    /// <summary>HRESULT in hex for ExtractionFailed; never a path or system text.</summary>
    public string? Detail { get; } = detail;
}

/// <summary>Decodes a media file to a temporary 16 kHz mono 16-bit WAV. Refuses over 300 minutes.</summary>
public interface IImportedMediaPreparer
{
    Task<PreparedAudio> PrepareAsync(string sourcePath, CancellationToken cancellationToken);
}

// Port of: BrowserKind. Raw values are the Mac ones (selection ids stay compatible).
public enum BrowserKind { Brave, Chrome, Edge, Firefox, Zen }

// Port of: BrowserSession. ProfileId: Chromium folder name or Firefox profile path.
public sealed record BrowserSession(BrowserKind Browser, string? ProfileId, string? ProfileName);

public sealed record RemoteDownloadedAudio(string FilePath, string TemporaryDirectory);

public sealed record RemoteDownloadProgress(long DownloadedBytes, long? TotalBytes);

// Port of: RemoteMediaExtractorError
public enum RemoteMediaFailure
{
    RuntimeUnavailable, MalformedMetadata, SourceIdentityMismatch, UnsupportedLiveStream, UnsupportedDrm,
    NoAudioOnlyStream, AuthorizationRequired, BrowserCookiesUnavailable, BotVerificationRequired,
    SourceUnavailable, ExtractorOutdated, InsufficientDiskSpace, AcquisitionFailed,
}

public sealed class RemoteMediaException(RemoteMediaFailure failure) : Exception(failure.ToString())
{
    public RemoteMediaFailure Failure { get; } = failure;

    public bool RequiresBrowserRecovery => Failure is RemoteMediaFailure.AuthorizationRequired
        or RemoteMediaFailure.BrowserCookiesUnavailable or RemoteMediaFailure.BotVerificationRequired;
}

/// <summary>yt-dlp behind the sandbox. A null session means public access (no browser cookies).</summary>
public interface IRemoteMediaExtractor
{
    Task<RemoteMediaMetadata> MetadataAsync(YouTubeRemoteMediaSource source, BrowserSession? session, CancellationToken cancellationToken);

    Task<TranscriptArtifact?> RetrieveCaptionAsync(YouTubeRemoteMediaSource source, RemoteMediaMetadata metadata, BrowserSession? session, CancellationToken cancellationToken);

    Task<RemoteDownloadedAudio> DownloadAudioAsync(YouTubeRemoteMediaSource source, RemoteMediaMetadata metadata, BrowserSession? session, IProgress<RemoteDownloadProgress> progress, CancellationToken cancellationToken);
}

public sealed record BatchSources(IReadOnlyList<string> FilePaths, IReadOnlyList<YouTubeRemoteMediaSource> RemoteSources, IReadOnlyList<Guid> ExistingRecordingIds);

/// <summary>The running batch, for the UI. Events and calls on the UI thread.</summary>
public interface IFileTranscriptionBatches
{
    event Action? Changed;

    IReadOnlyList<BatchTranscriptionItem> Items { get; }

    bool IsProcessing { get; }

    Guid? ActiveBatchId { get; }

    Guid? LastCreatedBatchId { get; }

    /// <summary>Localized text, as the Mac stores it.</summary>
    string? BatchError { get; }

    bool IsActive(Guid itemId);

    /// <summary><paramref name="engine"/>: the composer's pick (Mac PR #128); null = Files engine from Modes.</summary>
    bool BeginBatch(BatchSources sources, string name, string description, EngineChoice? engine);

    bool Append(TranscriptionBatch batch, BatchSources sources);

    bool CanResume(TranscriptionBatch batch);

    void Resume(TranscriptionBatch batch, IReadOnlySet<Guid>? retrying = null);

    void Retry(IReadOnlySet<Guid> itemIds);

    void RetryFailed();

    void RetryAuthorization();

    void CancelAll();
}
```

---

## 18. Open questions (new, with proposed defaults)

Agents build with the default and mark code `// OPEN-QUESTION Qn`. Add these to `OPEN-QUESTIONS.md` when Roman reviews this spec.

| # | Question | Proposed default | Section |
|---|---|---|---|
| Q90 | Engine for files and URLs. The Mac runs them **on this Mac only** (Parakeet V3, else Whisper; `d57bf23`); spec 09 says "reuse `POST /api/v1/jobs`". Local on a weak PC is slow (a 60-minute video can take about as long on CPU [unverified]). | Mac parity: on this PC only (Parakeet if Q20 shipped it, else Whisper). No cloud branch for files. If Roman wants cloud, the batch adds Diduny Cloud to the engine picker and uses section 12 (3 at once, job resume per item). | 6 |
| Q91 | The jobs client (section 12) is not needed by files under Q90. Port it in P9 anyway and move the meeting after-Stop queue onto it (closes the P3 `OPEN-QUESTION`, survives a restart)? | Yes, in P9 as stream S4. Alternative: move it to P6 with the other meeting work. | 12 |
| Q92 | Ship yt-dlp and the JS runtime in the installer (signed with the Diduny certificate, as the Mac bundles and signs them), or download on first use? | Download on first YouTube use from the official releases, SHA-256 pinned by a Diduny manifest; not signed by Diduny, not in the installer. Option B: a separate `win-tools-*` GitHub release that CI signs, if Smart App Control or antivirus blocks the upstream files. | 7.3 |
| Q93 | Update channel for yt-dlp (the Mac updates it only with app releases). | Manifest on `gh-pages` (`windows/remote-media-runtime.json`), a weekly CI job opens a PR with new hashes after a smoke test, the app reads it at most daily and after `ExtractorOutdated`; a compiled-in pin is the floor. | 7.3 |
| Q94 | JS runtime for yt-dlp on Windows. | QuickJS-NG (Mac parity, about 1-2 MB). Deno (about 100 MB, has its own permission sandbox) only if QuickJS-NG has no Windows arm64 build or fails the YouTube challenge. | 7.3 |
| Q95 | Windows has no `sandbox-exec`. | Job object (kill on close, process cap) + low integrity + minimal environment. It blocks writes and child processes beyond the cap, not network or reads. Alternative: AppContainer (blocks more, costs a spike). | 7.3 |
| Q96 | Chrome, Edge and Brave cookies on Windows are app-bound encrypted; yt-dlp cannot read them. The Mac requires a browser session for URLs. | Add "No browser (public videos only)" as the first session; a batch with URLs needs only the rights step; Firefox and Zen work for sign-in videos; Chromium sessions stay listed and fall back to public access. | 7.4 |
| Q97 | FFmpeg on Windows (N editions have no Media Foundation; Ogg is not in Media Foundation). | No FFmpeg. Media Foundation + managed Ogg Vorbis/Opus (NVorbis, Concentus) + own AIFF reader. On N without the Media Feature Pack, show the pack message for other formats. | 5 |
| Q98 | Stored audio of an imported file: the Mac keeps AAC at source quality. | 16 kHz mono FLAC, as dictation rows (smaller, enough for speech and playback). | 5.1 |
| Q99 | The 00-plan check drags files onto the "Batch files tile"; the Mac has a link with no drop. | The panel link, the Recordings page and the composer accept a file drop (Windows addition); the check uses them. | 2 |
| Q100 | The Mac asks for sign-in before local Whisper files (not before Parakeet). | Mac parity. Roman may drop the sign-in step for local engines. | 6.2 |
| Q101 | Batch status shows raw English values ("Processing", "Completed", "Completed with Issues"), no UK. | Localize: «Обробка», «Завершено», «Завершено з проблемами». | 1.3 |
| Q102 | Where batches are listed if P7's filter menu is not there. | P7 filter entry "Batches"; else a "Batches" toggle button in the Recordings header. | 8.4 |
| Q103 | Ctrl+Shift+B (Mac ⇧⌘B app-menu shortcut). | Main-window accelerator only, not global, not in `shared/shortcuts.json`. | 2 |
| Q104 | Where the YouTube runtime lives. | Fixed folder `%LOCALAPPDATA%\Diduny\tools\remote-media\`, shared by all channels, like the Whisper models. | 7.3 |

---

## 19. Work split for parallel agents

Four streams start from the same base commit (the P8 integration branch with this spec), each in its own worktree and PR. Agents (`windows/.claude/agents/`): `core-port`, `windows-audio`, `windows-native-input`, `winui-dev`, `release-windows`.

### 19.1 Shared files: touch minimally

| File | Rule |
|---|---|
| `Diduny.Win.Core/Batches/BatchContracts.cs` | S1, S2 and S3 add it byte-identical to section 17 as their first commit. Nobody edits it. |
| `Strings/en-US/Resources.resw`, `Strings/uk-UA/Resources.resw` | Keys only, with a prefix per stream (`Batch_`, `Media_`, `Remote_`, `Group_`, `Jobs_`), after the last key of that prefix or at the end. Conflicts: keep both sides. `LocalizationParityTests` must pass. |
| `SettingsStore.cs` | Do not edit. S1 adds `SettingsStore.Batches.cs` (15.1 keys). S2 reads them through a port. |
| `Library/RecordingsLibraryStorage.cs`, `DeletionJournal.cs` | S1 only (section 13). |
| `Services/AppHost.cs`, a new `Services/BatchComposition.cs` | S3 owns `BatchComposition.cs`; S3 adds one block in `AppHost` marked `// P9 batches` (tray item, `OpenBatchComposer`). S4 adds one block marked `// P9 jobs` in `MeetingComposition.cs`. |
| `Diduny.Win.Native/NativeMethods.txt` | Append lines; union on conflict. |
| `Main/Pages/RecordingsPage.xaml(.cs)`, `RecordingDetailView.cs` | S3 only. |

Merge order into the integration branch: S4 → S1 → S2 → S3. Each later stream merges the earlier ones before its last check.

### 19.2 S1: Batch core and groups (`core-port`)

Owns: `Diduny.Win.Core/Batches/` except `Media*` and `Remote*` files, `SettingsStore.Batches.cs`, section 13 changes in `Library/`, the `SwiftCaseEnumConverter` in `LibraryJson`. Sections 1, 4, 6, 10.1-10.2 (logic), 11, 13.

```
Add BatchContracts.cs exactly as section 17 → verify: diff against the spec block is empty; dotnet build passes
SwiftCaseEnumConverter + TranscriptionBatchStorage → verify: ported TranscriptionBatchStorageTests (29) pass; a hand-made fixture with {"queued":{}} round-trips byte-identical
FileTranscriptionSettingsSnapshot (resolve, options, default, preflight) → verify: section 6.3 tests pass against fake ITranscriptionEngines
FileTranscriptionBatchService with fake preparer, extractor and engines → verify: ported FileTranscriptionBatchServiceTests pass (count and drops in the PR), incl. the #128 tests
Library store adapter over RecordingsLibrary (save row, duplicates, mark states) → verify: duplicate tests 4.3 pass with a real library in a temp folder
RecordingsGroupAction, RecordingsGroupName, group ops → verify: RecordingsGroupsTests (8) pass
Delete journal and retention integration (section 13) → verify: kill-between-steps test restores both files; the two OPEN-QUESTION notes are gone
Ask Roman for a Mac-exported transcription_batches.json → verify: it loads and saves unchanged (or the PR says it is still missing)
```

Depends on: P5 engine contracts. Gives S3 the real service (S3 uses a fake until then).

### 19.3 S2: Media and YouTube runtime (`windows-audio` + `core-port` + `release-windows`)

Owns: `Diduny.Win.Native/Media/`, `Diduny.Win.Core/Batches/ImportedMediaRules.cs`, `Diduny.Win.Core/RemoteMedia/` (URL rules, metadata decoder, WebVTT, classifier, arguments, sessions logic, manifest and runtime manager), `Diduny.Win.Native/RemoteMedia/` (sandboxed process, browser detection, launcher), `tests/assets/media/`, `.github/workflows/remote-media-runtime.yml`, the manifest on `gh-pages`. Sections 5, 7.1-7.7, 15.3.

```
Add BatchContracts.cs exactly as section 17 → verify: byte-identical to S1's file
ImportedMediaRules + MF decoder (Source Reader → Mono16kResampler → WAV) → verify: section 5.5 fixtures pass; 6-hour-container mp4 reads as 3 minutes
Ogg Vorbis/Opus and AIFF fallbacks → verify: .ogg, .opus, .aiff fixtures decode; licences listed in the PR
Port YouTubeRemoteMediaSource, RemoteCaptionTrack, metadata decoder, WebVTT parser, classifier, arguments → verify: ported tests pass on recorded yt-dlp JSON and stderr fixtures
Browser discovery for Windows paths + selection + launch arguments → verify: tests on fake Local State and profiles.ini in a temp folder
SandboxedProcess (job object, low integrity, env, kill) → verify: section 7.9 sandbox test passes; cancel leaves no yt-dlp or qjs process (Get-Process)
Runtime manager (manifest, pin, download, SHA-256, unpack, smoke check, cleanup) → verify: manifest tests of 7.9 with a fake HTTP handler
BundledRemoteMediaExtractor over the runtime → verify: manual run on 3 public videos (one with captions) on Windows 11 x64 and arm64; results in the PR
CI workflow + first manifest → verify: workflow_dispatch run opens a PR with hashes that match a local sha256sum
Smart App Control and Defender check on a clean VM → verify: result written in the PR (Q92 option B if blocked)
```

Depends on: nothing (fakes the engines it never calls).

### 19.4 S3: Batch UI, groups UI and entry points (`winui-dev`)

Owns: `Diduny.Win/Main/Pages/Batches/` (composer, inspector, status view, URL editor, recordings picker), `Services/BatchComposition.cs`, `RecordingsPage` (Add button, Batches list, multi-select, group row, selection and group inspectors, drop), `RecordingDetailView` (source and caption boxes), tray item and `OpenBatchComposer` in `AppHost`, edge panel link in `EdgePanelView.xaml` and `EdgePanelController`. Sections 2, 3, 7.8, 8, 9, 10.1-10.3 (UI), 16 (UI checks).

```
Add BatchContracts.cs exactly as section 17 → verify: byte-identical to S1's file
Fake IFileTranscriptionBatches with scripted items (every status) → verify: a debug page shows each status row in light and dark
Entry points: tray item, panel link, Recordings button, Ctrl+Shift+B, drop → verify: each opens the composer; drop of 3 files lists 3
Composer incl. engine section and no-model box → verify: section 3.4 checks with the fake; parity capture vs Mac composer (no reference screenshot: capture the Mac by hand or list as missing)
Batch inspector, status view, URL editor, recordings picker, Copy All, delete → verify: section 8 strings EN and UK show; Copy All equals the Markdown of a test batch
Recovery box (sessions, Open YouTube, Check access) → verify: with a fake paused item, Check access calls RetryAuthorization
Recording detail source and captions → verify: section 9 acceptance
Groups UI (multi-select, actions, flash with Undo, group row, group inspector) → verify: section 10.4 checks; reduce motion removes the expand animation
After S1 and S2 merge: real service → verify: section 16 exit checks 1-5 pass on Windows 11
parity-reviewer on Recordings (batches, groups), detail, panel home → verify: no blocker or high finding left open
```

Depends on: S1 (real service, last steps), S2 (real preparer and extractor, last step). Fakes before that.

### 19.5 S4: Jobs client and meeting queue (`core-port`) (Q91)

Owns: `Diduny.Win.Core/Net/AsyncTranscriptionJobService.cs`, the streaming auth call in `Session/AuthService.cs`, `Meetings/MeetingAdapters.cs` (`CloudMeetingTranscriptionQueue`), use of `Library/QueueJournal.cs`, the `// P9 jobs` block in `MeetingComposition.cs`. Section 12.

```
SSE parser + contract tests on jobs.*.json → verify: dotnet test --filter Jobs passes on the three fixtures
Submit (file-backed multipart, upload progress, 401 refresh) → verify: ported AsyncTranscriptionJobFileUploadTests (2) pass with a fake handler
waitLoop → verify: ported AsyncJobWaitTests (6) pass with a fake clock
Meeting queue on jobs + processing_queue.json resume → verify: controller test: journaled job id resumes with no second upload; 404 uploads again
Manual 30-minute meeting, kill during the wait → verify: next launch finishes the row from the same job id
```

Depends on: nothing.

### 19.6 Integration and P9 exit

```
Merge S4, S1, S2, S3 in that order → verify: dotnet build and dotnet test of Diduny.Win.sln pass; dotnet format --verify-no-changes passes
Run section 16 exit checks on Windows 11 x64 and arm64 → verify: each check passes; Windows 10 22H2 differences written down
Privacy check (section 14) → verify: diagnostics export test passes
Update spec 08 §2/§9, OPEN-QUESTIONS.md and 00-plan P9 checks from sections 15, 16 and 18 → verify: Roman reviews the doc PR
```
