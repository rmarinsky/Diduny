# Performance scenarios, by hand

`scripts/perf/measure.sh` runs these; this page lists the same steps for a person
(docs/specs/perf/00-README.md section 2.3). Quit every other Diduny build first, keep the Mac on AC
power, do not touch mouse or keyboard during the window.

| Scenario | App | Steps |
|---|---|---|
| `idle` | Diduny DEV | Launch with `--perf-bridge`. Wait 60 s. Measure 300 s with no window open and no audio playing. |
| `audio-playing` | Diduny DEV | Launch, wait 60 s. Play `build/perf/fixtures/speech-10min.m4a` with `afplay -v 0.05` in a loop. Measure 300 s. |
| `meeting` | Diduny DEV | A local engine must be set (never a cloud engine). Launch, wait 30 s, play the speech file in a loop, `bridge.sh '{"cmd":"perf.meeting.toggle"}'`, wait for `perf.state` = recording. Measure 600 s. Toggle again, wait for idle, stop the audio. The meeting stays in the DEV library: list its id in results.md. |
| `silent-dictation` | Diduny DEV | Local engine. Launch, wait 30 s, `perf.dictation.toggle`, wait for recording, measure 20 s of room silence, `perf.dictation.cancel`. The clipboard must not change. |
| `library-large` | Diduny Perf | First launch writes 3 000 generated recordings (`--perf-library-fixture=3000`). Launch, wait 30 s, `perf.open recordings`, wait 5 s. 0–10 s still; 10–30 s type `зустріч`, clear, `meeting` one character per 200 ms (`perf.library.search`); 30–50 s select rows 0…19 one per second (`perf.library.select`); 50–60 s still. |
| `live-replay` | Diduny Perf | `scripts/perf/replay_meeting_tokens.sh 3 60`: 3 hours of meeting tokens in 3 minutes into the live meeting panel. |
| `calendar` | Diduny DEV | As `idle`, 600 s, counting log lines `[CalendarBlocks] applied`. |
| `clipboard` | Diduny Perf | `pbcopy` 200 texts at 2/s, then `perf.open clipboard`. |
| `settings-open` | Diduny Perf | `perf.open <section>` (`--section`), window kept open. |
| `typing`, `mouse`, `permission-guide` | — | Need a person at the keyboard, the mouse or System Settings. Steps are in results.md under "Owner checks". |

Compare two runs with `scripts/perf/compare.sh <before prefix> <after prefix>`.
