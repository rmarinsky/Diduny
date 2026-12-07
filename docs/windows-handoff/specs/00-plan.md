# 00 Phase plan (P0-P10)

This plan comes from the jury's final plan (winner: minimalist-mvp, with grafts). It is adapted to `../DECISIONS.md`, which is binding:

- No keymap audit against other apps (decision 9). P0 tests the hook against system shortcuts and AltGr layouts only.
- Shortcuts follow v4 (decision 10) and `shared/shortcuts.json`. The jury's Ctrl+Alt+D / Shift-means-translate table is replaced.
- Because v4 makes modifier gestures the main way, the Right Alt gesture (hold and double tap) moves into P1. Translate in place moves into P2 with the other selection actions.

v1 = P0-P4 (decision 8). Each phase ships an installable `win-v0.x` build to testers. Every exit check is a list of `step → verify` checks. A phase is done only when every check passes on Windows 11. Windows 10 22H2 is best effort (decision 5): run the check there too and write down what differs.

Feature ids are the ids of the Mac feature inventory. The specs 01-09 describe each feature.

## P0 Skeleton and risk spikes (win-v0.0, internal)

**Goal.** Prove the four hard unknowns before feature work, on a thin installable app.

1. One `WH_KEYBOARD_LL` hook on its own thread. It matches physical scancodes. It recognises the v4 gestures (Right Alt hold and double tap, Right Shift double tap, Left Ctrl + Left Alt double tap, Ctrl+Shift double tap, Esc x3) and the Left Ctrl + Left Alt chords. It drops the synthetic Left Ctrl of AltGr (scancode 0x21D). It sends a menu-mask key after Alt gestures. It observes Esc and never swallows it. When Windows uses Ctrl+Shift to switch layouts, it swallows the second switch; Convert then sets the end layout itself and checks it (spec 02 §1.C). A key after a started Right Alt hold cancels that dictation with no paste (slow AltGr typing).
2. A no-activate topmost edge tab that docks and snaps across monitors and DPI.
3. A loopback spike: full-system loopback on Windows 11 and Windows 10, as on the Mac (Diduny's own sounds are not excluded, see the parity rules in DECISIONS.md).
4. A paste spike: `SendInput` Ctrl+V. The text stays on the clipboard, excluded from clipboard history, as on the Mac. A copy-only fallback for elevated windows.

Also the shell: tray icon, main window, single instance, `diduny://` URL scheme, logging with the privacy rules, EN and UK resources, Velopack packaging and `win-v*` tags. Foundation work: settings store, secure token store (DPAPI or Credential Manager), proxy client with `X-App-Platform: windows`. Start the OV code-signing certificate order (decision 3).

**Features.** session-state, modifier-key-monitor, shortcut-registry, shortcut-defaults, edge-panel-tab, main-window, tray-flyout, url-scheme, logging, localization-en-uk, updates-whats-new.

**Exit check** (on en-US, uk-UA, uk-UA Enhanced, pl-PL Programmers and de-DE):

- Gesture script → AltGr+U types ґ, AltGr+M types µ, AltGr+S types ś, each pressed within 1 s of AltGr; none of them starts dictation. AltGr held over 1 s, then a letter → the started dictation is cancelled with no paste, its audio is deleted (no row, no file), and the letter types.
- Right Alt held 1 s → `onKeyDown` fires; released → `onKeyUp` fires. Right Alt tapped twice within 300 ms → hands-free toggle fires.
- Right Shift tapped twice → translation toggle fires. Right Shift + letter → no gesture, the capital is typed.
- Left Ctrl + Left Alt tapped twice → translate-in-place fires. Notepad, Excel and Word show no menu focus and no KeyTips after it.
- Ctrl+Shift tapped twice with the Ctrl+Shift layout switch on (P0 has no Convert yet) → the gesture fires once and the second switch is swallowed, so the layout moved at most one step. From P2, Convert sets the end layout (P2 check).
- Ctrl+Alt+M on de-DE through physical Left Ctrl + Left Alt → meeting fires, Notepad gets no character. AltGr+M → µ.
- Esc x3 while a fake recording runs → cancel fires, and Notepad got all three Esc.
- System shortcuts (Win+*, Alt+Tab, Ctrl+Alt+Del, Win+Space, Win+H, Game Bar Win+Alt chords, the language-switch pair) → all still work with the hook on.
- Edge tab → stays topmost over a maximized window; the caret stays in Notepad when the tab is clicked; the dock survives restart and monitor unplug.
- 30-minute loopback capture on Windows 11 and Windows 10 → all system sound is in it, Diduny's own sounds included (as on the Mac); silence gaps are filled, so the length matches the wall clock.
- Paste → lands in Notepad, Chrome, VS Code, Cursor, Word and Windows Terminal; an admin PowerShell gets the copy-only fallback.
- `win-v0.0.1` → updates over `win-v0.0.0` through Velopack. The log holds no text and no file names.

**Risks.** Windows removes a hook whose callback exceeds `LowLevelHooksTimeout`, so the callback decides only whether to swallow the key, from in-memory state, and posts all other work; the app detects and re-installs a dead hook. Keys from elevated windows never reach a non-elevated hook. A lone Alt press focuses the menu bar unless masked.

## P1 Dictation, edge panel and a simple Recordings list (win-v0.1 alpha)

**Goal.** A tester signs in and dictates into any app with Right Alt (hold, or tap twice) or the Transcribe tile. Live text streams into the panel. The cleaned text is pasted and stays on the clipboard, out of clipboard history (DECISIONS parity rules). An outcome card shows the result. Every dictation, also a failed or interrupted one, is a row in a simple Recordings list (JSON + FLAC storage starts here). Cloud engine only. The panel shows only the tiles of shipped features.

**Features.** audio-capture-mic, engine-routing, account-sign-in, account-proxy-url, dictation-toggle, dictation-push-to-talk, dictation-realtime-text, dictation-batch-transcribe, dictation-cleanup, dictation-paste, cancel-esc, recording-processing-queue, live-panel, edge-panel-commands, edge-panel-live, edge-panel-outcome, recordings-list, recording-playback, recording-delete-retention, recording-recovery-ui, recordings-recovery, dictation-recovery, settings-general, permissions-page.

**Exit check.**

- Contract tests → pass against `shared/api` fixtures (transcriptions, realtime frames).
- Hold Right Alt and speak 20 s of Ukrainian → text pasted into Notepad, Chrome, Telegram Desktop, Cursor, VS Code and Windows Terminal. The clipboard holds the dictated text and Windows clipboard history has no entry for it.
- Tap Right Alt twice, speak, tap twice → same result, hands-free.
- Esc x3 → cancels; the app in front still received Esc; the audio is kept.
- Network cut mid-dictation → panel shows Reconnecting; after Stop the batch upload returns text.
- Process killed mid-dictation → next launch shows a "Needs processing" row; Process now finishes it.
- Each dictation → a row that plays, copies and deletes.
- Panel → shows no meeting, translation or batch tile.

**Risks.** Clipboard managers can still record the pasted text if they ignore the exclusion formats. Realtime reconnect with the 15 s pre-connect buffer. Offline use shows a clear "needs internet" state, with the audio kept in Recordings.

## P2 Voice translation and selection actions (win-v0.2)

**Goal.** Right Shift tapped twice (or the Translate tile) records speech in one language and pastes the translation; the original stays in Recordings. Ctrl+Alt+T captures the selection and opens the translation window (backend `POST /api/v1/translations`). Left Ctrl + Left Alt tapped twice replaces the selection with its translation. Ctrl+Shift tapped twice swaps the layout of the selection through a `ToUnicodeEx` map between installed layouts; doing it again restores the text. The Papuga engine takes over this gesture in P8. Settings > Shortcuts lists every shortcut with on/off, rebinding, a conflict check against Diduny's own shortcuts and the system list, and a per-app pass-through list.

**Features.** language-pair, settings-languages, translation-toggle, translation-push-to-talk (toggle only), selection-capture, text-translation-window, translate-selected-text, inplace-translation, convert-layout-selected, shortcut-settings-page, settings-shortcut-recorder.

**Exit check.**

- Pair uk-en, Right Shift twice, speak, Right Shift twice → English pasted into Gmail in Chrome; a translation row in Recordings.
- Select a Ukrainian sentence in Chrome, Word and Telegram, press Ctrl+Alt+T → the window shows the English result.
- Select a Ukrainian sentence in Notepad, tap Left Ctrl + Left Alt twice → the selection becomes English.
- Select `ghbdsn` in Chrome, Word and Cursor, tap Ctrl+Shift twice → `привіт`; again → `ghbdsn`. With Windows set to switch layouts on Ctrl+Shift, the layout ends on the converted layout, not one step further; in an app that rejects the change, the hint "Layout not switched" shows.
- Clipboard → byte-identical after translate in place and after the layout swap (restore after 400 ms and 500 ms).
- Rebind dictation to another key → works at once. A duplicate shows a warning. A system shortcut is refused. Switching an action off keeps its keys.
- Add Word to the pass-through list → Ctrl+Alt+T in Word does Word's own action and Diduny does nothing.
- 30-minute IDE and RDP session with Ctrl+Alt chords → translate in place fires zero times.

**Risks.** Simulated Ctrl+C fails in elevated and some Electron apps; UIA TextPattern is the fallback. The plain swap picks the direction from the active layout only, with no scorer. False triggers of the double taps.

## P3 Meeting recording (win-v0.3)

**Goal.** Ctrl+Alt+M or the Record meeting tile records system sound plus microphone for long calls, in crash-safe 5-minute chunks with a manifest and a 2-channel tracks file. After Stop the audio is stitched, transcribed and saved as a Recordings row. Interrupted meetings are recovered at launch. No live captions, meeting translation or chapters yet.

**Features.** meeting-toggle, meeting-system-audio, meeting-mic-mix, meeting-tracks-file, meeting-chunks, meeting-stop-pipeline, meeting-recovery, settings-audio.

**Exit check.**

- Windows 11, 65-minute Teams or Zoom call, System + Microphone → transcript holds both sides; a clap marker shows under 50 ms drift between channels at the end.
- Sleep at minute 30, wake → the meeting ended at sleep; the row is marked for recovery; Process now gives the audio up to the sleep (length within 2 s of the time before sleep).
- Kill the process at minute 40 → relaunch shows a Recovered row; Process now gives a transcript.
- Play a Diduny sound (start tick) during the call → it is in the recorded system channel (full-system loopback, as on the Mac).
- Windows 10 22H2, 10-minute call through whole-system loopback → transcript is saved.
- Meeting row → plays and copies in Recordings.

**Risks.** Clock drift between mic and loopback. Bluetooth headsets switch to HFP and change the sample rate mid-call. Loopback delivers nothing during silence, so the timeline needs silence fill.

## P4 v1 completion and release (win-v1.0)

**Goal.** Make v1 shippable: a basic recording detail with the transcript, onboarding that shows the default shortcuts and the tray-pin step, usage and quota, the billing link, About and diagnostics, a signed installer. v1 = edge panel, dictation, voice translation, selection actions, meeting recording, one simple Recordings list. Start the Google and Microsoft OAuth app verification for P7.

**Features.** recording-detail, recording-transcript-view, onboarding, onboarding-tray-pin, settings-about-diagnostics, account-usage-quota, account-billing.

**Exit check.**

- Clean Windows 11 and Windows 10 22H2 VMs → the signed `win-v1.0.0` installer runs; every exe and dll is signed with a timestamp; the files were submitted to WDSI.
- Onboarding → finishes with no doc lookup and lists Right Alt (hold / tap twice), Right Shift tap twice, Left Ctrl + Left Alt tap twice, Ctrl+Shift tap twice, Esc x3, Ctrl+Alt+M and Ctrl+Alt+T.
- One dictation, one voice translation and one meeting → each in Recordings with the right type icon; opening a row shows the transcript.
- Account with no quota left → sees the quota message and reaches payment through `diduny://billing`.
- Diagnostics export → holds no transcript text and no file names.
- `win-v1.0.1` → installs over 1.0.0 while the app is idle.
- SmartScreen reputation → tracked, not promised.

**Risks.** A new certificate has no SmartScreen reputation. Scope creep from P5 and P6.

## P5 Dictation depth (v1.1)

**Goal.** Add back what v1 cut from dictation: the Modes page, silence stop, text styling and spoken commands, vocabulary, live engine switch, output picker, force submit, history palette, copy buttons, panel auto-hide, PasteMark, clipboard history capture, and local Whisper as the offline engine.

**Features.** settings-modes-shortcuts, silence-auto-stop, force-submit, dictation-text-styling, spoken-commands, vocabulary-words, vocabulary-protected-lexicon, dictation-engine-switch-live, dictation-output-picker, history-palette, live-panel-copy, edge-panel-auto-hide, pastemark-caret, pastemark-header-fallback, clipboard-history, models-whisper-local, providers-engine-choice.

**Exit check.**

- Ctrl+Enter during a recording in an allow-listed app → text pasted, then submitted. In Outlook, Word and other apps → Diduny sends Enter, never Ctrl+Enter.
- Ctrl+Enter when not recording → reaches the app unchanged.
- Ctrl+Alt+H → palette opens; Enter copies the first match.
- Network off → dictation returns text from local Whisper.
- PasteMark → lands at the Notepad caret, and in the panel header where the caret is unknown.
- Ctrl+Shift swap → leaves no entry in clipboard history.

**Risks.** Local Whisper live text is heavy on CPU and battery.

## P6 Meeting depth (v1.2)

**Goal.** Live captions in the panel, mid-meeting engine switch, meeting translation in both directions (panel tile, no default shortcut), chapters (Ctrl+Alt+B while a meeting records), Me/Others labels from the tracks file, call detection prompt in the edge panel, tray work board and input submenu, and the remaining account pages.

**Features.** meeting-live-text, meeting-engine-switch, meeting-translation, meeting-chapters, speaker-labels-basic, meeting-detection-prompt, meeting-detection-suggest, tray-work-board, tray-input-processing, account-add-email, account-notification-prefs, account-telegram-bot.

**Exit check.**

- Meeting translation tile on a 20-minute uk-en call → live translated captions; the saved translation has Me/Others labels.
- Ctrl+Alt+B during a meeting → adds a chapter. Outside a meeting → the keys reach Cursor and IntelliJ.
- Joining a Teams call → edge-panel prompt; Start begins recording. With "keep suggesting" off → no prompt.
- Switch Cloud to local mid-meeting → earlier live text is kept after Stop.
- Tray → shows queued and processing items with Open recording.

**Risks.** Detection from window titles is fragile for browser Meet. Local live captions drain the battery.

## P7 Calendar, List/Calendar views and library extras (v1.3)

**Goal.** Microsoft 365 and Google calendars, tray timeline and next meeting, reminders, join and record, the List/Calendar switch with the day timeline, search and filters, organize, trim, transcript versions, transcribe again, export, the clipboard page and tray list, and notes. Duplicate id pairs (recording-* and recordings-*) are one piece of work each. Can ship as 7a (calendar and views) and 7b (library tools, clipboard, notes).

**Features.** calendar-connect-ms-google, calendar-select-calendars, calendar-timeline, calendar-next-meeting-in-tray, calendar-agendas-people, calendar-reminder, calendar-join, calendar-join-and-record, calendar-copy-link, calendar-recording-attach, calendar-transcribe-policy, recordings-calendar-day-view, settings-meetings, recordings-search-filter, recording-organize / recordings-organize, recording-trim / recordings-trim, transcript-versions, recording-retranscribe / recordings-retranscribe, recording-export-copy / recordings-export-copy, clipboard-page, clipboard-tray-list, notes-writers, notes-page, notes-auto-and-backfill, notes-test-run.

**Exit check.**

- Microsoft 365 and Google accounts → connect in the system browser; calendars are chosen.
- Teams test event 5 minutes ahead → shows in the tray; the reminder fires; Join and record opens Teams and starts a meeting row attached to the event.
- Recordings > Calendar → shows that row on the event; it can be detached.
- "Hide names" on → the tray shows no titles.
- Search → finds a recording by a word that is only in its transcript.
- Trim, then Restore original → byte-identical file.
- Transcribe again → adds a version; the previous one reopens.
- One writer → notes that save as Markdown.

**Risks.** OAuth verification takes weeks (started in P4). Focus Assist and a locked workstation hide reminders.

## P8 Papuga typing engine (v1.4)

**Goal.** Port PapugaKit with its test corpus first. Then: wrong-layout autofix while typing, hint panel at the caret, undo of the last fix (no default shortcut; the user records one), excluded apps, vocabulary learning and decisions, typing stats, typing test, and Overview. The engine replaces the plain P2 swap on Ctrl+Shift tapped twice.

**Features.** typing-engine-autofix, typing-hint-panel, typing-undo-hint, typing-convert-selection, typing-excluded-apps, typing-learn-vocabulary, vocabulary-decisions, typing-papuga-guard, typing-stats-speed, typing-test, overview-stats.

**Exit check.**

- Ported Mac corpus on .NET → same pass rate as on the Mac (empty diff report).
- Type `ghbdsn ` in Notepad, Telegram and VS Code with en-US active → becomes `привіт `; that window's layout switches to uk-UA; the undo hint shows.
- The recorded undo shortcut → restores the text.
- Password field (UIA IsPassword) and an excluded app → never changed.
- Ctrl+Shift twice on a selection → matches the Mac output on the shared fixture.
- 2-hour typing session → no hook delay over 10 ms.
- Overview numbers → match Recordings.

**Risks.** Windows keeps the layout per thread, so `ActivateKeyboardLayout` must target the foreground thread. The scorer must run off the hook thread. Conflicts with IME and Windows text suggestions.

## P9 Batches, files, URLs, YouTube and grouping

**Goal.** Add files and links, batch transcription of audio and video, YouTube URLs with captions, the Batch files tile and tray entry, and grouping of recordings.

**Features.** recordings-add-files-links, batch-files, batch-from-recordings, batch-youtube-urls, copy-captions, recordings-grouping, tray-batch-entry.

**Exit check.**

- Drag 10 mixed files (mp4, m4a, wav, ogg, one broken) onto the Batch files tile → 9 transcribed; the broken one shows Retry; Stop keeps the finished ones.
- Paste 3 YouTube URLs with one duplicate → the duplicate is flagged; captions used where they exist, audio transcribed otherwise.
- Select 3 recordings, Group, then Ungroup → all 3 remain.

**Risks.** YouTube download breaks often and has ToS exposure. Chrome app-bound cookie encryption blocks cookie reading. Windows N editions lack Media Foundation codecs, so a bundled decoder may be needed.

## P10 The diduny command line tool

**Goal.** Port the Mac `diduny` tool so local agents (Claude Code, Codex) read meetings, notes, search and the typing log, and ask the app for small changes. Spec: `15-p10-cli.md`.

**Features.** cli-read (meetings, search, audio, typing, notes, status), cli-changes through the app (`AgentCommands\` inbox), agent settings file, skill installer, PATH entry through the Velopack hooks.

**Exit check.**

- `diduny meetings list`, `meetings show latest --json` and `search "<word>"` against a copy of a library → the Mac JSON shape.
- `diduny tag latest x` while Diduny runs → "Tags added." and the tag shows in Recordings.
- General → Agents → Remove takes `bin\` out of the user PATH; an update does not put it back.

## Dropped or deferred

- Dropped (decision 7): calendar read from a browser page, Apple Speech, notch mode.
- Deferred (decision 7): a top-center pill.
- Deferred by the jury, not yet confirmed by Roman: PasteMark for the Chromium caret, voice-profile speaker labels and speaker separation, Parakeet, benchmark. The CLI, agent inbox and skill installer moved to P10.

## Open questions for Roman

- Is a Cloud-only v1 acceptable? Local Whisper comes in P5.
- Are Ctrl+Alt+T, Ctrl+Alt+H and Ctrl+Alt+B matched on physical Left Ctrl + Left Alt, like Ctrl+Alt+M? This plan assumes yes.
- How does CI pick the next `win-v*` version (a label scheme like the Mac's `release:*`)?
- x64 only, or x64 and arm64?
- Are the deferred items in the right place?
