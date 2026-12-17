# Performance baseline

> Correction (item 30): `busy_main_samples` in the tables below came from a `reduce_sample.py` that counted a second run-loop wait branch as busy. Corrected values are in `results.md`, section "Measurement tool fix" (for example library-large runs 25 / 393 / 685 → 21 / 25 / 24). Other numbers are unaffected.

Branch `fix/calendar-duplicate-invites` (PR #148) at **7370077b8d**: main plus the calendar dedup fix plus
the DEBUG-only perf tooling (T1–T4). No app behaviour change yet: this is the "before" for every item.

## Environment

| | |
|---|---|
| Commit | 7370077b8d |
| Date | 2026-12-17 |
| macOS | 27.2.1 (26B131) |
| Hardware | MacBookPro18,1, Apple M1 Pro, 16 GB |
| Xcode | 27.3 (27C47) |
| AC power | yes |
| Identities | DEV `ua.com.rmarinsky.diduny.dev` (idle, audio-playing, calendar, live-replay); Perf `ua.com.rmarinsky.diduny.dev.perf` (library-large fixture) |
| Signing | ad hoc (no team on this Mac) |
| Engines | no local engine is ready and no permission is granted on this Mac (see Blocked) |

## Blocked scenarios

| Scenario | Why | Who |
|---|---|---|
| `meeting`, `meeting --minimized` | Needs Screen Recording and Microphone permission and a ready local engine (Apple speech or Parakeet); the screen of this Mac is locked during the run and the dialogs cannot be answered. Cloud engines are not allowed (README "Cloud cost"). | owner |
| `silent-dictation` | Needs Microphone permission and a local engine; same reason. | owner |
| `batch --sockets --disk` | `--disk` needs `sudo fs_usage`; no sudo here. Needs a local engine. | owner |
| `meeting --heap CloudRealtimeService` | Needs 5 real meetings. | owner |
| `library-large --xctrace Allocations` | No spec asks for it in this run. | — |

## Notes on the runs

- Every scenario ran 3 times with 60 s between runs, except `calendar` (once, as the README asks).
- The first attempt at `library-large` r1 stopped with "another Diduny app runs with --perf-bridge":
  the DEV app from the `audio-playing` runs was still open. The script now quits both apps between
  groups; `library-large` was then run again from r1 with `--reset-fixture`.
- One `idle` r2 run was taken while the worktree had a tracked change (`-dirty` label); it is not used.
  `idle` r2 was run again on the clean tree (the file used here).
- The `calendar` run was stopped once by the agent's 30-minute command limit at its start and run
  again from the beginning.
- `library-large` r1 ran right after `--reset-fixture` (cold fixture): its footprint (187 MB) is lower
  than r2/r3 (278 MB). r2/r3 are the warm state; compare items against the median.
- `wakeups_per_s_coreaudiod` jumps to 342/s in some runs: it follows the system audio state, not
  Diduny (the same value shows in runs with and without the library window).
- In `library-large`, the top main-thread frames are the perf bridge itself (`UITestBridge.handle`,
  `PerfBridge.writeReply`): the scenario drives the window through it. They are measurement cost.
- `live-replay` is `replay_meeting_tokens.sh 3 60` (3 turns per batch, 60 batches per minute;
  360 batches up to about 1 800 turns). `handle_ms` p95 is already flat over the length of the meeting
  (≈ 3 ms at turns 0–100 and at 1 600–1 800): the MEET-1 claim "today it grows ≥ 5×" (UNVERIFIED in
  the spec) does not hold on this machine for this replay.
- `calendar`: `log_count` counts "[CalendarBlocks] applied". It is 0: the DEV identity has no Calendars
  permission on this Mac, so no calendar is read and no busy block is written. The run still shows the
  timers that run with no calendar (`AgentCommandCenter.writeStatus`, the clipboard poll). The calendar
  read cost itself needs the owner's Mac (CAL-1, CAL-2, CAL-3 owner checks).

## Results

### audio-playing

Files: `audio-playing-7370077b8d-baseline-r1.txt`, `audio-playing-7370077b8d-baseline-r2.txt`, `audio-playing-7370077b8d-baseline-r3.txt`; seconds=300

| metric | r1 | r2 | r3 | median | spread |
|---|---|---|---|---|---|
| cpu_avg_app | 0.67 | 0.66 | 0.66 | 0.66 | 0.01 |
| cpu_max_app | 1.1 | 1.2 | 0.9 | 1.1 | 0.3 |
| cpu_avg_coreaudiod | 11.76 | 11.78 | 11.77 | 11.77 | 0.02 |
| cpu_avg_windowserver | 0.23 | 0.22 | 0.21 | 0.22 | 0.02 |
| wakeups_per_s_app | 5.67 | 3.08 | 6.2 | 5.67 | 3.12 |
| wakeups_per_s_coreaudiod | 60.2 | 0.77 | 0.72 | 0.77 | 59.48 |
| footprint_start_mb | 56.6 | 56.8 | 56.6 | 56.6 | 0.2 |
| footprint_end_mb | 56.6 | 56.8 | 56.5 | 56.6 | 0.3 |
| footprint_peak_mb | 61.8 | 62 | 61.8 | 61.8 | 0.2 |
| busy_main_samples | 17 | 0 | 55 | 17 | 55 |

Top main-thread frames (r1)

  1. `thunk for @escaping @callee_guaranteed @Sendable (@guaranteed NSTimer) -> ()` (1 samples)
  2. `closure #1 in ClipboardHistoryService.retentionChanged()` (1 samples)
  3. `static MainActor.assumeIsolated<A>(_:file:line:)` (1 samples)
  4. `closure #1 in static MainActor.assumeIsolated<A>(_:file:line:)` (1 samples)
  5. `partial apply for thunk for @callee_guaranteed () -> (@out A, @error @owned Error)` (1 samples)
  6. `thunk for @callee_guaranteed () -> (@out A, @error @owned Err` (thunk for @callee_guaranteed () -> (@out A, @error @owned Err samples)


### idle

Files: `idle-7370077b8d-baseline-r1.txt`, `idle-7370077b8d-baseline-r2.txt`, `idle-7370077b8d-baseline-r3.txt`; seconds=300

| metric | r1 | r2 | r3 | median | spread |
|---|---|---|---|---|---|
| cpu_avg_app | 0.62 | 0.62 | 0.62 | 0.62 | 0 |
| cpu_max_app | 0.9 | 1 | 1.1 | 1 | 0.2 |
| cpu_avg_coreaudiod | 1.13 | 1.17 | 1.16 | 1.16 | 0.04 |
| cpu_avg_windowserver | 0.2 | 0.33 | 0.41 | 0.33 | 0.21 |
| wakeups_per_s_app | 1.9 | 4.12 | 0.41 | 1.9 | 3.71 |
| wakeups_per_s_coreaudiod | 1 | 342 | 1 | 1 | 341 |
| footprint_start_mb | 60.4 | 58.1 | 56.9 | 58.1 | 3.5 |
| footprint_end_mb | 58 | 58.1 | 56.9 | 58 | 1.2 |
| footprint_peak_mb | 62.4 | 62 | 62.2 | 62.2 | 0.4 |
| busy_main_samples | 0 | 0 | 13 | 0 | 13 |

Top main-thread frames (r1)

  1. `thunk for @escaping @callee_guaranteed @Sendable (@guaranteed NSTimer) -> ()` (2 samples)
  2. `closure #1 in ClipboardHistoryService.retentionChanged()` (2 samples)
  3. `static MainActor.assumeIsolated<A>(_:file:line:)` (2 samples)
  4. `closure #1 in static MainActor.assumeIsolated<A>(_:file:line:)` (2 samples)
  5. `partial apply for thunk for @callee_guaranteed () -> (@out A, @error @owned Error)` (2 samples)
  6. `thunk for @callee_guaranteed () -> (@out A, @error @owned Err` (thunk for @callee_guaranteed () -> (@out A, @error @owned Err samples)


### library-large

Files: `library-large-7370077b8d-baseline-r1.txt`, `library-large-7370077b8d-baseline-r2.txt`, `library-large-7370077b8d-baseline-r3.txt`; seconds=60

| metric | r1 | r2 | r3 | median | spread |
|---|---|---|---|---|---|
| cpu_avg_app | 1.09 | 1.03 | 1.13 | 1.09 | 0.1 |
| cpu_max_app | 5.4 | 4 | 6.4 | 5.4 | 2.4 |
| cpu_avg_coreaudiod | 1.2 | 1.16 | 1.24 | 1.2 | 0.08 |
| cpu_avg_windowserver | 0.17 | 0.17 | 0.19 | 0.17 | 0.02 |
| wakeups_per_s_app | 0.57 | 1.5 | 1.88 | 1.5 | 1.31 |
| wakeups_per_s_coreaudiod | 342 | 342 | 342 | 342 | 0 |
| footprint_start_mb | 186.8 | 277.9 | 278.5 | 277.9 | 91.7 |
| footprint_end_mb | 187.3 | 278.3 | 279 | 278.3 | 91.7 |
| footprint_peak_mb | 226 | 278.4 | 279 | 278.4 | 53 |
| busy_main_samples | 25 | 393 | 685 | 393 | 660 |

Top main-thread frames (r1)

  1. `thunk for @escaping @callee_guaranteed @Sendable (@in_guaranteed Notification) -> ()` (10 samples)
  2. `closure #1 in UITestBridge.start()` (10 samples)
  3. `static MainActor.assumeIsolated<A>(_:file:line:)` (10 samples)
  4. `closure #1 in static MainActor.assumeIsolated<A>(_:file:line:)` (10 samples)
  5. `partial apply for thunk for @callee_guaranteed () -> (@out A, @error @owned Error)` (10 samples)
  6. `thunk for @callee_guaranteed () -> (@out A, @error @owned Error)` (10 samples)
  7. `pa` (pa samples)


### live-replay

Files: `live-replay-7370077b8d-baseline-r1.txt`, `live-replay-7370077b8d-baseline-r2.txt`, `live-replay-7370077b8d-baseline-r3.txt`; seconds=190

| metric | r1 | r2 | r3 | median | spread |
|---|---|---|---|---|---|
| cpu_avg_app | 45.02 | 42.95 | 46.84 | 45.02 | 3.89 |
| cpu_max_app | 91.3 | 91.4 | 91.4 | 91.4 | 0.1 |
| cpu_avg_coreaudiod | 1.06 | 0.99 | 1.03 | 1.03 | 0.07 |
| cpu_avg_windowserver | 0.7 | 0.67 | 0.71 | 0.7 | 0.04 |
| wakeups_per_s_app | 1.74 | 2.82 | 2.36 | 2.36 | 1.08 |
| wakeups_per_s_coreaudiod | 342 | 342 | 342 | 342 | 0 |
| footprint_start_mb | 291.5 | 283.8 | 283.8 | 283.8 | 7.7 |
| footprint_end_mb | 545 | 545.5 | 544.5 | 545 | 1 |
| footprint_peak_mb | 545 | 545.6 | 544.6 | 545 | 1 |
| busy_main_samples | 0 | 0 | 0 | 0 | 0 |
| replay_batches | 360 | 360 | 360 | 360 | 0 |
| replay_p50_ms_0_100 | 2.28 | 2.19 | 2.31 | 2.28 | 0.11 |
| replay_p50_ms_1600_1800 | 2.42 | 2.55 | 2.3 | 2.42 | 0.25 |
| replay_p50_ms_500_700 | 2.44 | 2.24 | 2.33 | 2.33 | 0.2 |
| replay_p95_ms_0_100 | 3.21 | 3.13 | 2.69 | 3.13 | 0.52 |
| replay_p95_ms_1600_1800 | 3.07 | 4.58 | 3.46 | 3.46 | 1.51 |
| replay_p95_ms_500_700 | 3.04 | 3.05 | 4.48 | 3.05 | 1.45 |


### calendar (one run, 600 s)

File: `calendar-7370077b8d-baseline.txt`

| metric | value |
|---|---|
| cpu_avg_app | 0.63 |
| cpu_max_app | 1.1 |
| cpu_avg_coreaudiod | 1.23 |
| cpu_max_coreaudiod | 1.4 |
| cpu_avg_windowserver | 0.20 |
| cpu_max_windowserver | 4.4 |
| wakeups_per_s_app | 9.92 |
| wakeups_per_s_coreaudiod | 342.00 |
| wakeups_per_s_windowserver | 0.01 |
| wakeups_source | top |
| footprint_start_mb | 56.7 |
| footprint_end_mb | 56.6 |
| footprint_peak_mb | 61.9 |
| footprint_tool | 57 |
| busy_main_samples | 14 |
| log_count | 0 |

Top main-thread frames:

  1. `thunk for @escaping @callee_guaranteed @Sendable (@guaranteed NSTimer) -> ()` (2 samples)
  2. `closure #1 in AgentCommandCenter.start()` (2 samples)
  3. `static MainActor.assumeIsolated<A>(_:file:line:)` (2 samples)
  4. `closure #1 in static MainActor.assumeIsolated<A>(_:file:line:)` (2 samples)
  5. `partial apply for thunk for @callee_guaranteed () -> (@out A, @error @owned Error)` (2 samples)
  6. `thunk for @callee_guaranteed () -> (@out A, @error @owned Error)` (2 samples)
  7. `closure #1 in closure #1 in AgentCommandCenter.start()` (2 samples)
  8. `AgentCommandCenter.writeStatus()` (2 samples)
  9. `protocol witness for Encodable.encode(to:) in conformance AgentCommandProtocol.Status` (2 samples)
  10. `closure #1 in ClipboardHistoryService.retentionChanged()` (2 samples)

