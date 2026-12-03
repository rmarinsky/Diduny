# 02. Voice translation and selection actions

Status: draft for the Windows build (phase P3).
Source of truth: the Mac code at the commit of this handoff. File paths are relative to `Diduny/` unless stated.
Binding decisions: `docs/windows-handoff/DECISIONS.md`.
Depends on: `specs/01-dictation.md` (hook, audio, clipboard, cloud protocol). Data model: `specs/08-data-model.md`.

This spec covers four features:

| # | Feature | Windows default | Mac default |
|---|---|---|---|
| A | Instant voice translation: speak, get the translation pasted | **Right Shift tap twice** (toggle) | Right Shift tap twice |
| B | Translate in place: the selection is replaced by its translation | **Left Ctrl + Left Alt tap twice** | ⌥⌘ tap twice |
| C | Convert: the selection is retyped in the other keyboard layout | **Ctrl+Shift tap twice** | ⌥⇧ tap twice |
| D | Translate selected text in a window | **Ctrl+Alt+T** | ⌘⌥T |

Conventions: "Mac:" = Mac fact with source. "Win:" = Windows rule. [unverified] = not confirmed in code. [no UK string] = the Mac has no UK entry; a proposed UK text follows for Roman to approve.

---

## 1. User-visible behaviour

### 1.A Instant voice translation

Entry points:

| Entry point | Behaviour | Mac source |
|---|---|---|
| Right Shift tap twice | First double tap starts. Next double tap stops. | `translationPushToTalkService` in `AppDelegate+Hotkeys.setupTranslationPushToTalk` |
| Edge panel tile "Translate", caption "Voice → %@" (UK «Голос → %@») | The tile can pick a "Translate into" language for this recording. | `EdgeCommandPanelController+Actions` `.translate` → `startTranslationRecording(targetLanguage:)` |
| Tray item "Translation %@" (UK «Переклад %@»), %@ = target code in capitals | Toggle. Recording: "Stop Translation" («Зупинити переклад»). Processing: "Processing Translation…" («Обробка перекладу…»). | `MenuBarContentView.translationTitle` |
| Esc ×3 | Cancel, same rules as spec 01 §1.4 | `setupTranslationEscapeCancelHandler` |
| Ctrl+Enter while recording | Force submit, same rules as spec 01 §1.5 | `setupTranslationForceSubmitHandler` |

Gesture timings (Mac defaults, `SettingsStorage.applyNewUserDefaultsIfMissing`):

- Key: Right Shift. Hold mode: **off**. Toggle mode: on. Tap count: 2 (2...3). Tap window: 0.3 s press to press. Start cooldown 0.5 s.
- Win: no hold mode at all for Right Shift (DECISIONS v4): holding Shift for 8 s opens the Filter Keys prompt. Hide the hold option when the key is a Shift key.
- Win: like Right Alt in spec 01, a key-down of any other key while Right Shift is down resets the tap count. Typing capitals with Right Shift must never start a translation. [Windows rule; the Mac watches modifier changes only.]

Target language:

- Default target: Settings > Modes > Translation "Into" (`effectiveDictationTranslationTargetLanguage`). If not set, the default translation target (`defaultTranslationTargetLanguage`).
- The panel tile can override it for one recording.
- The default language pair (`resolveTranslationLanguagePair`) adds its two languages to the speech hints. It does not change the target.

States and messages (`RecordingMode.translation`):

| State | EN | UK |
|---|---|---|
| recording | Recording -> %@... (%@ = "→ UK" style label, `translationPairLabel`) | Запис → %@… |
| processing | Translating... | Переклад… |
| error, mic | Microphone access required | Потрібен доступ до мікрофона |
| error, no device | No microphone found. Please connect a microphone. | Мікрофон не знайдено. Під’єднайте мікрофон. |
| no speech | No speech detected. Recording cancelled. (2.5 s) | [no UK string] proposed: Мовлення не виявлено. Запис скасовано. |
| cancel | Recording cancelled and saved / Recording cancelled | [no UK string] see spec 01 |
| silence countdown | Stopping in %llds | Зупинка через %lld с |

Success shows the text, then idle after **1.5 s**. Error shows the message, then idle after **2.0 s** (`handleTranslationStateChange`).

Stop after silence: own setting per mode. If the translation setting was never set, it reads the dictation values: on, 5 s, range 1...10 s (`SettingsStorage+ModeDefaults`). Hold-key rule from spec 01 does not apply (no hold mode).

No-speech gate: the same 15 s gate as spec 01 §1.7.

Differences from dictation output:

- No spoken commands (`SpokenCommandProcessor` runs only on original-language dictation).
- Semicolons become commas: `[ \t]*;` → `,` (`TranscriptCleanupService.replaceSemicolonsWithCommas`).
- Chat formatting (spec 01 §1.8) applies (`preparedMessageText` with the default type).

### 1.B Translate in place

Mac source: `InplaceTranslationGesture`, `InplaceTranslationHotkeyMonitor`, `Features/InplaceTranslation/*`.

Gesture:

- Chord: Win Left Ctrl + Left Alt (Mac ⌥⌘). Default on (`inplaceTranslationEnabled` default true). Press count 2 (2...3; 1 reads as 2).
- A tap = every chord key down, then all keys up. Partial states (one key of the chord) are normal ramp-up and are ignored.
- Each press must start less than **0.35 s** after the previous press started (`defaultThreshold`).
- It fires on the release of the last tap.
- Reset rules: any non-modifier key-down resets. Any modifier outside the chord resets. A key that a push-to-talk shortcut owns (Right Alt, Right Shift) counts as "outside the chord" (`reservedKeys`).
- Win: AltGr is ignored. AltGr sends synthetic Left Ctrl (scancode 0x21D) + Right Alt; Right Alt is reserved and outside the chord, so an AltGr tap never fires. The 0x21D Left Ctrl must not count as the physical Left Ctrl.
- Win: send the menu-mask key (spec 01 §3.2) while Left Alt is down, so Alt does not open menus or KeyTips.

Flow (`InplaceTranslationService.run`):

1. If a run is already going, ignore.
2. Show the badge at the mouse. Then move it to the end of the selection once its bounds are known.
3. Pause clipboard-history capture for the whole run.
4. Save the whole clipboard (all formats). Remember the foreground process.
5. Copy the selection: send Ctrl+C, poll the clipboard every **40 ms** for at most **0.8 s**. Accept when the clipboard changed and the trimmed text is not empty. On success, restore the saved clipboard at once.
6. No selection → hide the badge, toast "Select text to translate" for **2 s**. Do not restore the clipboard (a change may be the user's own copy).
7. Pick the direction: detect the language of the text, limited to the two languages of the default pair. Detected = A → target B, detected = B → target A, unknown → source A, target B.
8. Translate with `POST /api/v1/translations`, timeout **8 s** for the whole step (`translationTimeoutSeconds`).
9. If the foreground process changed while translating → fail ("focus changed"). Never paste into another app.
10. Put the translation on the clipboard (transient, see spec 01 §3.4), paste with Ctrl+V.
11. Badge: success state "Translated", held **1.2 s**, then hide.
12. Wait **400 ms**, then restore the saved clipboard, but only if the clipboard still holds Diduny's write (sequence number unchanged).
13. On any failure: restore the clipboard under the same condition, show the failure badge for **3 s**: quota → "Translation limit reached. Original text kept.", anything else → "Translation failed. Original text kept."

Messages:

| When | EN | UK |
|---|---|---|
| Badge, working | Translating… | Перекладаю… |
| Badge, done | Translated | Перекладено |
| Nothing selected (2 s) | Select text to translate | [no UK string] proposed: Виділіть текст для перекладу |
| Network or other failure (3 s) | Translation failed. Original text kept. | Переклад не вдався. Збережено оригінал. |
| Quota (HTTP 402) (3 s) | Translation limit reached. Original text kept. | [no UK string] proposed: Ліміт перекладу вичерпано. Збережено оригінал. |
| Paste blocked by UIPI | Copied. Press Ctrl+V: this app runs as administrator. | see spec 01 [new] |

### 1.C Convert (swap the layout of the selection)

Mac source: `Core/Typing/TypingConvertMonitor.swift`, `TypingEngineHost.convertSelection`, `ClipboardService.replaceSelection`, PapugaKit `TypingEngine.layoutConversion` / `finishLayoutConversion`, `TextSwitchSourceLayout`, `CharacterMapper`, `LayoutManager`.

Gesture:

- Pair: Win Ctrl+Shift (Mac default ⌥⇧, `typingConvertPair` default `.optionShift`). Press count 2 (2...3). Window **0.4 s** press to press (`TypingConvertMonitor.threshold`, Papuga's `doublePressInterval`). Same tap rules as 1.B. Left and right keys both count.
- Default on (`typingConvertEnabled` default true).
- Win: the synthetic AltGr Left Ctrl (0x21D) does not count as Ctrl.
- Win (DECISIONS v4): if Windows uses Ctrl+Shift to switch layouts, the hook swallows the second switch. Convert then sets the foreground window's layout to the converted text's layout itself (`WM_INPUTLANGCHANGEREQUEST`), so the toggles from the taps do not decide the end layout. After 150 ms it reads `GetKeyboardLayout` of the foreground thread; if the window rejected the change, it retries once, then shows the hint "Layout not switched" and logs a count (no text). Read `HKCU\Keyboard Layout\Toggle`, values `Hotkey`, `Language Hotkey`, `Layout Hotkey`: "1" = Left Alt+Shift, "2" = Ctrl+Shift, "3" = none, "4" = grave accent. A missing value means the Windows default. [unverified: the Windows default for each value; test on a clean install.] Risk: the first Ctrl+Shift tap already switches the layout before Diduny knows a second tap comes. The source-layout detection (below) uses letter coverage, not only the current layout, so it still works. Check it with the acceptance tests.

Flow:

1. If a convert is already running, ignore.
2. Pause clipboard-history capture.
3. Save the whole clipboard. Send Ctrl+C. Poll up to 10 times, **40 ms** apart, for a clipboard change.
4. No change, empty text, or no other layout → restore the clipboard, stop. Nothing visible on the Mac (log only).
5. Find the source layout: among the installed layouts, the one that can type the most letters of the text. The current layout wins ties (`TextSwitchSourceLayout.sourceLayout`, port 1:1).
6. Target layout = the next layout after the source in the system order (`LayoutManager.nextLayout(after:direction: .forward)`).
7. Map each character from the source layout to the target layout through the same physical key (`CharacterMapper.convert`).
8. Put the converted text on the clipboard, paste with Ctrl+V, wait **500 ms** (`replaceSelectionRestoreDelay`), restore the saved clipboard. On a paste error, restore and stop.
9. Switch the system layout to the target layout. Show the hint "Swapped" («Поміняв») near the mouse, if hints are on (`autoFixToastEnabled`, default true).

### 1.D Translate selected text in a window

Mac source: `AppDelegate+Hotkeys.registerTranslateSelectedTextHotkey`, `Features/TextTranslation/*`.

Gesture: Ctrl+Alt+T, press count 1 (`translateSelectedTextHotkeyPressCount` default 1, multi-press window 0.35 s). Win: match physical Left Ctrl + Left Alt + T in the hook, like Ctrl+Alt+M in DECISIONS v4, so AltGr+T keeps typing on layouts that map it. Swallow the T key-down only when the chord matches. [This rule for Ctrl+Alt+T is this author's extension of the Ctrl+Alt+M decision.]

Flow:

1. Pause clipboard-history capture.
2. Copy the selection (same as 1.B step 5; on success the user's clipboard is restored).
3. On failure the Mac only logs; nothing is shown. Win: show the toast "Select text to translate" (2 s). [proposed change; confirm with Roman]
4. Open the window, or update it if it is open, and translate at once.

Window:

- Title "Translate" («Перекласти»). Size 540 × 450, centred, always on top. Esc closes it. Win: caption buttons on the right; close hides (DECISIONS #11).
- Source language picker with "Auto" («Автоматично»). Default source: the last used, else "auto". Default target: the last used, else the voice translation target.
- Shows the detected language name when the source is Auto.
- Labels: "Source" («Джерело»), "Translation" («Переклад»). Button "Translate" («Перекласти»), shortcut Win Ctrl+Enter (Mac ⌘↩).
- A swap button swaps texts and languages. It is on only when a translation exists and the source language is known.
- After each translation the result is copied to the clipboard (a normal copy, not transient) and "Copied to clipboard" («Скопійовано в буфер обміну») shows for **2 s**.
- Errors in the window: 402 → "Translation limit reached" ([no UK string] proposed «Ліміт перекладу вичерпано»); other → "Translation failed: %@" («Не вдалося перекласти: %@»); empty → "Translation returned an empty result" («Переклад повернув порожній результат»).
- Request timeout **20 s** (`TextTranslationClient`).

---

## 2. State machines

### 2.1 Voice translation

```mermaid
stateDiagram-v2
    [*] --> idle
    idle --> processing: Right Shift ×2 / tile / tray
    processing --> recording: audio engine running
    processing --> error: mic denied / no device / start error
    processing --> idle: cancelled during start
    recording --> processing: Right Shift ×2 / tile / tray / silence / Ctrl+Enter
    recording --> idle: Esc ×3 / no-speech gate
    processing --> idle: toggle while processing / empty text
    processing --> success: pasted and saved
    processing --> error: translation failed
    success --> idle: 1.5 s
    error --> idle: 2.0 s
```

Start order (`startTranslationRecording`): the same as spec 01 §2.1, with these changes:

- Resolve the target first (tile value, else settings).
- Realtime connect with `translation: {type: "one_way", target_language: <target>}`, `enable_speaker_diarization: false`, language hints = the pair's hints (`translationLanguageHints(for: pair)`), strict when not empty. No `cleanup` field.
- Recovery state stores the target language and its hints.

Stop order (`stopTranslationRecording`):

1. Remember the foreground process. Deactivate Esc cancel and Force submit.
2. State → processing.
3. In parallel: stop the recorder; finalize the socket (profile `dictationFast`, 1.2 s) after the mic tail flush; an optimistic cleanup runs on the text so far.
4. Raw text: realtime translated text if not empty, else HTTP `POST /api/v1/transcriptions` with config `mode: "translate"`, `translation: {type: "one_way", target_language}`, hints = pair hints + target, strict.
5. Clean: reuse the optimistic cleanup if finalize did not change the text, else `POST /api/v1/transcriptions/clean` (1.0 s). The HTTP path runs a full clean (3 s default timeout).
6. Replace semicolons with commas. Format (chat mode).
7. If the state is no longer processing, drop the result.
8. Copy (transient), paste if auto-paste is on, Force submit if armed.
9. Save as type `translation` with the target language. Success. Completion sound.

Accumulator (`RealtimeTranslationAccumulator`, port 1:1): a token goes to the translated text only if its `language` is nil or equals the target, AND its `translation_status` is `"translation"` or `"none"` (speech already in the target language is kept). Tokens that are not translation output also build the original text.

Cancel order: as spec 01 §2.3; the saved audio row is type `translation` with the target language.

Errors: as spec 01 §2.4. An empty result → idle with "No speech detected…".

### 2.2 Translate in place

```mermaid
stateDiagram-v2
    [*] --> idle
    idle --> capturing: chord tap ×2 released
    capturing --> idle: no selection (toast 2 s)
    capturing --> translating: text copied, clipboard restored
    translating --> failed: timeout 8 s / HTTP error / 402 / focus changed
    translating --> pasting: translation received, same app in front
    pasting --> done: Ctrl+V sent
    pasting --> failed: paste blocked
    done --> idle: badge 1.2 s, clipboard restored after 400 ms
    failed --> idle: badge 3 s, clipboard restored if unchanged
```

### 2.3 Convert

```mermaid
stateDiagram-v2
    [*] --> idle
    idle --> copying: Ctrl+Shift ×2 released
    copying --> idle: no change after 10 × 40 ms (restore)
    copying --> converting: selection text
    converting --> idle: no other layout (restore)
    converting --> pasting: converted text on clipboard
    pasting --> idle: paste error (restore)
    pasting --> switched: wait 500 ms, restore, switch layout, hint
    switched --> idle
```

### 2.4 Translate window

No recording state. The window holds: source text, target text, languages, "translating", error, "copied" flag. A new Ctrl+Alt+T while the window is open replaces the source text and translates again.

---

## 3. Windows implementation

### 3.1 Hook

All four gestures live in the one `WH_KEYBOARD_LL` hook from spec 01 §3.2, on its own thread.

Gesture engines to port 1:1:

- `PushToTalkService` (logic) for Right Shift, with `holdModeEnabled = false`.
- `InplaceTranslationGesture` for both Translate in place (threshold 0.35 s) and Convert (threshold 0.4 s, `TypingConvertMonitor`). Feed it `modifiersChanged(set, time)` and `keyDown` events built from the hook.
- `InplaceTranslationHotkeyMonitor.modifiers(from:reserved:chord:)`: maps held modifiers to chord members or `.other`. Replace the Mac device masks (`NX_DEVICE*KEYMASK`) with the hook's per-key down state: `VK_LCONTROL`, `VK_RCONTROL`, `VK_LMENU`, `VK_RMENU`, `VK_LSHIFT`, `VK_RSHIFT`, `VK_LWIN`, `VK_RWIN`. Caps Lock is ignored.
- `PressCounter` (0.35 s) for Ctrl+Alt+T.

Swallow rules:

- Right Shift: pass through.
- Left Ctrl + Left Alt taps: pass through; send the menu-mask key.
- Ctrl+Shift second tap: swallow only when Windows uses Ctrl+Shift for layout switching (see 1.C).
- Ctrl+Alt+T: swallow the T key-down and key-up when the chord matches.

### 3.2 Selection capture and paste

Port `ClipboardService.captureSelectedText`, `ClipboardService.replaceSelection`, `PasteboardSnapshot`.

- Save: enumerate all formats with `EnumClipboardFormats`; copy each `HGLOBAL`. Skip formats that cannot be copied as memory (`CF_BITMAP`, `CF_ENHMETAFILE`, `CF_PALETTE`, owner-display); keep `CF_DIB`/`CF_DIBV5` instead. [Windows rule; the Mac copies every type as data.] Delayed-render formats are read at save time.
- Change test: `GetClipboardSequenceNumber()` replaces `changeCount`.
- Ctrl+C and Ctrl+V: `SendInput` with the marker, 12 ms key hold, key-ups always sent (spec 01 §3.4).
- Before Ctrl+C: wait until the user releases the gesture keys. The gesture fires on release, so this is normally true. If Ctrl or Alt is still physically down, Ctrl+C becomes Ctrl+Alt+C. [unverified on Windows; add a 30 ms wait for all modifiers up, max 300 ms.]
- Transient write: spec 01 §3.4 formats.
- UIPI: spec 01 §3.4 step 3. For Translate in place, Convert and the Translate window, check the target before Ctrl+C. If the target runs at a higher integrity level, Ctrl+C cannot reach it. Do not show "Select text to translate" (it is false there). Stop, log, and show nothing. [Windows rule; ask Roman if a toast is wanted.]

Selection bounds for the badge (Mac `InplaceTranslationAnchor` uses the Accessibility API): Win: UI Automation, `IUIAutomation.GetFocusedElement` → `TextPattern.GetSelection()` → `GetBoundingRectangles()`, take the last rectangle. Fallback: the caret from `GetGUIThreadInfo`. Fallback: the mouse position. Run off the UI thread with a 200 ms cap. [unverified: cap value; the Mac runs it detached with no cap.]

### 3.3 Language direction for Translate in place

Mac: `NLLanguageRecognizer` limited to the pair's two languages. Windows has no equal built-in.

Win v1 rule: count letters per script. Cyrillic vs Latin decides uk/en, uk/pl, uk/de pairs. For two languages in the same script, score letters unique to each language (pl: ąćęłńóśźż; de: äöüß; uk: іїєґ vs ru-only ыэъё). Tie → source A. [proposed; confirm with Roman. Option: CLD3 through a native DLL, which PapugaKit already has as `CLD3Scorer` on the Mac.]

The Translate window shows a detected language name. Use the same detector, not limited to a pair; unknown → "Unknown".

### 3.4 Layout conversion on Windows

Port 1:1: `TextSwitchSourceLayout.sourceLayout`, the core of `CharacterMapper.convert`, `LayoutManager.nextLayout`.

Windows APIs:

- Installed layouts in order: `GetKeyboardLayoutList`.
- Current layout of the foreground app: `GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow()))`.
- Character map per layout: for each scan code and shift state (none, Shift, AltGr, Shift+AltGr), call `ToUnicodeEx` with that `HKL`. Clear dead-key state after each call (call it again with VK_SPACE). Build char → (scan code, shift state) and back.
- Switch the layout: `PostMessage(GetForegroundWindow(), WM_INPUTLANGCHANGEREQUEST, 0, hkl)`. [unverified: works in Windows Terminal and Chrome; test.]
- Hint "Swapped" near the mouse.

On the Mac, Convert runs only while the Typing engine (Papuga auto-fix) runs (`TypingEngineHost.reconcile`). On Windows the Typing engine is P8. In v1, Convert runs standalone: it needs only the layout map, not the auto-fix engine. [Gap: confirm with Roman that Convert is in v1 without the engine.]

### 3.5 Translation API

`POST /api/v1/translations`, JSON body `{"q": text, "tl": target, "sl": source or "auto"}`. Text never goes in the URL. Response: `sentences[].trans`, joined and trimmed. 402 → quota. Not 200 → failure with the body. Empty → failure. Timeout 20 s. 401 → refresh and retry once.

Note: `diduny/CLAUDE.md` says "GET /api/v1/translations". The code uses POST. Follow the code.

### 3.6 Voice translation audio and socket

Same as spec 01 §3.3 and §3.5. Port `RealtimeTranslationAccumulator`, `TranscriptCleanupService.replaceSemicolonsWithCommas`, `CloudTranscriptionService.makeOneWayTranslationConfig`.

### 3.7 Threads

- Gestures on the hook thread; all flows on worker tasks; UI on the dispatcher.
- Only one Translate in place run and one Convert run at a time (`isRunning`, `isConverting`). They share the clipboard, so also never run them at the same moment: use one async lock for "clipboard round trips". [Windows rule; the Mac does not guard across the two.]

---

## 4. Data written

See `specs/08-data-model.md`.

- Voice translation: library recording type `translation`, FLAC audio, duration, text, `translationTargetLanguageCode`, source device. On an error or a cancel with "keep audio": same type, target language, no text. Recovery state with target language and hints. Clipboard history entry, origin "translated". Analytics scenario "translation".
- Translate in place: no recording. Clipboard history entry, origin "translated", pasted = true.
- Convert: a "manual switch" entry in the typing replacement history (`ReplacementHistoryEntry(kind: .manualSwitch, …)`) with original, converted, source and target layout IDs, and the front app. [unverified: whether Windows v1 keeps this history without the Typing engine.]
- Translate window: settings `textTranslationSourceLanguage` and `textTranslationTargetLanguage` change when the user picks or swaps.

---

## 5. Reference screenshots

- `live.translation` — live panel while a voice translation records.
- `panel.home` — the "Translate" tile with "Voice → UK".
- `translate.window` — the Translate window with source, translation and the "Copied to clipboard" line.
- `settings.modes` — translation target and silence settings.
- `settings.languages` — the language pair used by Translate in place.
- `settings.typing` — the Convert pair and press count.
- `settings.general` — shortcut rows. [unverified: which section holds them.]

There is no screenshot id for the in-place badge or the "Swapped" hint. [Gap: add `inplace.badge` and `convert.hint` to the convention if Roman wants them.]

---

## 6. Acceptance checks

Setup: Windows 11, signed in, default pair en ↔ uk [unverified: `TranslationLanguagePair.defaultPair` value], target uk.

Voice translation:

- In Notepad, tap Right Shift twice, say "good morning", tap Right Shift twice → Ukrainian text pastes (chat mode: lowercase start, no final period).
- Type "Hello World" with Right Shift for the capitals → no translation starts.
- Hold Right Shift 9 s → no recording; the Filter Keys prompt may appear (Windows). Diduny does nothing.
- Tap Right Shift twice, say nothing for 16 s → "No speech detected. Recording cancelled."
- Say a sentence, stay quiet → countdown, then auto-stop after 5 s.
- Say Ukrainian words while the target is uk → they stay in the result.
- In Telegram Desktop, translate and press Ctrl+Enter while recording → the message sends.
- Pick "Polish" in the "Translate" tile, record → Polish text pastes; the next Right Shift recording uses the settings target again.
- Recordings list shows a "translation" row with the target language.

Translate in place:

- In Word, select "good morning", tap Left Ctrl + Left Alt twice → the selection becomes Ukrainian, the badge shows "Translated", and after the run the clipboard holds what it held before.
- Copy an image in Paint, then do the step above → after the run, Ctrl+V in Paint pastes the image.
- Select Ukrainian text, run → it becomes English.
- With nothing selected in Notepad, run → toast "Select text to translate" for 2 s.
- On de-DE, press AltGr+Q twice → «@@» types, no translation.
- On en-US, in Word, run the gesture → no KeyTips appear.
- Tap Left Ctrl + Left Alt, then type a letter, then tap again → no run (a key-down resets).
- Disable the network, run → "Translation failed. Original text kept.", selection unchanged, clipboard restored.
- Start a run in Chrome and click Notepad within 1 s → nothing pastes into Notepad.
- In admin PowerShell, select text, run → nothing is replaced, no crash.

Convert:

- Install uk-UA and en-US. In Notepad on en-US, type "ghbdsn", select it, tap Ctrl+Shift twice → "привіт" replaces it; the layout switches to uk-UA; hint "Swapped" shows.
- Select "руддщ" on uk-UA, convert → "hello"; layout switches to en-US.
- Set Windows "Switch keyboard layout" to Ctrl+Shift, repeat → the layout ends on the converted layout, not one step further.
- Copy "keep me", convert a selection, wait 1 s, Ctrl+V → "keep me" pastes.
- With pl-PL and uk-UA Enhanced, convert "ąę" typed by mistake → the matching uk keys come out. [unverified: expected characters; build from the layout maps.]
- In VS Code and Cursor, convert inside the editor → works; no extra Ctrl+Shift action in the editor (for example the command palette) runs. [unverified: VS Code binds Ctrl+Shift+<key> only, not the bare pair.]

Translate window:

- Select text in Chrome, press Ctrl+Alt+T → the window opens on top with the translation; "Copied to clipboard" shows for 2 s.
- On pl-PL or de-DE, AltGr+T → the layout character types (if any); the window does not open.
- Press Esc → the window closes.
- Change source to "Polish", target to "German", press Ctrl+Enter → translates again; reopen → the same languages are kept.
- Press Ctrl+Alt+T with nothing selected → toast "Select text to translate" (Windows change).

Locale: switch the app to Ukrainian → all strings in this spec show UK text.

---

## 7. Out of scope for v1

[Phase split proposed by this author from DECISIONS #8.]

- Hold mode for voice translation (never on Windows with Shift).
- Output picker and spoken translation commands in the live panel: P5.
- Local Whisper translation and bring-your-own-key engines (ElevenLabs + Diduny text translation, `ByokTranslationStep`): P5.
- Engine switch during a recording: P5.
- Key-chord path for Translate in place (`InplaceTranslationShortcut.keyChord`): P5. v1 supports only the modifier chord.
- Papuga auto-fix, undo of a layout fix, typing hints other than "Swapped": P8.
- Clipboard history UI: other spec.
