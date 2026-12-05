# AGENTS.md: Diduny for Windows

This is the manual for AI agents and engineers who make the Windows app. You work on a Windows computer. You do not have a Mac. All the data about the Mac app is in `docs/windows-handoff/`.

## Goal

Make Diduny for Windows with the same design, the same buttons and the same behavior as the Mac app. A user who knows the Mac app must find each screen, tile, label and flow in the same position.

Window behavior follows Windows, not the Mac (DECISIONS 11):

- The caption buttons are on the right.
- Close hides the window to the tray. The tray menu has the command to stop the app.
- In dialogs, the primary button is on the left.
- Notifications are Windows toasts.

Brand, tokens and motion are the same as on the Mac. Include the Inter font in the app. Use Fluent System Icons. Use the Diduny sounds.

## Read these files first, in this sequence

1. `docs/windows-handoff/DECISIONS.md`. These decisions are mandatory. If a decision stops your work, write a question to Roman.
2. `docs/windows-handoff/README.md`. The map of the handoff package.
3. `docs/windows-handoff/specs/00-plan.md`. The phase plan P0-P9 with exit checks.
4. The specs `docs/windows-handoff/specs/01-*.md` to `09-*.md` for your feature.
5. `docs/windows-handoff/screenshots/INDEX.md` and the reference screenshots for your screen.
6. `shared/shortcuts.json` for each shortcut, gesture and timing.
7. `shared/api/` for the proxy API fixtures and contract.

When a spec gives the behavior, do not read the Swift code to find it. Obey the spec first. If the spec does not give the behavior, read the Swift type that the spec names. Then write the result in your PR.

## Stack

- C# on .NET 10. WinUI 3 on Windows App SDK 2.x.
- Unpackaged and self-contained: `WindowsPackageType=None`, `WindowsAppSDKSelfContained=true`, `SelfContained=true`.
- Win32 through CsWin32 (`Microsoft.Windows.CsWin32`, one `NativeMethods.txt` for each project). Use it for hooks, overlays, input, audio and UI Automation.
- Velopack installs and updates the app from GitHub Releases. Do not use the Microsoft Store.
- Windows 11 is the primary target. Windows 10 22H2 is "best effort". It gets full-system loopback, no Mica and no rounded corners.
- Tests use xUnit. This is an assumption. Change it only after Roman agrees.

## Folder layout

```
windows/
├── Diduny.Win.sln
├── AGENTS.md, CLAUDE.md
├── .claude/agents/          agent definitions (see below)
├── src/
│   ├── Diduny.Win/          WinUI 3 app: shell, tray, windows, pages, edge panel, design system in XAML
│   ├── Diduny.Win.Core/     no UI, plain net10.0: proxy client, realtime WebSocket, state machines,
│   │                        storage, settings, Swift logic ported to C#
│   ├── Diduny.Win.Native/   net10.0-windows: keyboard hook, gestures, SendInput, clipboard,
│   │                        WASAPI mic and loopback, UIA, overlays (CsWin32)
│   └── diduny-cli/          not now (deferred). Only when Roman tells you.
└── tests/
    ├── Diduny.Win.Core.Tests/    logic and contract tests. They run on all operating systems.
    └── Diduny.Win.Native.Tests/  gesture recognizers and parsers. Windows only.
```

Rules for the layers:

- `Diduny.Win.Core` has no Windows reference. Keep it plain `net10.0`. Then its tests can also run in CI on Linux.
- `Diduny.Win.Native` has no XAML.
- `Diduny.Win` has no business logic. It connects view models to Core and Native.

The data that the two apps share is in `shared/` at the root of the repo: `shared/shortcuts.json` and `shared/api/`.

## Commands

Run these commands from `windows/`.

```powershell
dotnet restore Diduny.Win.sln
dotnet build Diduny.Win.sln -c Debug -p:Platform=x64
dotnet test Diduny.Win.sln -c Debug -p:Platform=x64
dotnet run --project src/Diduny.Win -c Debug -p:Platform=x64
```

Only the Core tests (fast, on all operating systems):

```powershell
dotnet test tests/Diduny.Win.Core.Tests
```

The format check before a PR:

```powershell
dotnet format Diduny.Win.sln --verify-no-changes
```

Only CI makes release builds. See "Signing and release".

## Rules

### Before you write code

- Read the spec for the feature before you write code. If there is no spec, stop and write a question to Roman.
- Write your assumptions in the PR description before the code.
- If a request has two or more meanings, show all of them to Roman. Do not select one without a word.
- Write the minimum code for the task. Do not add speculative features. Do not add an abstraction for only one use. Do not add settings that Roman did not request.

### The visual reference

- The reference screenshots in `docs/windows-handoff/screenshots/` show the correct design. The specs tell about the screenshots. The specs do not change them.
- Use the design tokens from the specs: colors, distances, radii, type scale, motion curves and durations. Do not make new values. Put them in one XAML resource dictionary in `Diduny.Win`.
- Give all strings in English and Ukrainian from the first build. Do not put UI text in the code. Use the Mac words. The specs list them.

### Swift logic in C#

- Copy pure Swift logic 1:1 into C#: the same states, transitions, timings and edge conditions.
- Put the name of the Swift type in a comment above the C# type. Example: `// Port of: InplaceTranslationGesture (Diduny/Core/Services/InplaceTranslationGesture.swift)`.
- Also copy the Swift tests of that type into C#. A type without its tests is not complete.
- Get each timing from `shared/shortcuts.json` or from the spec. Do not guess a timing.

### Proxy and API

- All cloud calls go through the proxy. Do not call transcription vendors directly.
- Each request sends `X-App-Platform: windows` and the app version. The proxy has a minimum version for each platform (DECISIONS 4).
- Contract tests use the fixtures in `shared/api/`. To change the API, first change a fixture in `shared/api/`. Roman examines that change.

### Privacy and logs

- Do not log transcript text, selected text, clipboard text, file names, device names or URLs. Do not log error messages that can contain them.
- Log only IDs, engine names, counts, durations, status codes and error codes.
- Diagnostics exports obey the same rule. A test makes sure of it.

### Keyboard

- Use one low-level keyboard hook on its own thread. The callback decides synchronously, from in-memory state only, whether to swallow the key (no I/O, no locks, no waits); it posts all other work to another thread. Do not block the callback.
- Identify keys by physical scancode. Ignore the synthetic Left Ctrl that AltGr sends (scancode 0x21D).
- Do not use system shortcuts: Win+*, Alt+Tab, Ctrl+Alt+Del, Win+Space, Win+H, the Game Bar Win+Alt chords, the language-switch pair.
- The user can record a new key for each shortcut. Do not compare the defaults with the keymaps of other apps (DECISIONS 9).

### Each task has a check

Each task, and each step of a long task, has a `step → verify` line:

```
Port PressCounter → verify: dotnet test --filter PressCounterTests passes, 6 tests from the Swift tests
Edge tab topmost → verify: screenshot of the tab above a maximized Word window at 150%
```

If the check did not run, the task is not complete.

### Git

- One chat = one PR. Push to the PR branch of the chat. Update the branch from `origin/main` with a merge, not with a rebase.
- Do not push to `main`. Do not use `--force`. Do not make `win-v*` or `v*` tags manually.
- Do not change `Diduny/` (the Mac app) in a Windows task. If the Mac app must change, write a question to Roman.

## Signing and release

- The signer is a Ukrainian FOP. The certificate is an OV code-signing certificate on a cloud HSM, for example SSL.com eSigner or Certum SimplySign.
- Sign each exe, each dll and the installer. Each signature has an RFC 3161 timestamp. Velopack starts the signer through `vpk pack --signTemplate`.
- Before each release, send the files to Microsoft WDSI as a software developer.
- The versions are different: `v*` is the Mac, `win-v*` is Windows. CI makes the `win-v*` tags. Do not make them manually.
- `.github/workflows/release-windows.yml` starts on a `win-v*` tag. It builds, signs, makes the Velopack package and publishes the GitHub Release.
- Users get the app only as a direct download. Do not use the Microsoft Store, winget or a different source. Only Roman can change this.
- How CI calculates the next `win-v*` version is an open question for Roman. Do not make a label scheme.

## Phase plan

The full plan with risks is in `docs/windows-handoff/specs/00-plan.md`. v1 = P0-P4. The shortcuts are in `shared/shortcuts.json` (v4). There is no keymap audit.

| Phase | Build | Features | Exit check (short) |
|---|---|---|---|
| P0 | win-v0.0 | Skeleton: tray, main window, single instance, `diduny://`, logs, EN and UK, Velopack. Spikes: keyboard hook with all v4 gestures, edge tab, loopback, paste. Settings store, token store, proxy client. Start the certificate purchase. | AltGr letters type on uk, pl and de. Each v4 gesture starts its action. No menu bar focus after Alt gestures. The Ctrl+Shift layout change keeps the layout. System shortcuts operate. The edge tab stays on top and the caret stays in the app. Loopback is clean for 30 minutes. Paste operates in 6 apps. The Velopack update operates. The logs have no text. |
| P1 | win-v0.1 | Dictation with Right Alt (hold, or two taps) and the tile. Live text in the edge panel. Paste; the text stays on the clipboard, out of clipboard history. Esc x3. Recovery. Simple Recordings list. Cloud only. | A 20 s Ukrainian dictation goes into 6 apps. Clipboard history has no entry for the dictated text. Esc x3 cancels and the app also gets Esc. The app recovers after a network cut and after a process kill. Rows play, copy and delete. |
| P2 | win-v0.2 | Voice translation (two Right Shift taps). Ctrl+Alt+T: translate the selected text. Translate in place (two Left Ctrl + Left Alt taps). Change the layout of the selection (two Ctrl+Shift taps). Shortcuts page with new keys and a list of apps that Diduny ignores. | The translation goes into Gmail. The Ctrl+Alt+T window opens in 3 apps. The in-place translation replaces the selection. `ghbdsn` changes to `привіт` and back. A new key operates. In 30 minutes of IDE and RDP work, no gesture starts by mistake. |
| P3 | win-v0.3 | Meeting recordings with Ctrl+Alt+M: system sound and mic, 5-minute chunks, tracks file, stitch, recovery. | A 65-minute call has the two sides. The difference between channels is less than 50 ms. The app recovers after sleep and after a kill. Windows 10 loopback operates. |
| P4 | win-v1.0 | Recording detail, onboarding, quota and billing, About and diagnostics, signed installer, WDSI. | Clean VMs install the signed build. Onboarding shows the v4 defaults. Quota and `diduny://billing` operate. 1.0.1 installs on top of 1.0.0. |
| P5 | v1.1 | Dictation depth. Modes page, automatic stop on silence, styles, spoken commands, vocabulary, engine change, output picker, Force submit (Ctrl+Enter), history palette (Ctrl+Alt+H), PasteMark, clipboard history, local Whisper. | Ctrl+Enter sends only as the spec tells. The palette opens. Whisper operates with no network. PasteMark goes to the caret or the header. |
| P6 | v1.2 | Meeting depth: live captions, engine change, meeting translation (tile), chapters (Ctrl+Alt+B during a meeting), Me/Others, call detection, tray board, account pages. | Live translated captions have labels. The chapter keys go to the app when no meeting records. The Teams prompt operates. |
| P7 | v1.3 | Microsoft 365 and Google calendars, List and Calendar views, search, organize, trim, versions, transcribe again, export, clipboard page, notes. | "Join and record" attaches a row to the event. Search finds a word in a transcript. "Restore original" gives the same bytes. |
| P8 | v1.4 | Papuga typing engine: autofix, hint panel, undo (no default shortcut), apps to ignore, learning, statistics, test, Overview. It replaces the P2 Ctrl+Shift layout change. | The Mac corpus pass rate is the same. `ghbdsn ` changes to `привіт `. Password fields do not change. The hook delay is less than 10 ms. |
| P9 | after P8 | Files and links, batch transcription, YouTube URLs, Batch tile, groups. | 9 of 10 files have a transcript, the broken file shows Retry. The duplicate URL has a mark. Group and Ungroup keep all rows. |

## How to compare with the screenshots

Do these steps for each screen that you make or change. Do them before you tell that the screen is complete.

1. Find the reference in `docs/windows-handoff/screenshots/INDEX.md`. Write down the Mac window size in points.
2. Start the Windows app at display scale 100%. Make the window the same logical size.
3. Capture the window four times: light English, light Ukrainian, dark English, dark Ukrainian.
4. Do steps 2 and 3 again at 150%.
5. Put each capture adjacent to its reference, at the same logical size. Compare layout, distances, type sizes and weights, colors, icons, labels, button sequence and button states (hover, pressed, disabled, focus).
6. Ukrainian text is longer. Make sure that no label is cut and that no row wraps when the Mac row does not wrap.
7. Keep the captures as `windows/docs/parity/<screen>-<light|dark>-<en|uk>-<100|150>.png`. Put links to them in the PR.
8. Write each difference in the PR with a severity: blocker (incorrect behavior or a missing control), high (a layout or color difference that the user sees), low (one or two pixels), Windows rule (a difference that DECISIONS 11 lets you make).

The `parity-reviewer` agent does this check and gives a report.

## Agents

The definitions are in `windows/.claude/agents/`.

| Agent | Scope |
|---|---|
| `winui-dev` | App shell, tray, windows, pages, edge panel, design system in XAML |
| `windows-native-input` | Keyboard hook, gestures, AltGr, menu mask, SendInput paste, UIPI, selection capture |
| `windows-audio` | WASAPI mic and loopback, mixer, clock drift, chunks, recovery, FLAC |
| `core-port` | Proxy client, realtime WebSocket, state machines, storage, settings, Swift logic in C#, contract tests |
| `parity-reviewer` | Read-only. Compares the app with the screenshots and specs. Gives the differences with a severity. |
| `release-windows` | Velopack, signing with the OV cloud HSM, `release-windows.yml`, `win-v*` tags, WDSI |

## Questions

- Send open questions to Roman. A question costs less than incorrect code.
- Write the question in the PR or in the chat. Give the options that you see and the cost of each option.
- The known open questions are at the end of `docs/windows-handoff/specs/00-plan.md`.
- If a spec and a screenshot do not agree, obey the screenshot for the design. Obey the spec for the behavior. Write the difference in the PR and tell Roman.
