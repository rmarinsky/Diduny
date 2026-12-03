# 03. Meeting recording

Status: draft for the Windows build (phase P4).
Source of truth: the Mac code at the commit of this handoff. File paths are relative to `Diduny/`.
Binding decisions: `docs/windows-handoff/DECISIONS.md`.
Depends on: `specs/01-dictation.md` (hook, Esc cancel, clipboard, cloud protocol). Data model: `specs/08-data-model.md`.

A meeting recording captures the computer's sound (the other people in the call) and, by default, the microphone. It writes the audio to disk in 5-minute chunks, shows a live transcript from Diduny Cloud, and makes the final transcript after Stop. It must survive a crash, a killed process and a sleep without losing audio.

Conventions: "Mac:" = Mac fact with source. "Win:" = Windows rule. [unverified] = not confirmed in code. [no UK string] = the Mac has no UK entry; a proposed UK text follows for Roman to approve.

---

## 1. User-visible behaviour

### 1.1 Entry points

| Entry point | Windows default | Mac source | Behaviour |
|---|---|---|---|
| Meeting shortcut | **Ctrl+Alt+M** (physical Left Ctrl + Left Alt through the hook; AltGr+M still types µ on de-DE) | `HotkeyService` `toggleMeetingRecording` (⌘⌥M), `AppDelegate+MeetingRecording.toggleMeetingRecording` | idle → start, recording → stop, processing → cancel |
| Edge panel tile | "Record meeting" («Записати зустріч»), caption "System + mic" («Система + мікрофон») | `EdgeCommandPanelController+Actions` `.meeting` | same toggle; the tile can pick a segment and engine for this meeting |
| Tray item | "Meeting" («Зустріч») / "Stop Meeting" («Зупинити зустріч») / "Processing Meeting…" («Обробка зустрічі…») | `MenuBarContentView.meetingTitle` | same toggle |
| Add chapter | **Ctrl+Alt+B**, active only while a meeting records | `registerChapterHotkey` (⌘⌥B) | adds "Chapter N" at the current time |
| Cancel | **Esc ×3** | `setupMeetingEscapeCancelHandler` | see 1.5 |
| Meeting translation | no default shortcut; edge tile "Translate meeting" («Перекладати зустріч»), caption "Live · %@" («Наживо · %@») or "After Stop · %@" («Після Stop · %@»); tray "Meeting Translation %@" («Переклад зустрічі %@») | `AppDelegate+MeetingTranslationRecording` | see 1.7 |

Win: Ctrl+Alt+M, Ctrl+Alt+B and Ctrl+Alt+T are matched in the hook on the physical keys. The hook ignores the synthetic AltGr Left Ctrl (scancode 0x21D). It swallows the letter key only when the chord matches.

Win: Ctrl+Alt+B is swallowed only while a meeting records. When idle it reaches the front app.

### 1.2 Defaults (exact Mac values)

| Setting | Default | Range | Source |
|---|---|---|---|
| Audio source | System + microphone | System only / System + microphone | `SettingsStorage.meetingAudioSource` |
| Mic gain | 1.0 | 0...2 | `meetingMicGain` |
| System gain | 0.3 | 0...2 | `meetingSystemGain` |
| Stop after silence | on, 60 s | 10...300 s | `meetingSilenceAutoStop*` |
| Chunk length | 300 s | — | `MeetingRecorderService.chunkDurationSeconds` |
| Keep audio on cancel | on | — | `escapeCancelSaveAudio` (shared with dictation) |
| Auto-paste after Stop | on | — | `autoPaste` (shared) |

Note: the Mac pastes the final meeting transcript into the app in front at Stop when auto-paste is on (`stopMeetingRecording`, `clipboardService.paste`). The copy is a normal copy, not transient. Keep this on Windows.

### 1.3 States and messages

`RecordingMode.meeting`:

| State | EN | UK |
|---|---|---|
| recording | Meeting Recording... | Запис зустрічі… |
| processing | Processing Meeting... | Обробка зустрічі… |
| silence countdown | Stopping in %llds | Зупинка через %lld с |

Success: idle after **2.0 s**. Error: idle after **2.0 s** (`handleMeetingStateChange`).

Messages during and after a meeting:

| When | EN | UK | Shown for |
|---|---|---|---|
| Another mode records | Stop current recording first | [no UK string] proposed: Спершу зупиніть поточний запис | 1.5 s |
| Chapter added | Chapter %d added | [no UK string] proposed: Розділ %d додано | 1.0 s |
| System audio lost | System audio interrupted. Reconnecting… | [no UK string] proposed: Системний звук перервано. Перепідключаю… | 2.0 s |
| System audio back | System audio reconnected | [no UK string] proposed: Системний звук відновлено | 2.0 s |
| Mic changed | Microphone changed. Reconnecting… | [no UK string] proposed: Мікрофон змінено. Перепідключаю… | 2.0 s |
| Mic back | Microphone reconnected | [no UK string] proposed: Мікрофон відновлено | 2.0 s |
| Mic fallback | %@ unavailable. Using System Default… | [no UK string] proposed: %@ недоступний. Використовую системний… | 2.0 s |
| Mic gone | Microphone unavailable. Continuing with system audio | [no UK string] proposed: Мікрофон недоступний. Продовжую із системним звуком | 2.0 s |
| Live text reconnecting (row detail) | Reconnecting… | [no UK string] proposed: Перепідключення… | row |
| Live text lost (row detail) | Live transcript interrupted — audio still recording | [no UK string] proposed: Живу транскрипцію перервано — аудіо далі записується | row |
| Queued after Stop | Transcribing in background | Транскрибуємо у фоні | 2.0 s |
| Nothing can transcribe | The whole recording is saved. No engine on this Mac can make the transcript yet. Download a model in Local models. | Весь запис збережено. На цьому Mac поки нема рушія для транскрипту. Завантаж модель у Локальних моделях. | notice |
| Transcription error | Transcription failed: %@. Audio saved to Recordings. | [no UK string] proposed: Транскрибування не вдалося: %@. Аудіо збережено в Записах. | error state |
| Woke after sleep | Recording stopped. Open Recordings to recover audio. | [no UK string] proposed: Запис зупинено. Відкрийте Записи, щоб відновити аудіо. | 5.0 s |
| Recovery failed (row) | Could not recover meeting audio | Не вдалося відновити аудіо зустрічі | row |
| Cannot create file | Failed to create recording file | Не вдалося створити файл запису | error state |
| Start failed | Failed to start recording | Не вдалося почати запис | error state |
| Cancel | Recording cancelled and saved / Recording cancelled | [no UK string] see spec 01 | 1.5 s |

Win: "this Mac" in the "Nothing can transcribe" text must read "this PC" («цьому ПК»). [Windows wording]

Mac "Screen recording permission required for meeting capture" does not apply. Windows loopback needs no permission. The microphone needs the Windows privacy switch (see 3.3).

Recordings list (row of a recovered meeting): status "Needs Processing" («Потребує обробки»); buttons "Recover audio" («Відновити аудіо»), "Try again" («Спробувати ще раз»), "Recover and transcribe now" («Відновити й одразу транскрибувати»), "Discard…" («Відкинути…») (`RecordingDetailView`).

### 1.4 Chapters

- Ctrl+Alt+B while recording adds `MeetingChapter(timestampSeconds: now - start, label: "Chapter N")`, N = count + 1.
- Shows "Chapter N added" for 1.0 s.
- The chapter list resets at each meeting start. [unverified: where chapters are written to the row; see 08.]

### 1.5 Cancel

Same key rules as spec 01 §1.4 (Esc, 3 presses, 1.5 s window, hint 1.5 s). Effect:

- Keep audio on: stop capture, stitch the chunks. If stitching skipped a chunk, mark the row `needsRecovery`, keep the folder and stop here. Else finalize the library row with status `unprocessed` and the audio, and remove the in-progress folder. If the save fails, mark the row `needsRecovery` and keep the folder.
- Keep audio off: stop capture, delete the in-progress folder and the live row.

### 1.6 Stop after silence

- On, 60 s. VAD and timer as spec 01 §1.6 (Silero, on 0.5 / off 0.35, countdown in the last 3 s).
- Input: the mixed 16 kHz samples (`onMixedSamples`).
- Mac holds the stop while a call is active (`MeetingJoinMonitor.isCallActive`) or a linked calendar meeting has not ended (`CalendarMeeting.silenceStopHeld`). Then there is no countdown, and a due stop restarts the silence timer.
- Win v1: calendar is P7. Call detection is not in v1. So in v1 the meeting stops after 60 s of silence. [Open question for Roman: hold the stop while a known call app (Teams, Zoom, Meet in Chrome) uses the mic, read from `CapabilityAccessManager\ConsentStore\microphone\...\LastUsedTimeStop == 0`?]

### 1.7 Meeting translation (summary)

Mac source: `AppDelegate+MeetingTranslationRecording`, `AppDelegate+MeetingEngineSessions.realtimeSession`.

- Engine Diduny Cloud (v1): live two-way translation inside the default pair: `translation: {type: "two_way", language_a, language_b}`, pair hints, strict.
- Same capture, chunks, recovery and sleep rules as meetings.
- Stop: if live text exists → semicolons to commas → copy and paste → save the row with status `translated` and the text. Else HTTP `POST /api/v1/transcriptions` with `mode: "translate"`, two-way config, on the stitched audio.
- States: "Meeting Translation..." («Переклад зустрічі…»), "Translating Meeting..." («Переклад зустрічі…»). Tray: "Stop Meeting Translation" («Зупинити переклад зустрічі»), "Processing Meeting Translation…" («Обробка перекладу зустрічі…»).
- Its own silence setting; if never set it reads the meeting values.
- Signed out or out of quota on a non-cloud engine: "Translation uses Diduny. Sign in to enable it. Transcription with your own provider still works." / "Translation uses Diduny quota, which is used up. Upgrade to enable it. Transcription with your own provider still works." (UK in spec 02 sources: «Переклад іде через Diduny. Увійдіть, щоб увімкнути його. Транскрибування через ваш провайдер працює й без цього.» / «Переклад витрачає квоту Diduny, яку вичерпано. Оновіть тариф, щоб увімкнути його. Транскрибування через ваш провайдер працює й без цього.»)

---

## 2. State machine

```mermaid
stateDiagram-v2
    [*] --> idle
    idle --> processing: Ctrl+Alt+M / tile / tray
    processing --> recording: capture started, library row created
    processing --> error: capture start failed / file error
    processing --> idle: toggle while starting (cancel)
    recording --> processing: Ctrl+Alt+M / tile / tray / silence 60 s
    recording --> idle: Esc ×3 (cancel)
    recording --> error: capture failed mid-meeting (row needsRecovery)
    recording --> idle: sleep then wake (row needsRecovery)
    processing --> success: transcript pasted / queued in background
    processing --> error: transcription failed (audio kept)
    processing --> idle: toggle while processing (cancel)
    success --> idle: 2.0 s
    error --> idle: 2.0 s
```

A second Stop while processing does not run Stop twice: the state is already `processing`, so it becomes a cancel (`stopMeetingRecording` re-entry guard). Win: keep this, and debounce the shortcut so one physical press is one event.

### 2.1 Start, in order

Source: `toggleMeetingRecording`, `startMeetingRecording`.

1. Refuse if another mode is active ("Stop current recording first").
2. New pipeline generation number. State → processing at once.
3. Pre-fetch the access token.
4. Resolve the provider: Diduny Cloud if signed in and usage allows (`resolveMeetingTranscriptionProvider`), else Record only.
5. Keep the system awake (Win: `SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED)`).
6. Resolve the microphone (as dictation) when the source is System + microphone.
7. Build the live transcript store and start the WebSocket connect BEFORE capture, so the handshake overlaps capture start. Audio before the socket is ready is buffered (spec 01 §3.5).
8. Start the recorder:
   1. new UUID; create `InProgressRecordings\<uuid>\`;
   2. open `chunk_001.wav` (16 kHz, mono, 16-bit) and `tracks.wav` (16 kHz, 2 channels: mic, system);
   3. start loopback and microphone capture;
   4. write `manifest.json` (see 4).
9. If the user cancelled meanwhile (state changed or generation changed), stop everything and return.
10. State → recording, store the start time, show the live panel.
11. Create the library row with the SAME UUID, status `recording` (`beginMeetingRecording`).
12. Activate Esc cancel. Register Ctrl+Alt+B. Reset chapters.
13. Write the recovery state (path, start time, type meeting). [Win: the in-progress folder is the real recovery source; the legacy recovery state is kept for parity.]

### 2.2 Stop, in order

Source: `stopMeetingRecording`.

1. Ignore unless the state is `recording`.
2. Remember the foreground process (paste target).
3. Unregister Ctrl+Alt+B. Deactivate Esc cancel.
4. State → processing.
5. Finalize the live session: `{"type":"finalize"}`, empty text frame, wait for `finished` up to **5.0 s** (profile `safe`, 350 ms delay after the finalize message). Close the socket.
6. Stop capture. Flush the mixer. Close the current chunk and the tracks file (patch WAV headers).
7. Update the manifest: the last chunk gets `closedAt`, `byteCount`, `durationSeconds`.
8. Stitch all chunks into `stitched.wav` (one chunk → plain copy). Unreadable or mismatched chunks are skipped and counted. If the count is above 0, mark the row `needsRecovery`, keep the folder and stop here. [Windows rule: same check as recovery step 4]
9. Compress to FLAC. Finalize the library row with the FLAC, duration, end time, status `processing`. If that fails, mark the row `needsRecovery` and keep the folder.
10. Attach `tracks.wav` to the row (compressed alongside).
11. Decide the plan (`MeetingStopPlan.plan`, port 1:1). For v1 (Diduny Cloud only):
    - keep the live text when it is accepted: not empty, and either the `finished` signal arrived, or the meeting is shorter than **30 s**, or the trimmed text has at least **120** characters (`shouldAcceptRealtimeTranscript`); and the live session had no disconnect at all and the pre-connect buffer never dropped frames (a reconnect does not prove the frames sent before the drop reached the server) [Windows rule: the Mac does not check this];
    - else queue the whole recording for cloud transcription with speaker labels (action `transcribeDiarize`), with the live text saved as the fall-back text;
    - Record only → queue the whole recording.
12. Kept live text with speakers → render as timed segments (no cleanup, which would drop speakers). Without speakers → `POST /api/v1/transcriptions/clean`.
13. If the state is no longer processing, set the row `unprocessed` and stop.
14. Text exists → copy (normal copy) and paste if auto-paste is on → state success → row `transcribed` with text and segments.
    Queued → "Transcribing in background" (2.0 s, with the plan's detail line) → state success.
15. Remove the in-progress folder and temp files, only after the row holds the audio. Clear the recovery state. Completion sound if on.

### 2.3 Errors

| Error | Result |
|---|---|
| Live socket fails | Recording continues. Row detail "Live transcript interrupted — audio still recording (…)". The whole recording is transcribed after Stop. |
| Usage limit on the socket | Switch the meeting to "local" for the after-Stop step (`fallBackMeetingToLocalIfUsageUnavailable`). Win v1 has no local engine: the row stays `unprocessed` with the notice. [unverified for Windows] |
| Loopback device lost | Up to **3** re-opens, waits 0.75 s, 1.5 s, 3.0 s (`initialRecoveryDelay = 0.75`, doubling). Messages above. All fail → capture error. |
| Mic lost | Up to **3** re-opens with the same waits. After the first failure, switch to the system default mic once. All fail → continue with system audio only. |
| Chunk rotation fails | Capture error. Closed chunks stay. |
| Capture error mid-meeting | Error state with the message. Release the recorder, keep the folder, row → `needsRecovery` (`abandonMeetingForRecovery`). |
| Stitch or save fails at Stop | Row `needsRecovery`, folder kept. |
| Transcription fails after Stop | Row `failed` with the error. Audio kept. Message "Transcription failed: %@. Audio saved to Recordings." |
| Cancelled during Stop | Row `unprocessed`, audio kept. |

### 2.4 Sleep, wake, crash

Source: `SleepFlushCoordinator`, `SleepRecordingFlushBridge` (in `AppDelegate.swift`), `MeetingRecoveryService`, `AppDelegate.promoteOrphanedInProgressMeetings`.

Sleep:

1. On suspend, synchronously (before the handler returns): flush and close the current chunk.
2. Update the manifest: `recordingInterruptedBySleep = true`, `lastWriteAt`, last chunk `closedAt` (nil if the flush failed) and `byteCount`. Wait at most **2 s** for this write.
3. Release the keep-awake request.

Wake:

1. Show "Recording stopped. Open Recordings to recover audio." for 5.0 s.
2. Release the recorder without deleting chunks. Row → `needsRecovery` with end time and duration.
3. State → idle.

The meeting does NOT continue after wake. This is the Mac behaviour. Keep it in v1.

Launch after a crash or a killed process:

1. For each folder under `InProgressRecordings\`: if a row exists, is not `needsRecovery` and already holds playable audio, delete the folder. Never delete the folder of a `needsRecovery` row. If the row is `recording` or `needsRecovery`, make it `needsRecovery`. If no row exists, create one from the manifest (type, start, end = `lastWriteAt`), status `needsRecovery`.
2. The user picks in Recordings: "Recover audio" (save only), "Recover and transcribe now", or "Discard…".

Recover (`MeetingRecoveryService.resolve`, port 1:1):

1. Chunk list = files `chunk_NNN.wav` on disk plus the manifest entries, in index order. A damaged manifest must not block chunks the disk scan finds.
2. Skip chunks with no audio (empty file, or a header with nothing after it).
3. A chunk from a killed process has a WAV header that says 0 bytes. Write a repaired copy with sizes from the file length (`MeetingChunkStitcher.writeRepairedCopy`). Never change the original.
4. Stitch into `stitched-recovery.wav`. Require: no skipped chunk, total frames > 0, written frames == sum of chunk frames. Else fail and keep everything.
5. Compress to FLAC (keep WAV if the FLAC frame count differs). Finalize the row (`recoverySource = orphanedSession`). Check the saved file's frame count again.
6. Only then delete the in-progress folder. "Recover and transcribe now" also queues transcription.
7. A failure writes "Could not recover meeting audio" on the row.

---

## 3. Windows implementation

### 3.1 Threads

| Thread | Work |
|---|---|
| Loopback capture thread | WASAPI event loop, MMCSS "Audio". |
| Mic capture thread | WASAPI event loop, MMCSS "Audio". |
| Mixer (single-threaded queue) | Resample, gain, align, mix, silence checks. Mac `mixerQueue`. |
| File writer (single-threaded queue) | Chunk WAV writes, rotation, tracks file. Mac `fileWriteQueue`. |
| Realtime sender | s16le to the WebSocket. Mac `realtimeQueue`. |
| Power window thread | Hidden window for `WM_POWERBROADCAST`, or the callback of `PowerRegisterSuspendResumeNotification`. |
| UI thread | State and panel. |

Never write files on a capture thread. Never block the mixer on the network.

### 3.2 System audio capture

Win 11 and Win 10 22H2 (DECISIONS #5 and the parity rules): full-system loopback, as on the Mac. Diduny's own sounds are not excluded; the Mac also keeps them (`excludesCurrentProcessAudio = false`).

- `IMMDeviceEnumerator::GetDefaultAudioEndpoint(eRender, eConsole)` → `IAudioClient`.
- `GetMixFormat`, then `Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK | AUDCLNT_STREAMFLAGS_EVENTCALLBACK, …, mixFormat)`. The resampler converts the mix format to the mixer format (spec 01 §3.3).
- On a default device change (`IMMNotificationClient.OnDefaultDeviceChanged` for eRender), re-open: same recovery path as a lost stream.
- Event-driven loopback can send no events in silence on some builds; also wake on a timer (one buffer period) and read `GetNextPacketSize`. [unverified: which builds]

Loopback gaps: WASAPI loopback delivers no packets while nothing plays. The mixer must still advance. Fill gaps with zeros, sized from the stream clock (`IAudioCaptureClient::GetBuffer` device position and QPC). Also honour `AUDCLNT_BUFFERFLAGS_SILENT` (write zeros) and `AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY` (log it). The Mac covers this with the single-source flush (8000 frames); on Windows it is not enough, because the file must keep wall-clock time for chapter and transcript timestamps. [Windows rule]

### 3.3 Microphone capture

- WASAPI shared mode, as spec 01 §3.3, on the meeting's resolved mic.
- Privacy: if activation fails with `E_ACCESSDENIED`, the mic is blocked in Windows Settings > Privacy > Microphone. Continue with system audio, show "Microphone unavailable. Continuing with system audio". Offer a link to `ms-settings:privacy-microphone`. [Windows rule]
- Device change: `IMMNotificationClient` → mic recovery path (2.3).

### 3.4 Mixer and files

Port `SystemAudioCaptureService` mixer logic:

- Resample each source to 16 kHz mono float with the Media Foundation resampler (down-mix by mean first).
- Gain: mic × micGain, system × systemGain, each clipped to −1...1. Then sum, clip to −1...1.
- Align: buffer each source; mix `min(system, mic)` frames when both have data. A source buffer above **8000** frames (0.5 s) flushes alone (`flushThresholdFrames`).
- System only: no mixing; system samples go straight out.
- Per-source silence: RMS ≤ 0.001 for 5 s fires "silent" once (`silenceTimeout`, `silenceRMSThreshold`). The Mac app does not show anything for it. [Keep the event; no UI in v1.]
- Outputs of each mixed block, in order: silence VAD samples, s16le to the socket, WAV chunk write, tracks write.
- Tracks file: 2 channels, frame-aligned with the mixed file, gains undone (`sample / gain` when gain > 0.01 and ≠ 1), so speaker labelling compares real levels (`MeetingTracksWriter`, port 1:1 including `repairHeader`).
- Chunk writer: plain PCM WAV, 16 kHz mono 16-bit. Rotate when wall time since chunk open ≥ **300 s**: close (patch header), open `chunk_<index+1>.wav`, then update the manifest (closed chunk: `closedAt`, `byteCount`, `durationSeconds`; new entry with zeros). Rotation is on the writer queue; the manifest write is async and best effort.
- Patch WAV headers at least every **30 s** (`flushInterval`) and call `FlushFileBuffers`, so a killed process loses at most 30 s of header accuracy, not audio. [Mac logs a flush every 30 s; header patching every 30 s is a Windows rule that makes recovery simpler.]
- Port 1:1: `MeetingChunkStitcher` (stitch, `writeRepairedCopy`, `hasNoAudio`), `MeetingTracksWriter`, `InProgressRecordingStore`, `InProgressRecordingManifest`, `MeetingRecoveryService`, `MeetingStopPlan`, `shouldAcceptRealtimeTranscript`.

FLAC: libFLAC (static or `libFLAC.dll`), level 5, 16 kHz mono 16-bit, streamed from the WAV file, not loaded into memory. [unverified: the Mac compression level in `AudioCompressionService`.]

### 3.5 Live transcription

- Diduny Cloud WebSocket as spec 01 §3.5, with `enable_speaker_diarization: true` and speech hints. No `cleanup` field.
- Finalize profile `safe` at Stop (5.0 s).
- Reconnect rules as spec 01. Close code 1001 = server cap (8 h): stop live text, keep recording, treat as the end of the live session.
- Connection status updates the row detail (1.3).
- Panel: coalesce token updates to 100 ms.

### 3.6 Power events

- Register with `PowerRegisterSuspendResumeNotification(DEVICE_NOTIFY_CALLBACK, …)`. It also fires on Modern Standby (S0ix) laptops, where a plain `WM_POWERBROADCAST` window can miss suspend. Also handle `WM_POWERBROADCAST` `PBT_APMSUSPEND` / `PBT_APMRESUMEAUTOMATIC` on the hidden window as a backup. [unverified: which of the two fires first on S0ix; handle both, make the flush idempotent.]
- The suspend handler runs the flush synchronously with a 2 s cap (as the Mac).
- The keep-awake request (`ES_SYSTEM_REQUIRED`) stops idle sleep during a meeting. A lid close or Start > Sleep still sleeps.

### 3.7 Storage paths

- In-progress: `%LOCALAPPDATA%\Diduny\InProgressRecordings\<uuid>\` with `chunk_001.wav`…, `tracks.wav`, `manifest.json`, `stitched.wav` at Stop. [unverified: the final app data root is defined in another spec; the Mac uses Application Support/<bundle id>/.]
- Write `manifest.json` atomically: write `manifest.json.tmp`, `FlushFileBuffers`, `MoveFileEx(MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)`.

---

## 4. Data written

See `specs/08-data-model.md` for field names.

- Library row at start: same UUID as the in-progress folder, type `meeting` (or `meetingTranslation`), status `recording`, `createdAt`, `sourceDevice`.
- At Stop: audio file (FLAC), `durationSeconds`, `endedAt`, status `processing` → `transcribed` (text, segments) or queued (`processing`) or `unprocessed` / `failed` / `needsRecovery`. `statusDetail` for live connection problems. Tracks file attached. Chapters.
- Meeting translation: status `translated`, `translationTargetLanguageCode`.
- `manifest.json` (`InProgressRecordingManifest`, schema 1): `id`, `schemaVersion`, `type`, `startedAt`, `sourceDevice`, `audioConfig {sampleRate 16000, channels 1, bitDepth 16}`, `chunks[] {index, filename, byteCount, durationSeconds, closedAt}`, `lastWriteAt`, `recordingInterruptedBySleep`.
- Queue job for after-Stop transcription (`RecordingQueueService`). [Queue spec is elsewhere.]

---

## 5. Reference screenshots

- `live.meeting.cloud` — live panel, Diduny Cloud, live text with speakers.
- `live.meeting.record-only` — live panel in Record only (no live text).
- `live.meeting.local` — local live preview. Reference only: local engines are P6 on Windows (see 7).
- `live.meeting-translation` — meeting translation panel.
- `panel.home` — "Record meeting" and "Translate meeting" tiles.
- `settings.meetings` — audio source, gains, silence.
- `settings.audioDictation` — microphone choice.

There is no screenshot id for the Recordings row in "Needs Processing". [Gap: add `recordings.needs-recovery` if Roman wants it.]

---

## 6. Acceptance checks

Setup: Windows 11 23H2, signed in, defaults, a USB headset and laptop speakers.

Start and stop:

- Play a YouTube talk in Chrome, press Ctrl+Alt+M → panel "Meeting Recording..." and live text within 5 s.
- On de-DE, press AltGr+M in Notepad → «µ» types, no meeting starts.
- Speak into the mic while the video plays → both voices appear in the live text.
- Press Ctrl+Alt+M → "Processing Meeting..." then the transcript pastes into the app in front; the row shows status transcribed.
- Press Ctrl+Alt+M twice fast while recording → one stop, then a cancel of the processing (Mac behaviour). Check the row keeps the audio.
- Press Ctrl+Alt+B twice while recording → "Chapter 1 added", "Chapter 2 added"; the row has 2 chapters. Press Ctrl+Alt+B when idle in Chrome → Chrome gets it (opens its own shortcut, if any).
- Start a dictation, then press Ctrl+Alt+M → "Stop current recording first".

Own sounds:

- Windows 11: during a meeting, trigger an Esc hint (tick sound) → the tick is not in the recording.
- Windows 10 22H2: no tick or completion sound plays during a meeting.

Devices:

- Unplug the USB headset mid-meeting → "Microphone changed. Reconnecting…", then either "Microphone reconnected" (built-in mic) or "Microphone unavailable. Continuing with system audio". The recording continues.
- Change the default output device mid-meeting on Windows 10 → system audio continues after "System audio reconnected".
- Turn off "Let desktop apps access your microphone", start a meeting → system audio records, message "Microphone unavailable…".
- Pause all playback for 2 minutes mid-meeting while you speak → the file length equals the wall-clock length ±1 s.

Long call, sleep, kill (the 65-minute test):

- Join a Teams or Google Meet call in Chrome. Record 65 minutes with the default settings. Speak at least once every 50 s. → `InProgressRecordings\<uuid>\` holds chunk_001...chunk_014; Stop gives one FLAC of 65 min ±1 s; the transcript covers the end of the call.
- Same call, set silence to 60 s, stay quiet 70 s → countdown 3, 2, 1, then auto-stop. (v1: no call hold, see 1.6.)
- Record 12 minutes, then Start > Sleep. Wake after 1 minute → "Recording stopped. Open Recordings to recover audio."; state idle; the row is "Needs Processing"; "Recover audio" gives about 12 minutes of audio.
- Record 12 minutes, close the laptop lid (Modern Standby device), open it → the same result as the Sleep test.
- Record 7 minutes, kill Diduny in Task Manager. Start Diduny → the row is "Needs Processing"; "Recover and transcribe now" gives about 7 minutes of audio (chunk 2 repaired) and a transcript; the in-progress folder is gone afterwards.
- Kill Diduny within 2 s after a chunk rotation → recovery skips the empty new chunk and keeps all audio.
- Corrupt `manifest.json` by hand after a kill → recovery still finds every chunk on disk.

Cancel:

- Record 1 minute, press Esc 3 times → "Recording cancelled and saved"; the row has the audio and status unprocessed.
- With "Keep the audio when cancelled" off → "Recording cancelled"; no row, no folder.

Network:

- Disconnect Wi-Fi for 20 s mid-meeting → row detail "Reconnecting…", then live text resumes; the final transcript has no gap (queued whole-recording transcription if the live text was rejected).
- Disconnect Wi-Fi before Stop and keep it off → the row keeps the audio; after the network returns, the queued transcription finishes. [unverified: queue retry rules, other spec.]

Meeting translation:

- Tap the "Translate meeting" tile with pair en ↔ uk, play English speech → live Ukrainian text; Stop pastes the translation; the row status is translated.

Locale: switch the app to Ukrainian → all strings in 1.3 show UK text.

---

## 7. Out of scope for v1

Moved to P6 (meeting depth) or later, per DECISIONS #8. [Phase split proposed by this author; confirm with Roman.]

- Local engines for meetings (Whisper live preview, Parakeet, after-Stop local transcription): P6.
- Bring-your-own-key engines (ElevenLabs) and the "No speaker labels" notice: P6.
- Engine and segment switch during a meeting (`MeetingEngineController`, `meetingSwitchHandler`): P6. Port `MeetingStopPlan` now anyway; with one span it reduces to the v1 rules in 2.2.
- Speaker labels from the tracks file on this PC (`LocalSpeakerLabelService`): P6. v1 still writes `tracks.wav`.
- Meeting prompt when a call starts (`MeetingJoinMonitor`) and the silence-stop hold during a call: P6.
- Calendar link and the calendar-based silence hold: P7. Calendar read from a browser page is dropped (DECISIONS #7).
- Continuing a meeting after wake: not planned (Mac does not do it).
