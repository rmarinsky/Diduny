# 01. Dictation

Status: draft for the Windows build (phase P1).
Source of truth: the Mac code at the commit of this handoff. File paths are relative to `Diduny/`.
Binding decisions: `docs/windows-handoff/DECISIONS.md` (stack, shortcuts v4, phases).
Data model: `specs/08-data-model.md` (written by another agent; referred to by name only).

Dictation records the microphone, turns speech into text through Diduny Cloud, and pastes the text into the app that is in front.

Conventions in this file:

- "Mac:" gives the Mac fact and the Swift source.
- "Win:" gives the Windows rule.
- [unverified] marks a fact that this author could not confirm in the Mac code.
- [no UK string] marks a message that the Mac shows in English only, because `Resources/uk.lproj/Localizable.strings` has no entry. A proposed UK text follows. Roman must approve it.

---

## 1. User-visible behaviour

### 1.1 Entry points

| Entry point | Windows default | Mac source | Behaviour |
|---|---|---|---|
| Hold to talk | Hold **Right Alt** for the hold delay | `PushToTalkService`, `AppDelegate+Hotkeys.setupPushToTalk` | Recording starts after the hold delay. Release stops it. |
| Hands-free | Tap **Right Alt** twice | same | First double tap starts. Next double tap stops. |
| Edge panel tile | "Transcribe" tile, caption "Voice → text" | `EdgeCommandPanelController+Actions` (`.transcribe` → `toggleRecording()`) | Toggles: idle → start, recording → stop, processing → cancel. |
| Tray menu item | "Dictation" / "Stop Dictation" / "Processing Dictation…" | `Features/MenuBar/MenuBarContentView.recordingTitle` | Toggles, same as the tile. |
| Cancel | **Esc ×3** | `EscapeCancelService` | See 1.4. |
| Force submit | **Ctrl+Enter**, only while recording | `ForceSubmitService` | See 1.5. |

Notes:

- Mac also has a key-chord toggle ⌘⌥D (`HotkeyService`, name `toggleRecording`). DECISIONS v4 gives no Windows key chord for dictation. Do not add one in v1. It can be added as a rebindable row later.
- Win: Right Alt fires only when it goes down and up with no other key between (DECISIONS v4). A key-down of any other key while Right Alt is down cancels the pending hold start and resets the tap count. This rule does not exist on the Mac (the Mac watches modifier changes only). It keeps AltGr+letter typing on uk-UA, pl-PL and de-DE.
- Win: on layouts where Right Alt is AltGr, Windows sends a synthetic Left Ctrl with scancode 0x21D before Right Alt. The hook ignores that event for gesture tracking. It does not swallow it.
- Win: on layouts where Right Alt is plain Alt (en-US), a lone Alt release opens the menu bar or KeyTips in Notepad and Word. The hook must send the menu-mask key (see 3.2) while Right Alt is down. DECISIONS mentions the menu-mask key only for Ctrl+Alt. This spec extends it to Right Alt. [unverified on Windows: whether a lone AltGr release opens menus.]

### 1.2 Gesture timings (exact Mac numbers)

Source: `PushToTalkService`, `SettingsStorage.applyNewUserDefaultsIfMissing`.

| Setting | Default | Range / rule |
|---|---|---|
| Key | Right Option (Win: Right Alt) | any side-specific modifier, or none |
| Hold mode | on | |
| Toggle (tap) mode | on | |
| Tap count | 2 | clamped to 2...3 (`sanitizedToggleTapCount`) |
| Tap window | 0.3 s | measured press to press: `eventTime - lastTap < 0.3` |
| Hold delay | 1.0 s | clamped 0.5...2.0, rounded to 0.1 s |
| Start cooldown | 0.5 s | events in the first 0.5 s after the monitor starts are ignored |

Order of decisions on each key-down (port 1:1 from `processModifierKeyEvent`):

1. If toggle mode is on, count the tap. If the count reaches the tap count, flip hands-free mode and call `onToggle`. Do not schedule a hold.
2. Else, if hold mode is on and hands-free mode is off, schedule the hold start after the hold delay.
3. The scheduled hold start runs only if the key is still down, no shortcut is being recorded in Settings, and hands-free mode is still off. Then it calls `onKeyDown` → `startRecordingIfIdle()`.

On key-up:

1. Cancel the pending hold start.
2. If a hold recording started, call `onKeyUp` → `stopRecordingIfRecording()`.
3. Else ignore the release ("released before hold threshold").

`resetHandsFreeMode()` runs after every cancel and after a silence auto-stop.

A stop that arrives while the start is still in flight is kept (`voiceStopRequestedDuringStart`) and runs as soon as the recording begins. Port this. A quick hold-and-release must never leave a recording running.

### 1.3 States and messages

Panel and tray labels come from `RecordingMode.voice` (`Core/Models/RecordingMode.swift`).

| State | EN | UK |
|---|---|---|
| recording | Recording... | Запис… |
| processing | Processing... | Обробка… |
| tray, recording | Stop Dictation | Зупинити диктування |
| tray, processing | Processing Dictation… | Обробка диктування… |
| tray, idle | Dictation | Диктування |
| silence countdown | Stopping in %llds | Зупинка через %lld с |

After success the panel shows the text, then returns to idle after **1.5 s**. After an error it shows the message, then returns to idle after **2.0 s** (`AppDelegate.handleRecordingStateChange`).

Error and info messages:

| When | EN | UK | Shown for |
|---|---|---|---|
| Mic permission denied | Microphone access required | Потрібен доступ до мікрофона | error state |
| No input device | No microphone found. Please connect a microphone. | Мікрофон не знайдено. Під’єднайте мікрофон. | error state |
| Another mode records | Stop current recording first | [no UK string] proposed: Спершу зупиніть поточний запис | 1.5 s |
| No speech (gate or empty result) | No speech detected. Recording cancelled. | [no UK string] proposed: Мовлення не виявлено. Запис скасовано. | 2.5 s |
| Esc progress, 1 left | Press %@ 1 more time to cancel | Натисніть %@ ще 1 раз, щоб скасувати | 1.5 s |
| Esc progress, n left | Press %@ %lld more times to cancel | Натисніть %@ ще %lld рази, щоб скасувати | 1.5 s |
| Cancelled, audio kept | Recording cancelled and saved | [no UK string] proposed: Запис скасовано і збережено | 1.5 s (default `showInfo`) |
| Cancelled, audio dropped | Recording cancelled | [no UK string] proposed: Запис скасовано | 1.5 s |
| Cloud limit, local model exists | Cloud limit reached. Switching to local model. | [no UK string] proposed: Хмарний ліміт вичерпано. Перемикаюся на локальну модель. | 2.0 s |
| Cloud limit, no local model | Cloud limit reached. Download a local model in Settings to continue. | Хмарний ліміт вичерпано. Завантажте локальну модель у налаштуваннях, щоб продовжити. | error state |
| Mic lost mid-recording | Microphone disconnected | [no UK string] proposed: Мікрофон від’єднано | 2.0 s |
| Mic fallback at start | Selected microphone unavailable. Using %@ | [no UK string] proposed: Вибраний мікрофон недоступний. Використовую %@ | warning line |
| First save fails during onboarding | Couldn't save this dictation. Its audio was preserved for recovery. | [no UK string] | error state |
| Paste blocked by UIPI (Windows only) | Copied. Press Ctrl+V: this app runs as administrator. | proposed: Скопійовано. Натисніть Ctrl+V: ця програма працює від імені адміністратора. | toast, 4 s [new, no Mac source] |

Note: the Mac passes most info messages as plain `String` to `DictationOverlayController.showInfo`, so they never localize. On Windows, put every message in the resource file with both EN and UK.

### 1.4 Cancel (Esc ×3)

Source: `EscapeCancelService`, `SettingsStorage` (`escapeCancel*`).

- Active only while a dictation records. Deactivated in Stop and Cancel.
- Observed, never swallowed: Esc still reaches the front app.
- Defaults: enabled, key Esc, press count 3 (range 1...3), keep audio on cancel **on**.
- Window: a press counts toward the same series if `now - lastPress <= 1.5 s`. A timer resets the series 1.5 s after the last press.
- Each press before the last plays the "Tink" sound (Win: Diduny's own tick sound, DECISIONS #11) and shows the progress hint.
- The last press calls `cancelRecording()`, then shows "Recording cancelled and saved" or "Recording cancelled".
- While a shortcut is being recorded in Settings, presses are ignored.

### 1.5 Force submit (Ctrl+Enter)

Source: `ForceSubmitService`, `ForceSubmitPolicy`, `AppDelegate+Recording.submitAfterPasteIfRequested`.

- Default: enabled, press count 1. Registered only while a dictation records. When idle it must never take Ctrl+Enter from other apps.
- While recording, Ctrl+Enter is swallowed (Mac: a Carbon hotkey consumes it). It arms the submit and calls `stopRecordingIfRecording()`.
- Submit runs only if: armed, auto-paste on, text not empty, paste succeeded.
- After the paste, wait **80 ms**, then send the submit key.
- Mac sends ⌘↩ to every app. Win (DECISIONS v4): send Enter. Send Ctrl+Enter only to apps on an allow-list. The allow-list content is not defined. [unverified: allow-list content; ask Roman. Outlook and Word must not be on it.]
- Every failure path disarms (`disarm()`), so a later dictation never submits by mistake.

### 1.6 Stop after silence

Source: `SilenceAutoStopMonitor`, `SilenceAutoStop.swift`, `AppDelegate+SilenceAutoStop`.

- Dictation default: on, 5 s (range 1...10 s).
- The timer starts only after the first speech. Any speech resets it.
- The last 3 s show the countdown "Stopping in %llds" (`countdownWindow = 3`).
- While the hold key is held (`isHoldingToRecord`), the decision is always "keep recording".
- On stop: reset hands-free mode, then `stopRecordingIfRecording()`.
- VAD: Silero v6.2.0 (`ggml-silero-v6.2.0.bin`, shipped with whisper.cpp), 512-sample frames (32 ms at 16 kHz), 1 thread, no GPU. Hysteresis: speech above 0.5, silence below 0.35.

### 1.7 No-speech gate

Source: `RealtimeSpeechGate`, `PreConnectAudioBuffer`, `AudioSpeechDetector` (in `CloudTranscriptionService.swift`).

- Audio is held locally until speech is detected. Only then does it go to the socket.
- If no speech is found in the first 480,000 bytes (15 s of 16 kHz mono s16le), the recording is cancelled and its audio is discarded (`cancelRecording(forceDiscardAudio: true)`). Message: "No speech detected. Recording cancelled." for 2.5 s.
- Speech test (`AudioSpeechDetector.detectSpeech`): frames of 320 samples (20 ms). A frame is voiced if RMS ≥ 0.0015 and peak ≥ 0.015. Speech = at least 9 voiced frames in total (0.18 s) and a run of at least 4 consecutive voiced frames. Port these numbers 1:1.
- The same detector runs before every HTTP transcription upload. No speech → `emptyTranscription` → no request.

### 1.8 Text formatting before paste

Source: `ClipboardService.preparedMessageText`, `MessageFormattingMode`.

- Trim whitespace.
- Default mode is **chat** (`messageFormattingMode` default `.chat`). Chat mode applies only if the text is at most 280 characters, has no newline, and has at most 50 words. Then:
  - a single trailing full stop (`.`, `。`, `．`, `۔`) is removed (not a doubled one);
  - the first word is lowercased, including names and acronyms.
- Normal mode: trim only.

### 1.9 Spoken commands

Source: `SpokenCommandProcessor`. Port 1:1 with its phrase table and regex.

- Runs only on Diduny Cloud dictation, only when the output is the original language (not on translations or meetings).
- Commands (uk, en, pl): comma, period, question mark, exclamation mark, colon, semicolon («крапка з комою»), new line, new paragraph, delete the last sentence ("scratch that", «скасуй це», «видали це», "usuń to").
- A command word after a determiner ("the period", «ця крапка») stays text.

---

## 2. State machine

```mermaid
stateDiagram-v2
    [*] --> idle
    idle --> processing: start (hold delay passed / double tap / tile / tray)
    processing --> recording: audio engine confirmed running
    processing --> error: mic denied / no device / audio timeout 5 s / start error
    processing --> idle: cancelled during start
    recording --> processing: stop (release / double tap / tile / silence / Ctrl+Enter)
    recording --> idle: Esc ×3 / no-speech gate (15 s)
    processing --> idle: toggle while processing (cancel) / empty text / cancelled
    processing --> success: text delivered and saved
    processing --> error: transcription failed / limit with no local model
    success --> idle: after 1.5 s
    error --> idle: after 2.0 s
```

Only one recording mode can run at a time (`AppDelegate.canStartRecording`). A start while another mode is recording or processing shows "Stop current recording first" for 1.5 s and does nothing.

### 2.1 Start, in order

Source: `AppDelegate+Recording.beginVoiceRecording`.

1. Refuse if another mode is active, or the app restarts for an update.
2. Pre-fetch the access token in the background.
3. Ensure mic permission. Denied → error "Microphone access required".
4. Resolve the device: preferred device, else system default. If the preferred device is missing, use the fallback and show the warning line. If the fallback is the system default, clear the stored preference.
5. No device → error "No microphone found…".
6. Keep the system awake (Mac: `beginActivity(.idleSystemSleepDisabled)`; Win: `SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED)`).
7. State → processing (the panel shows "Processing...").
8. Install the realtime pipe and the silence monitor BEFORE the recorder starts. The recorder snapshots its callbacks at start.
9. Start the WebSocket connect in the background. Recording never waits for the network.
10. Start the recorder. If it fails, try fallback devices in this order: system default (if the failed one was not default), built-in mics, other wired mics, Bluetooth mics, then the rest. Hardware start has a **5 s** timeout (`audioOperationTimeout`).
11. If the state is no longer processing (the user cancelled), stop everything and return.
12. State → recording, store the start time, show the live panel, pipe the audio level.
13. Watch for device loss.
14. Activate Esc cancel and Force submit.
15. Write the recovery state (temp WAV path, start time, type `voice`).

### 2.2 Stop, in order

Source: `AppDelegate+Recording.stopRecording`, `stopVoiceRealtimeSession`.

1. Remember the foreground process ID. The paste goes only to that process.
2. Stop the audio level pipe. Deactivate Esc cancel and Force submit. The armed flag stays.
3. State → processing.
4. In parallel:
   - stop the recorder and read the WAV;
   - stop the realtime session: take the text so far, start an optimistic cleanup on it (1.0 s timeout), flush the mic tail (at most 100 ms), send `{"type":"finalize"}`, send an empty TEXT frame `""`, wait for `finished` up to **1.2 s** (profile `dictationFast`), then close the socket.
5. Choose the raw text, first match wins:
   1. realtime text, if not empty;
   2. else HTTP `POST /api/v1/transcriptions` with the WAV (with filler words, so the server also cleans).
6. Clean the text, first match wins:
   1. if the proxy sent `{"type":"cleaned"}` before `finished`, use it, then the local lexicon pass;
   2. else, if finalize did not change the text, reuse the optimistic cleanup;
   3. else call `POST /api/v1/transcriptions/clean` (1.0 s timeout on the realtime path);
   4. the HTTP path already cleaned on the server, so only the local lexicon pass runs.
7. Apply spoken commands (1.9).
8. Format (1.8). Empty after trim → treat as "No speech detected".
9. Check the state is still processing. If the user cancelled meanwhile, drop the result.
10. Copy to the clipboard (see 3.4). If auto-paste is on (default on), paste.
11. If Force submit is armed and the paste succeeded, wait 80 ms, send the submit key.
12. Compress the WAV to FLAC and save the recording (type `voice`, text, duration, source device).
13. State → success. Play the completion sound if enabled (default on). Clear the recovery state.

### 2.3 Cancel, in order

Source: `AppDelegate+Recording.cancelRecording`.

1. Cancel the output preview and the in-flight pipeline task.
2. Stop the audio level pipe.
3. Close the realtime session without finalize.
4. Deactivate Esc cancel and Force submit; disarm.
5. If "Keep the audio when cancelled" is on and the recorder runs: stop it and save the audio as a `voice` recording with no text. Else discard.
6. Release the keep-awake request. Clear the recovery state. Reset hands-free mode.
7. State → idle.

The no-speech gate cancels with `forceDiscardAudio: true`: the audio is never saved.

### 2.4 Errors

| Error | Result |
|---|---|
| HTTP 402 / realtime usage limit, a local model exists | Message "Cloud limit reached. Switching to local model." Transcribe locally, paste, save. [local Whisper is P5 on Windows, see 7] |
| HTTP 402, no local model | Save the audio with no text. Error "Cloud limit reached. Download a local model in Settings to continue." |
| Empty text | Idle (not error), message "No speech detected…", nothing saved, recovery state cleared. |
| Any other error | Save the audio with no text (status for later retry, see 08). Error state with the error text. |
| Cancellation | Idle, nothing shown. |
| Paste fails | Text stays on the clipboard. Force submit disarmed. The dictation is still a success and is saved. |

---

## 3. Windows implementation

### 3.1 Process and threads

| Thread | Work |
|---|---|
| UI thread (WinUI 3 dispatcher) | State, panel, tray, settings. Equivalent of Swift `@MainActor`. |
| Hook thread | `SetWindowsHookEx(WH_KEYBOARD_LL)` and its own `GetMessage` loop. Nothing else runs here. |
| Audio capture thread | WASAPI event-driven capture, `AvSetMmThreadCharacteristics("Audio")`. |
| Worker tasks | Resample, VAD, WebSocket, HTTP, FLAC. |

The hook callback must return fast. Windows removes a slow hook silently (`LowLevelHooksTimeout`, at most 1000 ms on Windows 10 1709 and later). The callback only reads the event, updates the small gesture state machines, decides swallow or pass, and posts an event to a channel. All timers (hold delay, tap window, Esc window) run off the hook thread.

### 3.2 Keyboard hook

One `WH_KEYBOARD_LL` hook serves all gestures in specs 01, 02 and 03.

- Ignore events with `LLKHF_INJECTED` whose `dwExtraInfo` is Diduny's marker `0x4449_4455_4E59` ("DIDUNY", port of `ClipboardService.syntheticEventMarker`). Diduny marks every `SendInput` it makes with that value.
- Right Alt: `vkCode == VK_RMENU (0xA5)`, extended flag set.
- AltGr filter: `vkCode == VK_LCONTROL` and `scanCode == 0x21D` (scan code 0x1D with the 0x200 bit that Windows sets for the synthetic Ctrl). Ignore it for gesture logic. Pass it on.
- Left Ctrl: `VK_LCONTROL` with scan code 0x1D (not 0x21D). Left Alt: `VK_LMENU`.
- Auto-repeat: Windows repeats WM_KEYDOWN while a key is held. Treat a key-down for a key that is already down as nothing (Mac: `guard isPressed != isKeyPressed`).
- Menu-mask key: while a tracked Alt is down and no other key has gone down, send one key-down and key-up of an unassigned virtual key (`0xE8`) with the marker. Then the lone Alt release does not open menus or KeyTips. Same rule as AutoHotkey's `#MenuMaskKey`.
- Dictation key: pass Right Alt through to the app. Do not swallow it.
- Esc: pass through always.
- Force submit: swallow Ctrl+Enter only while a dictation records and Force submit is on.
- While a shortcut is being recorded in Settings (`ShortcutCaptureSession.isActive` on Mac), gestures are off; key-ups still land so no key stays stuck.

Port 1:1 from Swift: `PushToTalkService` (logic only; replace `NSEvent` flags with the hook's key-down/key-up), `PushToTalkConfigurator`, `EscapeCancelService`, `ForceSubmitPolicy`, `PressCounter` / `ShortcutPressTracker` (0.35 s window for multi-press chords), `ShortcutCaptureSession`.

The Convert pair interaction (`convertPair` in `PushToTalkService`) also applies on Windows: a press of the dictation key while the other key of the Convert pair is down is not a tap and not a hold. With v4 defaults (Right Alt for dictation, Ctrl+Shift for Convert) the pairs do not share a key. Keep the logic for rebinding.

### 3.3 Audio capture

- API: WASAPI shared mode, `IAudioClient` with `AUDCLNT_STREAMFLAGS_EVENTCALLBACK`. Device: the stored preferred endpoint ID, else the default capture endpoint (`eCapture`, `eConsole`). [unverified: eConsole vs eCommunications; the Mac has only one "System Default".]
- Device list and change events: `IMMDeviceEnumerator`, `IMMNotificationClient`. Device removed mid-recording → message "Microphone disconnected" (Mac `wireDeviceLostNotification`). The recording continues if the device comes back; else the recorded audio stays.
- Format: capture in the mix format (usually 48 kHz float). Resample with the Media Foundation resampler (`CLSID_CResamplerMediaObject`, quality 60) to **16 kHz mono s16le**. Down-mix channels by mean before the resampler.
- One stream feeds three consumers (port `AudioRecorderService` + its `Mono16kConverter` and `RealtimeAudioStreamer`):
  1. the WAV file (16 kHz mono Int16), under the app data folder `RecoveryAudio\diduny_<uuid>.wav` (Mac: `RecoveryStateManager.makeRecordingURL`), so crash recovery works;
  2. the realtime pipe (s16le chunks) through the no-speech gate to the WebSocket;
  3. the analysis pipe (same s16le) to the silence VAD.
- Mic tail at Stop: wait for the buffer that was filling at Stop, at most 100 ms (`flushRealtimeAudio(timeout: 100 ms)`).
- Audio level for the panel: RMS of each buffer, normalized like `AudioLevel.normalized`.
- Keep awake: `SetThreadExecutionState`. Release it on every exit path.

### 3.4 Clipboard and paste

Port `ClipboardService` with these Windows rules.

Copy:

- Set `CF_UNICODETEXT`.
- Mac marks dictation output as transient (`org.nspasteboard.TransientType`). Win equivalent: also set these registered formats so Windows clipboard history and cloud clipboard skip it:
  - `ExcludeClipboardContentFromMonitorProcessing` (any data);
  - `CanIncludeInClipboardHistory` = DWORD 0;
  - `CanUploadToCloudClipboard` = DWORD 0.
- Mac does NOT restore the user's clipboard after a dictation. The dictated text stays on the clipboard, so the user can paste it again. Keep this on Windows. Save/restore applies only to the selection actions in spec 02.

Paste (`ClipboardService.paste(expectedProcessIdentifier:)`):

1. Wait **15 ms** after the clipboard write (`pasteReadinessDelayNanoseconds`).
2. Check the foreground window's process ID (`GetForegroundWindow` + `GetWindowThreadProcessId`) equals the ID taken at Stop. Else fail; the text stays on the clipboard.
3. UIPI check (Windows only): get the target process integrity level (`OpenProcessToken` + `GetTokenInformation(TokenIntegrityLevel)`). If it is higher than Diduny's, or the token cannot be opened, do not send keys. Show the toast "Copied. Press Ctrl+V: this app runs as administrator." The dictation still succeeds.
4. `SendInput`: Ctrl down, V down, wait **12 ms** (`shortcutKeyHoldMicroseconds`), V up, Ctrl up. All four events carry the marker. Send the key-ups on every path, also when the wait is cancelled (Mac does this with `defer`), so Ctrl never stays down.
5. Check the return count of `SendInput`. Fewer than 4 → paste failed.
6. If the user still holds a physical modifier (for example Right Alt in hold mode on some timing), release state matters: send Ctrl+V only after the dictation key is up. The hold flow stops on key-up, so this is normally true. [unverified on Windows: Ctrl+V while AltGr is still down.]

Clipboard access: retry `OpenClipboard` up to 10 times, 10 ms apart, because other apps hold it briefly. [new for Windows, no Mac source]

### 3.5 Cloud protocol (shared with specs 02 and 03)

Headers on every request: `Authorization: Bearer <token>`, `X-Request-Id: <uuid>`, `X-App-Version`, and, new for Windows, `X-App-Platform: windows` (DECISIONS #4). A 401 refreshes the session and retries once. A 426 means "update required": stop and show the update prompt (`AppUpgradeRequiredError`).

Realtime WebSocket (`CloudRealtimeService`):

- URL: `<proxyBase>/api/v1/realtime`, `wss://`. Token in the header, never in the URL.
- First frame (text, JSON): `audio_format: "s16le"`, `sample_rate: 16000`, `num_channels: 1`, `enable_speaker_diarization: false` (dictation), `language_hints` + `language_hints_strict: true` when hints exist, `cleanup: {filler_words: [...]}` for dictation, `user_context` when set (never log it).
- Then wait for `{"type":"proxy_ready"}`, at most **10 s**. An `{"error": "..."}` frame before it fails the connect at once.
- Audio: binary frames of s16le. Before the socket is ready, buffer up to 480,000 bytes; drop the oldest on overflow. Flush the buffer first, then new audio.
- Incoming: `tokens[]` with `text`, `is_final`, `speaker`, `start_ms`, `end_ms`, `language`, `source_language`, `translation_status`; `finished: true`; `{"type":"cleaned","text":...}`; tokens `<end>` and `<fin>` are segment boundaries, not text. Final tokens append; non-final tokens are a full snapshot of the provisional tail (see `RealtimeVoiceAccumulator`, `RealtimeTokenCoalescer`; port both 1:1).
- Panel updates: coalesce to at most one UI update per **100 ms**.
- Ping every **30 s**.
- Reconnect: at most **3** attempts, waits 2 s, 4 s, 8 s. No reconnect after Stop, on HTTP 402 (usage limit), 426, or close code 1001 (server cap).
- Finalize: send `{"type":"finalize"}`, then an empty text frame `""` (empty binary would be audio). Profiles (`RealtimeFinalizeProfile`): `dictationFast` = no delay, 1.2 s timeout, 0.18 s quiet window; `safe` = 350 ms delay, 5.0 s timeout, 0.35 s quiet window.

HTTP:

- `POST /api/v1/transcriptions`, multipart: part `audio` (FLAC of 16 kHz mono 16-bit), part `config` (JSON: `mode: "transcribe"`, `fillerWords`, `language_hints`, `language_hints_strict`). Response `{text, tokens}`. 402 → usage limit. Timeout: 20 min for bodies over 10 MB.
- `POST /api/v1/transcriptions/clean`, JSON `{text, fillerWords}` → `{text, applied}`. Any failure returns the raw text. Skip it when signed out or offline.

### 3.6 What to port 1:1 (pure logic, no platform calls)

`PushToTalkService` (logic), `PushToTalkConfigurator`, `EscapeCancelService` (logic), `ForceSubmitPolicy`, `PressCounter`, `SpeechProbabilityGate`, `SilenceAutoStopTimer`, `RealtimeSpeechGate`, `PreConnectAudioBuffer`, `AudioSpeechDetector`, `RealtimeVoiceAccumulator`, `RealtimeTokenCoalescer`, `RealtimeFinalizeProfile`, `SpokenCommandProcessor`, `MessageFormattingMode`, `TranscriptCleanupService` (HTTP client and fall-backs), `CloudRealtimeService` (protocol, buffer, reconnect), `CloudTranscriptionService.makeTranscriptionConfig`, `requireNonemptyVoiceDictation`, the stop pipeline in `AppDelegate+Recording`.

Silero VAD on Windows: load `ggml-silero-v6.2.0.bin` through whisper.cpp's VAD API (`whisper_vad_init_from_file_with_params`, `whisper_vad_detect_speech_no_reset`, `whisper_vad_probs`) with P/Invoke to `whisper.dll`. [unverified: whether the Windows build ships whisper.dll in v1; if not, ship only the VAD part.]

---

## 4. Data written

See `specs/08-data-model.md` for field names and storage.

- Library recording: type `voice`, the FLAC audio, `durationSeconds`, `transcriptionText`, `sourceDevice`, `createdAt`. On an error or a cancel with "keep audio": the same row with no text.
- Recovery state: temp WAV path, start time, type `voice` (`RecoveryStateManager`). Written at start, cleared on success, cancel and empty result.
- Clipboard history entry with origin "dictated" and the pasted flag (`ClipboardHistoryService.recordDelivery`). [The clipboard history feature itself is in another spec.]
- Analytics event: duration, provider, scenario "dictation", engine (`AnalyticsService.record`).

---

## 5. Reference screenshots

Files: `docs/windows-handoff/screenshots/<id>--<light|dark>--<en|uk>.png`.

- `live.dictation` — the live panel while recording, with live text and the level meter.
- `panel.home` — edge panel with the "Transcribe" tile.
- `panel.tab` — the collapsed edge tab.
- `settings.modes` — dictation mode and silence settings.
- `settings.general` — auto-paste, sound, message formatting, shortcuts. [unverified: which Mac section holds the Shortcuts rows.]
- `settings.audioDictation` — microphone choice.

---

## 6. Acceptance checks

Setup: Windows 11 23H2 or later, signed in, default settings, en-US layout unless stated.

Gestures:

- Hold Right Alt 1.2 s in Notepad, say "hello world", release → "hello world" appears in Notepad within 2 s of release (chat mode: no capital, no final period).
- Hold Right Alt 0.8 s, release → no recording starts, nothing typed.
- Tap Right Alt twice within 0.3 s → recording starts. Speak. Tap twice again → text pastes.
- Tap Right Alt twice 0.5 s apart → nothing starts.
- en-US layout, tap Right Alt once in Notepad → the menu bar does not get focus (menu-mask key works).
- en-US layout, tap Right Alt twice in Word → KeyTips do not appear.
- uk-UA layout, AltGr+г in Notepad → «ґ» types, no recording starts (letter pressed within 1 s of AltGr). [unverified: uk-UA AltGr map]
- uk-UA Enhanced layout, AltGr+ї key → the layout's AltGr character types, no recording starts (letter pressed within 1 s of AltGr). [unverified: which AltGr characters uk-UA Enhanced has; pick one from the layout map.]
- pl-PL layout, AltGr+a → «ą» types, no recording starts (letter pressed within 1 s of AltGr).
- de-DE layout, AltGr+q → «@» types, no recording starts (letter pressed within 1 s of AltGr).
- de-DE layout, hold AltGr alone 1.2 s, speak, release → text pastes.
- de-DE layout, hold AltGr 1.2 s (dictation starts), then press q → the dictation is cancelled with no paste, its audio is deleted (no row, no file), and «@» types.
- Hold Right Alt, press "a" during the first second, release → no recording.

Paste targets:

- Dictate into Chrome address bar, Word, Telegram Desktop, Cursor, VS Code, Windows Terminal → text appears in each, once.
- After a dictation, open Win+V → the dictated text is NOT in clipboard history. Press Ctrl+V → the dictated text pastes again.
- Copy "abc", dictate "test" into Notepad → after the paste, the clipboard holds "test" (Mac behaviour: no restore).
- Start hands-free dictation in Notepad, click Chrome, then tap Right Alt twice while Chrome is in front → the text pastes into Chrome (the target is the app in front at Stop).
- Stop in Notepad, then switch to Chrome within 15 ms → nothing pastes into Chrome; the text is on the clipboard. (Script it with a delay hook in a test build.)
- Open PowerShell as administrator, dictate into it → no text typed, toast "Copied. Press Ctrl+V…" appears, Ctrl+V pastes the text.

Cancel and submit:

- Record, press Esc once → hint "Press Esc 2 more times to cancel" for 1.5 s, tick sound, recording continues.
- Press Esc 3 times within 1.5 s gaps → "Recording cancelled and saved"; Recordings list has a new voice row with audio and no text.
- Turn "Keep the audio when cancelled" off, repeat → "Recording cancelled"; no new row.
- Press Esc, wait 2 s, press Esc twice → no cancel (the series reset).
- In Telegram Desktop, record, press Ctrl+Enter → recording stops, text pastes, message sends (Enter).
- In Word, record, press Ctrl+Enter → text pastes, Enter is sent (new paragraph), no page break.
- Idle, press Ctrl+Enter in Word → Word inserts a page break (Diduny does not take the key).

Silence and no speech:

- Hands-free, say one sentence, stay quiet → countdown "Stopping in 3s", "2s", "1s" appears, then the text pastes about 5 s after the last word.
- Hold Right Alt, stay quiet for 10 s while holding → no auto-stop; release → stop.
- Hands-free, say nothing for 16 s → "No speech detected. Recording cancelled." appears; no row saved.

Errors and network:

- Disable Wi-Fi, dictate 5 s → error message; Recordings has a voice row with audio and no text.
- Block the proxy for 3 s in the middle of a 20 s hands-free dictation (firewall rule) → panel shows reconnecting, then the full text pastes.
- Unplug the USB mic mid-recording → "Microphone disconnected".
- Set the preferred mic to a device, unplug it, start → warning "Selected microphone unavailable. Using …", recording works.
- Kill Diduny (Task Manager) during a recording, start it again → the recovery prompt offers the audio.

Spoken commands:

- Say "hello comma world period new line second line" → "hello, world.\nSecond line" (before chat formatting; with chat on and a newline present, chat formatting is skipped).
- Say «привіт кома як справи знак питання» → «привіт, як справи?» with chat mode lowercase first word.

Locale:

- Switch the app to Ukrainian → every message in 1.3 shows the UK text.

---

## 7. Out of scope for v1

Moved to P5 (dictation depth) unless Roman decides otherwise. [The split below is this author's proposal from DECISIONS #8; confirm with Roman.]

- Output picker in the live panel (`DictationOutput`, `switchedOutputText`).
- Spoken translation commands ("translate into Polish", `VoiceTranslationCommand`).
- Engine switch during a recording (`AppDelegate+DictationEngineSwitch`).
- Local engines: Whisper, Parakeet, Apple Speech (Apple dropped, DECISIONS #7), the local live preview, and the "Cloud limit → local model" fall-back.
- Bring-your-own-key engines (ElevenLabs).
- Typing speed hints, onboarding "first dictation" flow (`OnboardingManager.didSaveSuccessfulDictation`). [unverified: onboarding may be in another spec.]
- Notch mode (dropped, DECISIONS #7). Top-center pill (deferred).
- Key-chord toggle for dictation (Mac ⌘⌥D): not in v4.
