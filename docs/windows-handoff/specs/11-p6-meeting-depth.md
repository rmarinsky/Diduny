# 11. P6 Meeting depth (v1.2)

Status: draft written by an agent from the Mac code; Roman to confirm.
Phase: P6 (`specs/00-plan.md`, "P6 Meeting depth"). Base: branch `claude/windows-p5` at `ff1db02` (P0-P4 implemented in `windows/`, P5 spec in `specs/10-p5-dictation-depth.md`, P5 code in progress). P6 code starts on the P5 integration commit (spec 10 §19.7).
Source of truth: the Mac code at this commit. Mac paths are relative to `Diduny/`, Windows paths to `windows/src/`.
Binding: `../DECISIONS.md`, `windows/AGENTS.md`, `../OPEN-QUESTIONS.md` (defaults apply until Roman answers).

This spec covers only the gap. It names the Windows types that P3 (meetings), P4 (account, tray) and P5 (engines, switch machine) built and that P6 extends. Specs 03 (meeting recording), 04 (edge panel and live panel), 05 (main window and tray), 07 (API), 08 (data) and 10 (P5) stay valid. Where this spec changes one of them, it says so.

Conventions (as in specs 01 and 10):

- "Mac:" gives the Mac fact and the Swift source. "Win:" gives the Windows rule.
- [unverified] marks a fact this author could not confirm.
- [Win text] marks a string changed for Windows ("Mac" → "PC", «Mac» → «ПК»). The Mac string is given next to it.
- Every Mac string named here has an EN and a UK entry in `Resources/{en,uk}.lproj/Localizable.strings` unless it says [no UK string].
- Ukrainian uses the "ти"/"ви" form of the Mac string as found; Q16 (one form for Windows) still applies.

---

## 0. Scope and what already exists

### 0.1 Features and status in `windows/src` at the base commit

| Feature id | Status at base | Gap that P6 fills | Section |
|---|---|---|---|
| meeting-live-text | **Cloud done.** `Meetings/MeetingController.cs` (cloud branch of `setupMeetingLiveTranscription`), `Meetings/MeetingLiveTranscript.cs` (port of `LiveTranscriptStore`), `EdgePanelController.UpdateMeetingTranscript`, status detail, Record only calm box. Local segment painted unavailable (`RenderSegments`) | Local segment (Whisper live preview), switch markers and gap notes, battery / offline / quota lines, live text for own-key engines | 2 |
| meeting-engine-switch | Types only. `Meetings/MeetingStopPlan.cs` ports `MeetingEngineIds`, `MeetingSegment`, `MeetingEngineTarget`, `MeetingEngineSpan`, `MeetingStopPlan` (incl. `Parts`), 18 stop-plan tests; the controller always runs one span. P5 adds `Engines/Switch/MeetingSwitchMachine.cs`, `EngineAudioFanOut.cs`, `WavSlice.cs` (spec 10 §10.3) | `MeetingEngineController` port, segment and engine pickers while recording, mixed Stop, parts queue actions, Modes Meeting rows | 1, 3 |
| meeting-translation | Data only. `RecordingType.MeetingTranslation`, `InProgressRecordingStore.RecordingTypeKind.MeetingTranslation`, recovery queues `Translate` (`MeetingRecoveryService.cs:97`), `CloudRealtimeClient` encodes `two_way`, `CloudTranscriptionService.TranslateTwoWayAsync`, `TranslationTimestampBackfill`, row colours and titles | Start/Stop, live panel content, tile, tray item, Modes row, silence keys, after-Stop translation queue | 4 |
| meeting-chapters | **Done.** `MeetingController.AddChapter`, `IMeetingKeyboardHooks.Register/UnregisterChapterHotkey`, `GestureKind.AddChapter` in `Services/MeetingComposition.cs`, `Meeting_ChapterAdded`, chapters saved at Stop, detail list (`RecordingDetailView.AddChapters`) | No chapter key during meeting translation (Mac); acceptance checks only | 5 |
| speaker-labels-basic | Input only. `MeetingTracksWriter.cs` writes `tracks.wav`; `RecordingsLibrary.AttachTracksAsync` keeps `Recordings\<uuid>.tracks.flac`; `TracksPath(id)` | Tracks reader, Me/Others rule, formatter, queue hook, label display, Meetings page group | 6 |
| meeting-detection-prompt | UI shell only: spec 04 §5.3 describes it; nothing in `EdgePanel/` | Prompt content in the edge panel, Start route, call-ended offer | 7 |
| meeting-detection-suggest | Missing. Settings comment `OPEN-QUESTION Q2` in `SettingsStore.Meetings.cs` and `MeetingsPage.cs:229` | Call detector (WASAPI sessions + window titles), setting, Modes row, silence-stop hold | 7, 8 |
| tray-work-board | Missing. `Services/AppHost.BuildTrayMenu` has no work rows; `CloudMeetingTranscriptionQueue` (in `MeetingAdapters.cs`) runs jobs without publishing progress | `ProcessingBoard` port, queue publishing, tray rows | 9 |
| tray-input-processing | Missing. `Native/Shell/TrayIcon.cs` `TrayMenuItem(Id, Text, Enabled)` has no submenu, check or header | Submenu support in `TrayIcon`, Input submenu, Meeting Translation item | 9 |
| account-add-email | Missing. `Billing/BillingService.NeedsEmail` and `Billing_NeedsEmail` note exist | Sign-in methods group, Add an email row, link calls | 10 |
| account-notification-prefs | Missing | Notifications group, prefs service | 10 |
| account-telegram-bot | Missing. Fixtures `telegram.link.response.json`, `telegram.link-code.response.json` exist | Telegram group, link service | 10 |

The meeting silence stop turns on in P6 (OPEN-QUESTIONS Q2): section 8.

### 0.2 Dependencies on P5

P6 uses these P5 types as P5 ships them. If a P5 stream has not merged, the P6 stream codes against the spec 10 §17.3 contract with fakes, and runs the real-engine checks after the merge.

| P5 type (spec 10) | Used by P6 for |
|---|---|
| `Engines/EngineContracts.cs` (`ITranscriptionEngines`, `ILiveTranscriber`, `IBatchTranscriber`, `EngineChoice`, `EngineFailure`, `SttJob.Meeting`, `SttJob.MeetingTranslation`) | every meeting engine |
| `Engines/Switch/MeetingSwitchMachine.cs`, `EngineAudioFanOut.cs`, `WavSlice.cs` | the meeting switch (P5 ports them for dictation; P6 drives the meeting events) |
| `Engines/ModeDefaults`, `ModeEngineRules`, `EffectiveEngineResolver`, `RunTimeRouting` | meeting segment engines, Modes rows, tray Processing |
| local Whisper + live preview (`LocalWhisperStreamingService` port) | Local segment |
| Silero VAD binding (spec 10 §2) | meeting silence stop |
| Engines → Providers / Local models pages | links from meeting warnings |

### 0.3 Not in P6

- Speaker labels from a voice model (Mac rule B: FluidAudio diarizer, voice profile, "Speaker N (room/remote)"): deferred by the jury (00-plan "Dropped or deferred"), Q33. P6 ships the tracks rule only (spec 09: "Ship that first").
- Notes on recordings, the Notes page, notes rows on the work board: P7 (00-plan P7 `notes-*`). `MainSection.Notes` stays Hidden although `MainSection.cs` marks it "P6"; spec 09 also lists notes under P6, 00-plan wins.
- Agent commands (`Core/Agents/*`): deferred (CLI and agent inbox, 00-plan).
- Calendar: the calendar silence hold, "From calendar" start, calendar stop offer ("%@ has ended"), calendar rows in the tray: P7.
- Telegram sign-in (`/auth/messenger/*`): not asked for; only the bot link.
- Google link on a signed-in account (Mac Sign-in methods "Google" row): Q38.
- Continuing a meeting after wake: not planned (spec 03 §2.4).

---

## 1. Meeting engines and segments (shared by 2, 3, 4)

Mac: `Core/Providers/EngineCapabilities.swift` (`MeetingSegment`), `Core/Providers/ModeDefaults.swift`, `Core/Providers/RunTimeRouting.swift`, `Features/Settings/Modes/ModeExpanders.swift` (meeting rows), `Features/DictationOverlay/MeetingLiveContent.swift`. Screenshot: `settings.modes-meeting`.

### 1.1 Segments and engines

| Segment (raw value) | Panel label EN / UK | Engines offered on Windows | Default engine (`newInstallEngine(for:)`) |
|---|---|---|---|
| `thisMac` (Win: keep the raw value, it is stored) | Local / Локально | Whisper (Parakeet when spec 10 §9.8 ships it). Apple Speech dropped. | Whisper |
| `cloud` | Cloud / Хмара | Diduny Cloud, ElevenLabs (own key) | Diduny Cloud |
| `recordOnly` | Record only / Лише запис | group "On this PC, recommended" / «На цьому ПК, рекомендовано» [Win text; Mac "On this Mac, recommended"]: Whisper, Parakeet; group "Cloud" / «Хмара»: Diduny Cloud, ElevenLabs | Whisper |

- "Starts in" (`meetingTranscriptMode`, default `cloud`): the segment a new meeting starts in. Engine per segment: key `sttJobDefault.meeting.<segment raw value>`, value JSON `{providerID, modelID?}` (P5 `ProviderDefaultsStore` format).
- Readiness (spec 10 §8.2) decides what a segment offers. Cloud is unavailable when signed out or out of quota; the prompt and the panel show it disabled (spec 04 §5.3).
- Start route (`RunTimeRouting.meetingStart`): the segment's engine; Local not ready → the stop refusal of spec 10 §8.2; Cloud unavailable → Local if ready, else Record only. Record only never needs the network at Start.
- Win: keep `MeetingEngineIds` (`Meetings/MeetingStopPlan.cs`) as the only id type (spec 10 §8.1). Replace `MeetingController`'s fixed `target` with the route.

### 1.2 Modes › Meeting rows (extend `Main/Pages/ModesPage.cs` `ModeOptions(ShortcutAction.Meeting)`)

The P3 code shows "Engine in Cloud" (static) and "Stop after silence". P6 shows the Mac order:

| Row | EN | UK | Control |
|---|---|---|---|
| Local engine | Local engine · Live text made on this PC. [Win text; Mac "on this Mac."] | Локальний рушій · Живий текст створюється на цьому ПК. | engine picker (id `modes.meeting.engine.localLive`) |
| Engine in Cloud | Engine in Cloud · Live text from the cloud. | Рушій у хмарі · Живий текст із хмари. | picker; static when one engine (`modes.meeting.engine.cloudLive`) |
| Transcript for Record only | Transcript for Record only · Made after Stop. Engines on this PC are recommended; speaker labels come with Diduny Cloud. [Win text] | Транскрипт для «Лише запис» · Створюється після зупинки. Радимо рушії на цьому ПК; мітки мовців дає Diduny Cloud. | picker (`modes.meeting.engine.recordOnly`) |
| Suggest recording | Suggest recording when a meeting starts | Пропонувати запис на початку зустрічі | toggle `meetingSuggestionsEnabled` (`modes.meeting.suggest`), section 7 |
| Stop after silence | (P3 row, unchanged) | | P3 `MeetingsPage.SilenceRow` |

The Meeting row's main engine field shows the "Starts in" segment's engine, with caption "Live text · speaker labels" for Cloud (screenshot). The "From calendar" field is P7; leave its slot empty.

The Translate meeting row (section 4.6) comes after the Meeting row.

---

## 2. Live text in a meeting (meeting-live-text)

Mac: `Features/DictationOverlay/MeetingLiveContent.swift`, `MeetingSwitchText.swift`, `App/AppDelegate+MeetingEngineSessions.swift` (`WhisperEngineSession`, lines 79-120), `App/MeetingEngineController.swift`. Spec 04 §5.4.2 gives the panel layout and most strings; this section gives what P6 adds to the Windows panel.

### 2.1 Behaviour

- **Cloud** (P3): unchanged. `enable_speaker_diarization: true`, "Speaker N" turns.
- **Local** (new): Whisper live preview over the meeting's mixed 16 kHz audio (P5 `LocalWhisperStreamingService` port). Every preview text is provisional until a cut or Stop commits it. Each session has its own streaming hold. A preview error sets the status "Live preview unavailable" [no UK string; proposed «Попередній текст недоступний»]; recording continues. Parakeet is never live.
- **Own key (ElevenLabs)**: live text from `scribe_v2_realtime` (spec 10 §8.5). No speaker labels: at Start show "No speaker labels" / «Без міток спікерів» for **3 s** (`AppDelegate+MeetingRecording.swift:482-486`). `MeetingLiveTranscript.SpeakerLabels` is true only for Diduny Cloud or when not live.
- **Record only**: calm box (P3), "Recording, no live text" status.
- Status line (spec 04 §5.4): "Recording live" / «Запис наживо», "Recording offline" / «Запис без мережі», "Recording, no live text" / «Запис, без живого тексту», "Recording · connecting..." / «Запис · підключення...».

### 2.2 Warning lines (any that apply; spec 04 §5.4.2 item 3)

| When | EN | UK | Action link |
|---|---|---|---|
| Local live segment and the PC runs on battery | On battery, live text on this PC drains it fast. [Win text] | Від батареї живий текст на цьому ПК швидко її розряджає. | "Use Cloud" / «Перейти на Хмару» (hidden when Cloud is unavailable) |
| Cloud segment and the network is down | No internet. Recording continues. | Немає інтернету. Запис триває. | "Use Local" / «Перейти на Локально» (hidden when Local is not ready) |
| Cloud quota ran out during the meeting | Diduny quota used up. Recording continues without live text. | Квоту Diduny вичерпано. Запис триває без тексту наживо. | none |
| A switch failed | spec 10 §10.2 "Still on %@" lines ("Whisper has no model yet. Still on %@." has no "Use Apple Speech" link on Windows) | | "Try again" / «Спробувати ще раз» |

Win: battery from `GetSystemPowerStatus` (`ACLineStatus == 0`) plus `RegisterPowerSettingNotification(GUID_ACDC_POWER_SOURCE)` for changes. Network from `NetworkInformation.NetworkStatusChanged` or the realtime client status; do not ping.

### 2.3 Markers and gap notes (panel only, never saved)

| Item | EN | UK |
|---|---|---|
| Switch marker | %@ · switched to %@ (time, segment or engine) | %@ · перемкнено: %@ |
| Restart marker (translation pair change) | %@ · now %@ | %@ · тепер %@ |
| Gap while on Record only | No text here until you switch back. All of it goes into the transcript after Stop. | from the Mac file |
| Gap for one engine | No live text for %@. It goes into the transcript after Stop. | from the Mac file |

Time format `06:22`, or `1:06:22` past an hour (same as `TimedTranscriptSegment.TimestampLabel`). Markers are separate panel lines in `caption` `secondary`; Copy never includes them.

### 2.4 Windows

- `EdgePanelController.RenderSegments`: Local becomes available when the Local engine is ready; a click while recording calls the meeting switch handler (section 3). Arrow keys move focus only; Space or Enter commits (spec 04 §5.4.2).
- `IMeetingFeedback` gains: `ShowSegment(MeetingSegment segment, string engineId, bool switchable)`, `ShowMeetingLine(MeetingPanelLine? line)` (warning or switch-failure line with an optional action), `AddMarker(string text)`. Keep the 100 ms coalescer (`RealtimeTokenCoalescer`).
- `MeetingLiveTranscript.CommitProvisional()` already exists; the switch calls it at each cut (Mac `closeTurn`).

### 2.5 Acceptance

- Start a meeting with Starts in = Local, Whisper Base downloaded → status "Recording live", provisional text appears within 10 s of speech, Task Manager shows Diduny CPU; the row after Stop has the Whisper transcript.
- Unplug the charger during a Local meeting → the battery line shows; "Use Cloud" switches to Cloud and the line goes.
- Wi-Fi off during a Cloud meeting → "No internet. Recording continues." with "Use Local"; Wi-Fi on → the line goes after reconnect.
- ElevenLabs Cloud engine → "No speaker labels" for 3 s, live text without speaker names.

---

## 3. Engine switch during a meeting (meeting-engine-switch)

Mac: `App/MeetingEngineController.swift`, `Core/Providers/MeetingSwitchMachine.swift`, `Core/Providers/MeetingStopPlan.swift`, `Core/Services/MeetingAudioFanOut.swift`, `App/AppDelegate+MeetingEngineSessions.swift` (`enqueueTranscribeMeetingAfterStop`, lines ~320-344), `Core/Services/RecordingQueueService.swift` (`transcribeParts`, `translateParts`). Tests: `DidunyTests/MeetingSwitchingTests.swift` (Swift Testing: `MeetingSwitchMachineTests` 24, `MeetingStopPlanTests` 18, `TranslatePlanTests` 5, `MeetingQueueSeamTests` 11, `MeetingAudioFanOutTests` 4, `LiveTranscriptCommitTests` 2, `WhisperHoldTests` 1), `DidunyTests/RunningMeetingPanelTests.swift` (`RunningMeetingPanelTests` 8, `MeetingEngineControllerTests` 14).

### 3.1 Machine (port 1:1; P5 ports the type, P6 the meeting events)

- State: `selected`, `running`, `runningID` (starts at 1, next 2), `pending`, `markers`, `failure`, `failedTarget`, `persistentNote` (`quotaMoved`, `offline`), `history.spans`, `afterStopEngine`, `isEnded`.
- Events: `click`, `restartLive`, `sessionReady`, `sessionFailed`, `dropped(terminal)`, `audioLost(from, to?)`, `quotaExhausted`, `wordsArrived`, `tailFinished`, `end`. Effects: `startSession`, `cancelSession`, `cutTo`, `stopCurrent`.
- `roundTripWindow = 3 s`: switching back within 3 s with no words removes the marker. Consecutive live → live switches with no words merge into one marker.
- Live → Record only with 0 turns adds no marker and opens a gap (`gapStart`/`gapEnd`).
- Quota exhausted cuts to `afterStopOnly(afterStopEngine)` and sets `persistentNote = quotaMoved`.

### 3.2 Controller (port `MeetingEngineController`)

- `tailCap = 2 s`: the old session finishes in the background, capped; new text waits until the old tail lands, then `closeTurn` commits the provisional text and marks a segment boundary.
- Connect budget: Whisper **45 s**, others **15 s**; timeout → `EngineFailure.TimedOut`, the machine keeps the old engine.
- A cut is `fanOut.SetConsumer(...)` with the frame count read under the same lock, so spans are 16 kHz mono frame offsets (`MeetingEngineSpan.StartFrame`).
- `liveTexts[span]` snapshots the store-text delta when a session finishes; `MeetingStopPlan.AudioInfo.LiveTexts` takes it.
- Reconnect loss: the pre-connect buffer holds `PreConnectAudioBuffer.defaultMaxBytes = 480_000` bytes (240 000 frames); frames beyond it raise `audioLost(from, to)`.
- Drop signal: Diduny reconnecting / disconnected = non-terminal; `failed` = terminal; ElevenLabs reconnects are ignored.
- Level pump every **50 ms**; RMS mapped from −60...0 dB to 0...1 (`MeetingAudioFanOut`). Replace the P3 level path with it.

Win: new `Diduny.Win.Core/Meetings/Engine/MeetingEngineController.cs`. It owns one `EngineAudioFanOut` fed by `MeetingCaptureSession.MixedSamples` (s16le, 16 kHz mono). Engines come from `ITranscriptionEngines.CreateLive(choice, SttJob.Meeting)`. The P3 `IMeetingRealtimeSession` (`CloudMeetingRealtimeSession`) becomes one `ILiveTranscriber` adapter (`CloudMeetingLiveTranscriber`), as spec 10 §10.3 does for dictation. A meeting with no switch must send the same frames and config as P3 (contract test `RealtimeSessionContractTests` stays green).

### 3.3 Stop with several spans

`MeetingStopPlan.Plan` (ported in P3) decides; P6 executes all cases:

| Plan | Action |
|---|---|
| `KeepLiveText` (one clean cloud span) | P3 path (spec 03 §2.2 steps 11-14) |
| `Parts` | queue `transcribeParts(parts)`: cloud live text kept, every stretch without it (Local, Record only, lost audio, after a failure) goes to the plan's one engine; adjacent ranges merged |
| `WholeRecording` | queue `transcribe` with `engineOverride` (local) or `transcribeDiarize` (cloud) on the whole file; the live text is the fall-back text |
| `SaveOnly` | row `unprocessed`, notice "The whole recording is saved. No engine on this PC can make the transcript yet. Download a model in Local models." [Win text, spec 03 §1.3] |

Engine choice for stretches: cloud span → its own engine; local span → first ready of [own, the Record only engine, Parakeet, Whisper] (Apple Speech dropped); after-Stop-only span → its engine. If a local engine ran, never fall back to cloud (spec 10 §8.4 step 5).

Stop line under the progress row (`stopLine`, Mac L2079-2097). Each has an "on this PC" and an "in the cloud" form; use the Mac UK text with «на цьому Mac» → «на цьому ПК» [Win text]:

| Case | EN (this PC form) |
|---|---|
| Parts | The live text stays. %@ transcribes only the parts without it, on this PC. |
| Whole, ended on another engine | You ended on %@, so %@ makes one transcript from the whole recording, on this PC. It replaces the live text. |
| Whole, engine changed | The engine changed during this meeting, so %@ makes one transcript from the whole recording, on this PC. It replaces the live text. |
| Whole, live text was a preview | The live text was a preview from %@. %@ is making the transcript of the whole meeting, on this PC. It replaces the live text. |
| Whole, Record only | %@ is making the transcript of the whole meeting, on this PC. |
| Save only | (above) |

### 3.4 Queue (extend `CloudMeetingTranscriptionQueue` → `MeetingTranscriptionQueue`)

Today the adapter refuses every action except `TranscribeDiarize`, runs one `POST /api/v1/transcriptions` at once and keeps no journal (its OPEN-QUESTION comment).

P6:

- Actions: `transcribe` (whole file, engine override, local or cloud), `transcribeDiarize` (cloud), `translate` (section 4), `transcribeParts(parts)`, `translateParts(parts, target)`. `parts` = `MeetingTranscriptPart` list (`LiveText` or `AfterStop(range, engine)`).
- Parts: slice the 16 kHz WAV with `WavSlice` (P5) for each `AfterStop` range, transcribe with that engine, then compose in time order. Cloud parts keep their speaker turns; a failed part becomes "[part not transcribed]" / «[частину не розпізнано]» (spec 10 §10.1).
- Lanes (`RecordingQueueService.Lane`): engines on this PC take one recording at a time; cloud up to `cloudLaneLimit = 3` at once.
- Journal (`processing_queue.json`, `Library/QueueJournal.cs`): write `transcribe`, `transcribeDiarize`, `translate` with `engineOverride`, `speakerLabels`; **do not journal parts actions** (Mac `QueueJournal.Entry.Action` has only the three; "only actions that can be redone from the recording alone"). A parts item interrupted by exit leaves the row `processing`; at launch such a row becomes `unprocessed` [unverified Mac launch rule; read `RecordingQueueService` restore before coding].
- After a local engine transcribes a meeting, run speaker labels (section 6) before saving.
- Each start, progress and end goes to the processing board (section 9.1).
- Port `MeetingQueueSeamTests` (11) and the queue parts of `TranslatePlanTests` (5).

### 3.5 Strings

Engine and segment pickers, failure lines and "Try again" are in spec 10 §10.2 and spec 04 §5.4.2. Engine names are not localized. Win text: every "on this Mac" / «на цьому Mac» becomes "on this PC" / «на цьому ПК».

### 3.6 Acceptance

- `dotnet test --filter "FullyQualifiedName~MeetingSwitch|FullyQualifiedName~MeetingStopPlan|FullyQualifiedName~MeetingEngineController|FullyQualifiedName~MeetingQueueSeam|FullyQualifiedName~MeetingAudioFanOut"` → the Swift counts above pass (drops listed in the PR).
- 00-plan exit check: Cloud meeting 2 min, switch to Local, 2 min, Stop → the transcript has the Cloud half as live text (no second upload of it: proxy log has one realtime session and no `/transcriptions` for the first range) and the Local half from Whisper, in time order; the stop line reads "The live text stays. Whisper transcribes only the parts without it, on this PC."
- Switch Cloud → Local → Cloud within 3 s with no speech → no marker stays.
- Switch to Local with no Whisper model → "Whisper has no model yet. Still on Cloud." and the meeting keeps Cloud.
- Quota used up mid-meeting (proxy returns the usage-limit close) → quota line, the rest goes to the Record only engine after Stop.
- Kill Diduny during a `transcribeParts` job → relaunch: the row is not stuck `processing` forever; "Transcribe again" works.

---

## 4. Meeting translation (meeting-translation)

Mac: `App/AppDelegate+MeetingTranslationRecording.swift` (start 149-333, stop 405-719), `App/AppDelegate+MeetingEngineSessions.swift` (config 411-431, token filter 215-234 and 355-401), `Features/DictationOverlay/TranslateMeetingTranscript.swift`, `TranslateMeetingPanelContent.swift`, `Features/DictationOverlay/LiveMeetingInputs.swift`, `Features/EdgeCommandPanel/EdgeCommandHome.swift:132-144`, `Core/Storage/SettingsStorage+ModeDefaults.swift`. Tests: `TranslateMeetingTranscriptTests` 6, `TranslateMeetingPanelModelTests` 7, `TranslationAfterStopTests` 9, `RecoveryMeetingTranslationTests` 1, `TranslatePlanTests` 5. Screenshot: `live.meeting-translation`. OPEN-QUESTIONS Q4: ships in P6. DECISIONS: no default shortcut.

### 4.1 Entry points

| Entry | EN | UK |
|---|---|---|
| Edge panel tile | Translate meeting; caption "Live · %@" when the engine is live both ways, else "After Stop · %@"; `%@` = "EN ↔ UK" | Перекладати зустріч; «Наживо · %@» / «Після Stop · %@» |
| Tray item (idle / recording / processing) | Meeting Translation %@ / Stop Meeting Translation / Processing Meeting Translation… (`%@` = pair label) | Переклад зустрічі %@ / Зупинити переклад зустрічі / Обробка перекладу зустрічі… |
| Shortcut | none by default; recordable in Modes (Q41) | |

Tile, tray item and shortcut toggle: idle → start, recording → stop, processing → cancel (as a meeting). Refused while any other mode records: "Stop current recording first" (spec 03 §1.3).

### 4.2 Start

Order (cloud engine):

1. Gate (`canStartRecording(kind: .meetingTranslation)`).
2. Resolve the pair (`TranslationLanguagePair`, the default pair of Settings › Languages), mark it used. Reset `TranslationTimestampBackfill`.
3. Keep awake; state → processing.
4. Audio source and mic as a meeting (spec 03 §2.1 steps 5-8).
5. Engine controller with start `Live(diduny-cloud)`, after-Stop engine = the Record only engine, translation = the pair. **Wait for the connect** (Mac `startInitial(wait: true)`); a failed socket does not stop the recording.
6. If still starting: state → recording, live panel "Translating meeting", switch handler set.
7. Library row `type: meetingTranslation`, `translationTargetLanguageCode = pair.languageB`, status `recording`.
8. Esc ×3 cancel, recovery state `meetingTranslation`.

Differences from a meeting: **no** chapter key (Ctrl+Alt+B stays with the front app), no calendar link, no "No speaker labels" message.

Non-cloud engine (Whisper, Parakeet, ElevenLabs): check local readiness (spec 10 §8.2), then translation availability, then run a plain meeting in Record only with the translate target set; Stop queues `translate` (or `translateParts` after a switch); the engine transcribes, then Diduny text translation (`POST /api/v1/translations`) turns all of it into language B. Translation unavailable → a 4 s message, no recording:

| When | EN | UK |
|---|---|---|
| Signed in, quota used up | Translation uses Diduny quota, which is used up. Upgrade to enable it. Transcription with your own provider still works. | Переклад витрачає квоту Diduny, яку вичерпано. Оновіть тариф, щоб увімкнути його. Транскрибування через ваш провайдер працює й без цього. |
| Signed out | Translation uses Diduny. Sign in to enable it. Transcription with your own provider still works. | Переклад іде через Diduny. Увійдіть, щоб увімкнути його. Транскрибування через ваш провайдер працює й без цього. |

### 4.3 Realtime config

`RealtimeSessionOptions` for the translation session: `translation: {type: "two_way", language_a: A, language_b: B}` (already encoded by `CloudRealtimeClient`), `language_hints` = `SettingsStorage.translationLanguageHints(for: pair)`, `language_hints_strict: true` whenever hints exist, `enable_speaker_diarization: true`, audio PCM 16 kHz mono. The translation session is **not** coalesced on the client (`coalesce: translationPair == nil`). Tokens pass through `TranslationTimestampBackfill.Annotate`; a segment boundary resets it.

Two token streams:

- **Saved text** (`MeetingLiveTranscript`): only translated tokens (`filterMeetingTranslatedTokens`): status in `translation`, `translated`, `translated_text`, `translation_text`, `target`, `output`. If no token has a status, all tokens; else tokens whose language equals the target.
- **Panel** (`TranslateMeetingTranscript`): the full two-way stream, originals included.

### 4.4 Live panel (spec 04 §5.4.3, size 364 × 362)

- Title "Translating meeting" / «Переклад зустрічі», glyph with globe badge.
- Fields: "Between" / «Між» (pair, 0.475 of the width) and "Engine" / «Рушій» (0.525). Between menu: header "Both directions, between your languages", then "Other languages..." with subline "Add them to Your languages in Settings" (UK from the Mac file). Engine menu: only engines that can translate live both ways (Cloud group); static when one.
- Caption: live "Live · both directions · speaker labels" / «Наживо · в обидва боки · мітки мовців»; else "After Stop · everything into %@ · no speaker labels" / «Після зупинки · усе мовою: %@ · без міток мовців».
- Link "Show original text" / «Показати оригінал» ↔ "Hide original text" / «Сховати оригінал»; initial value from `meetingTranslationShowOriginal` (default **false**); 150 ms easeOut fade.
- Turns (`TranslateMeetingTranscript`): label + original line (`meta`, grey, only when shown) + translation line. Label: "Speaker 1 · UK → EN", or "UK → EN", or "Speaker 1" («Мовець %@»). New turn on a speaker change, or when an original token arrives after translated text. `shownLanguage` falls back to `pair.opposite(of: spoken)`.
- Changing Between while live → `restartLive(pair:)`, marker "%@ · now %@".
- Calm box when not live: title "Recording" / «Запис» + the Mac text "No live text with %@. It transcribes on this PC after Stop, then Diduny translates all of it into %@. Both directions need Diduny Cloud." [Win text; Mac L1780-1781, L2078].
- Copy: translations only, label + `\n` + text, turns joined by `\n\n` (Q37 for Copy vs Copy new).

### 4.5 Stop

1. Remember the foreground process; Esc off; state → processing.
2. Finalize the live session (`safe`, 5 s), stop capture, stitch, FLAC (spec 03 §2.2 steps 5-10).
3. Mixed spans (after a switch or a failed span) → queue `translateParts(parts, target)`, or `translate` with `engineOverride` when parts are empty; "Transcribing in background"; success.
4. Else `text = replaceSemicolonsWithCommas(store.FinalTranscriptText)` (format `[mm:ss] Speaker N: text`, turns joined by `\n\n`). Empty → `CloudTranscriptionService.TranslateTwoWayAsync` on the stitched audio.
5. Copy (normal copy) and paste if auto-paste is on → success → row status `translated`, text, `translationTargetLanguageCode = languageB`.
6. Error → row `unprocessed`, message "Translation failed: %@. Audio saved to Recordings." [no UK string for the full sentence; proposed «Не вдалося перекласти: %@. Аудіо збережено в Записах.»].

Cancel: as a meeting (spec 03 §1.5).

### 4.6 Settings and Modes row

| Key | Default | Notes |
|---|---|---|
| `meetingTranslationSilenceAutoStopEnabled` | unset → reads `meetingSilenceAutoStopEnabled` | section 8 |
| `meetingTranslationSilenceAutoStopSeconds` | unset → reads `meetingSilenceAutoStopSeconds` | clamp 10...300 |
| `meetingTranslationShowOriginal` | false | panel link |
| `sttJobDefault.meetingTranslation` | Diduny Cloud | P5 store format |

Modes row "Translate meeting" / «Перекладати зустріч» after the Meeting row: engine field (static "Diduny Cloud" when no other engine), "Between" pair picker (writes the default pair), shortcut field (empty, Q41), expander with "Stop after silence" bound to the two translation keys.

Win: add these keys in a new partial `Settings/SettingsStore.MeetingTranslation.cs`. `MeetingController` handles both kinds (one meeting at a time); `MeetingController.Kind` tells the tray and the panel which one runs. Do not add a second controller.

### 4.7 Acceptance

- Ported tests: `TranslateMeetingTranscript` 6, `TranslateMeetingPanelModel` 7, `TranslationAfterStop` 9, `RecoveryMeetingTranslation` 1 pass.
- 00-plan exit check (as reworded by Q32): pair uk-en, tap Translate meeting, 20-minute call with Ukrainian and English → live turns "Speaker N · UK → EN" and "· EN → UK"; Stop pastes the translated text; the row is `translated` with `translationTargetLanguageCode = en` and "Speaker N" labels.
- "Show original text" → the grey original lines show; Copy still copies translations only.
- Ctrl+Alt+B during meeting translation → reaches the front app, no chapter.
- Whisper as the Translate meeting engine, pair uk-en → calm box during recording; after Stop the row holds the English translation of the Whisper text.
- Signed out with Whisper selected → the 4 s "Translation uses Diduny. Sign in…" message; no row.
- Kill during meeting translation → relaunch shows "Needs Processing"; "Recover and transcribe now" queues `translate` and gives a translated row.

---

## 5. Chapters (meeting-chapters)

P3 implemented chapters (spec 03 §1.4). P6 adds:

- Ctrl+Alt+B is registered only for `MeetingKind.Meeting`, not for meeting translation (Mac start path has no chapter hotkey).
- Chapters of a meeting that ends by crash or sleep are lost (Mac keeps them in memory only, saved at Stop) [unverified for the sleep path: Mac `abandonMeetingForRecovery` does not write chapters]. Keep parity.

Acceptance (00-plan exit check):

- Ctrl+Alt+B twice during a meeting → "Chapter 1 added", "Chapter 2 added"; the row detail lists both; a click plays from that time.
- Ctrl+Alt+B when no meeting records, in Cursor and in IntelliJ IDEA → each app gets the chord (IntelliJ: its own action runs); Diduny logs no chapter.
- On de-DE, AltGr+B during a meeting → types its character, no chapter.

---

## 6. Me / Others labels (speaker-labels-basic)

Mac: `Core/Services/MeetingTracksReader.swift`, `SpeakerLabeling.swift` (`sides` 37-50, `labelByTracks` 55-84, segment ends 151-159), `LocalSpeakerLabelService.swift`, `Core/Models/JobModels.swift` (`DiarizedTranscriptFormatter` 566-588), `RecordingQueueService.swift:487-500`, `Features/Settings/SpeakerLabelsSection.swift`. Tests: `SpeakerLabelsTests.swift` 16 (`func test`).

### 6.1 Rule (port 1:1, tracks only)

1. Read `Recordings\<uuid>.tracks.flac` (or `.wav`): 2 channels, channel 1 mic, channel 2 system, gains already undone by `MeetingTracksWriter`. Not 2 channels → error "The meeting tracks file doesn't have two channels." (log only, never shown).
2. Energy envelope: **100 frames per second** (160 samples at 16 kHz); each frame = sum of squared samples per channel; no dB, no smoothing. Read in blocks of 100 frames. A trimmed recording reads only `TrimRange`.
3. Per transcript segment: frames `from = (int)(start × 100)` to `to = (int)ceil(end × 100)`. No end → the next segment's start, or start + 1 s for the last; end never before start.
4. Sum mic and system energy over the span. Mic > system → "Me"; system > mic → "Others"; exact tie → the previous segment's side; the first tie → "Others". Segments beyond the sides list → "Others".
5. Rebuild the text with `DiarizedTranscriptFormatter.format(labelledSegments:)`: line `[timestamp] Label: text`; consecutive segments of one speaker merge when the gap is ≤ **2500 ms**.
6. No segment got a label → keep the transcript as it was. Never throw; any failure keeps the unlabelled transcript.

### 6.2 When it runs

- Only after a **local** engine (Whisper, Parakeet) transcribed a `meeting` (or, from P9, a file) with status `transcribed`, and the queue item's `speakerLabels` is not false. Never for translations, never for cloud results.
- Cloud results keep the cloud's "Speaker N" labels; local and cloud labels are never merged.
- Progress stage "Identifying speakers" / «Визначаємо мовців» is shown only while a model runs; with the tracks rule alone it is too fast to show (Mac shows it only for rule B).

### 6.3 Labels stored and shown

| Label | EN | UK |
|---|---|---|
| Me | Me | Я |
| Others | Others | Інші |

Mac stores the label already localized (`String(localized:)` at labelling time). Keep this (Q34).

Win: `TimedTranscriptSegment.SpeakerLabel` (`Library/Recording.cs`) prefixes "Speaker " to any label that does not start with "speaker", so "Me" would show "Speaker Me" (the Mac `speakerLabel` has the same code [unverified whether the Mac detail shows it]). Windows rule: a label that is not a bare number stays as stored. Change `SpeakerLabel` and `MeetingPresentation.SpeakerNumber` together; update their tests.

### 6.4 Meetings page

Mac `SpeakerLabelsSection` on an unsupported machine: group "Speaker labels on this Mac", switch "Identify speakers" disabled and off, caption "Needs macOS 15 or later. Meetings are labelled Me and Others.". Windows (Q33 default, no model in P6):

| Item | EN | UK |
|---|---|---|
| Group | Speaker labels on this PC [Win text] | Мітки мовців на цьому ПК |
| Switch (disabled, off) | Identify speakers | Розпізнавати мовців |
| Caption | Meetings recorded on this PC are labelled Me and Others. [new, no Mac string] | Зустрічі, розпізнані на цьому ПК, позначаються як «Я» та «Інші». [new] |

Place it in `Main/Pages/MeetingsPage.cs` on the Audio sub-page, where the Mac `AudioSettingsView` has it. No voice-profile row. The key `speakerIdentificationEnabled` (default true) is not written in P6.

### 6.5 Acceptance

- `dotnet test --filter FullyQualifiedName~SpeakerLabels` → the rule-A tests of `SpeakerLabelsTests` pass (rule-B tests listed as dropped in the PR).
- Fixture: a 2-channel WAV with speech on channel 1 at 0-5 s and on channel 2 at 5-10 s, segments 0-5 and 5-10 → labels Me, Others.
- Record only meeting with Whisper, speak into the mic while a video plays, Stop → the row text has `[00:00] Me: …` and `Others: …` lines; in Ukrainian UI «Я:» and «Інші:».
- Cloud meeting → "Speaker 1" labels, no Me/Others.
- Delete the tracks file, transcribe the row again with Whisper → plain transcript, no labels, no error.

---

## 7. Call detection and the meeting prompt (meeting-detection-suggest, meeting-detection-prompt)

Mac: `Core/Services/MeetingJoinMonitor.swift`, `Core/Services/RemoteMediaService.swift:429-462` (browser ids), `App/AppDelegate.swift:501-528`, `App/AppDelegate+Calendar.swift:66-75` (stop offer), `Features/EdgeCommandPanel/EdgeCommandMeetingSuggestionView.swift`, `EdgeCommandPanelController.swift:291-314`, `EdgeCommandPanelModel.swift:117`, `Features/Calendar/CalendarReminderController.swift:127-152, 351+` (`MeetingEndedView`). Tests: `MeetingJoinMonitorTests` 16, `EdgeCommandPanelModelTests` 27 (Swift Testing; the suggestion part), `SettingsStorageProviderTests` (3 for the setting). Screenshot: `panel.prompt`.

### 7.1 Detection logic (port the decision core 1:1)

The Mac monitor has a platform part (Core Audio per-process I/O, ScreenCaptureKit window titles) and a pure part (signals → state → events). Port the pure part to `Diduny.Win.Core/Meetings/Detection/MeetingJoinMonitor.cs` over a snapshot input:

```
CallSnapshot { IReadOnlyList<AppSignal> Apps; int? ForegroundProcessId }
AppSignal { CallClient Client; bool IsBrowser; bool InputActive; bool OutputActive; bool HasCallWindow; bool CallWindowIsForeground }
```

- Clients (raw values and order): `zoom`, `teams`, `googleMeet`, `webex`, `slackHuddle`, `faceTime` (no Windows client; keep the case for the tests). Display names are not localized: Zoom, Microsoft Teams, Google Meet, Webex, Slack, FaceTime.
- Valid: native client → (input AND output) OR (call window AND (input OR output)). Browser → call window AND (input OR output).
- Several valid: foreground call window first, then input+output both active, then the client order above.
- Poll every **1 s**, and at once when a known process starts, comes to the foreground or exits.
- States idle → candidate → prompted → ended. Candidate → prompted only when the same client is still seen **≥ 1 s** later; this emits `joined` (prompt about 1-2 s after the call starts). Another client resets the candidate; losing it while candidate → idle.
- Prompted: each sighting refreshes `lastSeenAt`; **30 s** without one → `ended`, back to idle. No other cooldown.
- `IsCallActive` = state is prompted.
- The setting `meetingSuggestionsEnabled` (default **true** when unset) starts and stops the monitor; off → the monitor does not run and `IsCallActive` is false.

Title rules (lowercased; port the Mac tables):

| Client | Native window title contains | Browser tab title |
|---|---|---|
| Zoom | meeting, webinar, waiting room, joining | "zoom" and (meeting or webinar) |
| Teams | meeting, call, lobby | "microsoft teams" and (meeting or call) |
| Google Meet | — | contains "google meet", or matches `\bmeet\b.*\b[a-z]{3}-[a-z]{4}-[a-z]{3}\b` |
| Webex | meeting, webinar, personal room | "webex" and (meeting or personal room) |
| Slack | huddle | — |

### 7.2 Windows signals (new, `Diduny.Win.Native/Meetings/`)

| Mac | Windows |
|---|---|
| Bundle ids `us.zoom.*`, `com.microsoft.teams*`, `Cisco-Systems.Spark*`, `com.cisco.webexmeetingsapp*`, `com.tinyspeck.slackmacgap*` | Process image names (case-insensitive): Zoom `Zoom.exe`; Teams `ms-teams.exe` (new), `Teams.exe` (classic); Webex `CiscoCollabHost.exe`, `webexmta.exe`, `atmgr.exe`; Slack `slack.exe` [unverified: Webex names on current builds, Q35] |
| Browsers: Brave, Chrome, Edge, Firefox, Safari, Zen | `brave.exe`, `chrome.exe`, `msedge.exe`, `firefox.exe`, `zen.exe` |
| Core Audio per-process running input / output | WASAPI session enumeration: for each active **capture** and **render** endpoint (`IMMDeviceEnumerator::EnumAudioEndpoints(eCapture/eRender, DEVICE_STATE_ACTIVE)`), `IAudioSessionManager2::GetSessionEnumerator`, each `IAudioSessionControl2`: `GetState() == AudioSessionStateActive` and `GetProcessId()`. Capture = input, render = output. |
| Fallback "default input running somewhere" | Fallback when session enumeration fails: `HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone\NonPackaged\<path with # for \>` `LastUsedTimeStop == 0` (and the packaged-app keys) gives input per executable; output counts as false (as the Mac fallback). |
| ScreenCaptureKit window titles (needs permission) | `EnumWindows` over visible, non-cloaked top-level windows with a title; `GetWindowThreadProcessId` → image name. Foreground = `GetForegroundWindow`. No permission is needed. |

Rules:

- Map a session's PID to its client by image name; if the image is `msedgewebview2.exe` or a browser child process, walk the parent chain (`CreateToolhelp32Snapshot`, at most 4 levels) to a known client (new Teams plays audio through WebView2 [unverified]). Chrome and Edge run audio in a utility child process with the same image name; the image name is enough.
- Exclude Diduny's own process and its children (its mic session during a meeting).
- The scan runs on a background thread every 1 s, takes < 20 ms on a normal PC (measure; log the time as a count only), and never runs on the hook thread.
- Register `IMMNotificationClient` and `IAudioSessionNotification` to poll at once on a new session; use a WinEvent hook (`EVENT_SYSTEM_FOREGROUND`, already in `Native/Input/ForegroundAppWatcher.cs`) for foreground changes.
- Privacy: window titles, process paths and app names stay in memory; log only the client id and event (`joined zoom`, `ended`).

### 7.3 Events (port `AppDelegate.swift:515-528`)

On `joined`:

1. Close a "call ended" offer if one shows; if a meeting records, show "Back in the call — still recording" / «Знову в дзвінку — запис триває» for **3 s** on the live panel.
2. If nothing records or processes → show the prompt (7.4).
3. (Calendar acknowledgement: P7.)

On `ended`:

1. Close the prompt of that call.
2. If a meeting records → the stop offer (7.5).

### 7.4 Prompt (spec 04 §5.3, `commandPanel.prompt`, 364 × 229)

| Part | EN | UK |
|---|---|---|
| Accessibility name | Meeting recording suggestion | Пропозиція запису зустрічі |
| Title | Looks like a meeting started | Схоже, почалася зустріч |
| Status | Record it? | Записати її? |
| Segments | Local / Cloud / Record only | Локально / Хмара / Лише запис |
| Engine field | Engine; on Record only "Transcript after Stop" | Рушій; «Транскрипт після зупинки» |
| Switch | Keep suggesting when a meeting starts | Пропонувати запис, коли починається зустріч |
| Buttons | Not now (Esc) · Start recording (Enter, primary) | Не зараз · Почати запис |

- Icon: the generic `person.2` (Fluent `People`); the client's name and icon are **not** shown (Mac).
- Initial segment = Modes "Starts in"; Cloud unavailable → Local; Local not ready → Record only. A segment or engine pick applies to this meeting only and is not written to Settings.
- The switch writes `meetingSuggestionsEnabled` at once; off stops the monitor.
- No auto-hide. Closes on Not now, ×, Esc, Start, the call's `ended`, or when any recording starts.
- Not now only closes the prompt; the monitor stays "prompted" until the call ends, so there is no second prompt in the same call.
- Start → `MeetingController.ToggleAsync` with a start request (segment, engine override) and the configured audio source. Button order: the Windows dialog order (primary on the left, DECISIONS 11) applies to dialogs; the prompt is a panel and keeps the order of the screenshot (Not now left, Start right), as spec 04 §5.3 already says.
- The prompt never takes focus by itself (no-activate window). Enter and Esc work after the user clicks into it (spec 04 keyboard rules).

### 7.5 Call-ended offer (port `MeetingEndedView`)

- When: `ended` while a meeting (not a meeting translation [unverified: Mac checks `meetingRecordingState` only]) records.
- Window 380 × 160, top-right of the work area of the active monitor, 20 px margin, topmost, no-activate (reuse `Native/Overlay/NoActivateWindow.cs`). Not a toast (Q44).
- Title "Looks like the call ended" / «Схоже, дзвінок завершився». Message "%@ stopped. Diduny is still recording. If you rejoin, recording just continues." / «%@ зупинився. Diduny досі записує. Якщо ви повернетеся, запис просто продовжиться.» (`%@` = client display name).
- Buttons "Keep recording" / «Продовжити запис» (Esc) and "Stop recording" / «Зупинити запис». Stop stops that meeting only if it is still the same recording id.
- `joined` again closes the offer (7.3).

### 7.6 Acceptance

- `dotnet test --filter FullyQualifiedName~MeetingJoinMonitor` → 16 ported tests pass (with Windows snapshot fakes).
- 00-plan exit check: join a Teams meeting (new Teams) → the prompt shows within 3 s; Start recording → meeting starts in the chosen segment.
- Turn "Keep suggesting" off in the prompt → next Teams call shows no prompt; Modes › Meeting "Suggest recording" is off.
- Google Meet in Chrome, Edge and Firefox → prompt; a YouTube video with the mic idle → no prompt.
- Zoom call → prompt; Not now → no second prompt in this call; leave and join a new call 40 s later → prompt again.
- Record a meeting, leave the Teams call → after ~30 s the call-ended offer; rejoin → offer closes, "Back in the call — still recording" for 3 s.
- Diagnostics export and logs after these tests → no window title, no process path.

---

## 8. Stop after silence in a meeting (Q2 follow-up)

Mac: `App/AppDelegate+SilenceAutoStop.swift:45-71`, `Core/Calendar/CalendarMeeting.swift:248-252` (`silenceStopHeld`). Spec 03 §1.6.

- Detector: replace the stand-in `MeetingControllerDependencies.IsSpeech` (energy detector, `OPEN-QUESTION` in `MeetingController.cs`) with Silero VAD (on 0.5 / off 0.35) from P5 (spec 10 §2), fed by the mixed 16 kHz samples.
- Hold: while `ICallActivity.IsCallActive` (section 7) the stop is held: no countdown, and a due stop restarts the silence timer. The calendar part of `silenceStopHeld` is P7.
- Default: `meetingSilenceAutoStopEnabled` unset reads **true** again (Mac default; `SettingsStore.Meetings.cs` reads false today with `OPEN-QUESTION Q2`). Remove the Q2 comments in `SettingsStore.Meetings.cs` and `MeetingsPage.cs:229`. Mention it in the 1.2 What's new (Q36).
- Meeting translation uses its own keys (4.6).

Acceptance:

- Fresh settings, Teams call with 70 s of silence → no countdown, no stop (held).
- Same with "Suggest recording" off (no detector) → countdown 3, 2, 1, auto-stop at 60 s.
- A YouTube video with speech playing → no stop (Silero hears speech in the system channel).

---

## 9. Tray: work board, Input submenu, Meeting Translation (tray-work-board, tray-input-processing)

Mac: `Features/MenuBar/MenuBarContentView.swift` (`StatusMenuBuilder.items()` 138-156, recording items 308-330, `workItems` 285-298, `inputItem` 403-440, `MenuBarProcessingModeSelection` 7-35), `Core/Services/ProcessingBoard.swift`, `Core/Services/QueueProgress.swift:79`. Tests: `ProcessingLanesTests` 4 (`@Test`). Spec 05 §2.3 gives the full menu table.

### 9.1 Processing board (port `ProcessingBoard`, without notes)

- Work `{recordingID, kind, lane, startedAt, progress?}`; kind `transcription` or `translation` (`notes` is P7); lane `onThisMac` (Win: `OnThisPc`) or `cloud`.
- `Start(id, kind, lane)`, `Update(id, progress)`, `Finish(id, kind)`; `ordered` by `startedAt`, oldest first. No row limit.
- Line (`ProcessingBoard.line`):

| Case | EN | UK |
|---|---|---|
| Transcribe, this PC | Transcribing "%@" on this PC [Win text] | Транскрибуємо "%@" на цьому ПК |
| Transcribe, cloud | Transcribing "%@" in the cloud | Транскрибуємо "%@" у хмарі |
| Translate, this PC | Translating "%@" on this PC [Win text] | Перекладаємо "%@" на цьому ПК |
| Translate, cloud | Translating "%@" in the cloud | Перекладаємо "%@" у хмарі |

- Title: the row's display title, else "Recording" / «Запис»; longer than 40 characters → 39 + "…".
- Progress: when a percent is known, append `", " + "%lld%%"`; percent = `QueueProgressFormatter.percent` rounded down; cloud estimates capped at 95 % (`CloudTranscriptionEstimate.maxFraction`).
- Who publishes: the meeting queue (3.4), P5 dictation recovery and local jobs [unverified which P5 jobs run in a queue], meeting translation `translate`/`translateParts`.

### 9.2 Menu order (Windows, extends spec 05 §2.3)

1. Dictation, Translation, Meeting, **Meeting Translation %@** (new; disabled while another mode records or processes).
2. When the board is not empty: separator, header "Working on" / «Зараз у роботі», one row per work item. Click → open the main window on that recording (`MainWindow` Recordings, select id). No cancel or retry in the menu (Mac).
3. Separator, **Input** submenu, separator.
4. Open Diduny, Recordings, separator, Check for Updates…, Settings…, Exit (unchanged; Notes, Clipboard and Batch stay out until P7/P9).

### 9.3 Input submenu

- Parent: "Input: %@ · %@" / «Введення: %@ · %@» = microphone name (or "System Default" / «Як у системі») · "Cloud" / «Хмара» or "Local" / «Локально» (Local whenever the provider is not Cloud).
- Header "Processing" / «Обробка», radio items Cloud and Local. Pick → `ModeEngineRules.useOneEngineForEverything` (P5): Cloud = Diduny Cloud, Local = Whisper. Neither is checked when the modes use different engines. Cloud while signed out → overlay "Log in to use cloud processing" / «Увійдіть для хмарної обробки» for **3.0 s** and open Account; do not switch. Local with no Whisper model → open Engines › Local models [unverified Mac behaviour; Mac `.whisper` pick does not check readiness].
- Header "Microphone" / «Мікрофон», radio "System Default" / «Як у системі» (sets `preferredDeviceUID = null`; checked when the effective device is the default), then one radio item per active capture endpoint (`IMicrophoneList`, as in Settings › Audio). Label = endpoint friendly name; the default device adds " — Default" (UK " - за замовчуванням", Mac text as found). No transport suffix (Q40).
- Pick → writes `preferredDeviceUID` (spec 08 §9); the next recording uses it; a running recording is not changed.

### 9.4 Windows

- `Native/Shell/TrayIcon.cs`: extend `TrayMenuItem` with `Children` (submenu, `MF_POPUP`), `Checked` (radio check: `MFT_RADIOCHECK` + `MFS_CHECKED` via `InsertMenuItem`), `IsHeader` (disabled item, `MFS_DISABLED`; Win32 menus have no section headers). No icons (Q39). Keep the build-on-open rule.
- `Services/AppHost.BuildTrayMenu`: add the items; read the board snapshot on open. Rows are plain text, so the tooltip carries nothing private.
- Access keys (spec 05): Meeting Translation `N`, Input `I`; UK keys picked from the UK labels, unique per menu.

### 9.5 Acceptance

- 00-plan exit check: queue two meetings for cloud transcription and one Whisper job → the tray shows "Working on" with three rows, oldest first, Whisper row "on this PC"; clicking a row opens that recording; when all finish, the block is gone the next time the menu opens.
- A 60-character title → cut to 39 characters + "…".
- Input → Local with Whisper downloaded → every mode's engine is Whisper (Modes page shows it); Input → Cloud signed out → the 3 s overlay and the Account page.
- Input → pick a USB headset → next dictation records from it; the menu shows it checked.
- Meeting Translation tray item starts, stops and shows "Processing Meeting Translation…".

---

## 10. Account extras (account-add-email, account-notification-prefs, account-telegram-bot)

Mac: `Features/Settings/AccountSettingsView.swift`, `GoogleAccountViews.swift:108,161`, `AddEmailRow.swift`, `TelegramSettingsSection.swift`, `NotificationsSettingsSection.swift`, `BillingSettingsSection.swift:111`, `Core/Services/AuthService.swift:81-88, 265-312, 355-388`, `Core/Services/NotificationPrefsService.swift`. Tests: `AuthServiceTests` (4 add-email tests at :591, :619, :640, :658; Telegram :728), `NotificationPrefsServiceTests` 2 (`@Test`). Screenshot: `settings.account`. API: spec 07 §4.5, §10, §12.

### 10.1 Page order (signed in)

1. Account card (P1) and the dev-only proxy row.
2. **Sign-in methods** / «Способи входу» (new): row "Email code" / «Код з листа», caption "A code sent to %@." / «Код, надісланий на %@.», value "On" (green) — or, when the account has no email, the Add an email row (10.2). The Google row is Q38.
3. **Telegram** (new, 10.3), when the server has a bot.
4. **Notifications** (new, 10.4), when Telegram is linked.
5. Plan (P4 `BillingSection`), Cloud usage (P1). (Usage and Analytics: not in P6 [unverified phase].)

### 10.2 Add an email

Shown in Sign-in methods when `user.email` is null, and in the Plan group when `BillingService.NeedsEmail` (replaces the `Billing_NeedsEmail` note with the row).

| State | Item | EN | UK |
|---|---|---|---|
| reason (Sign-in methods) | caption | No email yet. You add one before your first payment; it also lets you back in if you lose Telegram. | Email ще не додано. Його треба додати перед першою оплатою, а ще він допоможе повернути доступ, якщо зникне Telegram. |
| reason (Plan) | caption | Add an email to pay: the receipt goes there, and it lets you back in if you lose Telegram. | Щоб оплатити, додайте email: туди прийде чек, і з ним можна повернути доступ, якщо зникне Telegram. |
| 1 | row title | Add an email | Додати email |
| 1 | field (width 200) | placeholder "Your email address", name "Email address" | «Ваша електронна адреса», «Електронна адреса» |
| 1 | button | Send Code (disabled when invalid or busy; Enter sends) | Надіслати код |
| 2 | row title | Enter the code sent to %@. | Введіть код, надісланий на %@. |
| 2 | caption | Diduny checks the code when you type the sixth digit. | Diduny перевіряє код, щойно ви введете шосту цифру. |
| 2 | field (width 140) | placeholder "6-digit code", name "Code from the email"; digits only, max 6, verify at 6 | «6-значний код», «Код із листа» |
| 2 | buttons | Resend Code · Change email | Надіслати код повторно · Змінити адресу |
| busy | spinner name | Sending the code / Checking the code | Надсилаємо код / Перевіряємо код |
| done (Plan) | note | Email added. Choose a plan again to pay. | Email додано. Щоб оплатити, оберіть план ще раз. |

Calls (Bearer, through `AuthService.PerformWithAuth`): `POST /api/v1/auth/email/link/send` `{email}`, `POST /api/v1/auth/email/link/verify` `{email, otp}`; email trimmed and lower-cased. Success → `userEmail` = `user.email` of the response, else the typed address. 409 with `email_already_set` → refresh the account (`/auth/me`); the row goes.

| Status | EN | UK |
|---|---|---|
| 409 `email_taken` | This email belongs to another Diduny account. | Цей email належить іншому акаунту Diduny. |
| other 409 | This account already has an email. | У цього акаунта вже є email. |
| 429 | Too many attempts. Try again in a few minutes. | Забагато спроб. Спробуйте ще раз за кілька хвилин. |
| 422 on verify | Wrong or expired code. Check the latest email, or resend the code. | Неправильний або застарілий код. Перевірте останній лист або надішліть код ще раз. |
| 400 on send | Enter a valid email address. | Введіть коректну електронну адресу. |
| other | Couldn't add the email. Try again. | Не вдалося додати email. Спробуйте ще раз. |

A verify error clears the code field; the error shows in red under the row. A 422 here is not a session error (never signs out; Mac test `test_aWrongCodeWhenAddingAnEmailIsNotASessionError`).

### 10.3 Telegram bot

- `GET /api/v1/telegram/link` → `{linked, username?}`; 404 → hide the group. Read when the Account page loads and each time the main window is activated (Mac: on `didBecomeActive`; no timer) (Q42).
- Heading "Telegram"; row "Telegram bot" / «Бот у Telegram».
- Not linked: caption "Send or forward voice messages to the Diduny bot and get their text back. Uses your cloud hours." / «Надсилайте або пересилайте голосові боту Diduny й отримуйте їхній текст. Витрачає ваші хмарні години.»; button "Connect Telegram" / «Під'єднати Telegram» → `POST /api/v1/telegram/link-code` `{}` → `{url}`; open only an `https` URL with host `t.me` (`Launcher`/`ShellExecute`), else the error. Error "Couldn't connect Telegram. Try again." / «Не вдалося під'єднати Telegram. Спробуйте ще раз.»
- Linked: caption "@%@. Send or forward voice messages to the bot. It replies with text." / «@%@. Надсилайте або пересилайте голосові боту, і він відповість текстом.», or without username "Send or forward voice messages to the bot. It replies with text." / «Надсилайте або пересилайте голосові боту, і він відповість текстом.»; button "Disconnect" / «Від'єднати» → `DELETE /api/v1/telegram/link`; state from the body, or `linked: false` if unreadable. Error "Couldn't disconnect Telegram. Try again." / «Не вдалося від'єднати Telegram. Спробуйте ще раз.»
- A spinner replaces the button while a call runs. Never log the username or the URL.

### 10.4 Notifications

- Shown only when Telegram is linked. Heading "Notifications" / «Сповіщення».
- `GET /api/v1/notifications/prefs` → `{kind: bool}`. No client defaults: a missing kind shows off. All switches disabled until the first read succeeds. Cleared when the account id changes.
- A switch change updates at once and sends `PUT` with only that kind (`{"news": true}`); the response (all kinds) replaces the local copy. Any error: "Couldn't update notifications. Try again." / «Не вдалося оновити сповіщення. Спробуйте ще раз.» and the switch goes back.

| Kind | Title / caption EN | UK |
|---|---|---|
| `quotaLow` | Cloud hours running out / When 15 minutes of cloud time are left this month. | Закінчуються хмарні години / Коли цього місяця лишиться 15 хвилин хмарного часу. |
| `quotaExhausted` | Cloud hours used up / When this month's cloud time is used up. | Хмарні години вичерпано / Коли хмарний час цього місяця вичерпано. |
| `billingFailed` | Payment problems / When a renewal charge doesn't go through. | Проблеми з оплатою / Коли не вдалося списати оплату за продовження. |
| `subscriptionEnding` | Subscription ending / Three days before a cancelled subscription ends. | Підписка закінчується / За три дні до кінця скасованої підписки. |
| `news` | News / Big updates, every few weeks at most. | Новини / Великі оновлення, не частіше ніж раз на кілька тижнів. |

### 10.5 Windows

- Core: `Session/AuthService.cs` gains `SendEmailLinkCodeAsync`, `VerifyEmailLinkAsync`, `GetTelegramLinkAsync`, `CreateTelegramLinkCodeAsync`, `UnlinkTelegramAsync` (Mac names `refreshTelegramLink`, `telegramConnectURL`, `unlinkTelegram`). New `Net/NotificationPrefsService.cs` (port, 2 tests).
- Fixtures first (AGENTS: "first change a fixture in `shared/api/`"): add `auth.email-link.send.request.json`, `auth.email-link.verify.request.json`, `auth.email-link.error.response.json` (409 `email_taken`), `notifications.prefs.response.json`, `notifications.prefs.request.json`. The Telegram fixtures exist. Roman reviews the fixture commit.
- UI: `Main/Pages/AccountPage.xaml(.cs)` adds three groups; keep the `SettingsRow` controls and the write-at-once rule. `MainWindow.Activated` → Telegram refresh when the Account page is open.
- Privacy: never log the email, the code, the Telegram username or URLs; log status codes only.

### 10.6 Acceptance

- Ported `AuthServiceTests` add-email (4) and Telegram (1) tests, `NotificationPrefsServiceTests` (2) pass against the fixtures.
- Account made through Telegram (test account without email) → Sign-in methods shows "Add an email"; send, type the 6 digits → verify runs without a button press; the row becomes "Email code · On".
- Email of another account → "This email belongs to another Diduny account."
- Connect Telegram → the browser opens `https://t.me/...`; after linking in Telegram, switch back to Diduny → the row shows "@username" and the Notifications group appears.
- Toggle News off → `PUT {"news": false}`; reopen the page → still off.
- Proxy without a bot (404) → no Telegram group, no Notifications group.
- Parity captures of the Account page vs `settings.account` (4 × 2 scales).

---

## 11. Data written and shared contracts

### 11.1 Settings keys (add to spec 08 §9 when this spec is accepted)

| Key | Type | Default | Section |
|---|---|---|---|
| `meetingTranscriptMode` | `thisMac` / `cloud` / `recordOnly` | `cloud` | 1 |
| `sttJobDefault.meeting.thisMac`, `.cloud`, `.recordOnly` | provider JSON | Whisper / Diduny Cloud / Whisper | 1 |
| `sttJobDefault.meetingTranslation` | provider JSON | Diduny Cloud | 4 |
| `meetingTranslationSilenceAutoStopEnabled`, `meetingTranslationSilenceAutoStopSeconds` | bool, number | unset → meeting values | 4, 8 |
| `meetingTranslationShowOriginal` | bool | false | 4 |
| `meetingSuggestionsEnabled` | bool | true (spec 08 §9 said P7; it is P6) | 7 |
| `meetingSilenceAutoStopEnabled` | bool | true (unset reads true again) | 8 |
| `meetingTranslation` shortcut | P2 shortcut store | none | 4 |

`speakerIdentificationEnabled` is not written in P6 (Q33).

### 11.2 Files and rows

| What | Change |
|---|---|
| `recordings_metadata.json` | `meetingTranslation` rows (`translationTargetLanguageCode`, status `translated`); Me/Others in `transcriptSegments[].speaker` and in `transcriptionText`; `generatedTranscriptProvenance.provider` = the engine that made the text (for parts: [unverified: which engine the Mac writes for a mixed meeting; read `RecordingQueueService` parts completion]) |
| `processing_queue.json` | entries `transcribe` / `transcribeDiarize` / `translate` with `engineOverride`, `speakerLabels`; parts actions are not journaled |
| `InProgressRecordings\<uuid>\manifest.json` | `type: meetingTranslation` for translation meetings (exists) |
| Logs | client ids, engine ids, span counts, queue lanes, status codes. Never titles, names, emails, usernames, URLs, transcript text. |

### 11.3 Meeting contract (file shared by the streams)

All streams add this file **byte-identical** in their first commit, so the merge is clean. Nobody edits it later in P6; a change after merge is its own PR. Path: `windows/src/Diduny.Win.Core/Meetings/MeetingContracts.cs`.

```csharp
using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Library;

namespace Diduny.Win.Core.Meetings;

/// <summary>Plain meeting or Translate meeting. One meeting runs at a time.</summary>
public enum MeetingKind { Meeting, Translation }

/// <summary>How a meeting starts: shortcut, tile, tray, prompt. Null fields read Settings › Modes.</summary>
public sealed record MeetingStartRequest(
    MeetingKind Kind = MeetingKind.Meeting,
    MeetingSegment? Segment = null,
    string? EngineOverride = null,
    TranslationLanguagePair? Pair = null);

// Port of: DetectedMeeting.Client (Diduny/Core/Services/MeetingJoinMonitor.swift)
public enum CallClient { Zoom, Teams, GoogleMeet, Webex, SlackHuddle, FaceTime }

public enum CallEventKind { Joined, Ended }

public sealed record CallEvent(CallEventKind Kind, CallClient Client, string DisplayName);

/// <summary>The call detector. IsCallActive holds the meeting silence stop (spec 11 section 8).</summary>
public interface ICallActivity
{
    bool IsCallActive { get; }

    event Action<CallEvent>? Changed;
}

// Port of: ProcessingBoard.Work.Kind / Lane (Diduny/Core/Services/ProcessingBoard.swift), without notes (P7).
public enum WorkKind { Transcription, Translation }

public enum WorkLane { OnThisPc, Cloud }

/// <summary>The tray "Working on" rows. Any thread.</summary>
public interface IProcessingBoard
{
    void Start(Guid recordingId, WorkKind kind, WorkLane lane);

    /// <summary><paramref name="fraction"/> 0...1, or null when unknown.</summary>
    void Update(Guid recordingId, WorkKind kind, double? fraction);

    void Finish(Guid recordingId, WorkKind kind);
}

/// <summary>Me / Others from the tracks file (spec 11 section 6). Never throws; returns the input when it cannot label.</summary>
public interface IMeetingSpeakerLabeler
{
    Task<(string Text, IReadOnlyList<TimedTranscriptSegment> Segments)> LabelAsync(
        Recording recording,
        string text,
        IReadOnlyList<TimedTranscriptSegment> segments,
        CancellationToken cancellationToken);
}
```

---

## 12. Open questions (new, with proposed defaults)

Agents build with the default and mark code `// OPEN-QUESTION Qn`. Add these to `OPEN-QUESTIONS.md` when Roman reviews this spec.

| # | Question | Proposed default | Section |
|---|---|---|---|
| Q32 | 00-plan exit check: "the saved translation has Me/Others labels". The Mac puts Me/Others only on local-engine meeting transcripts; a cloud meeting translation keeps "Speaker N". | Mac parity. Reword the exit check: "the saved translation has speaker labels; a Whisper meeting has Me/Others". | 4.7, 6.2 |
| Q33 | Voice-model diarization and the voice profile (spec 09 P6) vs "deferred by the jury" (00-plan). | Not in P6. Tracks rule only; the "Identify speakers" switch shows disabled with the Windows caption. | 0.3, 6.4 |
| Q34 | Me/Others are stored in the UI language at labelling time (Mac), so a later language change shows mixed labels. | Mac parity (store localized). | 6.3 |
| Q35 | Windows process names of the call apps (Webex, new Teams through WebView2) and the browser list. | The lists in 7.2; testers confirm names on current builds; no Opera or Arc (Mac list). | 7.2 |
| Q36 | Meeting silence stop: unset reads true again in P6, so upgraded users get auto-stop after 60 s of silence (held during a detected call). | Yes, Mac default; say it in the 1.2 What's new. | 8 |
| Q37 | Meeting panels: the Mac code has "Copy new" (copies the text since the last copy); the screenshots and the P3 Windows panel show "Copy" (all). | Keep "Copy" (all) as the screenshots show; Roman decides. | 4.4 |
| Q38 | Sign-in methods "Google" row (link Google to a signed-in account): no endpoint in spec 07. | Not in P6; the group shows only Email code / Add an email. | 10.1 |
| Q39 | Tray menu rows have icons on the Mac (`waveform`). Win32 menus need bitmaps per item. | No icons. | 9.4 |
| Q40 | Input submenu: the Mac adds the transport type (USB, Bluetooth) to device names; Windows endpoints have no such field, the friendly name often includes it. | Friendly name only, plus " — Default". | 9.3 |
| Q41 | Translate meeting has no default shortcut (DECISIONS). Should the Modes row offer a recorder? | Yes, an empty recorder; recorded chords follow the physical Left Ctrl + Left Alt rule. | 4.1, 4.6 |
| Q42 | Telegram link refresh: Mac reads it when the app becomes active, no polling. | Read on Account page load and on main-window activation; no timer. | 10.3 |
| Q43 | Call detection reads window titles of all apps (in memory only). The Mac needs Screen Recording permission for this; Windows needs none. Tell the user? | On by default (Mac default); the Modes row caption is enough; no new consent step. | 7.2 |
| Q44 | The call-ended offer: a Windows toast (DECISIONS 11) or a small panel like the Mac? | Small no-activate panel top-right (toasts can be hidden by Focus Assist and cannot hold two buttons reliably for an unpackaged app). | 7.5 |
| Q45 | Meeting translation after a crash: recovery queues `translate`. With a non-cloud engine the Mac transcribes then translates; Windows has no queue journal for it before P6. | Journal `translate` with `engineOverride` (3.4). | 4.7 |

---

## 13. Work split for parallel agents

Five streams start from the same base commit (the P5 integration commit after spec 10 §19.7, with this spec), each in its own worktree and PR. Agents (`windows/.claude/agents/`): `core-port`, `windows-native-input`, `windows-audio`, `winui-dev`.

### 13.1 Shared files: touch minimally

| File | Rule |
|---|---|
| `Meetings/MeetingContracts.cs` | Each stream adds it byte-identical to 11.3 in its first commit. Nobody edits it. |
| `Strings/en-US/Resources.resw`, `Strings/uk-UA/Resources.resw` | Add keys only, with the stream's prefix (`MeetingEngine_`, `MeetingTr_`, `Speakers_`, `Prompt_`, `Tray_`, `Account_`), after the last key of that prefix or at the end. Keep both sides on conflict. `LocalizationParityTests` must pass. |
| `SettingsStore.cs` | Do not edit. Partial files per stream: `SettingsStore.MeetingEngines.cs` (S1), `SettingsStore.MeetingTranslation.cs` (S2), `SettingsStore.MeetingDetection.cs` (S3). `SettingsStore.Meetings.cs` (silence default): S1 only. |
| `Meetings/MeetingController.cs` | S1 owns it. S1's **first** commit makes the class `partial`, adds `MeetingStartRequest` overloads of `ToggleAsync`/`StartAsync` that ignore unknown kinds, and adds the `ICallActivity`, `IProcessingBoard`, `IMeetingSpeakerLabeler` dependencies as `init` properties with no-op defaults. S2 cherry-picks that commit and adds `MeetingController.Translation.cs` only. |
| `Meetings/MeetingPorts.cs` (`IMeetingFeedback`) | S1 adds its members; S2 adds its members in a separate block `// P6 S2`. Default interface implementations (no-op) so fakes keep compiling. |
| `Services/AppHost.cs`, `Services/MeetingComposition.cs` | One wiring block per stream, marked `// P6 S<n>`. |
| `EdgePanel/EdgePanelController.cs`, `EdgePanelView.xaml` | S1 owns the meeting live content; S2 adds the Translate meeting content and tile in its own partial file `EdgePanelController.TranslateMeeting.cs`; S3 adds the prompt in `EdgePanelController.Prompt.cs`. XAML: each stream adds its own named `Grid` at the end of the content host. |
| `Main/Pages/ModesPage.cs` | S1 the Meeting rows (except "Suggest recording"), S3 the "Suggest recording" row (one line in S1's list, merged last), S2 the Translate meeting row. |
| `Diduny.Win.Native/NativeMethods.txt` | Append lines; union on conflict. |

Merge order into the integration branch: **S5 → S4 → S3 → S1 → S2**. Each later stream merges the earlier ones before its last check.

### 13.2 S1: Meeting engines, switch, queue and silence (`core-port` + `windows-audio` + `winui-dev`)

Owns: `Diduny.Win.Core/Meetings/Engine/`, `MeetingController.cs`, `MeetingAdapters.cs` (queue → `MeetingTranscriptionQueue`), `SettingsStore.MeetingEngines.cs`, `SettingsStore.Meetings.cs`, meeting live content in `EdgePanelController`, Modes Meeting rows. Sections 1, 2, 3, 5, 8.

```
Add MeetingContracts.cs as 11.3; make MeetingController partial + start-request overloads + no-op deps; publish this commit first → verify: file byte-identical to the spec block (diff); dotnet test of the existing Meeting* tests passes unchanged
Port MeetingEngineController with fake ILiveTranscribers → verify: MeetingEngineControllerTests 14 + LiveTranscriptCommitTests 2 + WhisperHoldTests 1 pass
Meeting events in MeetingSwitchMachine (P5 type) → verify: MeetingSwitchMachineTests 24 pass (drops listed)
CloudMeetingLiveTranscriber over the P3 session; one-span meeting through the controller → verify: RealtimeSessionContractTests and MeetingControllerTests unchanged and green
Segment routing (1.1) + Modes Meeting rows (1.2) → verify: parity captures vs settings.modes-meeting (4 × 2 scales)
Mixed Stop: Parts / Whole / SaveOnly + stop lines → verify: MeetingStopPlanTests 18 still pass; controller test "Cloud 5 s, Local 5 s" composes in time order
MeetingTranscriptionQueue: actions, lanes, journal, parts slicing, board publishing, speaker-labeler call → verify: MeetingQueueSeamTests 11 pass; journal test: parts not written
Panel: Local segment, markers, gap notes, battery/offline/quota lines → verify: 2.5 checks on Windows 11
Silence: Silero + ICallActivity hold + default true → verify: section 8 checks
00-plan check "switch Cloud to local mid-meeting keeps earlier live text" → verify: 3.6 checks pass
```

Depends on: P5 S1 (engines, Whisper, VAD) and P5 S3 (switch machine, fan-out, WavSlice) merged; fakes before.

### 13.3 S2: Meeting translation (`core-port` + `winui-dev`)

Owns: `Diduny.Win.Core/Meetings/Translation/` (`TranslateMeetingTranscript`, token filter, panel model, `TranslatePlan` use), `MeetingController.Translation.cs`, `SettingsStore.MeetingTranslation.cs`, `EdgePanelController.TranslateMeeting.cs` (tile + live content), the tray Meeting Translation item (one block in `AppHost`), the Modes Translate meeting row. Section 4.

```
Cherry-pick S1's first commit → verify: build passes; MeetingContracts.cs byte-identical
Port TranslateMeetingTranscript + filterMeetingTranslatedTokens → verify: TranslateMeetingTranscriptTests 6 pass
Panel model (Between, Engine, caption, Show original) → verify: TranslateMeetingPanelModelTests 7 pass
Start/Stop/cancel in MeetingController.Translation.cs over the P3 cloud session (S1 controller after merge) → verify: controller tests: two_way config, saved text only translated tokens, status translated, no chapter key
After-Stop translate via queue (non-cloud engines, empty live text) → verify: TranslationAfterStopTests 9 + RecoveryMeetingTranslationTests 1 pass
Tile, live panel content, tray item, Modes row → verify: parity captures vs live.meeting-translation and settings.modes-meeting (Translate meeting row)
After S1 merge: engine switch in translation (translateParts) → verify: TranslatePlanTests 5 pass; 4.7 checks pass on Windows 11
```

Depends on: S1's first commit (cherry-pick); S1 merged for the last step.

### 13.4 S3: Call detection, prompt and call-ended offer (`windows-native-input` + `windows-audio` + `winui-dev`)

Owns: `Diduny.Win.Core/Meetings/Detection/` (`MeetingJoinMonitor` port, title rules, `ICallActivity` implementation), `Diduny.Win.Native/Meetings/` (`AudioSessionScanner`, `CallWindowScanner`, `ConsentStoreMicReader`, process-parent walk), `SettingsStore.MeetingDetection.cs`, `EdgePanelController.Prompt.cs`, `Diduny.Win/Meetings/CallEndedWindow.cs`, the Modes "Suggest recording" row. Section 7.

```
Add MeetingContracts.cs as 11.3 → verify: byte-identical
Port MeetingJoinMonitor decision core over CallSnapshot → verify: MeetingJoinMonitorTests 16 pass with snapshot fakes
Title rules incl. the Meet code regex → verify: table tests for every row of 7.1 (positive and negative)
AudioSessionScanner (capture + render endpoints, PID → image, WebView2 parent walk, own PID excluded) → verify: Native test harness prints "chrome input+output" during a Meet test call and nothing for a YouTube video with the mic idle
CallWindowScanner + ConsentStore fallback → verify: harness lists Teams and Zoom call windows; scan time < 20 ms (logged count)
Setting + Modes row + start/stop of the monitor → verify: SettingsStore test default true; toggle stops the poll (no scan logged)
Prompt in the edge panel → verify: parity captures vs panel.prompt (4 × 2 scales); Enter/Esc after a click
Start route from the prompt (MeetingStartRequest) → verify: controller fake receives segment + engine override
Call-ended offer + "Back in the call" → verify: 7.6 checks on Windows 11 with Teams, Zoom, Meet in Chrome/Edge/Firefox
Privacy → verify: LogPrivacyTests extended with a window title and a process path; diagnostics export has neither
```

Depends on: nothing (the controller takes `MeetingStartRequest` from the contract; S1 wires `ICallActivity` into the silence hold).

### 13.5 S4: Speaker labels and tray (`core-port` + `winui-dev`)

Owns: `Diduny.Win.Core/Meetings/Speakers/` (`MeetingTracksReader`, `SpeakerLabeling` rule A, `DiarizedTranscriptFormatter`, `IMeetingSpeakerLabeler` implementation), `TimedTranscriptSegment.SpeakerLabel` and `MeetingPresentation.SpeakerNumber` changes, the Meetings page "Speaker labels on this PC" group, `Diduny.Win.Core/Processing/ProcessingBoard.cs` (`IProcessingBoard`), `Native/Shell/TrayIcon.cs` (submenus, checks, headers), the tray menu block in `AppHost`. Sections 6, 9.

```
Add MeetingContracts.cs as 11.3 → verify: byte-identical
Port MeetingTracksReader + SpeakerLabeling rule A + formatter → verify: SpeakerLabelsTests rule-A cases pass (count and drops in the PR); fixture test Me 0-5 s / Others 5-10 s
Label display (no "Speaker Me") → verify: RecordingModelTests and MeetingPresentationTests updated and green
Meetings page group → verify: parity capture of the Audio sub-page; the switch is disabled
Port ProcessingBoard (no notes) + line text → verify: ProcessingLanesTests 4 pass; title cut test (40 → 39 + "…")
TrayIcon submenu / radio / header support → verify: Native test builds a menu with a submenu and a checked radio item (GetMenuItemInfo reads MFT_RADIOCHECK, MFS_CHECKED)
Tray menu: Working on, Input submenu (Processing, Microphone), Meeting Translation slot → verify: 9.5 checks with a fake board; screenshot of the menu in EN and UK
```

Depends on: P5 S1 (`ModeEngineRules.useOneEngineForEverything`) for the Processing radio; S1 publishes to the board after merge.

### 13.6 S5: Account extras (`core-port` + `winui-dev`)

Owns: `shared/api/` new fixtures (10.5), `Session/AuthService.cs` (email link, Telegram), `Net/NotificationPrefsService.cs`, `Main/Pages/AccountPage.xaml(.cs)`, `Main/Pages/BillingSection.cs` (needs-email row). Section 10.

```
Fixtures for email link and notification prefs → verify: fixture PR commit reviewed by Roman; README in shared/api lists them
AuthService email link + Telegram calls → verify: ported AuthServiceTests (4 add-email + 1 Telegram) pass against fixtures and FakeProxy
NotificationPrefsService → verify: NotificationPrefsServiceTests 2 pass
Account page groups (Sign-in methods, Telegram, Notifications) + Billing needs-email row → verify: parity captures vs settings.account (4 × 2 scales)
Refresh on main-window activation → verify: manual: link in Telegram, switch back → username shows without reopening the page
Privacy → verify: LogPrivacyTests: no email, code, username or t.me URL in logs
```

Depends on: nothing.

### 13.7 Integration and P6 exit

```
Merge S5, S4, S3, S1, S2 in that order → verify: dotnet build and dotnet test of Diduny.Win.sln pass; dotnet format --verify-no-changes passes
Run the 00-plan P6 exit checks (with Q32's wording) on Windows 11 → verify: each check passes; Windows 10 22H2 differences written down
65-minute Teams call with one Cloud → Local → Cloud switch, two chapters, call-ended offer at the end → verify: one row, chapters, transcript in order, no stuck queue entry
parity-reviewer on Modes (Meeting, Translate meeting), live.meeting-translation, panel.prompt, Account, Meetings › Audio, tray menu → verify: no blocker or high finding left open
Update spec 08 §9, spec 05 §2.3, spec 04 §5.3 note and OPEN-QUESTIONS.md with sections 11-12 → verify: Roman reviews the doc PR
```
