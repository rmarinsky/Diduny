# 08. Data model: the library on disk, settings and secrets

Source: `Core/Models/Recording.swift`, `Core/Storage/*`, `Core/Services/QueueJournal.swift`, `Core/Services/MeetingRecorderService.swift`, `Core/Services/MeetingRecoveryService.swift`. Anything not confirmed in code is marked [unverified].

Example files: `shared/fixtures/recordings_metadata.example.json`, `shared/fixtures/in_progress_manifest.example.json`.

## 1. Where the data lives

### 1.1 Mac

`~/Library/Application Support/<bundle id>/`. Each build has its own folder:

| Build | Folder |
|---|---|
| release | `ua.com.rmarinsky.diduny` |
| DEV | `ua.com.rmarinsky.diduny.dev` |
| TEST | `ua.com.rmarinsky.diduny.test` |

A few files use a fixed `Diduny/` folder instead (Whisper models, the remote delete queue). The DEV build can read the release library as read-only.

### 1.2 Windows (recommendation)

Use **`%LOCALAPPDATA%\Diduny\`** for the release channel, `%LOCALAPPDATA%\Diduny DEV\` and `%LOCALAPPDATA%\Diduny TEST\` for the others.

Why `%LOCALAPPDATA%` and not `%APPDATA%` (Roaming):

- Audio files are large. A roaming profile copies Roaming at each sign-in and sign-out. Big folders make sign-in slow and can hit quota limits on company PCs.
- In-progress chunks are written all the time during a meeting. A roaming sync in the middle can copy a half-written file.
- Device ids, the microphone choice and the edge-panel position belong to one PC.
- The Mac folder is also local. There is no sync between devices in v1.

Velopack installs the app to `%LOCALAPPDATA%\<packId>\` and owns that folder. Do not put the library inside it: an update or an uninstall must never touch recordings. Give Velopack a different `packId` (for example `Diduny.App`), or use a `Data` folder that Velopack does not manage [unverified: check what Velopack uninstall removes before release].

## 2. Files in the app folder

v1 column: which files Windows needs in P0-P4.

| Path | Format | Owner (Mac) | v1 | Content |
|---|---|---|---|---|
| `recordings_metadata.json` | JSON array of `Recording` | `RecordingsLibraryStorage` | yes | The library index (section 3) |
| `Recordings\<uuid>.<ext>` | audio | same | yes | One audio file per recording. `ext` is `flac`, `wav`, `m4a`, `mp3`, `ogg` |
| `Recordings\<uuid>.tracks.flac` (or `.wav`) | 2-channel audio | same | yes (meetings) | Channel 1 microphone, channel 2 system audio. 16 kHz, 16-bit. Used for speaker labels. |
| `InProgressRecordings\<uuid>\` | folder | `InProgressRecordingStore` | yes | One folder per meeting in progress (section 5) |
| `recordings_delete_recovery.json` | JSON | `RecordingsLibraryStorage` | yes | Delete journal, step 1 (section 6) |
| `recordings_delete_cleanup.json` | JSON array of paths | same | yes | Staged files still to remove |
| `recordings_delete_commit.json` | JSON | same | yes | Delete journal, step 2 |
| `usage_stats_archive.json` | JSON array of `UsageStatRow` | same | yes | Stats of recordings that were deleted, so Overview totals stay correct |
| `processing_queue.json` | JSON array | `QueueJournal` | yes | Queued transcriptions that must survive a restart (section 7) |
| `recovery_state.json` | JSON | `RecoveryStateManager` | yes | The dictation in progress, for crash recovery (section 7) |
| `RecoveryAudio\diduny_<uuid>.wav` | WAV | same | yes | The audio of that dictation |
| `Diagnostics\diagnostics.<n>.jsonl` | JSON lines, rotated | `DiagnosticLog` | yes | Failed calls (status, path, request id, never bodies). Exported with diagnostics. |
| `.lock` | empty | `AppInstanceLock` | yes | One running instance per build. On Windows a named mutex is enough. |
| `notes.json` | JSON | `NotesService` | no (P6) | Notes linked to recordings |
| `transcription_batches.json` | JSON | `TranscriptionBatchStorage` | no (P9) | Batches and groups |
| `vocabulary_extras.json`, `vocabulary_evidence.json` | JSON | `VocabularyStore` | no (P5) | Learned words |
| `voice-profile.json` | JSON | `VoiceProfileStore` | no (P6) | The user's voice, for "me" in speaker labels |
| `Clipboard\index.jsonl`, `Clipboard\Images\` | JSON lines, images | `ClipboardHistoryStore` | no (P5) [unverified phase] | Clipboard history |
| `Typing\` (for example `typing_stats_daily.json`) | JSON | `TypingEngineHost`, `TypingDailyStats` | no (P8) | Papuga state and stats |
| `CalendarBrowser\...` | JSON | `SavedConnection` | dropped | Calendar read from a browser page (DECISIONS #7) |
| `Diduny\models\` (fixed folder) | model files | `WhisperModelManager` | no (P5) | Local models |
| `Diduny\pending-remote-deletes.json` (fixed folder) | JSON | `RemoteDeletionQueue` | no | Bring-your-own-key provider clean-up |

Write rules (all JSON files):

- Write to a temp file in the same folder, then replace (atomic). `InProgressRecordingStore` also flushes the manifest to disk (fsync). On Windows use `File.Replace` or `MoveFileEx(MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)`.
- One writer per file. The Mac writes metadata on one serial queue.
- A file that cannot be decoded is moved aside (`*.unreadable-<unix>.json`) for `usage_stats_archive.json`. For `recordings_metadata.json` a failed decode leaves the library not loaded; do not overwrite the file.

## 3. `recordings_metadata.json`

A JSON array of `Recording` objects. Encoding rules:

- Dates: ISO 8601, UTC, **no fractional seconds** (`2026-12-03T09:41:07Z`). Swift's `.iso8601` decoder rejects fractional seconds.
- UUIDs: uppercase strings (Swift default).
- A field that is `nil` is left out (Swift default). Readers must accept a missing key for every optional field.
- `TimeInterval` is a JSON number in seconds.
- Unknown keys must be ignored, so older and newer builds can read the same file.

### 3.1 `Recording` fields

| Field | Type | Required | Meaning |
|---|---|---|---|
| `id` | UUID | yes | Recording id. Also the audio file name. |
| `createdAt` | date | yes | Start of the capture |
| `endedAt` | date | no | End of the capture. Missing while `recording`, and on old rows. |
| `type` | enum `RecordingType` | yes | See 3.2 |
| `audioFileName` | string | yes | File name in `Recordings\`. Empty while the capture has no saved audio yet. |
| `durationSeconds` | number | yes | Length of the original audio |
| `fileSizeBytes` | int64 | yes | Size of the audio file |
| `status` | enum `ProcessingStatus` | yes | See 3.3 |
| `transcriptionText` | string | no | The current transcript (plain text) |
| `errorMessage` | string | no | Last error, shown on `failed` |
| `statusDetail` | string | no | Short UI hint for live rows ("Reconnecting…"). For `needsRecovery`: why recovery failed. |
| `processedAt` | date | no | When the current transcript was made |
| `chapters` | `[MeetingChapter]` | no | Chapters added during a meeting: `{id, timestampSeconds, label, createdAt}` |
| `sourceDevice` | `RecordingDeviceInfo` | no | `{uid, name, transportType, sampleRate, channelCount, wasDefaultRoute}` |
| `translationTargetLanguageCode` | string | no | Target language for translation rows |
| `recoverySource` | `"orphanedSession"` | no | Set when the row came from a recovered session. Never cleared. Drives the "Recovered" badge. |
| `sourceFileName` | string | no | Original name of an imported file (P9) |
| `sourceFileSizeBytes` | int64 | no | Size of the imported file, for duplicate checks (P9) |
| `remoteSource` | object | no | `{provider, mediaID, canonicalURL, title, channelName?, description?}` for URL/YouTube (P9) |
| `sourceCaptionArtifacts` | array | no | Provider captions `{text, languageCode, provenance}` (P9) |
| `generatedTranscriptProvenance` | `{provider}` | no | Which engine made `transcriptionText`, for example `diduny-cloud` |
| `transcriptSegments` | `[TimedTranscriptSegment]` | no | `{startMilliseconds, endMilliseconds?, speaker?, text}` |
| `title` | string | no | Title the user typed. Old Mac builds stored the type name ("Meeting", "Зустріч"); treat those as no title. |
| `description` | string | no | Description the user typed |
| `transcriptHistory` | `[TranscriptVersion]` | no | All transcript versions (3.4). If missing, the current transcript is the only version. |
| `trimRange` | `{startSeconds, endSeconds}` | no | Non-destructive trim. Duration and file stay the original. |
| `calendarMeeting` | `CalendarMeeting` | no | Linked calendar event (P7) |
| `calendarCandidates` | `[CalendarMeeting]` | no | Events that fit equally well; the user picks one (P7) |
| `calendarLinkDeclined` | bool | no | The user removed the link; auto-link leaves the row alone (P7) |
| `project` | string | no | Free-text project |
| `tags` | string[] | no | Free-text topics |
| `people` | string[] | no | People linked by hand |
| `speakerNames` | `{ "Speaker 1": "Olena" }` | no | Speaker label to name. Set only by the user. |

`CalendarMeeting` (P7): `id`, `calendarID`, `title`, `start`, `end`, `meetingURL`?, `cancelled`, `declined`, `allDay`, `notes`?, `location`?, `attendees`? (`{name?, email?, response}`), `calendarTitle`?, `calendarColorRGB`? (uint32), `eventIdentifier`?, `lastModified`?, `myResponse`?. `response` is `accepted`, `declined`, `tentative`, `pending` or `unknown`. `cancelled`, `declined` and `allDay` have a default in Swift but the synthesized decoder still requires the keys: always write them.

### 3.2 `type`

| Value | Meaning | Retention policy |
|---|---|---|
| `voice` | Dictation | dictation/translation |
| `translation` | Voice translation | dictation/translation |
| `meeting` | Meeting | meeting |
| `meetingTranslation` | Meeting with live translation | meeting |
| `fileTranscription` | Imported file or URL (P9) | dictation/translation |

### 3.3 `status`

| Value | Meaning | On app start |
|---|---|---|
| `unprocessed` | Audio saved, no transcript yet | — |
| `processing` | A transcription runs | reset to `unprocessed`, `errorMessage` cleared |
| `transcribed` | Has a transcript | — |
| `translated` | Has a translation | — |
| `failed` | Last transcription failed; see `errorMessage` | — |
| `partiallyRecovered` | Recovered audio; some chunks were not readable. Duration covers only the good chunks. | — |
| `recording` | Capture is writing now; the row may have no audio file yet | set to `needsRecovery`, `endedAt` = old value or now, duration from the dates |
| `needsRecovery` | Capture was interrupted; the user picks Process, Save or Discard | — |

`recording` and `needsRecovery` are "in-progress capture". Retention never removes them. Delete refuses a `recording` row.

On load, a row whose `audioFileName` is not in `Recordings\` is dropped, unless it is an in-progress capture with an empty `audioFileName`.

### 3.4 `TranscriptVersion`

| Field | Type | Meaning |
|---|---|---|
| `id` | UUID | Version id |
| `createdAt` | date | When it was made |
| `kind` | `cloud`, `local`, `translation` | Source of the version |
| `provider` | string? | Engine id |
| `modelIdentifier` | string? | Model, for local engines |
| `sourceLanguageCode`, `targetLanguageCode` | string? | Languages |
| `text` | string | Plain text |
| `segments` | `[TimedTranscriptSegment]`? | Timed lines |
| `provenance` | `{provider}`? | Same as on `Recording` |
| `sourceTrimRange` | `{startSeconds, endSeconds}`? | The trim used for this version |

Display text: when `segments` exist, each line is `[mm:ss] Speaker N: text` (or `[h:mm:ss]`), lines split by an empty line. Otherwise `text`.

### 3.5 Retention

Two settings: one for dictation and translation, one for meetings (section 9). Values: `never`, `days7`, `days30`, `days90`, `year1`, `forever`. `never` means new recordings are not saved at all. Before a recording is removed, its `UsageStatRow` (`id, createdAt, type, durationSeconds, wordCount, isYouTube, hasReadableTranscript`) goes to `usage_stats_archive.json`. If that write fails, the delete does not happen.

## 4. `TranscriptionBatch` (P9)

`transcription_batches.json`: `{id, name, description, createdAt, isProcessingClosed, recordingIDs[], workItems[]?, isRecordingGroup?}`. Work items hold the per-file state (`queued`, `downloading`, `uploading`, `processing`, `completed`, `failed`, `cancelled` and others). Not needed in v1.

## 5. In-progress meeting recordings

Source: `InProgressRecordingStore`, `InProgressRecordingManifest`, `MeetingRecorderService`, `MeetingRecoveryService`. ADR-0009.

### 5.1 Folder layout

```
InProgressRecordings\
  <recording uuid>\
    manifest.json          state of the session (5.2)
    manifest.json.tmp      only during a manifest write
    chunk_001.wav          first 5 minutes, 16 kHz mono 16-bit
    chunk_002.wav          next 5 minutes
    ...
    tracks.wav             2-channel file (mic, system), same frame count as the chunks together
    stitched.wav           made on a normal stop: all chunks joined
    stitched-recovery.wav  made by recovery
```

- A new chunk starts every **300 seconds** (`chunkDurationSeconds`). The name has 3 digits, so the order is stable up to 999 chunks (83 hours).
- The microphone and the system audio are mixed into the mono chunks. `tracks.wav` keeps them apart. Frames line up 1:1.
- `tracks.wav` is a plain WAV written by appending. Its size fields are fixed on close. After a crash, fix the header from the file size.
- On a normal stop: join the chunks into `stitched.wav`, move it to `Recordings\<uuid>.<ext>` (the Mac compresses to FLAC), move `tracks.wav` to `Recordings\<uuid>.tracks.flac`, then delete the folder.
- The library row exists from the start with `status: recording` and an empty `audioFileName` (`beginMeetingRecording`).

### 5.2 `manifest.json`

Written at start, then after each chunk change. Pretty-printed, sorted keys, ISO 8601 dates.

| Field | Type | Meaning |
|---|---|---|
| `id` | UUID | Same as the folder name and the library row |
| `schemaVersion` | int | `1` |
| `type` | `voice`, `meeting`, `translation`, `meetingTranslation` | Kind of capture |
| `startedAt` | date | Start |
| `sourceDevice` | object? | Same shape as `RecordingDeviceInfo`. `null`/missing for meetings. |
| `audioConfig` | `{sampleRate, channels, bitDepth}` | Always `16000`, `1`, `16` for meeting chunks |
| `chunks` | array | One entry per chunk, in index order |
| `chunks[].index` | int | 1-based |
| `chunks[].filename` | string | `chunk_001.wav` |
| `chunks[].byteCount` | int64 | Bytes when closed; `0` for the open chunk |
| `chunks[].durationSeconds` | number | Seconds when closed; `0` for the open chunk |
| `chunks[].closedAt` | date? | Missing for the open chunk or a chunk that did not close (crash) |
| `lastWriteAt` | date | Last manifest write |
| `recordingInterruptedBySleep` | bool | Set when sleep interrupted the session |

On a rotation: set `closedAt`, `byteCount`, `durationSeconds` on the closed chunk; add a new entry for the next chunk (only once); update `lastWriteAt`. A failed manifest write does not stop the recording.

### 5.3 Recovery

Source: `MeetingRecoveryService.resolve`.

On start, a library row with `status: recording` becomes `needsRecovery` (3.3). Its folder in `InProgressRecordings\` holds the only copy of the audio. The user picks one action:

- **Discard**: delete the library row, then delete the folder.
- **Save audio only** or **Process now**:
  1. Find the chunks: every `chunk_NNN.wav` on disk plus every chunk in the manifest that exists. The disk scan is needed because the manifest can miss the newest chunk. A damaged manifest must not block the chunks.
  2. Read an unclosed chunk through a repaired copy (fixed WAV header). Keep the original.
  3. Join the chunks into `stitched-recovery.wav`. If a chunk cannot be read, stop and keep everything.
  4. Move it into the library: `status` = `unprocessed` (save) or `processing` (process), `recoverySource: "orphanedSession"`.
  5. Check that the library file has the same frame count as the stitched file. If not, set the row back to `needsRecovery` and keep the folder.
  6. Attach `tracks.wav`, then delete the folder.
  7. Process now: queue `transcribeDiarize` (`translate` for `meetingTranslation`).
- A failure writes the reason to `statusDetail`, so the row and the detail show it.

`partiallyRecovered` is a status the model still decodes. This recovery flow does not set it [unverified: an older recovery path may still write it].

## 6. Delete journal

Deleting recordings is a two-step transaction so that a crash never loses audio or leaves rows without audio.

1. Write `recordings_delete_recovery.json`: `{recordings: <whole library before the delete>, batches?, stagedFiles: [{originalPath, stagedPath}], deferredBatchArtifactPaths?, rollbackApplied?}`.
2. Move each audio file, tracks file and in-progress folder to a staged name in the same folder: `.<name>.deleting-<uuid>`.
3. Write the staged paths to `recordings_delete_cleanup.json`.
4. Save the new `recordings_metadata.json` without the rows. Update batches.
5. Write `recordings_delete_commit.json` (same shape as step 1).
6. Delete the staged files, then the journals.

If a step fails, move the staged files back, restore the metadata, and write the journal again with `rollbackApplied: true`, then remove it.

On start:

- If `recordings_delete_commit.json` exists: finish the delete (remove staged files, journals).
- Else if `recordings_delete_recovery.json` exists without `rollbackApplied: true`: move staged files back, write `recordings` from the journal as the library, mark it rolled back, remove it.
- While a journal that cannot be read exists, the library refuses all changes.
- Paths in a journal must be inside `Recordings\` or `InProgressRecordings\` of this app folder. Refuse any other path.

On Windows the journals store absolute paths. Keep them absolute; the app folder does not move [unverified: a user who moves `%LOCALAPPDATA%` would break this, same as on the Mac].

## 7. Other recovery and queue files

### 7.1 `recovery_state.json` (dictation and voice translation)

`{tempFilePath, startTime, recordingType, translationTargetLanguage?, translationLanguageHints?}`. `recordingType` is `voice`, `meeting`, `translation` or `meetingTranslation`. The audio is in `RecoveryAudio\diduny_<uuid>.wav`. On start, if the file exists, the user can process or discard it.

Note: the Mac writes this file with the default `JSONEncoder`, so `startTime` is a number (seconds since 2001-01-01), not ISO 8601. Windows can use ISO 8601 here: this file never moves between platforms.

### 7.2 `processing_queue.json`

`[{recordingID, action, providerOverride?, whisperModelOverride?, targetLanguage?, engineOverride?, speakerLabels?, cloudJobID?}]`. `action` is `transcribe`, `transcribeDiarize` or `translate`. `cloudJobID` lets a restart wait for a job the server already has (spec 07, 6.3). The file is deleted when the queue is empty.

## 8. Example files

- `shared/fixtures/recordings_metadata.example.json`: three rows (a dictation, a meeting with segments and chapters, a meeting that needs recovery).
- `shared/fixtures/in_progress_manifest.example.json`: a meeting with two closed chunks and one open chunk.

Both platforms decode them in a test. Both platforms encode a decoded file again and compare it with the input as JSON.

## 9. Settings (v1)

Mac: `UserDefaults` of the bundle id. Windows: **`%LOCALAPPDATA%\Diduny\settings.json`**, one JSON object, written atomically. Use the Mac key names, so a later export or import works without a map. A missing key means the default. Unknown keys are kept.

Shortcut keys (dictation key, translation key, chords) follow DECISIONS "Shortcuts v4". The Mac key names `pushToTalk*` stay; the Windows values name Windows keys (`rightAlt`, `rightShift`, ...) [unverified: spec of the Windows key enum is in the shortcuts spec, not here].

| Key | Type | Default | Meaning |
|---|---|---|---|
| `proxyBaseURL` | string | channel default (spec 07) | Dev and test builds only |
| `remoteConfigURL` | string? | none | Override for `/config`, dev only |
| `appLanguage` | `system`, `uk`, `en` | `system` | UI language. Mac uses `AppleLanguages`; Windows needs its own key. |
| `autoPaste` | bool | `true` | Paste the result |
| `playSoundOnCompletion` | bool | `true` | Sounds |
| `launchAtLogin` | bool | `false` | Mac uses the system login item, not this key. Windows: store it and write the `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` value. |
| `shareFeatureUsage` | bool | `true` | Feature counters |
| `messageFormattingMode` | string | `chat` | Text format for pasting |
| `preferredDeviceUID` | string? | none | Preferred microphone. Windows: the MMDevice id. |
| `pushToTalkKey` | string | `rightOption` (Mac), `rightAlt` (Windows) | Dictation key |
| `pushToTalkHoldEnabled` | bool | `true` | Hold to talk |
| `pushToTalkToggleEnabled` | bool | `true` | Tap to toggle |
| `pushToTalkToggleTapCount` | int | `2` for new users (getter fallback `3`) | Taps for hands-free |
| `pushToTalkHoldStartDelaySeconds` | number | `1.0` | Hold time before recording starts |
| `translationPushToTalkKey` | string | `rightShift` | Voice translation key |
| `translationPushToTalkHoldEnabled` | bool | `false` | Windows: always false (Filter Keys, DECISIONS) |
| `translationPushToTalkToggleEnabled` | bool | `true` | |
| `translationPushToTalkToggleTapCount` | int | `2` for new users (fallback `3`) | |
| `translationPushToTalkHoldStartDelaySeconds` | number | `1.0` | |
| `handsFreeModeEnabled` | bool | `false` | |
| `escapeCancelEnabled` | bool | `true` | Esc ×N cancels |
| `escapeCancelPressCount` | int | `3` | |
| `escapeCancelSaveAudio` | bool | `true` | Keep the audio of a cancelled recording |
| `forceSubmitEnabled` | bool | `true` | Ctrl+Enter while recording |
| `inplaceTranslationEnabled` | bool | `true` | Translate in place |
| `translateSelectedTextHotkeyPressCount` | int | `1` | |
| `transcriptionProvider` | `cloud`, `local` | `cloud` | v1: `cloud` only |
| `favoriteLanguages` | string[] | `["en","uk"]` | "Your languages" |
| `manualSpeechLanguageHints` | string[] | same as `favoriteLanguages` | Languages the user speaks; sent as `language_hints` |
| `disabledDetectedSpeechLanguageHints` | string[] | `[]` | |
| `translationLanguageA`, `translationLanguageB` | string | `en`, `uk` | Legacy pair |
| `translationLanguagePairs` | `[{id, languageA, languageB}]` | `[{"id":"uk-en","languageA":"uk","languageB":"en"}]` | Two-way pairs. `id` defaults to `<a>-<b>`. Mac stores it as JSON data. |
| `defaultTranslationLanguagePairID` | string | first pair | |
| `lastUsedTranslationLanguagePairID` | string? | none | |
| `translationTargetLanguages` | string[] | codes of the pairs plus the hints; `["uk","en"]` if empty | One-way targets |
| `voiceTranslationTargetLanguage` | string | first target | |
| `voiceTranslationCommandsEnabled` | bool | `true` | "Translate to …" spoken commands |
| `voiceTranslationCommandPosition` | string | `startAndEnd` | |
| `voiceTranslationCommandTargets` | string | `anySupported` | |
| `textTranslationSourceLanguage` | string | `auto` | Text translation panel |
| `textTranslationTargetLanguage` | string | `voiceTranslationTargetLanguage` | Must be one of `translationTargetLanguages` |
| `fillerWords` | string[] | built-in UA + EN list | Words the cleanup removes |
| `speechVocabularyTerms` | string[] | `[]` | Sent as `user_context.terms` |
| `speechDomain` | string | `""` | Sent as `user_context.domain` |
| `speechTranslationTerms` | `[{source,target}]` | `[]` | Sent as `user_context.translation_terms` |
| `speechUsesCalendarContext` | bool | `true` | P7 |
| `dictationSilenceAutoStopEnabled` | bool | `true` | |
| `dictationSilenceAutoStopSeconds` | number | `5` | |
| `meetingSilenceAutoStopEnabled` | bool | `true` | |
| `meetingSilenceAutoStopSeconds` | number | `60` | |
| `meetingAudioSource` | `systemOnly`, `systemPlusMicrophone` | `systemPlusMicrophone` | |
| `meetingMicGain` | number | `1.0` | |
| `meetingSystemGain` | number | `0.3` | |
| `meetingRealtimeTranscriptionEnabled` | bool | `true` when provider is `cloud` | Live meeting transcript |
| `dictationTranslationHistoryRetentionPolicy` | retention value | `forever` | Section 3.5 |
| `meetingHistoryRetentionPolicy` | retention value | `forever` | Section 3.5 |
| `edgePanelDockEdge` | string? | none | Edge panel side |
| `edgePanelDockOffset` | number? | none | Edge panel position |
| `typingSpeedWordsPerMinute` | number | `40` | For "time saved" |

Not used: `textCleanupEnabled`, `microphoneSelectionStrategy`, `transcriptionRealtimeSocketEnabled`, `translationRealtimeSocketEnabled` exist as key names on the Mac but have no reader in `SettingsStorage.swift` (legacy or read by migrations). Do not port them.

Not in v1: Whisper and local engine keys, `recordingFeedbackSurface` (notch, dropped), browser calendar keys, `remoteMediaRightsAcknowledged` (P9), `speakerIdentificationEnabled` (P6), `meetingSuggestionsEnabled` (P7), Papuga `typing.*` (P8).

Mac first-run values (`applyNewUserDefaultsIfMissing`) differ from some getter fallbacks. Windows writes the first-run values on the first start, so both platforms behave the same.

## 10. Secrets

Mac: Keychain (`SessionKeychainStore`). Windows: **Credential Manager**, type `CRED_TYPE_GENERIC`, persist `CRED_PERSIST_LOCAL_MACHINE`, one credential per key.

| Key (Mac) | Windows target name | Content |
|---|---|---|
| `auth_access_token` | `Diduny/<channel>/auth_access_token` | Access token |
| `auth_refresh_token` | `Diduny/<channel>/auth_refresh_token` | Refresh token |
| `auth_access_token_expires_at` | `Diduny/<channel>/auth_access_token_expires_at` | Unix ms, as text |
| `auth_user_email` | `Diduny/<channel>/auth_user_email` | Email, can be missing |
| `auth_user_id` | `Diduny/<channel>/auth_user_id` | Account id |
| `auth_google_account` | `Diduny/<channel>/auth_google_account` | JSON `{email, name?, pictureURL?}` |

Rules from the Mac:

- A session is complete only when the access token, the refresh token and the expiry are all present. Otherwise delete all six and show "signed out".
- Sign-out and reset delete every key.
- A flag `_diduny_auth_session_present` in settings says whether a session exists, so the app can decide at start without reading secrets.
- Credential Manager limits a blob to 2560 bytes. A token larger than that must be split or stored with DPAPI in a file [unverified: token sizes were not measured].
- Never log a token, an email or a Google account.
