# 10. P5 Dictation depth (v1.1)

Status: draft written by an agent from the Mac code; Roman to confirm.
Phase: P5 (`specs/00-plan.md`, "P5 Dictation depth"). Base: branch `claude/windows-p5`, P0-P4 implemented in `windows/`.
Source of truth: the Mac code at this commit. Mac paths are relative to `Diduny/`, Windows paths to `windows/src/`.
Binding: `../DECISIONS.md`, `windows/AGENTS.md`, `../OPEN-QUESTIONS.md` (defaults apply until Roman answers).

This spec covers only the gap. It names the Windows types that already exist and must be extended, not rewritten. Specs 01 (dictation), 02 (translation), 04 (edge panel and live panel), 06 (motion), 07 (API) and 08 (data) stay valid. Where this spec changes one of them, it says so.

Conventions (as in spec 01):

- "Mac:" gives the Mac fact and the Swift source. "Win:" gives the Windows rule.
- [unverified] marks a fact this author could not confirm.
- [no UK string] marks a Mac string with no entry in `Resources/uk.lproj/Localizable.strings`. A proposed UK text follows; Roman approves it.
- [Win text] marks a string changed for Windows ("Mac" → "PC", ⌘ → Ctrl). The Mac string is given next to it.
- Ukrainian uses the "ти"/"ви" form of the Mac string as found; Q16 (one form for Windows) still applies.

---

## 0. Scope and what already exists

### 0.1 Features and status in `windows/src` at the base commit

| Feature id | Status at base | Gap that P5 fills | Section |
|---|---|---|---|
| settings-modes-shortcuts | Partly. `Main/Pages/ModesPage.cs`: Dictation/Translation/Meeting rows, Cloud only; expanders have Tap, Hold, Hold for | Engine menus, signed-out notice, Additional shortcut, Stop paste and send, Stop after silence, Clipboard history row | 1 |
| silence-auto-stop | Settings only. `SettingsStore.Languages.cs` keys `dictation/translationSilenceAutoStop*`; `Live_StoppingIn`; `EdgePanelController.SetSilenceCountdown`. `DictationController.cs` comment: not ported | Silero monitor, gate, timer, wiring for dictation and voice translation | 2 |
| force-submit | Logic done: `ForceSubmitPolicy` (`Dictation/MessageFormatting.cs`), `DictationController.ArmForceSubmit/ForceSubmitAsync`, `DictationDelivery.SendSubmitKeyAsync` (Enter), Ctrl+Enter hard-coded in `Native/Input/KeyboardGestureEngine.cs` | Recordable key + press count, allow-list (Q1), Modes row | 3 |
| dictation-text-styling | **Done.** `MessageFormatting.cs`, `SettingsStore.MessageFormattingMode`, General "Message style" | Nothing. Acceptance checks in 4 only | 4 |
| spoken-commands | **Done for dictation.** `Dictation/SpokenCommandProcessor.cs`, called in `DictationController` (cloud, original output) | Voice translation commands (`VoiceTranslationCommand`) and their Languages group | 5 |
| vocabulary-words | Plumbing only. `Net/SpeechUserContext.cs` (limits, payload); `CloudTranscriptionService` and `CloudRealtimeClient` accept `user_context`, but `DictationAdapters.cs` passes `null` | Settings keys, `SpeechUserContext.Current()`, Vocabulary page (Words tab) | 6 |
| vocabulary-protected-lexicon | Missing. `IDictationCloud.LocalLexiconPostprocess` is the identity | Port `ProtectedLexiconService` | 7 |
| providers-engine-choice | Missing. `Meetings/MeetingStopPlan.cs` has `MeetingEngineIds` and `IsLocal`; `Library/QueueJournal.cs` has override fields | Engine routing, readiness, Engines → Providers page, ElevenLabs own key | 8 |
| models-whisper-local | Missing. No whisper P/Invoke, no models folder | whisper.cpp build, P/Invoke, model catalog and download, Engines → Local models page, cloud-limit fallback, live preview | 9 |
| (spec 09) Parakeet V3 | Missing | Spike first, ship only if the speed gate passes (Q20) | 9.8 |
| dictation-engine-switch-live | Missing. Engine field is static "Diduny Cloud" (`EdgePanelController`) | Switch machine, fan-out, WAV slice, compose | 10 |
| dictation-output-picker | Partly. Static `OutputValue`; `Core/Panel/PanelTranslateTarget.MenuGroups` reusable | `DictationOutput`, menu, preview, `switchedOutputText` | 11 |
| live-panel-copy | Partly. `LiveCopy`/`OutcomeCopy` in `EdgePanelController` | "Copied" must not reset on new text | 12 |
| edge-panel-auto-hide | **Done.** `Native/Overlay/EdgeTabWindow.cs` (3 s, 2 epx reveal, 450 ms hover-out), spec 04 §4.1 | Open pickers block the hide | 13 |
| pastemark-caret, pastemark-header-fallback | Missing. `Native/Selection/SelectionAnchor.cs` gives a caret point (UIA, then `GetGUIThreadInfo`) | Plan port, caret rect, overlay window, header landing | 14 |
| clipboard-history | Missing. `Native/Clipboard/ClipboardWriter.cs` writes the 3 exclusion formats; `ClipboardSnapshot.SequenceNumber` | Listener, store, settings group, deliveries | 15 |
| history-palette | Gesture only. `KeyboardGestureEngine` emits `GestureKind.HistoryPalette`; nothing handles it in `Services/AppHost.cs`; resource `Modes_HistoryPalette` exists | Palette window, search, pick-and-paste | 16 |

### 0.2 Not in P5

- Clipboard page and tray Clipboard list: P7 (00-plan). `MainSection.Clipboard` stays Hidden in P5 although `MainSection.cs` marks it "P5".
- Vocabulary learning from typing, Decisions tab, Replacements: P8 (they come from PapugaKit).
- Calendar context in `user_context` (`speechUsesCalendarContext`): P7.
- Meeting engine switch, meeting translation, meeting "Copy new": P6. P5 ports the shared switch machine; P6 reuses it.
- Benchmark sub-page: deferred (00-plan "Dropped or deferred").
- Apple Speech: dropped (DECISIONS 7). Every Mac rule that falls back to Apple Speech falls back to "none" on Windows.
- PasteMark at the Chromium caret: deferred by the jury (00-plan). Chromium apps get the header fallback when UIA gives no caret.

---

## 1. Modes & shortcuts page (settings-modes-shortcuts)

Mac: `Features/Settings/ModesSettingsView.swift`, `Features/Settings/Modes/ModeRow.swift`, `ModeExpanders.swift`, `ModesViewModel.swift` (27 tests in `ModesViewModelTests`). Screenshots: `settings.modes`, `settings.modes-meeting`.

Win: extend `Diduny.Win/Main/Pages/ModesPage.cs`. Keep its grid and its write-at-once rule.

### 1.1 Additions

1. Signed-out notice at the top, only when signed out:
   "You are signed out. Modes that use Diduny Cloud run on a local model." + button "Sign in" (opens Account). UK from the Mac file. Routing rule in 8.4.
2. "Use one engine for everything" (220 epx picker; UK «Один рушій для всього»). Today it holds Diduny Cloud only. P5 fills it with the engine menu of 8.3. When the modes differ it shows "Different per mode" / «Різний для кожного режиму». Port `ModeEngineRules.useOneEngineForEverything` (9 tests): it writes Dictation and Translation; Meeting rows keep their own engine in P5 (Translate meeting is P6, Files P9).
3. Engine field of the Dictation and Translation rows: a picker with the menu of 8.3 (Mac: the row's engine field, not an option row). Under the row: the engine caption from `EngineCaptions.caption` (port `EngineCaptions`, 15 tests; strings in the Mac Localizable files) and the "Start:" line.
4. Parakeet warning (only if Parakeet ships, 9.8): "Parakeet V3 is not downloaded. Until it is, Whisper Large v3 Turbo makes the transcript." + "Download %@".
5. Footer link "Compare engines in Providers" → Engines → Providers.

### 1.2 Dictation and Translation expander rows (Mac order)

| Row | Control | EN | UK | Win status |
|---|---|---|---|---|
| Key to hold or tap | shortcut field of the row | Key to hold or tap | Клавіша для утримання або натискання | exists (P2 rebinding) |
| Tap to start and stop | Off / 2× / 3× | Tap to start and stop | Натискання для старту й зупинки | exists |
| Hold to record | switch | Hold to record | Утримувати для запису | exists |
| Hold for | slider 0.5-2.0 s, step 0.1, "%.1f s" | Hold for | Утримувати | exists |
| Additional shortcut | recorder, no default on Windows (v4 has no dictation chord) | Additional shortcut | Додатковий шорткат | **add** |
| Stop, paste and send | recorder, default Ctrl+Enter, press count 1-3 | Stop, paste and send | Зупинити, вставити й надіслати | **add** (3) |
| Stop after silence | switch + picker 3 / 5 / 10 s | Stop after silence | Зупиняти після тиші | **add** (2) |

- Caption of Stop, paste and send [Win text]: "Stops, pastes, then presses Enter." / «Зупиняє, вставляє, потім натискає Enter.» (Mac: "Stops, pastes, then presses ⌘↩.").
- Start line suffix: "· Send: Ctrl+Enter", or "2× Ctrl+Enter" when the press count is 2 (Mac `ModesViewModel.swift:481`; "· Send:" / «· Надіслати:»).
- Silence picker: options [3, 5, 10]; a stored value not in the list is added as a 4th item (`ModesViewModel.silenceOptions`). The picker is disabled while the switch is off. Labels "%lld s" / «%lld с» (Mac shows them unlocalized; Windows localizes).
- Translation uses `translationSilenceAutoStop*`; unset values fall back to the dictation values (already in `SettingsStore.Languages.cs`).
- Additional shortcut: Mac shortcut names `toggleRecording` / `toggleTranslation`. Win: a recordable chord through the existing `ShortcutField` and `ShortcutRules` (system shortcuts refused). Default empty.

### 1.3 Other shortcuts list

Add one row "Clipboard history" / «Історія буфера» (resource `Modes_HistoryPalette` exists; set UK to the Mac text «Історія буфера»), caption "Opens a window with what you copied. Pick an item to paste it." / «Відкриває вікно з тим, що ви копіювали. Виберіть запис, щоб вставити його.» Shortcut Ctrl+Alt+H, presses 1-3 (`shared/shortcuts.json` `historyPalette`). Place it after "Swap layout" and before "Add a chapter" [unverified: Mac order in `ShortcutsSettingsModel.swift:95-98`].

### 1.4 Acceptance

- Modes, Dictation expander → seven rows in the order of 1.2; screenshots match `settings.modes` in 4 captures × 2 scales (AGENTS "How to compare").
- Set Stop after silence to 3 s → `dictationSilenceAutoStopSeconds` = 3 in settings; Translation without its own value shows 3 s too.
- Sign out → the notice shows; Sign in opens Account.
- Pick Whisper in "Use one engine for everything" → Dictation and Translation rows show Whisper; Meeting row unchanged.

---

## 2. Stop after silence (silence-auto-stop)

Mac: `Core/Services/SilenceAutoStop.swift` (`SpeechProbabilityGate`, `SilenceAutoStopTimer`), `Core/Services/SilenceAutoStopMonitor.swift`, `App/AppDelegate+SilenceAutoStop.swift`. Tests: `DidunyTests/SilenceAutoStopTests.swift` (9). Spec 01 §1.6 gives the user view; this section adds the implementation.

### 2.1 Values (port 1:1)

| Item | Value |
|---|---|
| Dictation default | on, 5 s, clamp 1...10 |
| Voice translation default | the dictation value unless set |
| Timer start | after the first speech only; any speech resets it |
| Countdown | the last `min(3, timeout)` s; `.countdown(secondsLeft: ceil(remaining))`; `.stop` fires once |
| Hold rule | while the hold key is down and the hold start has passed (`isHoldingToRecord`) every decision is "keep recording" |
| VAD model | `ggml-silero-v6.2.0.bin` (Mac `Resources/`), 1 thread, no GPU |
| Frame | 512 samples (32 ms at 16 kHz mono) |
| Gate | speech when probability > 0.5; silence when < 0.35; between keeps the last state |
| Missing model | monitor not created, feature silently off (Mac returns nil) |
| On stop | `resetHandsFreeMode()`, then the normal stop (spec 01 §2.2) |
| Meetings | unchanged: Windows meetings keep the energy detector and Q2 (off by default) |

Countdown text: "Stopping in %llds" / «Зупинка через %lld с» (exists as `Live_StoppingIn`).

### 2.2 Windows implementation

- Core (pure, no Windows reference): `Diduny.Win.Core/Dictation/Silence/SpeechProbabilityGate.cs`, `SilenceAutoStopTimer.cs`, `SilenceAutoStopDecision` enum. Port the 9 Swift tests.
- Native: `Diduny.Win.Native/Whisper/SileroVad.cs`, over the whisper.dll VAD API (9.2): `whisper_vad_default_context_params`, `whisper_vad_init_from_file_with_params`, `whisper_vad_detect_speech_no_reset`, `whisper_vad_n_probs`, `whisper_vad_probs`, `whisper_vad_free`. These exist in upstream whisper.cpp v1.9.5 (the Mac header has them; no patch).
- Feed: the analysis pipe of `DictationCapturePipeline` (16 kHz s16le). Convert to float (/32768) and buffer to 512-sample frames on a worker task (never on the WASAPI thread). Post only changed decisions to the controller thread.
- Controller: `DictationController` gets a new port `ISilenceMonitorFactory` (default: none). Install the monitor BEFORE the recorder starts (spec 01 §2.1 step 8). The hold rule reads `PushToTalkGesture` state through the existing `IDictationKeyboardHooks` (add `bool IsHoldingToRecord { get; }`).
- Countdown: `IDictationFeedback.ShowSilenceCountdown(int?)` (same shape as `MeetingPorts.ShowSilenceCountdown`) → `EdgePanelController.SetSilenceCountdown`.
- Model file: ship `ggml-silero-v6.2.0.bin` as content of `Diduny.Win` (link the Mac file `..\..\..\Diduny\Resources\ggml-silero-v6.2.0.bin` in the csproj; do not copy the binary into `windows/`). Size 885,098 bytes.
- Logs at finish: speech frames, silence frames, noise floor in dBFS (counts only).

### 2.3 Acceptance

- `dotnet test --filter FullyQualifiedName~SilenceAutoStop` → 9 ported tests pass.
- Spec 01 §6 "Silence and no speech" checks pass (countdown 3-2-1, stop about 5 s after the last word; hold for 10 s silent → no stop).
- Voice translation with Stop after silence 3 s → stops 3 s after the last word.
- Delete the VAD file from the install folder → dictation works, never auto-stops, log line "silence monitor unavailable".

---

## 3. Force submit (force-submit)

Mac: `Core/Services/ForceSubmitService.swift` (`ForceSubmitPolicy` 7 tests, `ForceSubmitService` 7 tests), `AppDelegate+Recording.submitAfterPasteIfRequested`. Spec 01 §1.5 holds the rules; DECISIONS v4 and Q1 hold the Windows key.

### 3.1 Gap

| Item | Mac | Win at base | P5 |
|---|---|---|---|
| Key | ⌘↩, recordable | Ctrl+Enter hard-coded | recordable through `ShortcutField`; default from `shared/shortcuts.json` `forceSubmit` |
| Press count | `forceSubmitPressCount`, default 1 | none | add, 1-3, 350 ms window (`PressCounter`) |
| Enabled | `forceSubmitEnabled` true | key exists | Modes row switch (the recorder clear = off, as other rows) |
| Submit key | ⌘↩ to every app | Enter | Enter; Ctrl+Enter only for processes in `forceSubmitCtrlEnterApps` (Q1) |
| Swallow | only while recording | engine arms with the recording flag | unchanged |

### 3.2 Allow-list (Q1 default)

- New settings key `forceSubmitCtrlEnterApps`: list of process image names, case-insensitive (for example `slack.exe`). Default empty. No UI in P5 (Q24).
- `DictationDelivery.SendSubmitKeyAsync`: resolve the target process image name (`QueryFullProcessImageName`), send Ctrl+Enter (12 ms hold, marker, key-ups on every path) when listed, else Enter. Remove the `// OPEN-QUESTION Q1` note only when Roman answers.
- Outlook (`outlook.exe`, `olk.exe`) and Word (`winword.exe`) are refused by the setter even if listed (Q1: must never get Ctrl+Enter).

### 3.3 Acceptance

- Spec 01 §6 "Cancel and submit" checks pass (Telegram sends; Word gets a new paragraph, no page break; idle Ctrl+Enter reaches Word).
- Rebind to Ctrl+Shift+Enter → the new key stops, pastes and sends; Ctrl+Enter during a recording now reaches the app.
- Press count 2 → one Ctrl+Enter does nothing; two within 350 ms submit.
- Add `notepad.exe` to `forceSubmitCtrlEnterApps` in the settings file → a Notepad dictation ends with Ctrl+Enter (no visible effect, check with a key logger test build).

---

## 4. Message style (dictation-text-styling)

Mac: `MessageFormattingMode` (`Core/Services/ClipboardService.swift:6-35`), General → "After a recording" → "Message style" (Normal / For chat), key `messageFormattingMode` default `chat`. This is the only text style in the Mac app (no per-mode style, no capitalization setting).

Win: done (`MessageFormatting.cs`, GeneralPage `StylePicker`). P5 adds no code. It applies the style to text from every engine (Whisper, ElevenLabs, switched dictations), because `PreparedMessageText` runs at delivery.

Acceptance: dictate "Hello world." with Whisper in chat mode → "hello world"; Normal → "Hello world.".

---

## 5. Spoken commands (spoken-commands)

### 5.1 Punctuation and edit commands

Mac `Core/Services/SpokenCommandProcessor.swift` (10 tests): done on Windows (`SpokenCommandProcessor.cs`, 5 test methods with a theory in `TextPipelineTests.cs`). Rule to keep in P5: it runs only when the produced output is the original, the engine is Diduny Cloud and no own engine was used (`AppDelegate+Recording.swift:648`: `producedOutput == .original && !ownEngine && provider == .cloud`). With Whisper, ElevenLabs, Parakeet or a switched dictation that used one of them, the commands do **not** run.

Port the missing Swift tests so the count matches 10.

### 5.2 Voice translation commands ("translate into Polish")

Mac: `Core/Models/VoiceTranslationCommand.swift` (18 tests), `AppDelegate+Recording.swift:1242-1290`, Languages page group (`LanguagesSettingsView.swift:132-167`).

- Detects "translate into Polish", «переклади на польську», or a bare «польською» at the start or the end of the text. Position `anywhere` also finds a command in the middle that starts with a verb and does not follow "to". At most 8 words.
- The words around the command are translated with `POST /api/v1/translations` (existing `Net/TranslationClient.cs`), source `auto`.
- Active only when the session is Diduny Cloud, has output options (11), `voiceTranslationCommandsEnabled` is on, and the translation provider is cloud.
- A command sets the output picker; the panel shows "Set by voice · Undo" (11.3).

Settings:

| Key | Default | Values |
|---|---|---|
| `voiceTranslationCommandsEnabled` | true | |
| `voiceTranslationCommandPosition` | `startAndEnd` | `startAndEnd`, `endOnly`, `anywhere` |
| `voiceTranslationCommandTargets` | `anySupported` | `anySupported`, `translationPairsOnly` |

Languages page, new group "Voice commands" [UK: read from the Mac file; [no UK string] proposed «Голосові команди» if missing]:

| EN | UK |
|---|---|
| Translate by voice | Перекладати голосом |
| Say "translate into Polish" while you dictate. Diduny Cloud only. | Скажіть «переклади на польську» під час диктування. Лише Diduny Cloud. |
| Listen for the command | Слухати команду |
| At the start and end / At the end / Anywhere | На початку й у кінці / У кінці / Будь-де |
| Languages you can ask for | Мови, які можна назвати |
| Any supported language / Only my translation pairs | Будь-яка підтримувана мова / Лише мої мовні пари |

Win: `Diduny.Win.Core/Dictation/Output/VoiceTranslationCommand.cs` (pure, 18 tests), the settings partial, the group in `Main/Pages/LanguagesPage.cs`.

Acceptance:

- Say «привіт як справи переклади на англійську» → "hi, how are you" pasted (chat style), the panel output showed English before Stop.
- Position "At the end", say the command at the start → no translation, the words stay text.
- Switch the engine to Whisper → no command detection.

---

## 6. Vocabulary words (vocabulary-words)

Mac: `Features/Settings/VocabularySettingsView.swift`, `VocabularyText.swift`, `Core/Services/SpeechUserContext.swift` (5 tests). Screenshot: `settings.vocabulary`.

### 6.1 What the user sees in P5

Sidebar row "Vocabulary" / «Словник» (`MainSection.Vocabulary`, set to Ready). The page shows only the Words tab content; the "Words / Decisions" segmented control and "Typing settings" are hidden until P8 (no Decisions without Papuga).

Groups in Mac order:

1. "Words and names" / «Слова й імена»: field "Add a word or name" / «Додати слово або ім'я», button "Add" / «Додати», list with a trash button per row ("Delete %@" / «Видалити %@»). Hint: "%lld of 300. Write it the way it should appear in text." / «%lld з 300. Пишіть так, як має з'явитися в тексті.» The source line ("From typing", "Added automatically…") shows only for learned words (none before P8).
2. "What you usually talk about" / «Про що ви зазвичай говорите»: multi-line field, 3-6 lines, hint "Empty means software development." / «Порожнє поле означає «розробка програм».»
3. "Translation glossary" / «Глосарій перекладу»: pairs "Original" → "Translation" / «Оригінал» → «Переклад», hint "Used when translating." / «Діє під час перекладу.» At most 200; a new pair for the same original replaces the old one.

Hidden in P5: "Waiting for you" (learning, P8), "Replacements" (typing rules, P8), "Meetings" calendar toggle (P7). The UK tab label "Слів" in the Mac file is a wrong form; Windows uses «Слова» when the tab ships (P8).

### 6.2 Limits (port 1:1, already in `SpeechUserContext.cs`)

Domain 200 chars, text 3000, each item 80, terms 300, translation terms 200. Trim; drop case-insensitive duplicates.

### 6.3 How words reach the engines

- Diduny Cloud, HTTP and realtime: `user_context = {domain?, text?, terms?, translation_terms?: [{source, target}]}`. `terms` = user words, then `ProtectedLexiconService.vocabularyHints(limit: 300)` (7), then meeting attendees (P7). `translation_terms` only when the config has `translation`. Not sent as `language_hints`. Spec 07 already lists the field.
- Whisper: no `user_context`; the words go into the prompt (`ProtectedLexiconPromptBuilder.mergedPrompt`, 7.2).
- ElevenLabs: none [unverified: Mac sends no keyterms to ElevenLabs].

Win:

- Settings partial `SettingsStore.Vocabulary.cs`: `speechVocabularyTerms` ([string], `[]`), `speechDomain` (`""`), `speechTranslationTerms` ([{source, target}], `[]`). `speechUsesCalendarContext` stays out until P7.
- Implement the TODO `SpeechUserContext.Current()` from these settings plus lexicon hints. Pass it in `Dictation/DictationAdapters.cs` (both `userContext: null` sites) and in the realtime dictation and translation sessions (`CloudRealtimeClient` option `UserContext`). Meetings pass it too (same Mac call sites: `CloudRealtimeService.swift:164,994`, `RecordingQueueService`).
- Page: `Diduny.Win/Main/Pages/VocabularyPage.cs` (code-built like `ModesPage`).
- Never log terms or domain (`DiagnosticsSanitizer` already redacts `vocabulary`, `words`, `prompt`).

### 6.4 Acceptance

- Add "Diduny" and "Roman Marinsky" → a dictation's realtime first frame has `user_context.terms` with both (contract test against a fixture in `shared/api/`; add the fixture first, AGENTS rule).
- 300 words in the list → Add is disabled, hint "300 of 300…".
- Glossary "кіт → cat", voice translation uk→en → the translation request has `translation_terms`; a dictation request does not.
- The diagnostics export holds no term (`LogPrivacyTests` extended with a term).

---

## 7. Protected lexicon (vocabulary-protected-lexicon)

Mac: `Core/Services/ProtectedLexiconService.swift` (3 tests). No setting, no UI.

### 7.1 Behaviour

- 13 built-in entries, languages [en, uk], confidence 0.96: Payoneer, GitHub, OpenAI, ChatGPT, SwiftUI, AppKit, UIKit, Xcode, VS Code, WayForPay, LiqPay, Figma, Cursor, each with aliases ("pay one ear", "git hub", "visual studio code" …). Copy the table verbatim from the Swift file.
- Extra packs: `<app data>\ProtectedLexicon\Packs\*.json`, shape `{entries: [ProtectedLexiconEntry]}`; a pack entry with the same id overrides the built-in one. The app never writes packs (Mac: `~/Library/Application Support/Diduny/ProtectedLexicon/Packs`; Win: `%LOCALAPPDATA%\Diduny\ProtectedLexicon\Packs\`, fixed folder like models).
- `postprocessTranscript`: replace only multi-word aliases, case-insensitive, on word boundaries, with the canonical spelling. Runs as `TranscriptCleanupService.localLexiconPostprocess` after server cleanup, on every fallback path, and after HTTP `/transcriptions` (`AppDelegate+Recording.swift:639,1209`). It runs for every engine's text.
- `vocabularyHints(limit:)`: canonical names for `user_context.terms`.

### 7.2 Whisper prompt (`ProtectedLexiconPromptBuilder.mergedPrompt`)

User prompt (`whisperPrompt`), then "Use exact spelling for these names when relevant: " + at most 32 names, newest user terms first, then lexicon names.

### 7.3 Windows

`Diduny.Win.Core/Vocabulary/ProtectedLexiconService.cs` (pure; pack loading through an injected file reader). Wire it as the real `IDictationCloud.LocalLexiconPostprocess` and `TranscriptCleanupService` local pass. Port the 3 Swift tests, plus one test per built-in alias family.

Acceptance: dictate "I pushed it to git hub and opened visual studio code" → "…GitHub…VS Code" in the pasted text, with Cloud and with Whisper.

---

## 8. Engines and providers (providers-engine-choice)

Mac: `Core/Providers/*` (`EngineCapabilities` 11 tests, `EngineLanguages` 13, `EngineReadiness`, `EffectiveEngineResolver` 7, `ModeDefaults`, `ModeEngineRules` 9, `RunTimeRouting` 10, `ProviderDefaultsStore` 8, `ProviderKeyStore` 8, `JobRouter` 28), `Features/Settings/ProvidersSettingsView.swift`, `Features/Settings/Providers/*` (`ProviderTableModel` 8, `KeyPopupState` 10), `Features/Settings/EnginePicker.swift`. Screenshots: `settings.providers`, `settings.models`, `panel.home`.

### 8.1 Engines on Windows

| Engine id | Name (not localized) | Live text | Translation | Runs on / needs | P5 |
|---|---|---|---|---|---|
| `diduny-cloud` | Diduny Cloud | final, live | one- and two-way | cloud / account | yes (exists) |
| `local-whisper` | Whisper | preview (9.6) | after Stop, English only; other targets: Whisper text + Diduny text translation | this PC / model download | yes |
| `elevenlabs` | ElevenLabs | final (`scribe_v2_realtime`) | none; Diduny translates the text (`ByokTranslationStep`) | cloud / own key | yes (Q19) |
| `parakeet-v3` | Parakeet V3 | none | none | this PC / download | only if 9.8 passes (Q20) |
| `apple-speech` | — | — | — | — | dropped (DECISIONS 7) |

Use the existing `Meetings/MeetingEngineIds` constants; do not add a second id type. Jobs (`STTJob`): dictation, dictationTranslation, meeting, meetingTranslation, file.

### 8.2 Readiness (`EngineReadiness`)

States: ready, needsKey, notDownloaded(bytes), unsupportedHardware, signedOut, noQuota, unavailable. Menus hide needsKey and unsupportedHardware engines. notDownloaded stays pickable with subline "Not downloaded, %@" / «Не завантажено, %@».

Start refusals (spec 01 §2.1 step 1 extended):

| When | EN | UK |
|---|---|---|
| Local engine not ready | The selected on-device engine isn't ready on this PC. Download it in Local Models or pick another engine in Settings › Modes. [Win text; Mac "this Mac"] | Вибраний локальний рушій не готовий на цьому ПК. … [take the Mac UK text, replace «Mac» with «ПК»] |
| Other engine | The selected engine isn't available. Check Settings › Providers. | from the Mac file |

### 8.3 Engine menu (Modes rows, "use one engine", live panel)

Port `ModesViewModel.engineMenu` and `PickerMenuModel` (25 tests). Groups: "Cloud" (Diduny Cloud, ElevenLabs when a key exists) and "On this PC" [Win text; Mac "On this Mac", UK proposed «На цьому ПК»] (Parakeet first when it ships, then Whisper). Dictation and Translation offer both groups. Meeting keeps the P3 rows (P6 changes them).

Defaults (`ModeDefaults.swift`): every job → Diduny Cloud (file → Parakeet on the Mac; P9 decides Windows). Keys `sttJobDefault.<job>`, value JSON `{providerID, modelID?}` with sorted keys (`ProviderDefaultsStore`). `modelID` is set only for ElevenLabs (`scribe_v2_realtime` for dictation and translation).

### 8.4 Routing at Start (`RunTimeRouting`, `EffectiveEngineResolver`)

1. An explicit override (queue retry, live switch) wins.
2. Else the mode default.
3. Signed out and the engine is Diduny Cloud → run Whisper if a model is downloaded; else refuse with the signed-out error (Mac falls to Apple Speech; dropped).
4. Parakeet not ready → Large v3 Turbo if downloaded → the selected downloaded Whisper model → none.
5. A recording that used a local engine never falls back to a cloud engine (`DictationSwitchPlan.wholeFallbackEngine`).

Win: a new Core port `ITranscriptionEngines` (contract in 17.3) used by `DictationController` at Start and Stop. The Cloud path keeps today's `IDictationRealtimeSession` and `IDictationCloud` unchanged; only non-cloud engines go through the new port.

### 8.5 ElevenLabs own key (spec 09)

- Storage: Credential Manager, target `Diduny/<channel>/byok.elevenlabs.apiKey` (Mac Keychain account `byok.<providerID>.apiKey`). Add the key to `SecretKeys`. Trim on save. Mask: 8 dots + last 4 chars when longer than 8.
- Validate: `GET https://api.elevenlabs.io/v1/user/subscription`, header `xi-api-key`. 200 → tier and credits ("Used this month"). A missing User (read) permission still counts as valid. On Save only 401 (`invalidKey`) deletes the key; a network failure keeps it (`ElevenLabsKeyModel.swift:196`).
- Live: `wss://api.elevenlabs.io/v1/speech-to-text/realtime?model_id=scribe_v2_realtime&audio_format=pcm_16000&commit_strategy=manual&language_code=…`. Batch: `POST https://api.elevenlabs.io/v1/speech-to-text`, multipart `model_id=scribe_v2`, `language_code`, `diarize`. After a batch, `DELETE /v1/speech-to-text/transcripts/{id}` through the remote delete queue `pending-remote-deletes.json` (fixed folder, spec 08 §2).
- Remove: deletes the key and resets jobs that used it to Diduny Cloud (`ModeDefaults.resetModes`).
- Never log the key; log status codes only.
- Port `ElevenLabsBatchService` (17 tests), `ElevenLabsRealtimeService` (18 tests), `ElevenLabsErrors`, `RemoteDeletionQueue`. Calls go direct to ElevenLabs, not through the proxy; this is the only exception (Q19).

### 8.6 Engines page (Providers sub-page)

`MainSection.Models` becomes "Engines" / UK from the Mac file, with two sub-pages: Local models (9.5) and Providers. No Benchmark.

Providers: title "Providers" / «Способи обробки»; subtitle "What each engine does by itself, and what Diduny adds on top of it." Comparison table (`ProviderTableModel`), rows: Dictation, text as you speak · Dictation, after Stop · Dictation translation · Meeting, live transcript · Meeting speaker labels · Meeting translation · Translate selected text · Files and URLs · Languages · Needs. Columns: the engines of 8.1 that ship. "Add ElevenLabs": field "Paste your ElevenLabs API key", Save, "Checking...", the "Before you start" 3-step list, then "Use %@ by default?" with Not now / Apply (Windows dialog order: primary left, DECISIONS 11). Key popup: Key saved · Used this month · Key Replace · Connection Test · Remove → "Remove the key" / Keep. All UK strings exist in the Mac file.

### 8.7 Acceptance

- Ported test counts pass for every type named in 8 (run `dotnet test --filter` per class).
- Paste a wrong ElevenLabs key → Save shows the invalid-key error and stores nothing. A valid key → "Key saved", the popup shows credits; ElevenLabs appears in the Dictation engine menu.
- Dictation with ElevenLabs → live text in the panel, text pasted; no request to the proxy `/transcriptions` (proxy log).
- Remove the key → Dictation engine is back to Diduny Cloud.
- Signed out, Whisper model downloaded, Diduny Cloud selected → dictation runs on Whisper.

---

## 9. Local Whisper (models-whisper-local)

Mac: `Core/Whisper/WhisperModelManager.swift`, `WhisperContext.swift`, `AudioConverter.swift`, `SharedLoadRegistry.swift`, `Core/Services/WhisperTranscriptionService.swift` (incl. `LocalWhisperStreamingService`, 5 tests), `Features/Settings/OfflineModelsSettingsView.swift`, `Features/Settings/LocalModels/*` (`ModelTableModel` 26 tests), `scripts/build_whisper_xcframework.sh`. Q3: local Whisper ships in P5.

### 9.1 Model catalog (port 1:1, `WhisperModelManager.availableModels`)

| name | display | size | speed / accuracy | RAM | English only | translates |
|---|---|---|---|---|---|---|
| ggml-tiny | Tiny | 75 MB | .95 / .60 | ~0.3 GB | no | yes |
| ggml-tiny.en | Tiny (English) | 75 MB | .95 / .65 | ~0.3 GB | yes | no |
| ggml-base | Base | 142 MB | .85 / .72 | ~0.5 GB | no | yes |
| ggml-base.en | Base (English) | 142 MB | .85 / .75 | ~0.5 GB | yes | no |
| ggml-small | Small | 466 MB | .65 / .82 | ~1.0 GB | no | yes |
| ggml-small.en | Small (English) | 466 MB | .65 / .85 | ~1.0 GB | yes | no |
| ggml-medium | Medium | 1.5 GB | .45 / .90 | ~2.6 GB | no | yes |
| ggml-medium.en | Medium (English) | 1.5 GB | .45 / .92 | ~2.6 GB | yes | no |
| ggml-large-v2 | Large v2 | 2.9 GB | .30 / .96 | ~3.8 GB | no | yes |
| ggml-large-v3 | Large v3 | 2.9 GB | .30 / .98 | ~3.9 GB | no | yes |
| ggml-large-v3-turbo | Large v3 Turbo (recommended) | 1.5 GB | .75 / .97 | ~1.8 GB | no | no |
| ggml-large-v3-turbo-q5_0 | Large v3 Turbo (Q5) | 547 MB | .75 / .95 | ~1.0 GB | no | no |

- `translatesToEnglish = !isEnglishOnly && !name.contains("turbo")`. `sizeBytes` parsed from the size text, decimal units.
- URL: `https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/<name>.bin` (pinned commit). Copy the 12 SHA-256 values from `sha256ByName` into `Diduny.Win.Core/Engines/Whisper/WhisperModelCatalog.cs`; a test asserts 12 entries, each 64 hex chars.
- Speed and accuracy show ×10 with one decimal in the table; help text "%1$@. Memory: %2$@".

### 9.2 whisper.cpp native build and P/Invoke

- Pin: whisper.cpp tag **v1.9.5**, the Mac pin (`WHISPER_TAG` in `scripts/build_whisper_xcframework.sh`).
- New script `windows/native/whisper/build.ps1`: clone the tag, CMake + MSVC, `-DBUILD_SHARED_LIBS=ON -DWHISPER_BUILD_TESTS=OFF -DWHISPER_BUILD_EXAMPLES=OFF -DGGML_NATIVE=OFF -DGGML_BACKEND_DL=ON -DGGML_CPU_ALL_VARIANTS=ON`, plus `-DGGML_VULKAN=ON` for x64 (Q21). arm64: CPU only. Output to `windows/native/whisper/out/<rid>/` (gitignored); CI builds it before `dotnet publish` and copies the dlls next to the exe. Sign every dll (DECISIONS 3).
- Shim: a small C file `windows/native/whisper/diduny_whisper.c` compiled into `diduny_whisper.dll` against whisper. It exposes flat functions so C# never marshals `whisper_full_params` by value (its layout changes between versions):
  - `dw_init(const wchar_t* path, int use_gpu) → ctx*`, `dw_free(ctx*)`;
  - `dw_transcribe(ctx*, const float* samples, int n, const char* lang_or_null, int translate, const char* prompt_or_null, int threads, dw_progress_cb, dw_abort_cb, void* user) → int`;
  - `dw_segment_count`, `dw_segment_text` (UTF-8), `dw_segment_t0`, `dw_segment_t1`;
  - VAD: `dw_vad_init(path)`, `dw_vad_detect(vad*, const float*, int n) → int`, `dw_vad_n_probs`, `dw_vad_probs`, `dw_vad_free`.
- C#: `Diduny.Win.Native/Whisper/WhisperNative.cs` (`[LibraryImport("diduny_whisper")]`), `WhisperContext.cs` (port of the Swift actor: one run at a time, `SemaphoreSlim(1)`), `SileroVad.cs`.
- Parameters (Mac `WhisperContext.swift`): greedy sampling, threads `max(1, min(8, cores - 2))`, `no_timestamps = false`, `single_segment = false`, language code or null for "auto", `translate` as asked, `initial_prompt` when a prompt exists, progress 0-100, abort callback stops the run → `OperationCanceledException`. Segment times = t × 10 ms. GPU: try Vulkan, fall back to CPU when the backend fails to load; log the backend name.
- Rejected: Whisper.net NuGet. Its native version is not the Mac pin and the VAD API is not exposed [unverified].

### 9.3 Audio for Whisper

Dictation already writes a 16 kHz mono s16 WAV (`Pcm16WavWriter`). Read its PCM and divide by 32768 to get float. No resampler (the Mac `AudioConverter` is only needed for other formats). Reject other formats with an error (P9 adds file import).

### 9.4 Model files, download and lifetime

- Folder: `%LOCALAPPDATA%\Diduny\models\`, fixed for every channel (spec 08 §1.1, §2: DEV and release share it, as on the Mac).
- Download: `HttpClient`, `HttpCompletionOption.ResponseHeadersRead`, to `<name>.bin.partial`; hash with `IncrementalHash` (SHA-256) while writing; progress = bytes / Content-Length. Non-2xx → error. At the end: hash mismatch → delete the partial, error "The downloaded model is damaged. Try again." / «Завантажена модель пошкоджена. Спробуйте ще раз.»; match → `File.Move(partial, final, overwrite: true)`. No resume (Mac has none). One download per model; several models can download at once.
- Cancel: cancel the token, delete the partial, no error shown.
- First downloaded model becomes selected when none is. Delete removes the file; if it was selected, `selectedWhisperModel` = "".
- At start, rebuild the downloaded list from the folder (only names in the catalog; ignore `.partial`). Hash check runs only after download (Mac).
- Disk space: before the download, check free space ≥ size + 10% [new for Windows]; else error "Not enough disk space." / proposed «Недостатньо місця на диску.» [no Mac string].
- Load: `SharedLoadRegistry` port (one load per path, joined; weak holds). Preload at recording start (`beginRecordingHold`). Unload after `whisperModelUnloadPolicy` seconds idle; never while a hold exists.

Settings (Mac keys):

| Key | Default | Values |
|---|---|---|
| `selectedWhisperModel` | "" | catalog name |
| `whisperLanguage` | "auto" | 53 codes (`SupportedLanguage.whisperLanguages`) |
| `whisperPrompt` | "remove all uh, e, and other mimic words" | text |
| `whisperModelUnloadPolicy` | "60" | "30", "60", "120", "300", "600", "never" |

### 9.5 Local models sub-page

Mac `OfflineModelsSettingsView.swift`, `LocalModels/ModelTable.swift`, `ModelActionsCell.swift`, `WhisperOptionsSection.swift`. Screenshot `settings.models` (fixture: Turbo active).

- Title "Local models" / «Локальні моделі». Subtitle [Win text] "Run on this PC. Audio never leaves it." / proposed «Працюють на цьому ПК. Аудіо нікуди не передається.» (Mac: "Run on this Mac…").
- Table columns: Model, Live text, Translation, Speakers, Languages, Speed, Accuracy, Size. Rows: Parakeet V3 (only if it ships), then "Whisper <display>" ×12. No Apple Speech row.
- Filter "Show models that can" [do anything / show text live / translate into English without Diduny] "in" [any language / a language].
- Actions: Download → "n%" + Cancel → Use / Active / Ready / Not on this PC [Win text] / Failed + Retry; trash → "Delete <size>" + Keep.
- Whisper options: Language ("Used by Whisper only." / «Лише для Whisper.»); Initial prompt ("Names and terms Whisper should expect.", Edit → sheet Save / Cancel; «Початкова підказка», «Змінити»); "Unload the model after" (30 seconds / 1 minute / 2 minutes / 5 minutes / 10 minutes / Keep loaded; «Вивантажувати модель через», «Не вивантажувати»), caption "Frees memory when you are not recording."
- "Compare and test": only "Compare engines…" (→ Providers). No Benchmark.
- Port `ModelTableModel` with its 26 tests (drop Apple and Benchmark cases; write down each dropped test in the PR).

### 9.6 Whisper during a recording

- After Stop: transcribe the whole WAV with the hints of 7.2 and `whisperLanguage`. Translation target English → `translate = true` (turbo and `.en` models throw "model does not support translation"); other targets → transcribe, then `POST /api/v1/translations` (needs network; offline → paste the original and show the translation error) [unverified: Mac message for this case].
- Live preview (`LocalWhisperStreamingService`): 16 kHz input, a 10 s sliding window run every 3 s, speech gate RMS ≥ 0.0025 and peak ≥ 0.015, results merged by word overlap (≥ 2 words). Mac uses it for dictation only with the compact panel; the Windows edge panel is that surface, so it is on. The preview text is never pasted; the after-Stop run is.
- Status line while recording: as the Mac live panel for a preview engine (spec 04 §5.4.1 strings).
- Clean-up: no server cleanup with local engines; run the local lexicon pass (7), then style (4). Spoken commands do not run (5.1).

### 9.7 Cloud limit → local model

Spec 01 §2.4 rows become active: on HTTP 402 / realtime usage limit with a selected downloaded Whisper model, show "Cloud limit reached. Switching to local model." for 2.0 s [no UK string] proposed «Хмарний ліміт вичерпано. Перемикаюся на локальну модель.», transcribe the WAV with Whisper, paste, save. Without a model: save audio with no text, error "Cloud limit reached. Download a local model in Settings to continue." (UK exists). Queue retries (`RecordingQueueService.usageLimitFallbackProvider`): local only if usage limit, provider cloud, `allowsLocalFallback`, and a model exists.

### 9.8 Parakeet V3 (spec 09): spike, then ship or hide

Mac: `Core/Providers/ParakeetProvider.swift`, FluidAudio 0.17.7 (Core ML), model `nvidia/parakeet-tdt-0.6b-v3`, 25 European languages, about 480,000,000 bytes, no live text, no translation.

Win plan (Q20):

1. Spike: sherpa-onnx (NuGet `org.k2fsa.sherpa.onnx`, bundles ONNX Runtime) with its int8 export of parakeet-tdt-0.6b-v3 [unverified: package and export names, licence CC-BY-4.0 for the model]. Measure on the reference laptop (4-core x64, 16 GB, no GPU): 60 s of Ukrainian speech.
2. Gate: real-time factor ≤ 0.25 on CPU and WER not worse than Whisper Large v3 Turbo on the same 5 clips by more than 2 points.
3. Pass → ship as an engine: download with SHA-256 like 9.4 into `models\parakeet-v3\`; readiness notDownloaded/ready. Fail → readiness `unsupportedHardware` on every PC (rows hidden, Mac fallback order of 8.4 runs), and the spike report goes to Roman.

DirectML is not used in P5 (driver variance, spec 09 risk); CPU only.

### 9.9 Acceptance

- `windows/native/whisper/build.ps1` on a clean VS 2022 machine → `whisper.dll`, `ggml*.dll`, `diduny_whisper.dll` for x64 and arm64; `dumpbin /exports diduny_whisper.dll` lists every `dw_*` function.
- Download Base, cut the network at 50% → error, no `.bin` file, no `.partial` left. Retry → done; the hash matches the catalog.
- Corrupt a downloaded file by one byte, delete and download again with a forced wrong hash in a test build → "The downloaded model is damaged…", file removed.
- 00-plan exit check: network off, Dictation engine Whisper (Turbo), dictate 10 s of Ukrainian → text pasted, Recordings row with provider `local-whisper` and `modelIdentifier` `ggml-large-v3-turbo`.
- During that dictation the panel shows preview text that updates about every 3 s.
- Voice translation uk→en with Whisper Large v3 → English pasted; with Turbo → the panel says the model cannot translate, and the original is kept [unverified Mac message].
- Unload policy 30 s → 30 s after a dictation the process working set drops by roughly the model RAM.
- Cloud usage limit (fake proxy 402) with Turbo downloaded → "Cloud limit reached. Switching…", text pasted.
- CPU check: 10 min hands-free dictation with Turbo preview on the reference laptop → record the average CPU and battery drain in the PR (no gate; P5 risk in 00-plan).

---

## 10. Engine switch during a dictation (dictation-engine-switch-live)

Mac: `App/DictationEngineSwitcher.swift`, `App/AppDelegate+DictationEngineSwitch.swift`, `Core/Providers/DictationSwitchPlan.swift`, `Core/Providers/MeetingSwitchMachine.swift`, `Core/Services/MeetingAudioFanOut.swift`. Tests: `DictationEngineSwitchTests.swift` (15). Spec 04 §5.4 and §5.4.1 give the panel controls and three switch-line strings; this section gives the logic.

### 10.1 Behaviour

- The live panel Engine field is a picker only while a dictation or voice translation records (`canSwitchDictationEngine`: not a meeting, phase recording, handler set). After Stop it is static.
- Menu: the engine menu of 8.3, plus "as in settings" (picks `ModeDefaults.engine(for: job)`) and a "providers" row that opens Engines → Providers.
- The switch controller is created only at the first pick; a recording with no pick runs exactly as today.
- At the cut: the old engine's provisional text is committed (`store.commitProvisional()`) and stays; each audio buffer goes to exactly one engine (the fan-out counts frames); the old session gets at most `tailCap = 2 s` to finish; connect budget 45 s for Whisper, 15 s for others; the old session's disconnect handlers are removed so the status line follows the new engine.
- Target per engine (`DictationSwitchPlan.target`): Parakeet → after Stop only; ElevenLabs → live if its model is realtime; Whisper → after Stop when translating, else live preview; Cloud → live.
- At Stop (`collect`): spans with live text use it; spans without live text and every Whisper span are transcribed after Stop from their WAV slice (`slice(wav:from:to:)`, 16 kHz mono 16-bit only). Span 0 with empty live text uses its own audio. A failed part becomes "[part not transcribed]" / «[частину не розпізнано]». If the audio cannot be sliced, the whole recording is transcribed by `wholeFallbackEngine` (never cloud after local). `compose` trims parts, drops empty ones, joins with one space.
- Translation: untranslated parts go through `ByokTranslationStep` (Diduny text translation). `DictationSpanSink` keeps only tokens with status `translation` or `none` and language = target or null.
- Spoken commands do not run if any own engine was used (`dictationSwitchUsedOwnEngine`).
- Failures keep the old engine (`MeetingSwitchMachine.SwitchFailure`): noInternet, noModel, noQuota, signedOut, needsKey, timedOut, other. A round trip back to the previous engine within `roundTripWindow = 3` s reuses it.

### 10.2 Strings (engine names are not localized)

| EN | UK |
|---|---|
| Connecting to %@... | Підключення до %@... |
| The rest of the text comes after Stop. | Решта тексту з'явиться після «Стоп». |
| The rest is translated after Stop. | Решту буде перекладено після «Стоп». |
| No live text with %@. The text is pasted after Stop. | %@ не показує текст наживо. Текст вставиться після «Стоп». |
| Recording · no live text | Запис · без живого тексту |
| Couldn't switch. Still on %@. | Не вдалося перемкнути. Режим лишається: %@. |
| No internet. Still on %@. | Немає інтернету, режим лишається: %@. |
| Whisper has no model yet. Still on %@. | Whisper ще не має моделі, режим лишається: %@. |
| Diduny quota used up. Still on %@. | Квоту Diduny вичерпано, режим лишається: %@. |
| Sign in to use Diduny Cloud. Still on %@. | Увійди, щоб користуватися Diduny Cloud. Режим лишається: %@. |
| Check your ElevenLabs key. Still on %@. | Перевір ключ ElevenLabs. Режим лишається: %@. |
| Try again | Спробувати ще раз |
| Engine | Рушій |

UK strings mix "ти" and "ви" (Q16): use them as given until Q16 is applied.

### 10.3 Windows

- Core: `Diduny.Win.Core/Engines/Switch/DictationSwitchPlan.cs`, `MeetingSwitchMachine.cs` (shared with P6), `EngineAudioFanOut.cs`, `WavSlice.cs`, `DictationSpanSink.cs`. Port all 15 Swift tests plus the `MeetingSwitchMachine` tests that cover dictation events [unverified: Mac test file name for the machine].
- The Cloud engine as a live transcriber: `CloudLiveTranscriber` adapter over the existing `IDictationRealtimeSession`, so the switch treats all engines alike.
- Panel: `EdgePanelController` engine field becomes a menu while recording; add `IDictationPanel.ShowEngine(string engineId, bool switchable)` and `ShowSwitchLine(string?)`.
- Saved row: provenance provider [unverified: which engine the Mac writes for a switched dictation; read `AppDelegate+DictationEngineSwitch.dictationSwitchResult` before coding].

### 10.4 Acceptance

- `dotnet test --filter FullyQualifiedName~DictationEngineSwitch` → 15 pass.
- Dictate 5 s on Cloud, switch to Whisper, 5 s more, Stop → the pasted text holds both halves in order, joined by one space; the Cloud half was not transcribed again (proxy log shows one realtime session, no `/transcriptions`).
- Switch to Whisper with no model → "Whisper has no model yet. Still on Diduny Cloud." and recording continues on Cloud.
- Network off mid-dictation, switch to Cloud → "No internet. Still on Whisper."
- Switch Cloud → ElevenLabs (key set) → live text continues from ElevenLabs; spoken "comma" stays a word (commands off).

---

## 11. Output picker (dictation-output-picker)

Mac: `Core/Models/RecordingMode.swift` (`DictationOutput`), `Features/DictationOverlay/LivePanelState.swift` (`DictationOutputMenu`), `LiveDictationOverlayStore.swift`, `DictationOverlayController.scheduleOutputPreview`, `AppDelegate+Recording.switchedOutputText`. Tests: `LivePanelStateTests` (15), `LiveOutputPreviewTests` (2), `VoiceTranslationTests` (19). Spec 04 §5.4 has the menu content and strings.

### 11.1 Behaviour

- `DictationOutput { original, translation(targetLanguage) }`. Default: the session's native output (dictation: Original; voice translation: its target).
- Offered only when the engine is Diduny Cloud; otherwise the field is static. Static after Stop.
- Menu groups: "Original" (subline "Your words, no translation"), "Translate into: your languages", then all languages A-Z; search always on. Row ids `original`, `lang.<code>`. Reuse `Core/Panel/PanelTranslateTarget.MenuGroups`.
- Store: `nativeOutput`, `pickedOutput`, `selectedOutput` (a voice command wins over a pick). A manual pick or Undo turns voice commands off for the rest of the recording.
- Live preview of the converted text: 600 ms debounce, one request in flight, no delay after a pick or a command change, 3 s back-off after a failure. Above `maxPreviewSourceBytes = 1500` bytes the box goes back to the spoken words with caption "Translation after Stop".
- At Stop (`switchedOutputText`): text translation first (`POST /api/v1/translations`, source `auto`); if it fails, upload the audio (`transcribe` or `translateAndTranscribe`, spec 07) unless `allowAudioUpload` is false (own engines); if that fails, paste the native result.
- `DictationOutput.plan(native:nativeText:originalText:)` → `useAsIs` / `translate` / nil (no spoken words → use the audio).

### 11.2 Strings

| EN | UK |
|---|---|
| Output | Результат |
| Original | Оригінал |
| Your words, no translation | Ваші слова, без перекладу |
| Translate into: your languages | Перекласти: ваші мови |
| Translation after Stop | Переклад після Stop [Mac UK keeps "Stop"; Q16 → «Переклад після «Стоп»»] |
| Set by voice · | Задано голосом · |
| Undo | Скасувати |
| Keep the original output; the command words stay in the text. | Залишити попередній результат; слова команди лишаться в тексті. |
| Translating / Dictating | Переклад / Диктування |

### 11.3 Windows

Core: `Diduny.Win.Core/Dictation/Output/DictationOutput.cs`, `DictationOutputStore.cs`, `OutputPreviewScheduler.cs` (pure, injected clock and translator). Controller: at Stop, after the raw text (spec 01 §2.2 step 5) and before spoken commands, apply the plan. Panel: the Output field becomes a menu while recording.

### 11.4 Acceptance

- Ported tests pass (15 + 2 + 19, minus Apple/notch cases listed in the PR).
- Dictate in Ukrainian, pick English during the recording → preview shows English within about 1 s of the pick; Stop → English pasted; Recordings keeps the original text and the translation [unverified: Mac row shape for an output-switched dictation].
- Dictate 2000 bytes of text with English picked → caption "Translation after Stop"; the pasted text is English.
- Say a command, then click Undo → output back to Original, the command words stay in the text.
- Engine Whisper → Output field static.

---

## 12. Copy in the live panel (live-panel-copy)

Mac: `Features/DesignSystem/PanelButtons.swift` (`CopyButton`), `DictationOverlayController.copyCurrentTranscript(onlyNew:)`, `LivePanelState.isCopyEnabled`. Spec 04 §5.1 has the full rules.

Gap on Windows (`EdgePanelController.cs` `LiveCopy`): it resets "Copied" on any text change. Mac keeps "Copied" until the next session; only `resetForgets` (new session) clears it. Fix and port the `LivePanelStateTests` copy cases (`copyRules`, `firstCopy`, `nextCopy`, `resetForgets`). The copy writes with the exclusion formats like a dictation (spec 01 §3.4) and adds no clipboard history entry (Mac copies with `.raw` through `ClipboardService` inside the transient path [unverified]).

Meeting "Copy new" / "Copy all" split button: P6.

Acceptance: during a dictation click Copy → "Copied"; keep talking → still "Copied"; next dictation → "Copy". Win+V has no entry.

---

## 13. Edge panel auto-hide (edge-panel-auto-hide)

Done (spec 04 §4.1; `EdgeTabWindow.cs`: 3 s, 250 ms fade out, reveal within 2 epx with 150 ms fade in, 450 ms hover-out collapse). Mac `EdgeCommandPanelAutoHidePolicy.shouldHide` also requires that no surface is open. P5 adds the engine and output menus (10, 11): an open menu or flyout counts as an open surface, so the tab does not hide under it. Port the two Mac tests `tabAutoHidesOnlyWhenIdleAndUntouched` and `autoHideChecksThePointerAtTheEndOfTheDelay` if not yet ported.

Acceptance: open the engine menu in the live panel, wait 5 s without moving → the panel and tab stay.

---

## 14. PasteMark (pastemark-caret, pastemark-header-fallback)

Mac: `Features/PasteMark/PasteMarkController.swift`, `PasteMarkPlan.swift`, `AXCaretGeometry.swift`, `LogoBadgeView.swift`, `ChromiumAccessibility.swift`; `DictationOverlayController` (`startFinalizing`, `showDictationSuccess`, `finishDictation`, `finishHeaderLanding`). Tests: `PasteMarkTests.swift` (23). Spec 06 has the timeline rows; spec 04 §9.2 the window type. No screenshots exist.

### 14.1 What the user sees

After Stop on a dictation or voice translation, with auto-paste on, a 42 epx logo disc appears at the caret of the target app with a spinning arc while the text is finalized. After the paste the ring closes, the disc glides to the end of the pasted text, pulses once and fades (about 830 ms). It never delays the paste. If the caret is unknown, the same landing happens in the edge panel header instead.

### 14.2 Plan values (port `PasteMarkPlan` 1:1)

- `Surface` = `caret` / `panelHeader` / `none` from `surface(isMeeting:pasted:caretKnown:)`. Meetings: none.
- `disc = 42`, `panelMargin = 17` → window 76×76 epx.
- Timeline (s):

| | appear | ringClose | glide | pulseStart | pulse | fadeStart | fade |
|---|---|---|---|---|---|---|---|
| Normal | 0.18 | 0.20 | 0.22 | 0.22 | 0.40 (M8) | 0.68 | 0.15 |
| Reduce motion | 0.12 | 0.12 | 0 | 0 | 0 | 0.68 | 0.15 |

- `glideBudget = 0.3`: no glide if the pasted end is found later than that (`landing(endFoundAfter:)`).
- `pollPastedEnd`: timeout 300 ms, every 16 ms.
- `plausibleCaretRect`: reject empty, height > 80, width > 200 (epx).
- `DictationEnd` (`dictationEnd(autoPaste:pasted:caretKnown:)`): pasted + caret → `closeNow` (no outcome card); pasted + no caret → `headerLogo`; not pasted + auto-paste on → `copiedOutcome` (the "Copied" card); auto-paste off → `headerLogo`.
- `HeaderLanding`: `saving` / `done(line)`; dismiss after fadeStart 0.68 s. `headerPulsesOnAppear`.
- `Phase` idle → locating → waiting → landing, `Event`, `next()`.
- `keyDownClears`: any key-down clears the mark, except while Ctrl is held (Mac ⌘).
- Badge (`LogoBadgeView`): phases waiting / done / error; landing scale 1.15; appear spring bouncy 0.28; disappear easeIn 0.15.
- No setting; gated by `autoPaste`. Strings: none of its own (header lines reuse "Copied" / «Скопійовано»).

This changes spec 04 §5.5 and its acceptance item 13 for dictation: with a paste and a known caret there is no "Dictated and pasted" card; the 1.5 s `SuccessHold` OPEN-QUESTION is replaced by the Mac `DictationEnd` (Q29).

### 14.3 Windows implementation

- Core: `Diduny.Win.Core/PasteMark/PasteMarkPlan.cs` (pure). Port the 23 tests except the Chromium detection ones (deferred feature); list the dropped ones in the PR.
- Caret rect: new `Diduny.Win.Native/Selection/CaretGeometry.cs`, total budget 250 ms (Mac AX timeout), on a worker thread with its own UIA client (MTA):
  1. UIA focused element → `TextPattern2.GetCaretRange` → `GetBoundingRectangles`; a degenerate range gives no rect, so move the range start back one character (`MoveEndpointByUnit`, `TextUnit_Character`, -1) and take the right edge of that rect, width 1.
  2. `TextPattern.GetSelection()` last range, same rule (existing `SelectionAnchor` logic).
  3. `GetGUIThreadInfo(foreground thread).rcCaret` + `ClientToScreen` (classic edit controls, Notepad).
  4. The element frame: line height ≤ 22 epx; x = left + 6 when the value is empty, else right − 1.
  Convert to epx with the monitor DPI (`GetDpiForMonitor`). Apply `plausibleCaretRect`. `SelectionAnchor` keeps its point API and calls this.
- Pasted end: after the paste, re-read the rect every 16 ms for up to 300 ms until it moved right of or below the "before" rect.
- Window: `Diduny.Win.Native/Overlay/PasteMarkWindow.cs`, a layered window with `WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST` (spec 04 §9.2, `NoActivateWindow`), 76×76 epx. Frames drawn into a premultiplied BGRA DIB (reuse the `TabRenderer` path) with Direct2D, pushed with `UpdateLayeredWindow` at the monitor refresh rate during the animation, idle otherwise. The logo and colors come from spec 06 tokens.
- Reduce motion: `SPI_GETCLIENTAREAANIMATION` = false → the reduce-motion timeline (spec 06 rule).
- Clear on typing: the hook posts a "user key-down" event (non-injected, not the dictation key) to the UI thread; the controller clears unless Ctrl is down. The hook callback does nothing else (AGENTS keyboard rule).
- Header fallback: `IDictationPanel.ShowHeaderLanding(HeaderLanding)`; the existing outcome `LogoKind` gets a `Waiting` state with the spinning arc.
- Elevated target (paste refused, spec 01 §3.4 step 3): not pasted → `copiedOutcome`.
- Controller: `DictationController` calls an `IPasteMark` port (default no-op) at `startFinalizing` (Stop accepted, auto-paste on) and after delivery with (pasted, caretKnown).

### 14.4 Acceptance

- `dotnet test --filter FullyQualifiedName~PasteMark` → ported tests pass.
- 00-plan exit check: dictate into Notepad → the disc waits at the Notepad caret, lands at the end of the pasted text, fades; no outcome card.
- Dictate into a Chrome text field (no UIA caret) → the edge panel header shows the waiting logo, lands, the panel closes 0.68 s after.
- Start typing while the disc waits → it disappears; Ctrl+V during the wait → it stays.
- Windows "Animation effects" off → no glide, no pulse.
- At 150% and on a second monitor at 100% → the disc is centred on the caret line in both.
- Auto-paste off → header logo, no caret disc.

---

## 15. Clipboard history (clipboard-history)

Mac: `Features/Clipboard/ClipboardEntry.swift`, `ClipboardHistoryService.swift`, `ClipboardHistoryStore.swift`, `Core/Storage/SettingsStorage+Clipboard.swift`, `GeneralSettingsView.swift:178`. Tests: `ClipboardHistoryTests.swift` (47 `@Test`, two parameterized), `ClipboardSyntheticEventTests.swift` (3). Screenshot: `settings.clipboard`.

### 15.1 Capture rules

| Item | Mac | Win |
|---|---|---|
| Change signal | poll `changeCount` every 0.35 s | `AddClipboardFormatListener` on a message-only window (`HWND_MESSAGE`) on its own STA thread; `WM_CLIPBOARDUPDATE`; coalesce bursts for 100 ms, then read once [new for Windows]; dedupe with `GetClipboardSequenceNumber` |
| Start | at launch; the content present at start is not recorded | same |
| Off | retention "never" stops the timer | remove the listener |
| Skip marked content | `org.nspasteboard.ConcealedType`, `TransientType`, `AutoGeneratedType`, `com.agilebits.onepassword` | `ExcludeClipboardContentFromMonitorProcessing` present; `CanIncludeInClipboardHistory` = DWORD 0; `Clipboard Viewer Ignore` present (KeePass, Ditto convention). `CanUploadToCloudClipboard` alone does not skip |
| Password managers | 15 bundle ids, when frontmost and `skipPasswordManagers` | foreground process image name in: `1Password.exe`, `KeePass.exe`, `KeePassXC.exe`, `Bitwarden.exe`, `NordPass.exe`, `Enpass.exe`, `Dashlane.exe`, `Keeper Password Manager.exe`, `Proton Pass.exe`, `LastPass.exe`, `CredentialUIBroker.exe` [unverified names, Q26] |
| Kind order | file URLs → files; else non-blank text → text; else PNG/TIFF and `keepScreenshots` → image | `CF_HDROP` → files (paths only); else `CF_UNICODETEXT` non-blank → text; else `PNG` registered format, `CF_DIBV5` or `CF_DIB` and `keepScreenshots` → image (encode PNG with WIC) |
| Source app | frontmost app | foreground window process at capture: `appName` = file description or image name without `.exe`; `bundleID` field = image name (`chrome.exe`) so the file shape stays the same |
| Own writes | `suspend()`/`resume()` counter; `resume()` marks the current changeCount as seen | same, with the sequence number. Wrap: `SelectionClipboard` round trips (translate selected, translate in place, Convert), the palette pick (16), and any restore of `ClipboardSnapshot`. Dictation and translation copies already carry the exclusion formats, so they are skipped |
| Deliveries | `recordDelivery(text, origin, pasted)`: running, retention ≠ never, `keepDidunyPastes`, non-empty → one `diduny` entry; `appName` only when pasted | same. Call it from `DictationController` delivery (origin `dictated`) and voice translation (`translated`), and from `InplaceTranslationService` (`translated`, pasted true) |

### 15.2 Model and store

Entry (`ClipboardEntry`): `id` (UUID), `date`, `kind` (`text` | `image` | `diduny` | `files`), `origin?` (`dictated` | `translated`), `appName?`, `bundleID?`, `text?` (cap 100,000 chars), `filePaths?`, `imageFile?` (`<UUID>.png`), `thumbnailFile?` (`<UUID>.thumb.jpg`, JPEG quality 0.8, longest side 320 px), `pixelWidth?`, `pixelHeight?`, `imageBytes?`, `signature` (hex SHA-256 of the text, the image bytes, or the paths joined with "\n").

Store (`ClipboardHistoryStore`): `<app data>\Clipboard\index.jsonl` (one JSON object per line, oldest first, sorted keys, ISO-8601 dates; append on add; rewrite on delete or prune; skip a line that fails to decode) and `Clipboard\Images\`. Per channel (not a fixed folder).

- Dedup: skip a new entry only if kind and signature equal the newest entry. `diduny` entries are never deduplicated.
- Prune every 60 s and on add: (1) entries older than the retention; (2) oldest images while images exceed 1,000,000,000 bytes; (3) oldest entries beyond 20,000. "never" deletes nothing (and capture is off). Clear deletes the folder.

### 15.3 Settings (all keys start with `clipboard.`)

| Key | Default | Values |
|---|---|---|
| `clipboard.retention` | `oneWeek` | `never`, `oneHour`, `oneDay`, `twoDays`, `oneWeek`, `oneMonth` (30 days), `forever` |
| `clipboard.keepScreenshots` | true | |
| `clipboard.keepDidunyPastes` | true | |
| `clipboard.skipPasswordManagers` | true | |
| `clipboard.menuVisibleRows` | 10 | 5, 10, 15, 20; not shown in P5 (Q25), used for the palette height |

General page, new group "Clipboard" / «Буфер обміну» (Mac `GeneralSettingsView.swift:178`):

| EN | UK |
|---|---|
| Keep the clipboard for | Зберігати буфер обміну |
| Never / 1 hour / 1 day / 2 days / 1 week / 1 month / Forever | Ніколи / 1 годину / 1 день / 2 дні / 1 тиждень / 1 місяць / Назавжди |
| Keep screenshots — Screenshots take more space than text. | Зберігати знімки екрана — Знімки екрана займають більше місця, ніж текст. |
| Keep what Diduny pastes — Dictated and translated text. | Зберігати те, що вставляє Diduny — Надиктований і перекладений текст. |
| Skip password managers — [Win text] Nothing copied in 1Password, KeePass and similar apps is kept. | Пропускати менеджери паролів — proposed «Скопійоване в 1Password, KeePass та подібних застосунках не зберігається.» (Mac: "…1Password, Keychain…") |
| Clear the clipboard history → Clear → Clear everything / Keep | Очистити історію буфера обміну → Очистити → Очистити все / Залишити |

### 15.4 Windows files

- Core (pure): `Diduny.Win.Core/Clipboard/ClipboardEntry.cs`, `ClipboardHistoryStore.cs`, `ClipboardRetention.cs`, `ClipboardCapturePolicy.cs` (skip rules, password managers, kind order over an abstract snapshot), `ClipboardRowText.cs` (captions of 16.3). Port the 47 + 3 Swift tests (drop the macOS-type cases, add the Windows format cases).
- Native: `Diduny.Win.Native/Clipboard/ClipboardListener.cs` (listener thread, reading formats, WIC PNG and thumbnail), `ClipboardHistoryWriter.cs` (palette pick writes text, PNG + `CF_DIB`, or `CF_HDROP`).
- Settings partial `SettingsStore.Clipboard.cs`. General group in `GeneralPage`.
- Privacy: never log text, paths, app names; log kind and counts.

### 15.5 Acceptance

- Copy text in Notepad → one `text` entry with `appName` Notepad; copy it again → no new entry; copy other text, then the first again → two more entries.
- Copy a password in KeePass (it sets `Clipboard Viewer Ignore`) → no entry. Copy in Bitwarden desktop with skip on → no entry; off → entry.
- Win+Shift+S screenshot → `image` entry with PNG and thumbnail; Keep screenshots off → none.
- Copy two files in Explorer → `files` entry with both paths.
- Dictate into Notepad → one `diduny` entry, origin `dictated`, `appName` Notepad; Win+V has no entry for it (spec 01 rule kept).
- 00-plan exit check: Ctrl+Shift swap on a selection → no entry in Diduny's history (Q22 covers Win+V).
- Translate in place → one `diduny` entry, origin `translated`; no `text` entry for the selection copy.
- Retention 1 hour, change the system clock +2 h, wait 60 s → old entries gone.
- `index.jsonl` written by Windows decodes with the Mac fixture schema (shared fixture test in `shared/`).

---

## 16. History palette (history-palette)

Mac: `Features/HistoryPalette/HistoryPaletteModel.swift`, `HistoryPaletteView.swift`, `HistoryPaletteWindowController.swift`, rows from `Features/Clipboard/ClipboardMenuList.swift`. Screenshot `palette.history` (empty state). No palette tests on the Mac.

### 16.1 Behaviour

- Shortcut: Ctrl+Alt+H (physical Left Ctrl + Left Alt, DECISIONS parity rules), presses 1-3 (`historyPalettePressCount`, default 1; Windows ignores the count today), `historyPaletteHotkeyEnabled` default on. Pressing it while the palette is open closes it.
- Window: floating panel, closable, draggable by its background, centred on the monitor of the foreground window [Mac: `panel.center()`]. Title "Clipboard history" / «Історія буфера». Width 420 epx. List height = `clipboard.menuVisibleRows` (10) × 40 epx rows. It remembers the window that was in front when it opened.
- Lists clipboard history entries only, newest first, scrolls past the visible rows. Not recordings.
- Row: title = first non-blank line, spaces collapsed, cut to 50 chars + "…"; subtitle = `caption · time` (short time today; earlier days "19.11 21:54", numeric day.month); leading 36×24 column: thumbnail for images, file icon for files, blank for text. A files entry whose files are all gone is disabled with "Moved or deleted".
- Search: trimmed, lowercased plain substring match against (text, or title for images and files) + " " + caption, lowercased. So an app name finds every copy from that app. A query change selects the first row.
- Keys: Down/Up move by 1 and stop at the ends; Esc closes; Enter picks the selected row (first unless moved); click picks. The search field has focus whenever the palette is active.
- Pick (Q18 default = Mac): (1) put the full text, PNG or file paths on the clipboard with capture suspended (no new entry, no exclusion formats: the user chose it); missing files are skipped, all missing → nothing; (2) close; (3) bring back the remembered window (`SetForegroundWindow`; allowed because Diduny is in front) and poll up to 20 × 25 ms for it to be foreground; (4) paste with `PasteService` and the expected process id (UIPI rule of spec 01 §3.4 applies: elevated → copied only, toast).

### 16.2 Strings

| Use | EN | UK |
|---|---|---|
| Search field | Search the clipboard | Пошук у буфері обміну |
| Placeholder | Search text and apps | Пошук у тексті та застосунках |
| History off | Clipboard history is off | Історію буфера обміну вимкнено |
| Its button (opens General) | Turn on in Settings | Увімкнути в налаштуваннях |
| Empty | Nothing copied yet | Ще нічого не скопійовано |
| No match | No results | Немає результатів |
| Footer count | %lld item(s) | Елементів: %lld |
| Footer button | View All | Переглянути всі — hidden in P5 (Q23) |

### 16.3 Row captions (`ClipboardPageModel.caption` / `title`, shared with P7)

| EN | UK |
|---|---|
| Dictated into %@ / Dictated | Надиктовано в %@ / Надиктовано |
| Translated into %@ / Translated | Перекладено в %@ / Перекладено |
| Copied in %@ / Copied | Скопійовано в %@ / Скопійовано |
| Screenshot / Screenshot, %@ × %@ | Знімок екрана / Знімок екрана, %@ × %@ |
| Image, %@ × %@ | Зображення, %@ × %@ |
| %lld files: %@ | Файлів: %lld: %@ |
| Moved or deleted | Переміщено або видалено |

### 16.4 Windows

- `Diduny.Win/Palette/HistoryPaletteWindow.xaml(.cs)`: WinUI window with the same acrylic HUD style as `TextTranslation/TextTranslationWindow` (INDEX notes both are translucent HUD panels), caption buttons hidden, Esc closes, no taskbar button.
- `Diduny.Win.Core/Clipboard/HistoryPaletteModel.cs` (pure: filter, selection, row text). Write tests for it (the Mac has none): search by text, by app name, selection reset, ends of the list, disabled files row.
- `Services/AppHost.cs`: handle `GestureKind.HistoryPalette`; make `KeyboardGestureEngine` honour `historyPalettePressCount`.
- Label: UI uses "Clipboard history"; `shared/shortcuts.json` keeps its "History palette" label (doc text only).

### 16.5 Acceptance

- 00-plan exit check: Ctrl+Alt+H → palette opens with focus in search; Enter → the first entry is on the clipboard and pasted into the window that was in front (Notepad).
- Type "chrome" → only entries copied in Chrome remain. Down, Down, Enter → the third entry pastes.
- Ctrl+Alt+H again while open → closes. Esc → closes, the previous window gets focus back.
- Retention Never → "Clipboard history is off" + "Turn on in Settings" opens General.
- Palette pick → no new history entry; Win+V gets the entry (not excluded).
- de-DE layout, AltGr+H → types nothing special, palette does not open.
- Elevated PowerShell in front → pick → toast "Copied. Press Ctrl+V…".

---

## 17. Data written and shared contracts

### 17.1 New settings keys (add to spec 08 §9 when this spec is accepted)

`forceSubmitPressCount`, `forceSubmitCtrlEnterApps` (Windows only), `historyPalettePressCount`, `historyPaletteHotkeyEnabled` (if not already stored by P2), `toggleRecording`/`toggleTranslation` additional shortcuts (P2 shortcut store format), `voiceTranslationCommandsEnabled`, `voiceTranslationCommandPosition`, `voiceTranslationCommandTargets`, `speechVocabularyTerms`, `speechDomain`, `speechTranslationTerms`, `sttJobDefault.dictation`, `sttJobDefault.dictationTranslation`, `selectedWhisperModel`, `whisperLanguage`, `whisperPrompt`, `whisperModelUnloadPolicy`, `clipboard.retention`, `clipboard.keepScreenshots`, `clipboard.keepDidunyPastes`, `clipboard.skipPasswordManagers`, `clipboard.menuVisibleRows`. `transcriptionProvider` (spec 08 §9 line "v1: cloud only") is replaced by `sttJobDefault.*` routing [unverified: whether the Mac still reads `transcriptionProvider`; check `SettingsMigration` (19 tests)].

### 17.2 Files and secrets

| Path | Owner | Notes |
|---|---|---|
| `%LOCALAPPDATA%\Diduny\models\<name>.bin` | `WhisperModelManager` | fixed folder, all channels |
| `%LOCALAPPDATA%\Diduny\models\parakeet-v3\` | Parakeet (if shipped) | fixed folder |
| `%LOCALAPPDATA%\Diduny\ProtectedLexicon\Packs\*.json` | read only | fixed folder |
| `%LOCALAPPDATA%\Diduny\pending-remote-deletes.json` | `RemoteDeletionQueue` | fixed folder (spec 08 §2) |
| `<app data>\Clipboard\index.jsonl`, `Clipboard\Images\` | `ClipboardHistoryStore` | per channel |
| Credential `Diduny/<channel>/byok.elevenlabs.apiKey` | `ProviderKeyStore` | add to spec 08 §10 |
| `recordings_metadata.json` | existing | `generatedTranscriptProvenance.provider` = engine id; `transcriptVersions[].provider` / `modelIdentifier` = Whisper model name; no new field |

### 17.3 Engine contract (file shared by streams S1 and S3)

Both streams add this file **byte-identical**, so the merge is clean. Neither stream edits it; a change after merge is its own PR. Path: `windows/src/Diduny.Win.Core/Engines/EngineContracts.cs`.

```csharp
using Diduny.Win.Core.Meetings;

namespace Diduny.Win.Core.Engines;

// Port of: STTJob (Diduny/Core/Providers/EngineCapabilities.swift)
public enum SttJob { Dictation, DictationTranslation, Meeting, MeetingTranslation, File }

// Port of: EngineReadiness (Diduny/Core/Providers/EngineReadiness.swift)
public enum EngineReadinessState { Ready, NeedsKey, NotDownloaded, UnsupportedHardware, SignedOut, NoQuota, Unavailable }

public sealed record EngineReadiness(EngineReadinessState State, long? DownloadBytes = null);

// Engine ids are MeetingEngineIds constants. ModelId: Whisper model name or ElevenLabs model id.
public sealed record EngineChoice(string EngineId, string? ModelId = null);

public sealed record EngineRequest(string? Language, bool TranslateToEnglish, string? Prompt);

public sealed record EngineSegment(string Text, double StartSeconds, double EndSeconds);

public sealed record EngineTranscript(string Text, IReadOnlyList<EngineSegment> Segments, string EngineId, string? ModelId);

// Port of: MeetingSwitchMachine.SwitchFailure (Diduny/Core/Providers/MeetingSwitchMachine.swift)
public enum EngineFailure { NoInternet, NoModel, NoQuota, SignedOut, NeedsKey, TimedOut, Other }

public sealed class EngineFailureException(EngineFailure failure) : Exception(failure.ToString())
{
    public EngineFailure Failure { get; } = failure;
}

/// <summary>Transcribes a finished 16 kHz mono 16-bit WAV.</summary>
public interface IBatchTranscriber
{
    Task<EngineTranscript> TranscribeAsync(string wavPath, EngineRequest request, IProgress<double>? progress, CancellationToken cancellationToken);
}

/// <summary>Live text from 16 kHz mono s16le audio. Committed text only grows; provisional is a full snapshot of the tail.</summary>
public interface ILiveTranscriber : IAsyncDisposable
{
    event Action<string, string>? TextChanged; // (committed, provisional)

    event Action<EngineFailure>? Failed;

    Task StartAsync(EngineRequest request, CancellationToken cancellationToken);

    void Append(ReadOnlyMemory<byte> pcm16);

    Task<string> FinishAsync(TimeSpan tailCap, CancellationToken cancellationToken);

    Task CancelAsync();
}

public interface ITranscriptionEngines
{
    EngineReadiness Readiness(string engineId, SttJob job);

    EngineChoice DefaultFor(SttJob job);

    /// <summary>Null when the engine has no live text for this job (after Stop only).</summary>
    ILiveTranscriber? CreateLive(EngineChoice choice, SttJob job);

    IBatchTranscriber? Batch(EngineChoice choice);
}
```

---

## 18. Open questions (new, with proposed defaults)

Agents build with the default and mark code `// OPEN-QUESTION Qn`. Add these to `OPEN-QUESTIONS.md` when Roman reviews this spec.

| # | Question | Proposed default | Section |
|---|---|---|---|
| Q18 | 00-plan says "Enter copies the first match"; the Mac palette copies and then pastes into the previous app. | Mac: copy, then paste. | 16 |
| Q19 | AGENTS says "do not call transcription vendors directly"; the Mac calls ElevenLabs directly with the user's own key (CLAUDE.md). | Allowed for the user's own key only; ship ElevenLabs in P5. | 8.5 |
| Q20 | Parakeet V3 is in spec 09 but "deferred by the jury" in 00-plan. | Spike in P5; ship only if RTF ≤ 0.25 on a 4-core CPU and WER within 2 points of Turbo; else hidden (`UnsupportedHardware`). | 9.8 |
| Q21 | Whisper GPU on Windows. | x64: CPU + Vulkan (dynamic backend, CPU fallback). arm64: CPU. No CUDA (size). | 9.2 |
| Q22 | Selection actions make the target app press Ctrl+C; that copy lands in Win+V history and Diduny cannot mark it. | Accept; Diduny's own history skips it. Try WinRT `Clipboard.DeleteItemFromHistory` later [unverified for unpackaged apps]. | 15 |
| Q23 | "View All" in the palette opens the Clipboard page, which is P7. | Hide the button in P5. | 16 |
| Q24 | Q1 allow-list: UI or settings file only? | Settings key `forceSubmitCtrlEnterApps`, no UI in P5. Outlook and Word refused. | 3 |
| Q25 | "Items shown in the menu bar list" belongs to the tray list (P7). | Not shown in P5; the palette uses 10 rows. | 15.3 |
| Q26 | Password manager process names on Windows. | The list in 15.1; Roman or testers confirm the names. | 15.1 |
| Q27 | Clipboard history starts on upgrade with retention 1 week (Mac default), recording everything copied. | Mac default, on; mention it in the 1.1 What's new. | 15.3 |
| Q28 | "Additional shortcut" for dictation and translation: v4 gives no chord. | Row shown, empty by default. | 1.2 |
| Q29 | PasteMark replaces the dictation outcome card when the paste lands at a known caret (Mac `DictationEnd`); spec 04 §5.5 shows a card. | Mac behaviour; spec 04 §5.5 and the `SuccessHold` 1.5 s question are superseded for dictation. | 14.2 |
| Q30 | Local Whisper live preview costs CPU and battery. | On, as on the Mac; measure and report in the PR; no new setting. | 9.6 |
| Q31 | `MainSection.Clipboard` is marked P5, the Clipboard page is P7 in 00-plan. | Hidden until P7. | 0.2 |

---

## 19. Work split for parallel agents

Five streams start from the same base commit (this branch after this spec), each in its own worktree and PR. Agents (`windows/.claude/agents/`): `core-port`, `windows-native-input`, `windows-audio`, `winui-dev`.

### 19.1 Shared files: touch minimally

| File | Rule |
|---|---|
| `Strings/en-US/Resources.resw`, `Strings/uk-UA/Resources.resw` | Each stream adds keys only, with its own prefix (`Modes_`, `Vocab_`, `Engines_`, `Models_`, `Live_`, `PasteMark_`, `Clipboard_`, `Palette_`), inserted after the last key of the same prefix or at the end. Resolve conflicts by keeping both sides. `LocalizationParityTests` must pass. |
| `SettingsStore.cs` | Do not edit. Each stream adds its own partial file (`SettingsStore.Engines.cs`, `SettingsStore.Vocabulary.cs`, `SettingsStore.Clipboard.cs`, `SettingsStore.Output.cs`) with its own `Keys` entries. |
| `Dictation/DictationController.cs`, `DictationPorts.cs` | Each stream adds one new port as an `init` property of `DictationControllerDependencies` with a no-op default, and calls it from at most three places. No reformatting, no moves. |
| `Services/DictationComposition.cs`, `Services/AppHost.cs` | Each stream adds its wiring in one block, marked `// P5 <stream>`. |
| `Diduny.Win.Native/NativeMethods.txt` | Append lines; union on conflict. |
| `Main/MainSection.cs` | S2 changes the Vocabulary row, S1 the Models row; nobody else. |
| `EdgePanel/EdgePanelController.cs` | S3 owns it; S5 adds only the header landing calls. |

Merge order into the integration branch: S2 → S4 → S5 → S1 → S3. Each later stream merges the earlier ones before its last check.

### 19.2 S1: Local engines and providers (`core-port` + `windows-audio` + `winui-dev`)

Owns: `windows/native/whisper/`, `Diduny.Win.Native/Whisper/`, `Diduny.Win.Core/Engines/` (except `Switch/`), `Diduny.Win.Core/Engines/ElevenLabs/`, `SettingsStore.Engines.cs`, `Diduny.Win/Main/Pages/Engines/` (Local models, Providers), `ProviderKeyStore` secrets. Sections 8, 9, 17.3.

```
Add EngineContracts.cs exactly as 17.3 → verify: file byte-identical to the spec block (diff), build passes
Whisper build script + shim → verify: build.ps1 produces x64 and arm64 dlls; dumpbin lists all dw_* exports
WhisperNative + SileroVad P/Invoke (first, S2 needs it) → verify: Native test transcribes tests/assets/hello-en.wav with ggml-tiny to text containing "hello"; VAD returns n_probs > 0
Model catalog + manager (download, SHA-256, cancel, delete) → verify: Core tests with a fake HTTP handler: hash mismatch deletes, cancel leaves no .partial, 12 catalog entries
Port EngineCapabilities, EngineLanguages, EngineReadiness, EffectiveEngineResolver, ModeDefaults, ModeEngineRules, RunTimeRouting, ProviderDefaultsStore, ProviderKeyStore, JobRouter → verify: ported test counts (11, 13, -, 7, -, 9, 10, 8, 8, 28) pass
ElevenLabs batch, realtime, errors, RemoteDeletionQueue → verify: 17 + 18 ported tests pass against recorded fixtures
Routing in DictationController via ITranscriptionEngines + cloud-limit fallback → verify: controller tests: Whisper engine pastes Whisper text; 402 + model → fallback message and text; signed out → Whisper
Local Whisper live preview → verify: 5 ported LocalWhisperStreamingService tests pass
Engines page (Local models, Providers) → verify: parity captures vs settings.models and settings.providers (4 × 2 scales)
Parakeet spike → verify: spike report with RTF and WER numbers in the PR; readiness set per Q20
P5 exit check "network off → Whisper text" → verify: 9.9 checks pass on Windows 11
```

Depends on: nothing. Gives S2 the VAD binding (step 3) and S3 the engines. Publish step 3 early as its own commit so S2 can cherry-pick it.

### 19.3 S2: Dictation settings, silence and vocabulary (`core-port` + `winui-dev`)

Owns: `Diduny.Win.Core/Dictation/Silence/`, `Diduny.Win.Core/Vocabulary/`, `SettingsStore.Vocabulary.cs`, `Main/Pages/ModesPage.cs`, `Main/Pages/VocabularyPage.cs`, `Native/Clipboard/DictationDelivery.cs` (allow-list), force-submit key recording in `KeyboardGestureEngine` (only the force-submit and palette press-count lines). Sections 1, 2, 3, 4, 5.1, 6, 7.

```
Port SpeechProbabilityGate + SilenceAutoStopTimer → verify: 9 SilenceAutoStop tests pass
Silence monitor over ISileroVad (fake in tests) + controller port + countdown → verify: controller test: 5 s silence after speech stops; hold key keeps recording
Wire SileroVad from S1 step 3 (cherry-pick) + ship the VAD model → verify: spec 01 §6 silence checks pass on Windows 11
Force submit: recordable key, press count, Ctrl+Enter allow-list → verify: 3.3 checks pass; ForceSubmit 7 + 7 tests pass
Modes page rows of 1.1-1.3 (engine field shows Cloud until S1 merges) → verify: parity captures vs settings.modes
Vocabulary settings + SpeechUserContext.Current() + adapters → verify: contract test with the new shared/api fixture shows user_context.terms
Vocabulary page (Words tab) → verify: parity captures vs settings.vocabulary (hidden groups listed in the PR)
ProtectedLexiconService + prompt builder → verify: 3 ported tests + alias tests pass; "git hub" → "GitHub" in a controller test
Spoken commands test parity → verify: SpokenCommandProcessor test count = 10
```

Depends on: S1 step 3 for the real VAD (only the third step).

### 19.4 S3: Live panel: engine switch, output picker, voice commands, copy (`core-port` + `winui-dev`)

Owns: `Diduny.Win.Core/Engines/Switch/`, `Diduny.Win.Core/Dictation/Output/`, `SettingsStore.Output.cs`, `EdgePanel/*`, `Main/Pages/LanguagesPage.cs` (Voice commands group), `IDictationPanel` additions. Sections 5.2, 10, 11, 12, 13.

```
Add EngineContracts.cs exactly as 17.3 → verify: byte-identical to S1's file
Port DictationSwitchPlan, MeetingSwitchMachine, fan-out, WavSlice, DictationSpanSink → verify: 15 DictationEngineSwitch tests pass
CloudLiveTranscriber adapter + switch wiring with fake engines → verify: controller test: Cloud 5 s + fake local 5 s → composed text, one space
Port VoiceTranslationCommand + settings + Languages group → verify: 18 tests pass; parity capture of the Languages page
DictationOutput, store, preview scheduler, switchedOutputText → verify: LivePanelState 15 + LiveOutputPreview 2 + VoiceTranslation 19 ported (drops listed)
Panel: engine menu and output menu while recording; open menus block auto-hide → verify: 11.4 and 13 checks with Cloud only
Copy keeps "Copied" → verify: 12 check
After S1 merge: real engines in the switch → verify: 10.4 checks pass
```

Depends on: S1 for real engines (last step only); fakes before that.

### 19.5 S4: Clipboard history and palette (`windows-native-input` + `core-port` + `winui-dev`)

Owns: `Diduny.Win.Core/Clipboard/`, `Diduny.Win.Native/Clipboard/ClipboardListener.cs`, `ClipboardHistoryWriter.cs`, suspend/resume calls in `SelectionClipboard.cs` and `ClipboardSnapshot.cs`, `SettingsStore.Clipboard.cs`, `GeneralPage` Clipboard group, `Diduny.Win/Palette/`, the palette case in `AppHost.cs`. Sections 15, 16.

```
Port ClipboardEntry, store, retention, capture policy, row text → verify: ported ClipboardHistory tests pass (count in the PR, drops listed)
ClipboardListener (message-only window, coalesce, formats, WIC) → verify: Native test: SetText with exclusion formats → skipped; plain text → captured once
Suspend/resume around SelectionClipboard and snapshot restore → verify: 00-plan check: Ctrl+Shift swap leaves no entry
recordDelivery from dictation, translation, translate in place → verify: 15.5 delivery checks
General "Clipboard" group → verify: parity captures vs settings.clipboard
HistoryPaletteModel + tests → verify: search/selection tests pass
Palette window + Ctrl+Alt+H + pick-and-paste → verify: 16.5 checks; parity captures vs palette.history
```

Depends on: nothing.

### 19.6 S5: PasteMark (`windows-native-input` + `winui-dev`)

Owns: `Diduny.Win.Core/PasteMark/`, `Diduny.Win.Native/Selection/CaretGeometry.cs`, `Diduny.Win.Native/Overlay/PasteMarkWindow.cs`, `Diduny.Win/PasteMark/`, the `IPasteMark` port, the "user key-down" post in the hook, header landing calls in `EdgePanelController`. Section 14.

```
Port PasteMarkPlan → verify: ported PasteMark tests pass (drops listed)
CaretGeometry (TextPattern2, TextPattern, GetGUIThreadInfo, frame) → verify: Native test harness prints a plausible rect in Notepad, Word, WordPad-like RichEdit, VS Code; none in Chrome
PasteMarkWindow (layered, click-through, Direct2D frames) → verify: screen recording of the timeline at 100% and 150% in the PR
Controller wiring + DictationEnd (no card on caret paste) → verify: controller tests for the four DictationEnd cases
Header landing in the edge panel → verify: Chrome dictation shows the header logo, panel closes 0.68 s after landing
Clear on typing, reduce motion → verify: 14.4 checks pass
```

Depends on: nothing.

### 19.7 Integration and P5 exit

```
Merge S2, S4, S5, S1, S3 in that order → verify: dotnet build and dotnet test of Diduny.Win.sln pass; dotnet format --verify-no-changes passes
Run the 00-plan P5 exit checks on Windows 11 → verify: each check passes; Windows 10 22H2 differences written down
parity-reviewer on Modes, Vocabulary, Engines, General (Clipboard), palette → verify: no blocker or high finding left open
Update spec 08 §9/§10 and OPEN-QUESTIONS.md with sections 17-18 → verify: Roman reviews the doc PR
```
