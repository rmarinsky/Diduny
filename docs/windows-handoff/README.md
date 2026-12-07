# Windows handoff package

This folder has all the data that is necessary to make Diduny for Windows on a Windows computer, without a Mac. The Windows app has the same design, buttons and behavior as the Mac app. Only window behavior follows Windows.

The Mac app stays in `Diduny/`. The Windows app goes in `windows/`. The data that the two apps share goes in `shared/`.

## Reading sequence

1. `DECISIONS.md`. Roman's decisions. They are mandatory.
2. `README.md`. This file.
3. `specs/00-plan.md`. The phase plan P0-P9 with exit checks, risks and open questions.
4. `specs/01-*.md` to `specs/09-*.md`. The specs of the Mac app: screens, flows, behavior, strings, tokens. Each file title tells its subject.
5. `specs/10-p5-dictation-depth.md`. The P5 spec (draft): the gap after v1, the Windows design and the work split for parallel agents.
   `specs/13-p8-papuga.md`. The P8 Papuga spec (draft): typing engine port, corpus, work split.
6. `screenshots/INDEX.md`. The list of reference screenshots. The screenshots show the correct design.
7. `windows/AGENTS.md`. The manual for agents and engineers: stack, folders, commands, rules, agents.
8. `shared/`. `shortcuts.json` (the v4 shortcuts with timings), `api/` (proxy API fixtures for contract tests) and `papuga/` (the typing corpus exported from the Mac by `tools/export_papuga_corpus.py`).

## Phase plan

v1 = P0-P4. Each phase gives an installable `win-v0.x` build to testers. The full plan is in `specs/00-plan.md`.

| Phase | Build | Content | Exit check (short) |
|---|---|---|---|
| P0 | win-v0.0 | Skeleton and spikes: keyboard hook with the v4 gestures, edge tab, loopback, paste, tray, logs, EN/UK, Velopack. Start the certificate purchase. | AltGr letters type. Each gesture starts its command. System shortcuts operate. Paste operates in 6 apps. The update operates. |
| P1 | win-v0.1 | Dictation with Right Alt (hold or two taps), edge panel with live text, paste, Esc x3, recovery, simple Recordings list. | Dictation goes into 6 apps. The dictated text stays on the clipboard, out of clipboard history. The app recovers after a network cut and a kill. |
| P2 | win-v0.2 | Voice translation (two Right Shift taps), Ctrl+Alt+T, translate in place (two Left Ctrl + Left Alt taps), layout change of the selection (two Ctrl+Shift taps), Shortcuts page. | Each selection command operates in 3 apps. No command starts by mistake in 30 minutes of IDE and RDP work. |
| P3 | win-v0.3 | Meeting recordings (Ctrl+Alt+M): system sound and mic, chunks, tracks file, recovery. | A 65-minute call has the two sides and less than 50 ms of drift. |
| P4 | win-v1.0 | Recording detail, onboarding, quota, billing, diagnostics, signed installer, WDSI. | Clean VMs install the signed build. 1.0.1 updates on top of 1.0.0. |
| P5 | v1.1 | Dictation depth: Modes, styles, vocabulary, Force submit, history palette, PasteMark, local Whisper. | Ctrl+Enter only as the spec tells. Whisper operates with no network. |
| P6 | v1.2 | Meeting depth: live captions, meeting translation, chapters, Me/Others, call detection. | Translated captions with labels. Chapter keys go to the app when no meeting records. |
| P7 | v1.3 | Microsoft 365 and Google calendars, List and Calendar views, library tools, clipboard page, notes. | "Join and record" attaches a row to the event. |
| P8 | v1.4 | Papuga typing engine. | The Mac corpus pass rate is the same. |
| P9 | after P8 | Files, links, batches, YouTube, groups. | 9 of 10 files have a transcript. Group and Ungroup keep all rows. |

## How to start on a Windows computer

1. Use Windows 11 (x64). Windows 10 22H2 is only for tests.
2. Install Git and the GitHub CLI (`gh`). Sign in with `gh auth login`.
3. Clone the repo: `gh repo clone rmarinsky/Diduny`.
4. Install the .NET 10 SDK.
5. Install the Windows App SDK build tools. Use Visual Studio 2022 or later with the "WinUI application development" workload, or the Visual Studio Build Tools with the Windows 11 SDK. The Windows App SDK itself comes from NuGet when you build.
6. Install the Velopack CLI: `dotnet tool install -g vpk`.
7. Install Claude Code.
8. Open a terminal in `windows/` and start Claude Code there. It reads `windows/CLAUDE.md` and the agents in `windows/.claude/agents/`.
9. Before P0 starts, `windows/` has only the manual. The first P0 task makes `Diduny.Win.sln` and the projects. Use the layout in `windows/AGENTS.md`.
10. Make sure that the build operates: `dotnet build Diduny.Win.sln -c Debug -p:Platform=x64`.

## What the Mac does that Windows will not do

Dropped (DECISIONS 7):

- Calendar read from a browser page. The Microsoft 365 and Google calendar APIs in P7 replace it.
- Apple Speech as an engine. Cloud and local Whisper replace it.
- Notch mode.

Deferred (DECISIONS 7):

- The top-center pill. The edge panel shows the recording state.

Different on Windows (DECISIONS 5, 10, 11):

- Translation has no hold. Right Shift has only two taps, because an 8-second Shift hold opens the Filter Keys prompt.
- Meeting translation has no default shortcut. Use the panel tile.
- Windows 10 22H2 has no Mica and no rounded corners.
- No Sparkle and no Microsoft Store. Velopack updates from GitHub Releases.
- Window behavior follows Windows: caption buttons on the right, Close hides to the tray, primary button on the left in dialogs, toasts.

Deferred by the jury plan, not yet confirmed by Roman: PasteMark for the Chromium caret, voice-profile speaker labels and speaker separation, Parakeet, benchmark, CLI, agent inbox, skill installer.

## Known gaps

- No reference screenshot (the specs still describe them): recording detail (spec 05 §3.8), tray menu (spec 05 §2.3), four onboarding steps, three typing-hint rows, PasteMark, live-panel end states. Build from the spec. Compare with the Mac app when you can.
- A feature with no spec at all: stop and ask Roman (windows/AGENTS.md).

## Questions

Send open questions to Roman. The known open questions are at the end of `specs/00-plan.md`.
