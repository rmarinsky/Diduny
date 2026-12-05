# P0 exit check: results

Results of the P0 exit check in `docs/windows-handoff/specs/00-plan.md`. Each line is `step → verify → result`.

The checks ran on one machine:

- Windows 11 Pro 24H2, build 26200, x64.
- Display: 3440x1440 at 100 %.
- Installed layouts: en-US and uk-UA Enhanced (00020422).

Result values:

- **pass**: the check ran here and passed.
- **manual**: the check needs a person at a physical keyboard, or a layout, app or OS that this machine does not have. It is still open.
- **open**: the check depends on a question to Roman.

The gesture checks inject keys with `spikes/Diduny.Win.Spikes keys "<script>"`. That command calls `SendInput` without the Diduny marker, so the running app's real hook sees the keys as user input. Each check reads the app log (`%LOCALAPPDATA%\Diduny DEV\Logs`) for `gesture fired id=...`. Each check reads Notepad's text through UI Automation (`spikes/scripts/NotepadText.ps1`).

The engine decisions also have unit tests: `tests/Diduny.Win.Native.Tests/KeyboardGestureEngineTests.cs`, 30 cases on synthetic hook events.

## 1. Keyboard hook

| Step → verify | Result |
|---|---|
| uk-UA Enhanced: AltGr+U quick, after 300 ms and after 1.3 s → ґ is typed each time; quick and 300 ms start nothing | pass |
| AltGr held 1.3 s, then U → `DictationHoldStart` then `DictationHoldAbort`; ґ is typed | pass. P0 has no audio, so "audio deleted, no row" is a P1 check |
| AltGr+M → µ, AltGr+S → ś on pl-PL Programmers and de-DE | manual: pl-PL and de-DE are not installed. The unit tests cover AltGr+U/M/S |
| Right Alt held 1.2 s → `DictationHoldStart`; release → `DictationHoldStop` | pass |
| Right Alt tapped twice within 300 ms → `DictationToggle` (on, then off on the next double tap) | pass |
| Right Shift tapped twice → `VoiceTranslationToggle`. Right Shift + a → no gesture, "A" typed | pass |
| Left Ctrl + Left Alt tapped twice → `TranslateInPlace`. Then q, w typed into Notepad (no menu focus) | pass in Notepad. Excel and Word KeyTips: manual (not installed) |
| Control case: one lone Left Alt with no gesture → Notepad's menu gets focus | pass (shows that the check can detect menu focus) |
| Ctrl+Shift tapped twice with the Ctrl+Shift layout switch on → `SwapSelectionLayout` once; the second switch is swallowed | Engine: pass (unit test, and the log shows the gesture through the real hook). Layout effect: manual. Windows ignores injected language hotkeys, even injected Win+Space, so only a physical keyboard can show the layout move |
| Ctrl+Alt+M through physical Left Ctrl + Left Alt → `Meeting`; Notepad gets no "m" | pass on en-US. de-DE: manual |
| Esc x3 during a fake recording → `CancelProgress` 1/3, 2/3, then `Cancel` (keepAudio=true) | pass. The engine never swallows Esc (unit test) |
| System shortcuts with the hook on | Engine: pass (unit test: Win+X, Win+Space, Win+H, Win+Alt+R, Win+Alt+G, Alt+Tab, Alt+Shift, Ctrl+Shift, Ctrl+Alt+X, Ctrl+Shift+Esc are never swallowed). Physical run: manual. Ctrl+Alt+Del never reaches a low-level hook |
| Hook removed by Windows → raw-input watchdog re-installs it | Code path in place (1 s check, 10 s cooldown). Forcing `LowLevelHooksTimeout`: manual |

## 2. Edge tab

| Step → verify | Result |
|---|---|
| First launch → tab on the right edge, centred, 14x64 epx | pass |
| No input for 3 s → tab fades out; cursor at the right screen edge → tab fades in | pass (screenshots) |
| Click the tab while Notepad has focus → foreground stays Notepad | pass |
| Drag the tab to the top edge → re-docks at the top; `settings.json` stores `top`, offset and monitor device | pass |
| Restart the app → tab is at the saved top position | pass |
| Tab over a maximized window | pass: the tab draws over the maximized foreground window |
| Monitor unplug, second monitor with a different DPI | manual: this machine has one monitor |

## 3. Loopback

| Step → verify | Result |
|---|---|
| 10 s capture with two system chimes → both chimes are in the WAV; wall 9.832 s = file 9.832 s | pass |
| 30-minute capture on Windows 11 → file length matches the wall clock; no clock anomalies | pass for the length: wall 1799.859 s = file 1799.859 s, 0 clock anomalies, 2 discontinuities (the default device changed while the app restarted). The machine was mostly quiet, so only 2.75 s of the file is real audio and the rest is filled silence |
| 30 minutes with continuous system audio (a video) → all sound is in the file, no dropouts | manual |
| Same on Windows 10 22H2 | manual: no Windows 10 machine |

## 4. Paste

| Step → verify | Result |
|---|---|
| Paste into Notepad → text lands; clipboard keeps the text | pass |
| Clipboard holds `ExcludeClipboardContentFromMonitorProcessing`, `CanIncludeInClipboardHistory`=0 and `CanUploadToCloudClipboard`=0 | pass |
| Clipboard history (Win+V) has no entry | manual: clipboard history is off on this machine |
| Integrity check: Notepad (medium) → SendInput allowed; winlogon (system) → copy-only fallback | pass |
| Paste into Chrome, VS Code, Cursor, Word, Windows Terminal; admin PowerShell gets copy-only | manual |

## 5. Shell

| Step → verify | Result |
|---|---|
| Tray icon, right click → menu with Dictation, Voice translation, Meeting (with shortcut hints), Open Diduny, Recordings, Check for updates, Settings, Exit | manual: the icon is in the tray. Nobody opened the menu with a real right click |
| Explorer restart (`TaskbarCreated`) → icon comes back | Code path in place; manual |
| Second launch → first instance shows its hidden window; second exits | pass (one process; main window hidden → visible) |
| Close the main window (WM_CLOSE) → window hidden, process keeps running; `closeToTrayToastShown` set once | pass. Toast look: manual |
| `diduny://billing?...` with the app running → the second process hands the link over the pipe and exits; log `deep link route=billing product=Pro interval=Yearly mode=OneTime` | pass |
| `diduny://billing` with the app closed → app starts and routes the link | pass |
| `diduny://billing/evil` → ignored; only the route name is logged | pass |
| Scheme registered in `HKCU\Software\Classes\diduny` on launch (release builds always; dev and test builds only when no working registration exists) | pass |
| Tray left click → main window (spec 05 §2.2; Q11's flyout has no spec, marked `// OPEN-QUESTION Q11`) | pass |

## 6. Logs, EN/UK, settings, secrets

| Step → verify | Result |
|---|---|
| Privacy handler: interpolated strings and objects → `<private>`; numbers, booleans, enums and `Log.Public` values written; exceptions → type and HResult only | pass (unit tests) |
| Whole log of a P0 session (gestures, edge tab, update) → no text, file names, paths, URLs or device names | pass (grep for paths, URLs, `DISPLAY`, `.wav`, `.json`: none) |
| EN and UK `.resw` → same keys, same placeholders, same `&` count; UK tray access keys unique | pass (unit test) |
| App language follows `appLanguage`, then the system culture | pass (`language=uk-UA` in the log) |
| `settings.json` atomic write; a broken file is kept as `.broken` and defaults load | pass (unit tests) |
| Credential Manager: `Diduny/<channel>/<key>`, write, read, delete, size limit | pass (unit tests on the real Credential Manager) |
| Proxy headers match `shared/api/common.headers.json` (`X-App-Platform: windows`) | pass (contract test) |

## 7. Velopack

| Step → verify | Result |
|---|---|
| `vpk pack` 0.0.1 and 0.0.2 into a local folder; install 0.0.1 with Setup.exe | pass |
| Start 0.0.1 with `DIDUNY_UPDATE_URL=<folder> --check-for-updates` → downloads 0.0.2, applies it, restarts as 0.0.2 | pass (log: `start version=0.0.1`, `downloading version=0.0.2`, `exit applyUpdate=true`, `start version=0.0.2`) |
| `win-v0.0.1` over `win-v0.0.0` from GitHub Releases | open: needs `release-windows.yml` and the `win-v*` version rule (OPEN-QUESTIONS Q15, AGENTS.md "do not make a label scheme") |
| Uninstall → install folder and shortcuts removed; `%LOCALAPPDATA%\Diduny DEV` kept | pass |

`--check-for-updates` and `DIDUNY_UPDATE_URL` work only in dev and test builds.

## 8. Not started

- The OV code-signing certificate order (decision 3) is Roman's step.
- Windows 10 22H2 runs of all checks.
