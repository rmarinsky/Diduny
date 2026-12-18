# Diduny performance and memory work: entry point

Read this file first. It tells you what to build first, the order of all items, how to do and check
each item, and when to stop. The items are in four sibling specs in this folder:

| Spec | Item ids | Shared type it defines |
|---|---|---|
| `01-idle.md` | IDLE-1 … IDLE-12 | `DebouncedFileWriter` |
| `02-calendar-meetings.md` | CAL-1 … CAL-4, MEET-1 … MEET-6 | `EngineReadinessCache` |
| `03-dictation-network-models.md` | DICT-1 … DICT-3, NET-1 … NET-4, MOD-1 … MOD-4 | — |
| `04-library-notes-pages.md` | LIB-0 … LIB-6, NOTE-1, CLIP-1, SET-1 … SET-4 | the library caching layer (LIB-0) |

The sibling specs were written from the same merged plan as this file. That plan used package ids
`P00 … P29` and finding ids such as `A1`, `B17`, `C3`, `EC4`. This file gives those old ids in
parentheses as hints only. The sibling specs are the source of truth for each item. When this file
and a sibling spec disagree about one item, the sibling spec wins. When they disagree about the order
across specs, this file wins.

The work runs unattended on one Mac. It produces commits on one existing pull request. Nobody answers
questions during the run. Section 4 says what to do when you would want to ask.

---

## 1. Goal and hard rules

### Goal

Make Diduny (macOS 14+, Swift/SwiftUI menu bar app) use less CPU, fewer wakeups and less memory while
it is idle, while audio plays, during meetings, during dictation and with a large library. Do not
change what the user sees or what is stored, except where a sibling spec names a change and section 6
allows it. Prove each gain with numbers before and after.

### Hard rules

1. **One pull request.** All work goes to PR #148, https://github.com/rmarinsky/Diduny/pull/148, branch
   `fix/calendar-duplicate-invites`. Do not open a second PR. Do not push to `main`. Do not create or
   push `v*` tags. Do not edit `MARKETING_VERSION` or `appcast.xml`.
2. **One commit for each work package.** A work package is one sibling-spec item, or a group of items
   that its spec says must land together. Tooling, baseline and characterization tests have their own
   commits (section 3). Each commit must build and pass the unit tests on its own, so that one commit
   can be reverted alone later by the owner.
3. **Update from main with a merge.** Use `git fetch origin && git merge origin/main`. Never rebase.
   Never `git push --force` or `--force-with-lease`. Never rewrite pushed history (no amend of a pushed
   commit, no squash, no reset of a pushed branch). If a merge conflict touches behaviour that you
   cannot keep on both sides, stop and report (section 4.3).
4. **Data safety comes first.** No step may delete, truncate or rewrite user data that the sibling spec
   does not name, and a named delete runs only as section 6 allows. Recordings, transcripts, notes,
   the library database, batches, journals, backups, clipboard history and vocabulary are user data.
   The measurement tools write test data only into a separate app identity (section 2.1). Before the
   first scenario run on "Diduny DEV", copy its metadata files (section 2.1, "Backup").
5. **No feature removal.** Every feature, setting, menu item, shortcut, CLI command and stored field
   keeps working. An optimization may change *when* work happens (for example a write 0.5 s later)
   only where the sibling spec says so and section 6 has a "yes" default for it.
6. **Unused code is listed, not removed.** Section 7 lists candidates. Remove none of them. The only
   code you may remove is code that becomes unused because of your own change in the same commit (for
   example the old `URLSession` property that a shared session replaces). Name every such removal in
   the commit body.
7. **Formats stay additive.** The production build and the DEV build read each other's library, and
   the `diduny` CLI reads the app's files. Do not rename, remove or change the meaning of any stored
   field, table, column, file name or JSON key in: `library.sqlite` (and its `-wal`/`-shm`),
   `recordings_metadata*.json`, `notes.json`, the batch file, the delete journals, the usage archive,
   `vocabulary_evidence.json`, clipboard history files, `AgentResults/*.json`, the agent status file
   and `~/.config/diduny/settings.json`. New fields are allowed only if an older build ignores them.
   A new file format uses a new file name (see LIB-5 below and plan note U13).
8. **No new tools in CI and no new dependencies.** The guard is a shell script. SwiftLint stays as it is
   (nothing runs it today; see section 6, D-30).
9. **Release rules from `CLAUDE.md` hold.** See section 8 for the label and release files.
10. **Logging rules from `CLAUDE.md` hold.** Use `Log.<category>`; mark only ids, counts, engine names
    and status codes `privacy: .public`.

---

## 2. Tooling to build first

Build all of this before any app change. Commits T1–T4 in section 3. Every script is `bash` and must
run with macOS `/bin/bash` 3.2 (no `declare -A`, no `mapfile`, no `${var,,}`). Python helpers use
`python3` from the system with the standard library only. All output goes under `build/perf/`, which
is ignored by git (`build/` is in `.gitignore`).

### 2.1 App identities and data safety

| Identity | Built with | Used by scenarios | Why |
|---|---|---|---|
| `Diduny DEV` (`ua.com.rmarinsky.diduny.dev`) | `./scripts/dev_install.sh` | `idle`, `audio-playing`, `meeting`, `silent-dictation` | Microphone, Screen Recording and Accessibility are already granted to this identity on the machine. Nobody is there to grant them to a new identity. |
| `Diduny Perf` (`ua.com.rmarinsky.diduny.dev.perf`) | `DEV_APP_NAME="Diduny Perf" DEV_BUNDLE_ID=ua.com.rmarinsky.diduny.dev.perf ./scripts/dev_install.sh` | `library-large`, `live-replay` | Needs no permission. Its library folder (`~/Library/Application Support/ua.com.rmarinsky.diduny.dev.perf`) holds only generated data, and it reads no other build's library (only `.dev` and production read each other). |

- **Backup.** Before the first scenario on `Diduny DEV`, `measure.sh` copies the metadata of
  `~/Library/Application Support/ua.com.rmarinsky.diduny.dev` (every file except audio: `*.sqlite*`,
  `*.json`, `*.journal`, other non-audio files at the top level and in `Notes/`, `Batches/`) to
  `build/perf/backup/dev-appsupport-<UTC timestamp>/`. It makes the copy once per machine (it skips the
  copy when any backup folder exists). It never restores anything by itself.
- **Recordings made by scenarios.** `meeting` saves one meeting recording in the DEV library on each
  run. `silent-dictation` cancels, so it saves nothing. `measure.sh` writes the ids of new rows (from
  `diduny-dev meetings list` before and after, or a row count if the CLI is not installed) into the
  summary as `created_rows=`. Never delete them. List them in `results.md` for the owner.
- **Downgrade guard.** The baseline build and the new build use the same DEV library. Do not run a
  build that predates LIB-5 on the DEV identity after a build with LIB-5 has run there. Take all
  baseline runs first (section 2.7), then only move forward. `library-large` uses the Perf identity;
  regenerate its fixture with `--reset-fixture` when you switch between old and new builds.
- **Cloud cost.** Do not run `meeting` or `silent-dictation` with a cloud engine. `measure.sh` reads the
  meeting and dictation engine from the DEV app's settings (`diduny-dev settings get` or
  `defaults read ua.com.rmarinsky.diduny.dev`) and writes it to the summary. If the engine is a cloud
  engine, the script stops with exit code 3 and the message "set a local engine for DEV first". Use
  Apple speech or Parakeet. If neither is ready on the machine, mark these two scenarios
  `blocked: no local engine` in `baseline.md` and continue with the others.

### 2.2 Perf bridge (DEBUG only, app code)

The scenarios need to start and stop a meeting and a dictation without a person. The app already has a
DEBUG-only bridge: `Diduny/App/UITestBridge.swift` listens for the distributed notification
`ua.com.rmarinsky.diduny.dev.bridge` whose `object` is JSON `{"cmd": …, "seq": …}`, and it has a
`hotkey` command. Extend it; do not build a second channel.

- New launch argument `--perf-bridge`. It starts `UITestBridge.shared` exactly as
  `--ui-testing-input-bridge` does, but it turns on **no** other UI-test stub (no fake clock, no fake
  devices, no fake engines, no fake downloads, no replaced key sources). Read
  `Diduny/App/UITestHarness.swift` to find where `--ui-testing-input-bridge` is handled and make the
  perf flag start only the bridge observer. Real hotkeys and real services stay active.
- New bridge commands (all in `UITestBridge.perform`, all `#if DEBUG` as the whole file is):

  | `cmd` | Action | Calls |
  |---|---|---|
  | `perf.meeting.toggle` | start or stop a meeting with today's settings | `AppDelegate.toggleMeetingRecording()` |
  | `perf.dictation.toggle` | start (idle) or stop dictation | `AppDelegate.toggleRecording()` |
  | `perf.dictation.cancel` | cancel a running dictation without transcribing or pasting | the method that Escape calls through `EscapeCancelService` (find it; do not write a new cancel path) |
  | `perf.open` | open the main window at a section, `{"section":"recordings"}` | the code path of the menu item that opens that section |
  | `perf.library.search` | set the Recordings search text, `{"text":"…"}` | the same state the search field binds to |
  | `perf.library.select` | select row `{"index":n}` in the visible list | the same selection state a click sets |
  | `perf.state` | reply only; the bridge sets `lastAction` to the `RecordingState` name | read-only |

- Sender: `scripts/perf/bridge.sh '<json>'`. It posts with JXA, which needs no Accessibility:
  ```bash
  osascript -l JavaScript -e 'ObjC.import("Foundation");
    $.NSDistributedNotificationCenter.defaultCenter
     .postNotificationNameObjectUserInfoDeliverImmediately(
       "ua.com.rmarinsky.diduny.dev.bridge", "'"$1"'", $(), true)'
  ```
  It adds `seq` (a counter in `build/perf/.bridge-seq`). Both identities listen on the same name, so
  run only one Diduny DEBUG app with `--perf-bridge` at a time (`measure.sh` checks with `pgrep`).
- Check: a unit test calls `perform("perf.state", …)` and gets the state name. A Release build
  (`xcodebuild -scheme Diduny -configuration Release build CODE_SIGN_IDENTITY=- CODE_SIGN_STYLE=Manual DEVELOPMENT_TEAM= SKIP_REMOTE_MEDIA_RUNTIME=YES`) succeeds and
  `strings` of its binary contains no `perf-bridge` and no `perf.meeting`.

### 2.3 `scripts/perf/measure.sh <scenario> <seconds> [options]`

One entry point for every measurement.

**Arguments and options**

| Option | Meaning |
|---|---|
| `<scenario>` | one of the scenarios below, or an alias: `audio` = `audio-playing`, `dictation-silent` = `silent-dictation`, `library` = `library-large` |
| `<seconds>` | measured window after setup; defaults per scenario below if `0` |
| `--run N` | repeat index; adds `-rN` to the file names (baseline uses `--run 1..3`) |
| `--label L` | extra tag in file names, for example `baseline` |
| `--app NAME` | process name; default per scenario (`Diduny DEV` or `Diduny Perf`) |
| `--no-launch` | measure the app that already runs (no quit, no relaunch) |
| `--fs` | also count file writes per file under the app's folder with `fs_usage -w -f filesys` (only if `sudo -n true` works; else writes `fs=skipped`) |
| `--disk` | also record sizes of `library.sqlite*`, `notes.json`, journals, archives and `$TMPDIR/diduny-youtube-audio-*` at start and end |
| `--sockets` | also record the count of TCP sockets of the app (`lsof -a -p PID -i TCP`) at start and end |
| `--heap CLASS` | also record the live instance count of `CLASS` (`heap PID` line for the class) at end |
| `--log-count 'TEXT'` | also count lines that contain `TEXT` in `log stream --process PID` during the window |
| `--xctrace TEMPLATE` | also record `xcrun xctrace record --template TEMPLATE --attach PID --time-limit <seconds>s` to `build/perf/<base>.trace` |
| `--minimized` | for `meeting` and `live-replay`: minimize the live panel after setup (bridge command `hotkey` with the panel's minimize shortcut, or skip with a note if it has none) |

**What it collects, always**

For the app process and for `coreaudiod` and `WindowServer` (pids from `pgrep -x`):

1. **CPU, average.** `ps -o cputime= -p PID` at window start and end. Average %CPU =
   Δcputime ÷ Δwall × 100. This is the primary CPU number (exact, no sampling error).
2. **CPU, max and timeline.** One background `top -l $((S/2+1)) -s 2 -stats pid,cpu,idlew,mem -pid PID`
   per process. Drop the first sample (top's first CPU value is not valid). Each sample becomes a CSV
   row.
3. **Wakeups.** From the same `top` output, column `idlew`. If the values only grow, wakeups/s =
   (last − first) ÷ seconds; else the mean of the samples ÷ 2 s. If `sudo -n true` works, also run
   `sudo -n powermetrics --samplers tasks -i 2000 -n $((S/2))` and read "Intr Wakeups/s" and
   "Idle Wakeups/s" of the three processes; then `wakeups_source=powermetrics`, else `top`.
4. **Memory of the app.** `vmmap --summary PID` at start and end; read the lines
   `Physical footprint:` and `Physical footprint (peak):`. If `footprint -p PID` is present, also store
   its `phys_footprint` value. RSS from `ps -o rss=` in the CSV rows.
5. **Profile.** `sample PID 10 -file build/perf/<base>.sample.txt` during the last 10 s of the window.
   `scripts/perf/reduce_sample.py` reads it and prints the 20 frames of the app's own image (lines
   with `(in Diduny DEV)` or `(in Diduny Perf)`) with the highest sample counts on the main thread
   (`com.apple.main-thread`), and the total main-thread samples that are not in `mach_msg` /
   `__CFRunLoopServiceMachPort` wait (= "busy main-thread samples").

**Files** (`<sha>` = `git rev-parse --short=10 HEAD`, plus `-dirty` if `git status --porcelain` lists
tracked changes; a dirty run is never cited in `results.md`):

- `build/perf/<scenario>-<sha>[-<label>][-rN].csv` — columns
  `t_s,process,pid,cpu_pct,idle_wakeups,rss_mb`.
- `build/perf/<scenario>-<sha>[-<label>][-rN].txt` — the summary, one `key=value` per line:
  `scenario, seconds, sha, label, run, app, app_build_path, engine, macos (sw_vers), hw (sysctl hw.model),
  on_ac (pmset -g batt), cpu_avg_app, cpu_max_app, cpu_avg_coreaudiod, cpu_max_coreaudiod,
  cpu_avg_windowserver, cpu_max_windowserver, wakeups_per_s_app, wakeups_per_s_coreaudiod,
  wakeups_per_s_windowserver, wakeups_source, footprint_start_mb, footprint_end_mb, footprint_peak_mb,
  busy_main_samples, top_frames (one line, `;`-separated `frame:count`), created_rows`, plus one key per
  optional flag (`fs_writes_<file>`, `disk_<file>_bytes`, `sockets_start`, `sockets_end`,
  `heap_<class>`, `log_count`), and `notes=` for anything skipped.
- `build/perf/<scenario>-<sha>[-<label>][-rN].sample.txt` — the raw `sample` output.

**Common setup for every scenario.** Check that the machine is on AC power (`pmset -g batt`; on battery
write `on_ac=no` and continue). Quit every Diduny process with the scenario's process name
(`osascript -e 'quit app "NAME"'`, then `pkill -x` after 10 s). Launch with
`open -n -a "/Applications/NAME.app" --args --perf-bridge`. Wait until the process exists, then wait
the settle time. Do not touch mouse or keyboard. Keep other apps as they are.

**Scenarios**

| Scenario | App | Default seconds | Setup | Measured window |
|---|---|---|---|---|
| `idle` | Diduny DEV | 300 | Launch, settle 60 s. No window open, no audio playing (check `pmset -g assertions` for no "PreventUserIdleSystemSleep" by an audio app; else note it). | App idle in the menu bar. |
| `audio-playing` | Diduny DEV | 300 | Launch, settle 60 s. Start `afplay -v 0.05 build/perf/fixtures/speech-10min.m4a` in a loop for the whole window (volume low). The fixture is made once by `scripts/perf/make_audio_fixture.sh`: `say -v <a Ukrainian or English voice that exists> -f scripts/perf/fixtures/speech.txt -o build/perf/fixtures/speech.aiff`, then `afconvert -f m4af -d aac` and repeat to ≥ 10 min with `sox` if present, else play the file in a loop. `speech.txt` is about 1 500 words of public-domain or self-written text in the repo. | Diduny idle while another process plays audio (the meeting-join detector and Core Audio listeners work here). |
| `meeting` | Diduny DEV | 600 | Launch, settle 30 s. Check the meeting engine (section 2.1, "Cloud cost"). Start `afplay` of the speech fixture in a loop. Bridge `perf.meeting.toggle`, wait until `perf.state` says recording (poll ≤ 30 s, else exit 4). | Meeting recording with system audio playing speech. At the end: bridge `perf.meeting.toggle`, wait until the state is idle (≤ 120 s), stop `afplay`, record `created_rows`. |
| `silent-dictation` | Diduny DEV | 20 | Launch, settle 30 s. Check the dictation engine. Bridge `perf.dictation.toggle`, wait for recording state. | Dictation that hears only room silence. At the end: bridge `perf.dictation.cancel`; check the state is idle and the clipboard was not changed (`pbpaste` before and after). |
| `library-large` | Diduny Perf | 60 | If the Perf library has no fixture marker, or `--reset-fixture` is given: quit the app and run the fixture generator (2.5) with 3 000 recordings. Launch, settle 30 s. Bridge `perf.open` `recordings`, wait 5 s. | Scripted use: 0–10 s list open and still; 10–30 s `perf.library.search` with the text growing by one character each 200 ms over the strings `зустріч`, then cleared, then `meeting`; 30–50 s `perf.library.select` index 0…19, one each second; 50–60 s still. |

Secondary scenarios. Sibling specs may name scenarios from the merged plan. Support them with the
same collectors:

| Name | Setup |
|---|---|
| `live-replay` | runs the replay tool (2.6) and the collectors on Diduny Perf at the same time |
| `calendar` | `idle` on Diduny DEV with `--log-count '[CalendarBlocks] applied'`; default 600 s |
| `batch` | Diduny DEV, bridge `perf.open` `recordings`, then a file transcription of `speech-10min.m4a` through the CLI or the Recordings import path the spec names, with a local engine; add `--sockets --disk` |
| `clipboard` | Diduny Perf, `pbcopy` of 200 generated texts at 2/s, then bridge `perf.open` `clipboard` |
| `settings-open` | Diduny Perf, bridge `perf.open` with the settings section the item names, window kept open |
| `stop-meeting` | the last 30 s of `meeting`, measured from the stop command |
| `typing`, `mouse`, `permission-guide` | need real keyboard or mouse input or System Settings. Do not automate. Write the steps from the spec into `results.md` under "Owner checks". |

`scripts/perf/scenarios.md` repeats this table in plain steps so a person can run a scenario by hand.

**Exit codes:** 0 done; 2 bad arguments; 3 cloud engine set; 4 the app did not reach the expected state;
5 the app quit or crashed during the window (then attach the newest `~/Library/Logs/DiagnosticReports/NAME*`
file name to `notes=`).

### 2.4 `scripts/perf/compare.sh <before> <after>`

- `<before>` and `<after>` are summary files, or prefixes such as `build/perf/idle-1a2b3c4d5e-baseline`.
  With a prefix, the script takes every `…-rN.txt` that matches and uses the **median** of each metric.
- Output: a Markdown table with columns `metric | before | after | Δ | Δ%`, for every numeric key both
  files have, then one line `verdict=ok` or `verdict=regression: <metrics>`.
- Regression rule (beyond noise). A metric regresses when the after value is worse by more than both
  limits: `cpu_avg_*` > +10 % and > +0.3 percentage points; `wakeups_per_s_*` > +10 % and > +2/s;
  `footprint_end_mb` and `footprint_peak_mb` > +5 % and > +5 MB; `busy_main_samples` > +15 % and > +20.
  If the baseline has 3 runs, also widen each limit to the spread (max − min) of the 3 baseline runs.
- Exit code 0 for ok, 1 for a regression, 2 for bad input. The table goes to stdout so it can be pasted
  into `results.md`.

### 2.5 Library fixture generator (3 000 recordings)

- Generator code: `DidunyTests/Support/LibraryFixture.swift`, plus the same file added to the app target
  under `#if DEBUG` (or a shared file listed in both targets in `project.yml`; regenerate the project
  with `./scripts/generate_project.sh`). It writes through the real `RecordingsLibraryStorage`,
  `NotesStore` and batch storage APIs, so the files have today's exact format.
- API: `LibraryFixture.write(into appDirectory: URL, recordings: Int = 3000, seed: UInt64 = 42)`.
  Deterministic: the same seed gives the same rows, ids, dates and text.
- Content: 70 % dictations (50–400 words), 25 % meetings (30–120 min, 20–80 KB transcript with speaker
  segments, 1–3 transcript versions), 5 % voice translations; dates spread over the last 730 days;
  language mix about 60 % Ukrainian, 40 % English, built from a word list in the repo (no real data);
  30 % of rows with a note; 10 batches with items in mixed states; tags on 20 % of rows; a 1-second
  silent WAV (16 kHz mono) for 10 % of rows so "has playable audio" is true for some rows.
- App use: launch argument `--perf-library-fixture=<count>` (DEBUG only). The app runs the generator
  at launch before the library loads **only** when `Bundle.main.bundleIdentifier` ends with `.perf`
  and the app directory is empty or holds the file `perf-fixture.marker`. In every other case it logs
  "perf fixture refused" and does nothing. `--reset-fixture` in `measure.sh` removes and rewrites only
  that Perf folder, and only if `perf-fixture.marker` is in it.
- Tests use the generator on a temp directory (for example 2 000 or 3 000 rows) for counting and
  equality tests.
- Check: a unit test writes 3 000 rows to a temp folder, loads them with a new storage instance and gets
  3 000 rows, the expected count of notes and batches, and the same ids for the same seed.

### 2.6 Meeting token replay tool (3 hours)

- App side (DEBUG only): launch argument `--perf-replay-meeting=<hours>,<speed>,<csvPath>`. After launch
  it opens the live meeting panel in meeting mode with no audio capture, as `UITestScript.emit` does
  today (`Diduny/App/UITestStateFixtures.swift`), and feeds generated tokens through the same entry the
  realtime engine uses (`RealtimeToken` into the live transcript store and the overlay).
- Generated meeting: deterministic seed; 2–4 speakers; turns of 5–40 words; about 150 words per minute;
  a 3-hour run is about 27 000 words and about 1 800 turns; each turn first arrives as provisional
  tokens, then as final tokens, as the proxy sends them; 10 % of turns in the other language.
- Time: `<speed>` = 60 plays 3 hours in 3 minutes. Batches arrive every `0.5 s / speed × 60`.
- Output: for each batch, one CSV row `batch_index,turn_count,word_count,handle_ms` to `<csvPath>`;
  `handle_ms` is the main-thread time from the arrival of the batch until the panel's model is updated,
  measured with `Log.perf` signpost intervals (add `Log.perf` as an `OSSignposter` in
  `Diduny/Core/Utilities/Logger.swift` if it does not exist).
- Script: `scripts/perf/replay_meeting_tokens.sh [hours=3] [speed=60]` launches Diduny Perf with the
  argument, runs `measure.sh live-replay <duration> --no-launch` at the same time, waits for the end
  line in the CSV, quits the app and prints p50 and p95 `handle_ms` for turns 0–100, 500–700 and
  1 600–1 800, and `footprint_end_mb`. The first number pair shows whether the cost grows with the
  meeting length (it should be flat after MEET items).
- Check: a unit test of the generator gives the requested turn and word counts for 0.1 h and 3 h.

### 2.7 XCTest measure blocks

Use them only where a number in a test helps a reviewer, and never as a pass/fail gate:

- Library: `search`, the merged and sorted list, usage rows, `hasTranscript` on the 3 000-row fixture
  (`XCTClockMetric`, `XCTMemoryMetric`).
- `LiveTranscriptStore.finalTranscriptText` after 3 hours of replayed tokens (`XCTClockMetric`,
  `XCTCPUMetric`).
- `WordDiff` error count on a 2 000-word pair.
- `DebouncedFileWriter`: 1 000 `schedule` calls in a loop (`XCTClockMetric`).

Rules: put them in classes whose names end with `PerfTests`; `XCTMeasureOptions.iterationCount = 3`; do
not commit `.xcbaseline` files (CI runners differ). The pass/fail checks are **counters**, not times:
"0 writes in 10 s", "1 Keychain read per start", "compares 1 row", and so on, as each spec states.

### 2.8 `scripts/check_perf_rules.sh` (CI guard)

- Rules are lines in the script in the form `id|path ERE|line ERE|message` (one rule per line in a
  here-doc, so no bash arrays of maps are needed). The script runs `grep -rnE` over `Diduny/` (and
  `DidunyCLI/` where a rule says so), skips `DidunyTests/`, keeps hits whose path matches the path ERE,
  and drops hits that are allowed.
- Allowed: (a) a line in `scripts/perf_rules_allowlist.txt` of the form `id|path|exact trimmed line
  text` (line numbers are not used, so edits above a line do not break it); (b) the same line or the
  line above it has `// perf-rule: <id> ok — <reason>`.
- Count rules (marked `count` in the rule line, for example `transcript-access`): the allowlist line is
  `id|path|count=N`; the rule fails if a file has more hits than N (ratchet: the number may go down,
  never up).
- Start in ratchet mode: `scripts/check_perf_rules.sh --write-allowlist` writes every current hit into
  the allowlist, so the first run on unchanged code passes. Each item that removes a hit also removes
  its allowlist line in the same commit. The script prints `stale allowlist line: …` for a line that no
  longer matches anything and fails with exit 1, so the allowlist cannot keep dead lines.
- Output: `path:line: [id] message` per violation; exit 0 = clean, 1 = violations or stale lines,
  2 = script error. Runs in under 2 s.
- **Rules.** Start with the rules of the merged plan below. Then read each sibling spec's guard rules
  and add them; when a sibling spec uses the same `id`, its pattern wins. Record in the T3 commit body
  which spec each rule came from.

  | id | Hit (line ERE, path) | Guards |
  |---|---|---|
  | `sc-content` | `SCShareableContent\.(excludingDesktopWindows|current)` outside `ShareableContentCache.swift` | meeting join detection |
  | `task-per-buffer` | `Task \{` on a line that also has `appendPCM16` | audio hot path |
  | `poll-loop` | `while !Task\.isCancelled` in `Core/Services/` | every new polling loop is reviewed |
  | `urlsession` | `URLSession\(configuration:` | shared sessions |
  | `readiness-direct` | `LiveEngineReadinessSource\(\)` in `Features/`; `SFSpeechRecognizer\(` and `AppleBenchmarkEngine\(\)\.availability\(\)` outside the readiness cache; `ProviderKeyStore\.shared\.(hasKey|key\(for)` in `Features/` | `EngineReadinessCache` |
  | `global-monitor` | `addGlobalMonitorForEvents` with `.mouseMoved`, `.scrollWheel` or `.leftMouseDragged` on the line | mouse handlers |
  | `transcript-access` (count) | `\.(transcriptionText|transcriptSegments|transcriptHistory)\b` | library caching layer |
  | `sync-hint` | `saveMetadataSynchronously\(\)` or `saveMetadata\(\)` with no `changed:` | row-hint item |
  | `formatter` | `(DateFormatter|ISO8601DateFormatter|NumberFormatter)\(\)`, `NSRegularExpression\(`, `NSDataDetector\(` on a line that is not a `static let` | pages |
  | `defaults-observer` | `UserDefaults\.didChangeNotification` outside `DefaultsChangeBus.swift` and `AgentSettingsSync.swift` | settings pages |
  | `view-timer` | `Timer\.publish\(` in `Features/` | views |
  | `view-init-work` | `(@State private var|private let) \w+ = ` in `Features/` with `\.discover\(\)|\.load\(\)|\.bundled\(\)|\.availability\(\)|Data\(contentsOf|FileManager\.default\.|SecItem` on the line | views |

- Self-test: `scripts/test_check_perf_rules.sh` makes a temp tree with one hit and one allowed line per
  rule, runs the guard on it (option `--root DIR`) and checks the exit codes and output lines.
- CI wiring in `.github/workflows/test.yml`: a new job that does not depend on the `changes` filter, so
  it also runs on PRs that change only docs:
  ```yaml
  perf-rules:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
      - name: Performance guard rules
        run: |
          bash scripts/test_check_perf_rules.sh
          bash scripts/check_perf_rules.sh
  ```
  Use only `grep -E`, `sed`, `awk`, `find` options that work on both GNU (Ubuntu) and BSD (macOS).

### 2.9 Baseline protocol

1. Bring the branch up to date: `git fetch origin && git merge origin/main` (merge commit if needed),
   push. The baseline commit is the branch head at this point, after the tooling commits T1–T4 and
   before the first app change. It is main plus the calendar dedup fix plus DEBUG-only tooling, so it
   is "main-equivalent" for performance. Write its sha into `baseline.md`.
2. Build and install both identities from that commit (section 2.1).
3. Run every scenario 3 times: `measure.sh <scenario> 0 --label baseline --run N` for N = 1, 2, 3 and for
   `idle`, `audio-playing`, `meeting`, `silent-dictation`, `library-large`; then
   `replay_meeting_tokens.sh 3 60` 3 times. Leave 60 s between runs. Do not run other heavy work on
   the machine during the runs (no `xcodebuild` in parallel).
4. Also run once, for the gates named in the specs: `meeting --heap CloudRealtimeService` after 5 short
   meetings (if a spec asks), `calendar 600`, `batch --sockets --disk` (with a local engine),
   `library-large --xctrace Allocations` (if a spec asks for an Allocations run).
5. Write `docs/specs/perf/baseline.md`:
   - commit sha, date, macOS version and build, hardware model, Xcode version, AC power yes/no,
     engines used, which scenarios were blocked and why;
   - one table per scenario: rows = metrics from the summary, columns = run 1, run 2, run 3, median,
     spread;
   - the top 10 main-thread frames of the median run;
   - the replay table (p50/p95 per turn range, footprint).
6. Commit `docs(perf): baseline measurements` and push.

---

## 3. Order of work

### 3.0 Item index (first step of the implementation)

Read the four sibling specs. Make a table at the top of `docs/specs/perf/results.md` with one row per
item: `id | title | spec risk | depends on | scenario | phase (below) | status`. Status starts as
`todo`. Use it to track the run. If an item's spec gives no risk, use "medium". If it gives no
scenario, use `idle`.

### 3.1 Phases

| Phase | Commits | Content | Parallel? |
|---|---|---|---|
| 0 | none | Pre-checks (section 5). | — |
| 1 | T1 `chore(perf): measurement scripts` · T2 `chore(perf): perf bridge and fixtures (DEBUG only)` · T3 `ci(perf): guard rules` · T4 `test(perf): measure blocks for current code` (optional) | Section 2. | No. Everything waits for it. |
| 2 | B1 `docs(perf): baseline measurements` | Section 2.9. | No. |
| 3 | C1 `test(perf): characterization tests for all items` | One commit with the safety tests of every item (3.3). Must pass on unchanged app code. | No. |
| 4 | one per item | **Low-risk idle items**: every IDLE item that its spec marks low risk and that does not use a shared type from phase 6; the low-risk timer and polling items of SET and CAL (for example a calendar debounce, a view timer). Hints from the plan: agent status and settings sync (P02), mouse-move handler and clipboard poll (P03), permission-guide and typing-test timers (P04), small engine fixes (P12). | Yes, see 3.4. |
| 5 | one per item | **Leaks and release on stop**: items that make a service, socket, capture stream, task or timer go away when a recording, a failed start or a cancel ends. Hints: capture lifecycle on failure paths (P06), realtime service internals (P09), start and stop paths release what they created (P10), remote media cancel and temp files (P13). | Network items in sequence; others parallel. |
| 6 | one per shared type | **Shared components**, each with its own tests and no consumer yet except the ones its spec puts in the same commit: `DebouncedFileWriter` (01-idle), `EngineReadinessCache` (02), the library caching layer LIB-0 (04, expected to be `libraryRevision`, derived caches, id index, notes index; plan P16), and any other shared type a spec defines (for example the cached `LiveTranscriptStore` text, shared HTTP sessions, `OrderedAudioFeed`). | The three named types are independent of each other. |
| 7 | one per item | **Consumers** of phase 6: vocabulary evidence and batch progress on `DebouncedFileWriter`; readiness users (provider routing, live panels, settings and benchmark pages); library, notes, clipboard and settings pages; meeting join monitor on events (plan P05, medium risk); audio hot path; live meeting panels; selection button and typing hints; local model memory. | See 3.2 and 3.4. |
| 8 | one per item, each alone | **Risky items**, one at a time, each with a full suite run and a measurement before the next: calendar items that write to the user's calendars (CAL rewrite loop guard, plan EC4), row edits that compare only the changed row (plan P27), library load sharing buffers and WAL checkpoint at quit (plan P28), then **LIB-5 delete journal format 2 last and alone** (plan P29). | No. |
| 9 | R1 `chore(release): highlights, article, GIF for the performance release` | Section 8. | No. |

An item goes into phase 8 if its spec marks it high risk, or if it changes how user data is written,
deleted or recovered. Otherwise its spec risk and its dependencies decide phase 4, 5 or 7.

### 3.2 Dependencies across specs

Arrows mean "must be committed before". They come from the merged plan; a sibling spec's own
"depends on" lines are added to them.

```
T1-T4 → B1 → C1 → everything below

Storage chain (one at a time, in this order, all in RecordingsLibraryStorage.swift):
  LIB-0 (caching layer) → NOTE-1 (notes timer skips unchanged ticks)
        → row-hint item (only the changed row is compared) → buffer sharing + WAL checkpoint
        → LIB-5 (delete journal format 2) = last app commit of the PR

DebouncedFileWriter (01-idle)
  → vocabulary evidence item (01)          → selection button / typing hints item (VocabularyStore)
  → batch progress durability (03 or 04)   ← remote media cancel / temp files item (same service file) must come first
  → CLIP-1 (clipboard index write queue)   ← the transcript text view item in 04 (same palette files) must come first
  → MOD items that touch FileTranscriptionBatchService

EngineReadinessCache (02)
  ← realtime service internals (NET; same BenchmarkEngines.swift file)
  → provider routing (DICT/NET), live meeting panels (MEET), library page readiness (LIB),
    SET benchmark page, settings readiness users

Shared HTTP sessions (NET) → audio hot path (CloudTranscriptionService.swift, same file)
Realtime service internals (NET) → start/stop paths release what they created (DICT/MEET)

Live meeting panels (MEET) ← replay tool (T2), mouse-move item (IDLE; same EdgeCommandPanelController),
                             audio hot path, EngineReadinessCache, cached LiveTranscriptStore text
Calendar linker (CAL) uses libraryRevision if LIB-0 has landed; otherwise it keeps its fallback trigger.
  Recommended: LIB-0 before the CAL linker item.
Library pages (LIB) → transcript text view (LIB) → CLIP-1
Library pages (LIB, OverviewView/BillingSettingsSection) → SET pages that touch the same files
SET pages (AppNameCache, DefaultsChangeBus) → selection button / typing hints item
Benchmark results item (SET or MOD) → local model memory (MOD; same benchmark files)
```

### 3.3 Characterization tests (commit C1)

- For every item, take the "safety tests" or "must not change" list from its spec and write the tests
  that can be written against **today's** API. They pin today's behaviour: same search results as
  `Recording.matchesSearch`, same final transcript text, same calendar block notes, same journal
  recovery result, same file bytes, and so on.
- A test that needs a new API (for example a counter that does not exist yet) is written in the item's
  own commit instead. Write its behaviour half now if possible.
- The delete-journal crash matrix (fail at step k for every step) and the "format-1 journal written by
  today's code recovers" test belong here, because they must pass on today's code.
- Run the full unit suite with the CI command (section 4.2). It must pass with no app change. A test
  that fails on today's code shows either a wrong test or a current bug. Fix the test if it is wrong.
  If today's code has a bug, do not fix it here: mark the test `XCTExpectFailure("bug: …")`, write the
  bug under "Found bugs" in `results.md`, and continue.

### 3.4 Parallel worktrees (optional)

You may work on independent tracks in parallel worktrees to save time. Rules:

- Make each worktree from the PR branch **after** phases 1–3 and after the shared types it needs are
  committed on the PR branch: `git worktree add ../perf-<track> -b perf/<track> fix/calendar-duplicate-invites`.
- Tracks that may run in parallel: **Audio and meeting** (join monitor, capture lifecycle, audio hot
  path); **Network and engines** (sessions → realtime → start/stop → readiness → model memory);
  **Floating UI** (mouse/clipboard poll → live panels → selection/typing); **Pages** (permission and
  typing timers, calendar, library pages → text view → clipboard, settings, benchmark).
  The **storage chain** never runs in parallel with another track that touches
  `RecordingsLibraryStorage.swift`, `LibraryDatabase.swift` or `NotesService.swift`. Phase 8 never runs
  in parallel.
- Bring a track back with `git switch fix/calendar-duplicate-invites && git merge --no-ff perf/<track>`
  (no rebase, no squash), then run the full suite and the guard again before pushing. Push only the PR
  branch. Track branches stay local, except a held item (section 4.3).
- Do not run two `measure.sh` at the same time, and do not measure while another worktree builds.
- If in doubt, work in sequence. Sequence is always allowed.

---

## 4. Loop for each work package

### 4.1 Steps

For each item, in the order of section 3:

1. **Read** the item in its sibling spec, completely: files, change, "must not change", tests,
   scenario, manual checks, flags such as UNVERIFIED. Read the code it names. Write your assumptions
   for the item into `results.md` under the item heading (2–5 lines).
2. **Safety tests.** Confirm that the item's characterization tests from C1 exist. Add any missing test
   that can run on the old code, run it, and see it pass on the old code before you change app code.
3. **Implement** the smallest change the spec describes. Touch only the files the spec names, plus the
   allowlist and tests. Remove only code that becomes unused through this change.
4. **Class tests**:
   `xcodebuild test … -only-testing:DidunyTests/<ClassName>` with the flags of 4.2, for every test class
   the spec names and every class you added.
5. **Related tests only.** Do not run the full suite after each item. Run, with `-only-testing`, the
   test classes of step 4 plus every test class that uses a type or file the item changed
   (`grep -rl '<TypeName>' DidunyTests DidunyUITests`). Run the related UI test only when the item
   changes a UI flow. The **full suite** (CI command of 4.2, must end with `** TEST SUCCEEDED **`) runs
   only: after every 10th item, before each merge of `origin/main`, for each phase 8 item, and once
   before the final push. If a full run fails, find the item that broke it (bisect the last 10 commits)
   and fix it before the next item. CI on each push also runs the full suite: a red CI run stops the
   next item until it is fixed.
6. **Guard**: `bash scripts/check_perf_rules.sh` exits 0. Remove allowlist lines that the item made stale.
7. **Measure**: install the new build of the identity the scenario uses, run
   `scripts/perf/measure.sh <item scenario> 0 --label <ITEM-ID>` (3 runs if the result is within the
   baseline spread), then `scripts/perf/compare.sh build/perf/<scenario>-<baseline sha>-baseline build/perf/<scenario>-<sha>-<ITEM-ID>`.
   Append to `results.md` under the item: the compare table, `verdict=`, the build sha. Also run `idle`
   once after every 3 items to catch a regression in a place the item did not aim at.
8. **Manual checks** from the spec. Do the ones a script can do (launch the app, read logs, read files,
   run the CLI, count log lines). Write each one that needs a person (sound, screen look, System
   Settings, another app's UI, real calendar accounts) into `results.md` under "Owner checks", with the
   exact steps and the expected result.
9. **Commit** (format below). Update the item's status in the index table of `results.md` in the same
   commit.
10. **Push**: `git push origin fix/calendar-duplicate-invites` (fast-forward only). If the push is
    rejected, `git fetch` and `git merge origin/fix/calendar-duplicate-invites`, run the related tests, push.
11. **Every 5 items, or once a day**: `git fetch origin && git merge origin/main`, run the full suite and
    the guard, push.

### 4.2 Commands

Unit tests, exactly as CI runs them (`.github/workflows/test.yml`, job `unit-tests`):

```bash
xcodegen generate --quiet
set -o pipefail
mkdir -p build/screenshots
TEST_RUNNER_SCREENSHOT_DIR="$PWD/build/screenshots" \
TEST_RUNNER_DIDUNY_UI_TESTS=1 \
xcodebuild test \
  -project Diduny.xcodeproj \
  -derivedDataPath build/DerivedData \
  -scheme "Diduny DEV" \
  -destination "platform=macOS,arch=arm64" \
  -resultBundlePath build/TestResults-$(date +%s).xcresult \
  DEV_APP_NAME="Diduny Tests" \
  DEV_BUNDLE_ID=ua.com.rmarinsky.diduny.dev.testing \
  CODE_SIGN_IDENTITY=- CODE_SIGN_STYLE=Manual DEVELOPMENT_TEAM= \
  ONLY_ACTIVE_ARCH=YES SKIP_REMOTE_MEDIA_RUNTIME=YES \
  | tee build/xcodebuild-test.log | grep -E "error:|warning: .*failed|Test Case .*(failed|passed)|Executed|\*\* TEST" || true
grep -q "\*\* TEST SUCCEEDED \*\*" build/xcodebuild-test.log
```

For one class add `-only-testing:DidunyTests/<ClassName>`. The test host is "Diduny Tests" with its own
bundle id, so tests never touch the DEV or production data.

UI tests (job `ui-tests`, scheme "Diduny UI Tests") take over the screen. Run them locally once at the
end of phase 7 and once at the end (section 8), with the command in `test.yml`, only when no person
uses the Mac. CI runs them on every push anyway.

The guard: `bash scripts/check_perf_rules.sh`. Its self-test: `bash scripts/test_check_perf_rules.sh`.

### 4.3 When to stop and report instead of guessing

Stop work on the item, keep everything already committed, and write a note in `results.md` under
"Stopped items" (what the spec says, what the code shows, file and line, what you would need) when:

- the spec marks a point UNVERIFIED and the code contradicts it (for example a function the spec
  describes does not exist, does other work, or a "single caller" has more callers);
- a characterization test cannot pass on old code for a reason you cannot explain;
- the change would need a format change, a data delete or a feature removal that section 1 or section 6
  does not allow;
- a merge conflict with `origin/main` touches the item's behaviour and both sides cannot be kept.

Then go on with the next item that does not depend on the stopped one.

A finished item whose measurement shows a regression (`verdict=regression`), or that shows no gain and
has medium or high risk, is **not** merged into the PR branch. Keep it on a local branch
`perf/held/<ITEM-ID>`, push that branch (`git push origin perf/held/<ITEM-ID>`, no PR), and write the
numbers and the branch name in `results.md` under "Held items". The owner decides. Correctness items
(leaks, failure paths) need no CPU gain; their gain is the test.

### 4.4 Commit message format

```
perf(<area>): <what changed, plain words, ≤ 72 chars> [<ITEM-ID>[, <ITEM-ID>]]

<2–6 lines: what was slow or leaked, what the code does now, what stays the same.>
Removed because unused after this change: <symbols> (or "none").

Tests: <test classes run>; full suite: <passed (<N> tests) | not run, next at item <k>>.
Guard: check_perf_rules.sh clean; allowlist −<n> lines.
Measure (<scenario>, median of <k>): <metric> <before> → <after>; <metric> <before> → <after>.
Owner checks: <none | listed in results.md>

Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>
```

`<area>`: `idle`, `calendar`, `meeting`, `dictation`, `network`, `models`, `library`, `notes`,
`clipboard`, `settings`, `audio`, `storage`. Tooling commits use `chore(perf)`, `ci(perf)`,
`test(perf)`, `docs(perf)` with the same trailer.

### 4.5 `results.md` layout

```
# Performance results
## Item index            (table from 3.0, status per item)
## Pre-checks            (section 5 results)
## <ITEM-ID> — <title>   (one heading per item: assumptions, compare table, verdict, sha, notes)
## Summary per scenario  (baseline median vs final median, compare.sh output, one table per scenario)
## Owner checks          (steps that need a person)
## Held items            (branch, numbers, reason)
## Stopped items         (spec vs code, file:line, what is needed)
## Found bugs            (bugs seen in today's code, not fixed here)
## Rows created by measurements (ids in the DEV library)
```

---

## 5. Pre-checks before coding (phase 0)

Write the results under "Pre-checks" in `results.md`. These checks are information for the owner;
they do not change the plan unless the app does not start.

### 5.1 Permission onboarding on macOS 27

Apple changed the privacy panes on macOS 27.x: Accessibility is presented as "System & App Protection
Override" or "Device Control and Data Access" in some builds, listen-only event taps are gated by
Input Monitoring, and event posting is a separate permission (Apple forum thread 857997). Diduny uses
Accessibility for paste and the caret logo, and global key monitors for push-to-talk.

1. Record `sw_vers` and the Xcode version.
2. Build and install a fresh identity that has no permission yet:
   `DEV_APP_NAME="Diduny PermCheck" DEV_BUNDLE_ID=ua.com.rmarinsky.diduny.dev.permcheck ./scripts/dev_install.sh`.
   Launch it.
3. Check by script what you can: the onboarding window appears (`osascript` System Events window list
   if the runner has Accessibility; else a `screencapture -x` image if the runner has Screen Recording;
   else note "not checkable"); the app's own permission checks report "not granted"
   (`log show --last 2m --predicate 'process == "Diduny PermCheck"'`); each "Open System Settings"
   link the onboarding uses opens a pane that exists on this macOS (run the same
   `x-apple.systempreferences:` URLs with `open` and check with `osascript` which pane System Settings
   shows).
4. Do not grant permissions by hand and do not use `tccutil` on the real identities. After the check,
   quit the PermCheck app. Its folder holds no user data; leave it.
5. Write for the owner: what works, what could not be checked, and these steps to do by hand: grant
   Accessibility (or its new name) and Input Monitoring to "Diduny PermCheck", then check that
   push-to-talk (Right Option hold) starts dictation and that auto-paste pastes into TextEdit.
6. If a link opens a pane that does not exist, or the app crashes, write it under "Found bugs". Do not
   fix it in this work; the owner decides.

### 5.2 Apple DictationTranscriber and Ukrainian (information only)

No engine change in this PR. Only record the facts. Use a throw-away Swift file in `$TMPDIR` (not in
the repo):

```swift
import Speech
if #available(macOS 26.0, *) {
    let uk = Locale(identifier: "uk_UA")
    print("dictation supported:", await DictationTranscriber.supportedLocales.map(\.identifier).contains { $0.hasPrefix("uk") })
    print("dictation equivalent:", await DictationTranscriber.supportedLocale(equivalentTo: uk)?.identifier ?? "nil")
    print("dictation installed:", await DictationTranscriber.installedLocales.map(\.identifier).contains { $0.hasPrefix("uk") })
    print("speech transcriber uk:", await SpeechTranscriber.supportedLocale(equivalentTo: uk)?.identifier ?? "nil")
}
```

Run with `swift <file>`. If an API name differs on this SDK, adapt the call and note it. Do not start an
asset download (`AssetInventory` install requests). Expected from research on macOS 27.3:
DictationTranscriber lists `uk_UA`; SpeechTranscriber does not. Record what you see.

---

## 6. Owner decisions

The implementer applies the **recommended default** of each decision unless the owner wrote a different
answer on its "Owner answer:" line before the run, or changes it during the run in a commit to this
file. An empty "Owner answer:" means "use the default". The old plan ids are in parentheses; find the
sibling-spec item that covers the topic.

**D-1. Safety poll for meeting detection (A1).** Meeting detection moves from constant polling to
system notifications. Keep one check every 30 s as a safety net in the first release?
Recommended: **yes**. If a notification is missed, a join prompt comes at most 30 s late.
Owner answer:

**D-2. Live preview may drop old audio when local Whisper falls behind (A10).** Recommended: **yes**.
The saved recording is complete; only the live preview skips. Today the backlog grows without limit.
Owner answer:

**D-3. Leave two audio-copy optimizations for later (A13, A14).** Recommended: **yes, leave them**.
Small gain, and they touch the stop path that must never lose audio.
Owner answer:

**D-4. A meeting that fails to start may delete its own in-progress folder (A6).** Recommended: **only
when that folder holds zero audio frames**. Otherwise the folder stays and shows as "needs recovery" as
today.
Owner answer:

**D-5. Delete leftover YouTube download temp folders older than 24 h at launch (B11).** Recommended:
**yes**. They are downloads, not recordings. A folder that a stored batch still points to is kept.
Owner answer:

**D-6. The "unload model when idle" setting also covers Parakeet and the speaker model, renamed "local
models" (B13, B14).** Recommended: **yes**. Memory is freed after idle; the first use after idle takes
a few seconds to reload. Needs English and Ukrainian strings.
Owner answer:

**D-7. Benchmark loads Whisper once per run instead of per clip (B22).** Recommended: **no change now**.
The "load" column keeps its meaning.
Owner answer:

**D-8. An unfinished Google sign-in ends after 10 minutes (B9).** Recommended: **yes**. The local
listener port is closed; the sign-in shows as cancelled.
Owner answer:

**D-9. Split long files into windows for Whisper (B12).** Recommended: **no**. Text at window borders
could change.
Owner answer:

**D-10. A batch's intermediate status may be written up to 0.5 s late (B1, C14).** Recommended: **yes**.
A crash can lose a status label, never a resume point: job id, download and recording id are still
written at once.
Owner answer:

**D-11. Keep only the last N transcript versions (C, Q1).** Recommended: **no, keep all**. Memory is
saved by sharing buffers instead.
Owner answer:

**D-12. Delete `recordings_metadata.pre-sqlite.json` and `*.unreadable-*.json` automatically (C, Q2).**
Recommended: **never automatically**. They stay until removed by hand.
Owner answer:

**D-13. Load transcripts only on demand ("Stage B") in this PR (C, Q3).** Recommended: **no**. A later
PR, only if library memory is still over about 100 MB after the buffer-sharing item.
Owner answer:

**D-14. Up to 30 s of typing evidence may be lost in a crash (C, Q4).** Recommended: **yes**. Proposals
and the word list are not affected.
Owner answer:

**D-15. Delete `AgentResults/*.json` older than 24 h at start (C12d).** Recommended: **yes**. They are
answers to CLI commands that timed out.
Owner answer:

**D-16. At quit: WAL checkpoint yes, `VACUUM` no (C12b).** Recommended: **checkpoint yes, VACUUM no**.
The `-wal` file shrinks; the main file is never rewritten whole.
Owner answer:

**D-17. Start notes at once when a transcript finishes through a row update (C4 point 5).**
Recommended: **no**. Timing stays as today (within a minute).
Owner answer:

**D-18. "Hide in this app" also stops Diduny from switching on that app's accessibility tree (D4).**
Recommended: **yes**. The caret logo may then not find the caret in that app.
Owner answer:

**D-19. A drag that ends at its start point no longer counts as a text selection (D11).** Recommended:
**yes**. Such a drag selects almost nothing.
Owner answer:

**D-20. A copy made by a script while the Mac is idle may appear in clipboard history up to 2 s late
(D13).** Recommended: **yes**. Copies by the user are not affected.
Owner answer:

**D-21. Leave the correction countdown bar as it is (D12).** Recommended: **yes**.
Owner answer:

**D-22. With the calendar block note turned off, a Busy block's notes may still hold one marker line
(EC4).** Recommended: **yes**. Without it, a provider that drops the URL gets a new block on every pass.
Owner answer:

**D-23. Check on real Exchange and Google accounts that a Diduny Busy block keeps its URL after sync
(EC4).** Recommended: **owner runs it before the PR merges**. The fix ships either way; the answer says
how urgent it was. The implementer lists the steps under "Owner checks".
Owner answer:

**D-24. A new browser-calendar event may show up to 5 minutes late while that browser is in the
background and nothing changed for 3 minutes (EC5).** Recommended: **yes**. It goes back to 60 s when
the browser is in front or a read differs.
Owner answer:

**D-25. Recordings older than 30 days link to a late-added calendar event only after a relaunch
(EC3).** Recommended: **yes**. Manual linking works at any time.
Owner answer:

**D-26. A Busy block for a change 2–8 weeks ahead may come up to 10 minutes late when no calendar
notification arrives (EC2).** Recommended: **yes**. The normal path is the notification, within
seconds.
Owner answer:

**D-27. Drop stored browser meetings older than 90 days (EC6).** Recommended: **yes**. That is longer
than the 30-day linking window; the file stops growing.
Owner answer:

**D-28. Total text limit for clipboard history (50 MB, oldest first) (EL9).** Recommended: **not in this
PR**. Only the background write is done; retention "Never" still deletes nothing.
Owner answer:

**D-29. The microphone test in Audio settings stops after 30 s (ES7).** Recommended: **yes**. The mic
cannot stay on after the page is left.
Owner answer:

**D-30. Add SwiftLint to CI (the repo has a config that nothing runs).** Recommended: **no**. The rules
live in `check_perf_rules.sh`.
Owner answer:

**D-31. Remove unused code from section 7, or run Periphery for a full list.** Recommended: **keep
everything in this PR; no Periphery run**. The owner approves items one by one for a later commit.
Owner answer:

**D-32. Release label.** This scope is a new user-facing improvement, so the PR moves from
`release:patch` to `release:minor` (section 8). Recommended: **minor**.
Owner answer:

When an answer is "no" for an item that deletes data (D-4, D-5, D-15, D-27), the item is done without
the delete part, as its spec describes, and `results.md` says so.

---

## 7. Unused code candidates — do not remove without owner approval

Nothing in this list may be removed in this PR (D-31). Paths are under `Diduny/`.

| # | Symbol | Where | Evidence | Note |
|---|---|---|---|---|
| X1 | `onRecordingStarted`, `onRecordingStopped` | `Core/Services/MeetingRecorderService.swift` | 2 hits each (declaration, call); no subscriber | — |
| X2 | `flushInterval`, `lastFlushTime` | `Core/Services/SystemAudioCaptureService.swift` | only effect is the log "Audio buffer auto-flush"; nothing is flushed | the log is misleading |
| X3 | `onCaptureStarted` | set in `MeetingRecorderService.startRecording` | only writes a log line | could be a direct log |
| X4 | `lastRecordingStats.1` | `MeetingRecorderService.swift` (~218) | always written as 0 | 3 readers; check before touching |
| X5 | `RecordingsLibraryStorage.setCalendarCandidates(id:candidates:)` | `Core/Storage/RecordingsLibraryStorage.swift` (~950) | definition only; 0 tests | — |
| X6 | `shortPrefix` | `Core/Models/Recording.swift` (~353) | definition only | — |
| X7 | `TranscriptSegment.isFinal`, and through it stored `TranscriptSegment.tokens` | `Core/Models/RealtimeTranscription.swift` (~43, 64–66) | `isFinal`: definition only; `tokens`: two test assertions | removing `tokens` frees every token of a meeting; it is a model change |
| X8 | `LibraryDatabase.readCompleteRecordings(in:)` | `Core/Storage/LibraryDatabase.swift` (~236) | definition + 2 tests; comment says "for the CLI", the CLI calls `readLibrary` | **keep** until the CLI's intent is checked |
| X9 | `pruneExpiredRecordingsIfEnabled()` | `RecordingsLibraryStorage.swift` (~1717) | private wrapper, 2 callers | not dead; could be inlined |
| X10 | `LivePairLayout` | `Features/DictationOverlay/DictationLiveContent.swift` (~116) | 1 line in the whole repo | — |
| X11 | `isMouseOverProposal()` | `Features/TypingHints/TypingHintPresenter.swift` (~225) | 1 line in the whole repo | — |
| X12 | `panelShape` (private) | `Features/DictationOverlay/LivePanelView.swift` (~242) | declared, never read in the file | other views have their own `panelShape`; check each |

Checked and in use (not candidates): `sampleCount`, `delegateCallCount`, `systemBufferCount`,
`rawAudioCallbackCount`, `Recording.matchesSearch` (reference for search tests), both
`compressToFLAC` overloads, `isSystemInputActive`, `onMixedSamples`.

Code that becomes unused through an item is removed in that item's commit (rule 1.6). The plan expects:
`CloudRealtimeService._sharedSession` and `sharedSession()`; both `longRunningSession` lazy properties;
the three `JSONSerialization` blocks in the realtime `parseResponse`; `RecordingsLibraryView.searchIndex`
and `rebuildSearchIndex()`; `TypingTestView.timer` and `now`; the per-view defaults observers;
`BrowserCalendarSettingsView.discover()`. Confirm with grep in the commit that nothing else uses them.

Limits of this list: earlier scans checked only some files and names; a name used only by its own
tests counted as used. It is not complete.

---

## 8. Definition of done for PR #148

1. **CI green**: the `Tests` workflow (unit tests, UI tests, `perf-rules`) and the `Release label check`
   workflow pass on the last pushed commit (`gh pr checks 148`).
2. **Guard clean**: `scripts/check_perf_rules.sh` exits 0; the allowlist has no stale lines.
3. **Results**: `docs/specs/perf/results.md` has, for each of `idle`, `audio-playing`, `meeting`,
   `silent-dictation`, `library-large` and `live-replay`, the baseline median and the final median (3
   runs on the last commit), the `compare.sh` table and `verdict=ok`. Every item in the index is `done`,
   `held`, `stopped` or `deferred by spec`, each with a reason.
4. **No regression**: no scenario has `verdict=regression` against the baseline.
5. **Release.** CLAUDE.md requires every PR to be ready for a release. This scope is user-facing, so:
   - change the label: `gh pr edit 148 --remove-label release:patch --add-label release:minor`;
   - `Diduny/Resources/ReleaseHighlights.json`: new entries in English and Ukrainian, plain words about
     what the user notices (less CPU and battery while idle, smoother long meetings, faster large
     library, the calendar duplicate fix already in this PR), and the changed settings from section 6
     (for example D-6 "local models"). Validate with
     `python3 scripts/release_highlights.py validate Diduny/Resources/ReleaseHighlights.json`;
   - `ReleaseArticle.md` (UK + EN, with the front matter `features:` keys from `ARTICLE_FEATURES` in
     `scripts/release_highlights.py`), written with the `release-article` skill; validate with
     `python3 scripts/release_highlights.py validate-article ReleaseArticle.md`;
   - a new `Diduny/Resources/ReleaseDemo.gif` and one GIF per article section in `release-article/`,
     made as CLAUDE.md describes (`release-demo/scenario.js`, `python3 scripts/render_release_gif.py`),
     from demo data only (the Perf identity's fixture library and the replay tool are good sources).
     If the machine cannot record the screen (no Screen Recording permission for the runner), write
     the exact recording steps under "Owner checks" and leave the GIF for the owner; the release-label
     check will fail until it exists, which is correct.
6. **PR description** (`gh pr edit 148 --title … --body-file …`): title covers the scope, for example
   `perf: lower idle CPU, memory and wakeups; one Busy block per duplicate invitation`. Body: the GIF at
   the top, a short summary, the results table (one row per scenario: metric, baseline, final, Δ%), the
   list of done/held/stopped items, the owner decisions used, the owner checks, and the end line
   `🤖 Generated with [Claude Code](https://claude.com/claude-code)`.
7. **Branch state**: merged with the latest `origin/main` (merge commit, no rebase), pushed, no force
   push, nothing pushed to `main`, no tag created.
8. **Release build** compiles and has no perf tooling in it (section 2.2 check).

---

## 9. Handoff: machine setup and where to start

The machine needs:

- macOS 14 or later (macOS 27 for the section 5.1 check); Apple silicon (CI and the commands use
  `arch=arm64`); AC power during measurements.
- Xcode (the version CI's `macos-26` image uses or newer) selected with `xcode-select`; command line
  tools; `xcodegen` (`brew install xcodegen`); `python3`; `git`.
- `gh` signed in with push access to `rmarinsky/Diduny` (`gh auth status`).
- "Diduny DEV" installed from `./scripts/dev_install.sh` with Microphone, Screen Recording and
  Accessibility granted by the owner, and a local engine (Apple speech or Parakeet) ready for dictation
  and meetings. Without them, the DEV scenarios are marked blocked and the work goes on.
- Optional: password-less `sudo` for `powermetrics` and `fs_usage` (else these numbers are skipped).

Get the branch:

```bash
git clone https://github.com/rmarinsky/Diduny.git && cd Diduny     # or cd into an existing clone
git fetch origin
git switch fix/calendar-duplicate-invites                           # tracks origin/fix/calendar-duplicate-invites
git pull --ff-only
git merge origin/main                                               # merge, never rebase
./scripts/generate_project.sh
gh pr view 148                                                      # confirm the PR is open and this is its branch
```

Start here:

1. Read this file, then `CLAUDE.md`, then the four sibling specs `01-idle.md` … `04-library-notes-pages.md`.
2. Section 5 pre-checks → write `results.md` with the item index (3.0) and the pre-check results.
3. Section 2 tooling, commits T1–T4, push.
4. Section 2.9 baseline, commit B1, push.
5. Section 3.3 characterization tests, commit C1, push.
6. Phases 4–8 with the loop of section 4.
7. Section 8, then report: done, held, stopped items, owner checks, and the results table.
