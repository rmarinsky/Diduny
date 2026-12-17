#!/bin/bash
# One entry point for every performance measurement (docs/specs/perf/00-README.md section 2.3).
#
#   scripts/perf/measure.sh <scenario> <seconds> [--run N] [--label L] [--app NAME] [--no-launch]
#                           [--fs] [--disk] [--sockets] [--heap CLASS] [--log-count TEXT]
#                           [--xctrace TEMPLATE] [--minimized] [--reset-fixture]
#
# Scenarios: idle, audio-playing (audio), meeting, silent-dictation (dictation-silent),
# library-large (library), calendar, clipboard, settings-open, live-replay, stop-meeting.
# <seconds> = 0 uses the scenario's default. Output goes to build/perf/ (ignored by git).
#
# Exit codes: 0 done; 2 bad arguments; 3 cloud engine set; 4 the app did not reach the expected
# state; 5 the app quit or crashed during the window.
#
# Runs with macOS /bin/bash 3.2: no associative arrays, no mapfile.
set -u

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
PERF_DIR="$ROOT/build/perf"
SCRIPTS="$ROOT/scripts/perf"
mkdir -p "$PERF_DIR"

usage() { sed -n '2,15p' "$0" >&2; exit 2; }
[ $# -ge 2 ] || usage

scenario="$1"; seconds="$2"; shift 2
case "$scenario" in
  audio) scenario=audio-playing ;;
  dictation-silent) scenario=silent-dictation ;;
  library) scenario=library-large ;;
esac
case "$seconds" in ''|*[!0-9]*) echo "seconds must be a number" >&2; exit 2 ;; esac

run=""; label=""; app=""; launch=1; opt_fs=0; opt_disk=0; opt_sockets=0; heap_class=""
log_text=""; xctrace=""; minimized=0; reset_fixture=0; settings_section="general"
while [ $# -gt 0 ]; do
  case "$1" in
    --run) run="$2"; shift ;;
    --label) label="$2"; shift ;;
    --app) app="$2"; shift ;;
    --no-launch) launch=0 ;;
    --fs) opt_fs=1 ;;
    --disk) opt_disk=1 ;;
    --sockets) opt_sockets=1 ;;
    --heap) heap_class="$2"; shift ;;
    --log-count) log_text="$2"; shift ;;
    --xctrace) xctrace="$2"; shift ;;
    --minimized) minimized=1 ;;
    --reset-fixture) reset_fixture=1 ;;
    --section) settings_section="$2"; shift ;;
    *) echo "unknown option: $1" >&2; exit 2 ;;
  esac
  shift
done

# Scenario defaults: app, seconds, settle time.
settle=60
case "$scenario" in
  idle) def_app="Diduny DEV"; def_s=300; settle=60 ;;
  audio-playing) def_app="Diduny DEV"; def_s=300; settle=60 ;;
  meeting) def_app="Diduny DEV"; def_s=600; settle=30 ;;
  stop-meeting) def_app="Diduny DEV"; def_s=30; settle=30 ;;
  silent-dictation) def_app="Diduny DEV"; def_s=20; settle=30 ;;
  library-large) def_app="Diduny Perf"; def_s=60; settle=30 ;;
  calendar) def_app="Diduny DEV"; def_s=600; settle=60; [ -n "$log_text" ] || log_text="[CalendarBlocks] applied" ;;
  clipboard) def_app="Diduny Perf"; def_s=120; settle=30 ;;
  settings-open) def_app="Diduny Perf"; def_s=60; settle=30 ;;
  live-replay) def_app="Diduny Perf"; def_s=180; settle=0 ;;
  *) echo "unknown scenario: $scenario" >&2; exit 2 ;;
esac
[ -n "$app" ] || app="$def_app"
[ "$seconds" -gt 0 ] || seconds="$def_s"
if [ -n "${PERF_SETTLE:-}" ]; then settle="$PERF_SETTLE"; fi

app_path="/Applications/$app.app"
bundle_id=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' "$app_path/Contents/Info.plist" 2>/dev/null || true)
if [ -z "$bundle_id" ]; then echo "$app_path is not installed (see 00-README.md section 2.1)" >&2; exit 2; fi
app_support="$HOME/Library/Application Support/$bundle_id"

sha=$(git -C "$ROOT" rev-parse --short=10 HEAD)
if [ -n "$(git -C "$ROOT" status --porcelain --untracked-files=no)" ]; then sha="$sha-dirty"; fi
base="$scenario-$sha"
[ -n "$label" ] && base="$base-$label"
[ -n "$run" ] && base="$base-r$run"
csv="$PERF_DIR/$base.csv"
summary="$PERF_DIR/$base.txt"
sample_file="$PERF_DIR/$base.sample.txt"
tmp="$PERF_DIR/.tmp-$base"
rm -rf "$tmp"; mkdir -p "$tmp"

notes=""
add_note() { if [ -z "$notes" ]; then notes="$1"; else notes="$notes; $1"; fi; }
kv() { printf '%s=%s\n' "$1" "$2" >> "$summary"; }
note_log() { printf '[measure %s] %s\n' "$(date +%H:%M:%S)" "$*" >&2; }

# ---------------------------------------------------------------- data safety (section 2.1)

backup_dev_metadata() {
  local src="$HOME/Library/Application Support/ua.com.rmarinsky.diduny.dev"
  [ -d "$src" ] || return 0
  if ls -d "$PERF_DIR"/backup/dev-appsupport-* >/dev/null 2>&1; then return 0; fi
  local dest="$PERF_DIR/backup/dev-appsupport-$(date -u +%Y%m%dT%H%M%SZ)"
  mkdir -p "$dest"
  # Every file except audio, at the top level and in Notes/ and Batches/.
  (cd "$src" && find . -maxdepth 2 -type f \
      ! -iname '*.wav' ! -iname '*.m4a' ! -iname '*.flac' ! -iname '*.mp3' ! -iname '*.caf' ! -iname '*.aac' \
      \( -path './*' \) -print 2>/dev/null) | while IFS= read -r file; do
    case "$file" in
      ./*/*) case "$file" in ./Notes/*|./Batches/*) ;; *) continue ;; esac ;;
    esac
    mkdir -p "$dest/$(dirname "$file")"
    cp -p "$src/$file" "$dest/$file"
  done
  note_log "backed up DEV metadata to $dest"
}

# ---------------------------------------------------------------- helpers

app_pid() { pgrep -x "$app" | head -1; }

quit_app() {
  local pid
  pid=$(app_pid)
  [ -n "$pid" ] || return 0
  osascript -e "quit app \"$app\"" >/dev/null 2>&1 || true
  local i=0
  while [ $i -lt 10 ] && pgrep -x "$app" >/dev/null; do sleep 1; i=$((i + 1)); done
  pkill -x "$app" 2>/dev/null || true
  sleep 1
}

other_bridge_apps() {
  # Only one Diduny DEBUG app with --perf-bridge at a time: both identities listen on one name.
  ps -axo pid=,command= | grep -- '--perf-bridge' | grep -v grep | grep -v "/$app.app/" || true
}

launch_app() {
  local extra="${1:-}"
  if [ -n "$(other_bridge_apps)" ]; then
    echo "another Diduny app runs with --perf-bridge; quit it first" >&2; exit 2
  fi
  quit_app
  # shellcheck disable=SC2086
  open -n -a "$app_path" --args --perf-bridge $extra
  local i=0
  while [ $i -lt 30 ] && [ -z "$(app_pid)" ]; do sleep 1; i=$((i + 1)); done
  if [ -z "$(app_pid)" ]; then echo "$app did not start" >&2; exit 4; fi
}

bridge() { "$SCRIPTS/bridge.sh" "$1"; }

wait_state() { # job want timeout
  local job="$1" want="$2" timeout="$3" i=0 state
  while [ $i -lt "$timeout" ]; do
    state=$(bridge "{\"cmd\":\"perf.state\",\"job\":\"$job\"}" 2>/dev/null || true)
    [ "$state" = "$want" ] && return 0
    sleep 1; i=$((i + 1))
  done
  return 1
}

# CPU time of a process in seconds, from `ps -o cputime=` ([[dd-]hh:]mm:ss.ss).
cputime_s() {
  ps -o cputime= -p "$1" 2>/dev/null | awk '{
    t=$1; d=0; if (index(t,"-")>0) { split(t,a,"-"); d=a[1]; t=a[2] }
    n=split(t,p,":"); s=0; for (i=1;i<=n;i++) s=s*60+p[i]; printf "%.3f", s + d*86400 }'
}

footprint_mb() { # pid key
  vmmap --summary "$1" 2>/dev/null | awk -v key="$2" '
    index($0, key) == 1 { v=$NF; u=substr(v,length(v)); n=substr(v,1,length(v)-1)+0
      if (u=="K") n=n/1024; else if (u=="G") n=n*1024; else if (u=="B") n=n/1048576
      printf "%.1f", n; exit }'
}

engine_of_app() {
  # Mode engine selections of the app (ModeDefaults keys hold the provider id).
  defaults read "$bundle_id" 2>/dev/null | grep -iE 'providerID|provider\.|engine' | tr -d ' ;"' | head -20 | tr '\n' ',' | sed 's/,$//'
}

is_cloud_engine() {
  printf '%s' "$1" | grep -qiE 'cloud|diduny|elevenlabs|soniox|proxy'
}

# ---------------------------------------------------------------- setup

: > "$summary"
note_log "scenario=$scenario seconds=$seconds app=$app base=$base"
on_ac=yes
pmset -g batt | head -1 | grep -q "AC Power" || { on_ac=no; add_note "on battery"; }
runner_busy=$(pgrep -f 'Runner.Worker' | wc -l | tr -d ' ')
[ "$runner_busy" = "0" ] || add_note "a GitHub Actions runner job ran on this Mac during the run"

case "$app" in "Diduny DEV") backup_dev_metadata ;; esac

engine=""
case "$scenario" in
  meeting|stop-meeting|silent-dictation)
    engine=$(engine_of_app)
    if is_cloud_engine "$engine"; then
      echo "set a local engine for DEV first (engine: $engine)" >&2; exit 3
    fi ;;
esac

if [ "$scenario" = "library-large" ]; then
  marker="$app_support/perf-fixture.marker"
  case "$bundle_id" in *.perf) ;; *) echo "library-large needs the Perf identity" >&2; exit 2 ;; esac
  if [ "$reset_fixture" = 1 ] && [ -f "$marker" ]; then
    quit_app
    rm -rf "$app_support"
    note_log "removed the Perf fixture folder"
  fi
fi

created_before=""
count_rows() {
  if command -v diduny-dev >/dev/null 2>&1; then
    diduny-dev meetings list 2>/dev/null | awk '{print $1}' | sort
  else
    sqlite3 "$app_support/library.sqlite" 'select id from recordings' 2>/dev/null | sort
  fi
}
[ "$scenario" = "meeting" ] && created_before=$(count_rows)

if [ "$launch" = 1 ]; then
  extra=""
  if [ "$scenario" = "library-large" ] && [ ! -f "$app_support/perf-fixture.marker" ]; then
    extra="--perf-library-fixture=3000"
    note_log "the app writes the 3 000-row fixture at launch"
  fi
  launch_app "$extra"
  case "$scenario" in
    idle|audio-playing|calendar|meeting|stop-meeting|silent-dictation)
      sleep 3
      bridge '{"cmd":"perf.windows.close"}' >/dev/null 2>&1 || add_note "could not close the launch window" ;;
  esac
  note_log "settle ${settle}s"
  sleep "$settle"
fi
PID=$(app_pid)
[ -n "$PID" ] || { echo "$app is not running" >&2; exit 4; }

case "$scenario" in
  idle|calendar)
    if pmset -g assertions | grep -q "PreventUserIdleSystemSleep.*coreaudiod\|PreventUserIdleSystemSleep named: \"com.apple.audio"; then
      add_note "audio assertion active at start"
    fi ;;
esac

afplay_pid=""
start_audio() {
  local fixture="$PERF_DIR/fixtures/speech-10min.m4a"
  [ -f "$fixture" ] || "$SCRIPTS/make_audio_fixture.sh" >&2
  ( while true; do afplay -v 0.05 "$fixture"; done ) &
  afplay_pid=$!
}
stop_audio() {
  [ -n "$afplay_pid" ] || return 0
  kill "$afplay_pid" 2>/dev/null || true
  pkill -P "$afplay_pid" afplay 2>/dev/null || true
  pkill -x afplay 2>/dev/null || true
  afplay_pid=""
}
trap 'stop_audio' EXIT

clip_before=""
case "$scenario" in
  audio-playing) start_audio ;;
  meeting)
    start_audio
    bridge '{"cmd":"perf.meeting.toggle"}' >/dev/null || true
    wait_state meeting recording 30 || { stop_audio; echo "meeting did not start recording" >&2; exit 4; } ;;
  silent-dictation)
    clip_before=$(pbpaste | shasum | cut -c1-12)
    bridge '{"cmd":"perf.dictation.toggle"}' >/dev/null || true
    wait_state voice recording 30 || { echo "dictation did not start recording" >&2; exit 4; } ;;
  library-large)
    bridge '{"cmd":"perf.open","section":"recordings"}' >/dev/null || { echo "bridge did not answer" >&2; exit 4; }
    sleep 5 ;;
  settings-open)
    bridge "{\"cmd\":\"perf.open\",\"section\":\"$settings_section\"}" >/dev/null || { echo "bridge did not answer" >&2; exit 4; }
    sleep 5 ;;
  clipboard) ;;
esac
if [ "$minimized" = 1 ]; then
  case "$scenario" in
    meeting|live-replay)
      bridge '{"cmd":"perf.panel.minimize"}' >/dev/null 2>&1 || add_note "minimize skipped: no bridge command" ;;
  esac
fi

# ---------------------------------------------------------------- the window

ca_pid=$(pgrep -x coreaudiod | head -1)
ws_pid=$(pgrep -x WindowServer | head -1)
samples=$((seconds / 2 + 1))
for name in app coreaudiod windowserver; do
  case $name in app) p=$PID ;; coreaudiod) p=$ca_pid ;; windowserver) p=$ws_pid ;; esac
  [ -n "$p" ] || continue
  top -l "$samples" -s 2 -stats pid,cpu,idlew,mem -pid "$p" > "$tmp/top-$name.txt" 2>/dev/null &
done

cpu0_app=$(cputime_s "$PID"); cpu0_ca=$(cputime_s "$ca_pid"); cpu0_ws=$(cputime_s "$ws_pid")
t0=$(python3 -c 'import time; print(f"{time.time():.3f}")')
fp_start=$(footprint_mb "$PID" "Physical footprint:")
[ "$opt_sockets" = 1 ] && kv sockets_start "$(lsof -a -p "$PID" -i TCP 2>/dev/null | tail -n +2 | wc -l | tr -d ' ')"

disk_sizes() { # phase
  local f
  for f in "$app_support"/library.sqlite "$app_support"/library.sqlite-wal "$app_support"/library.sqlite-shm \
           "$app_support"/notes.json "$app_support"/*.journal "$app_support"/*archive*; do
    [ -e "$f" ] || continue
    kv "disk_$(basename "$f" | tr '.-' '__')_$1_bytes" "$(stat -f %z "$f")"
  done
  local yt
  yt=$(du -sk "${TMPDIR:-/tmp}"/diduny-youtube-audio-* 2>/dev/null | awk '{s+=$1} END {print s+0}')
  kv "disk_youtube_tmp_$1_kb" "$yt"
}
[ "$opt_disk" = 1 ] && disk_sizes start

log_pid=""
if [ -n "$log_text" ]; then
  /usr/bin/log stream --style compact --process "$PID" > "$tmp/log.txt" 2>/dev/null &
  log_pid=$!
fi
fs_pid=""
if [ "$opt_fs" = 1 ]; then
  if sudo -n true 2>/dev/null; then
    sudo -n fs_usage -w -f filesys "$PID" > "$tmp/fs.txt" 2>/dev/null &
    fs_pid=$!
  else
    kv fs skipped
  fi
fi
pm_pid=""
wakeups_source=top
if sudo -n true 2>/dev/null; then
  sudo -n powermetrics --samplers tasks -i 2000 -n $((seconds / 2)) > "$tmp/powermetrics.txt" 2>/dev/null &
  pm_pid=$!
  wakeups_source=powermetrics
fi
xc_pid=""
if [ -n "$xctrace" ]; then
  xcrun xctrace record --template "$xctrace" --attach "$PID" --time-limit "${seconds}s" \
    --output "$PERF_DIR/$base.trace" >/dev/null 2>&1 &
  xc_pid=$!
fi

# Scripted use during the window.
drive_pid=""
case "$scenario" in
  library-large)
    (
      start=$(date +%s)
      elapsed() { echo $(( $(date +%s) - start )); }
      sleep 10
      # 10-30 s: type the search text one character every 200 ms, clear, the next word.
      while [ "$(elapsed)" -lt 30 ]; do
        for word in "зустріч" "meeting"; do
          n=$(printf '%s' "$word" | python3 -c 'import sys; print(len(sys.stdin.read()))')
          i=1
          while [ $i -le "$n" ]; do
            part=$(printf '%s' "$word" | python3 -c "import sys; print(sys.stdin.read()[:$i])")
            bridge "{\"cmd\":\"perf.library.search\",\"text\":\"$part\"}" >/dev/null 2>&1
            sleep 0.2; i=$((i + 1))
          done
          bridge '{"cmd":"perf.library.search","text":""}' >/dev/null 2>&1
          [ "$(elapsed)" -lt 30 ] || break
        done
      done
      # 30-50 s: select rows 0...19, one each second.
      i=0
      while [ $i -lt 20 ]; do
        bridge "{\"cmd\":\"perf.library.select\",\"index\":$i}" >/dev/null 2>&1
        sleep 1; i=$((i + 1))
      done
      # 50-60 s: still.
    ) &
    drive_pid=$! ;;
  clipboard)
    (
      i=0
      while [ $i -lt 200 ]; do
        printf 'perf clipboard entry %d %s\n' "$i" "$(date +%s)" | pbcopy
        sleep 0.5; i=$((i + 1))
      done
      bridge '{"cmd":"perf.open","section":"clipboard"}' >/dev/null 2>&1
    ) &
    drive_pid=$! ;;
esac

crashed=0
watch_window() {
  local left="$1" step
  while [ "$left" -gt 0 ]; do
    step=$(( left < 5 ? left : 5 ))
    sleep "$step"; left=$((left - step))
    if ! kill -0 "$PID" 2>/dev/null; then crashed=1; return; fi
  done
}

if [ "$seconds" -gt 10 ]; then
  watch_window $((seconds - 10))
  [ "$crashed" = 0 ] && sample "$PID" 10 -file "$sample_file" >/dev/null 2>&1
else
  sample "$PID" "$seconds" -file "$sample_file" >/dev/null 2>&1 &
  watch_window "$seconds"
  wait $! 2>/dev/null
fi

t1=$(python3 -c 'import time; print(f"{time.time():.3f}")')
if [ "$crashed" = 0 ] && kill -0 "$PID" 2>/dev/null; then
  cpu1_app=$(cputime_s "$PID")
  fp_end=$(footprint_mb "$PID" "Physical footprint:")
  fp_peak=$(footprint_mb "$PID" "Physical footprint (peak):")
  fp_tool=$(footprint -p "$PID" 2>/dev/null | awk '/Footprint:/ { for (i=1;i<=NF;i++) if ($i=="Footprint:") { print $(i+1); exit } }')
else
  crashed=1; cpu1_app=""; fp_end=""; fp_peak=""; fp_tool=""
fi
cpu1_ca=$(cputime_s "$ca_pid"); cpu1_ws=$(cputime_s "$ws_pid")
sleep 3 # the top collectors end by themselves
[ -n "$drive_pid" ] && kill "$drive_pid" 2>/dev/null
[ -n "$log_pid" ] && kill "$log_pid" 2>/dev/null
[ -n "$fs_pid" ] && sudo -n kill "$fs_pid" 2>/dev/null
[ -n "$xc_pid" ] && wait "$xc_pid" 2>/dev/null
[ "$opt_sockets" = 1 ] && [ "$crashed" = 0 ] && kv sockets_end "$(lsof -a -p "$PID" -i TCP 2>/dev/null | tail -n +2 | wc -l | tr -d ' ')"
[ "$opt_disk" = 1 ] && disk_sizes end
if [ -n "$heap_class" ] && [ "$crashed" = 0 ]; then
  kv "heap_$heap_class" "$(heap "$PID" 2>/dev/null | awk -v c="$heap_class" 'index($0, c) { print $1; exit }')"
fi

# ---------------------------------------------------------------- end of scenario

created_rows=""
case "$scenario" in
  meeting)
    bridge '{"cmd":"perf.meeting.toggle"}' >/dev/null || true
    wait_state meeting idle 120 || add_note "meeting did not return to idle within 120 s"
    stop_audio
    created_after=$(count_rows)
    created_rows=$(comm -13 <(printf '%s\n' "$created_before") <(printf '%s\n' "$created_after") | tr '\n' ' ' | sed 's/ $//') ;;
  silent-dictation)
    bridge '{"cmd":"perf.dictation.cancel"}' >/dev/null || true
    wait_state voice idle 20 || add_note "dictation did not return to idle"
    clip_after=$(pbpaste | shasum | cut -c1-12)
    [ "$clip_before" = "$clip_after" ] || add_note "clipboard changed during silent dictation" ;;
  audio-playing) stop_audio ;;
esac

# ---------------------------------------------------------------- reduce

python3 - "$tmp" "$csv" "$t0" "$PID" "$ca_pid" "$ws_pid" <<'PY' > "$tmp/top-summary.txt"
import os, sys
tmp, csv, t0, pid_app, pid_ca, pid_ws = sys.argv[1:7]
def mb(v):
    v = v.strip().rstrip("+-")
    if not v: return 0.0
    unit = v[-1]
    try: n = float(v[:-1]) if unit.isalpha() else float(v)
    except ValueError: return 0.0
    return {"K": n / 1024, "M": n, "G": n * 1024, "B": n / 1048576}.get(unit, n / 1048576 if not unit.isalpha() else n)
rows = ["t_s,process,pid,cpu_pct,idle_wakeups,rss_mb"]
out = {}
for name, pid in (("app", pid_app), ("coreaudiod", pid_ca), ("windowserver", pid_ws)):
    path = os.path.join(tmp, f"top-{name}.txt")
    samples = []
    if os.path.exists(path):
        lines = open(path, errors="replace").read().splitlines()
        for i, line in enumerate(lines):
            parts = line.split()
            if len(parts) >= 4 and parts[0] == pid:
                try: samples.append((float(parts[1]), int(parts[2].rstrip("+")), mb(parts[3])))
                except ValueError: pass
    samples = samples[1:]  # top's first CPU value is not valid
    for k, (cpu, idlew, mem) in enumerate(samples):
        rows.append(f"{(k + 1) * 2},{name},{pid},{cpu},{idlew},{mem:.1f}")
    cpus = [s[0] for s in samples]
    wakes = [s[1] for s in samples]
    out[f"cpu_max_{name}"] = f"{max(cpus):.1f}" if cpus else ""
    if wakes:
        growing = all(b >= a for a, b in zip(wakes, wakes[1:])) and wakes[-1] > wakes[0] and len(wakes) > 2 and wakes[0] > 50
        if growing:
            out[f"wakeups_per_s_{name}"] = f"{(wakes[-1] - wakes[0]) / (2 * (len(wakes) - 1)):.2f}"
        else:
            out[f"wakeups_per_s_{name}"] = f"{sum(wakes) / len(wakes) / 2:.2f}"
    else:
        out[f"wakeups_per_s_{name}"] = ""
open(csv, "w").write("\n".join(rows) + "\n")
for k, v in out.items(): print(f"{k}={v}")
PY

cpu_avg() { # c0 c1
  [ -n "$1" ] && [ -n "$2" ] || { echo ""; return; }
  python3 -c "import sys; c0,c1,t0,t1=map(float,sys.argv[1:5]); print(f'{(c1-c0)/(t1-t0)*100:.2f}')" "$1" "$2" "$t0" "$t1"
}

get_top() { grep "^$1=" "$tmp/top-summary.txt" | head -1 | cut -d= -f2-; }

if [ "$wakeups_source" = powermetrics ] && [ -s "$tmp/powermetrics.txt" ]; then
  pm_wakeups() { # process-name pattern -> intr idle averages
    awk -v pat="$1" '
      /Name +ID +CPU ms\/s/ { hdr=1; next }
      hdr && $0 ~ pat { n++; intr+=$(NF-1); idle+=$NF }
      END { if (n) printf "%.2f", (idle)/n }' "$tmp/powermetrics.txt"
  }
fi

{
  echo "scenario=$scenario"
  echo "seconds=$seconds"
  echo "sha=$sha"
  echo "label=$label"
  echo "run=$run"
  echo "app=$app"
  echo "app_build_path=$app_path"
  echo "engine=$engine"
  echo "macos=$(sw_vers -productVersion) ($(sw_vers -buildVersion))"
  echo "hw=$(sysctl -n hw.model)"
  echo "on_ac=$on_ac"
  echo "cpu_avg_app=$(cpu_avg "$cpu0_app" "$cpu1_app")"
  echo "cpu_max_app=$(get_top cpu_max_app)"
  echo "cpu_avg_coreaudiod=$(cpu_avg "$cpu0_ca" "$cpu1_ca")"
  echo "cpu_max_coreaudiod=$(get_top cpu_max_coreaudiod)"
  echo "cpu_avg_windowserver=$(cpu_avg "$cpu0_ws" "$cpu1_ws")"
  echo "cpu_max_windowserver=$(get_top cpu_max_windowserver)"
  echo "wakeups_per_s_app=$(get_top wakeups_per_s_app)"
  echo "wakeups_per_s_coreaudiod=$(get_top wakeups_per_s_coreaudiod)"
  echo "wakeups_per_s_windowserver=$(get_top wakeups_per_s_windowserver)"
  echo "wakeups_source=$wakeups_source"
  echo "footprint_start_mb=$fp_start"
  echo "footprint_end_mb=$fp_end"
  echo "footprint_peak_mb=$fp_peak"
  echo "footprint_tool=$fp_tool"
} >> "$summary"

if [ -s "$sample_file" ]; then
  python3 "$SCRIPTS/reduce_sample.py" "$sample_file" "$app" >> "$summary"
else
  echo "busy_main_samples=" >> "$summary"; echo "top_frames=" >> "$summary"
  add_note "no sample"
fi
echo "created_rows=$created_rows" >> "$summary"
if [ -n "$log_text" ]; then
  # grep -c prints 0 itself when nothing matches (and exits 1); only a missing file needs the fallback.
  log_hits=$( (grep -cF -- "$log_text" "$tmp/log.txt" 2>/dev/null || true) | head -1)
  kv log_count "${log_hits:-0}"
fi
if [ "$opt_fs" = 1 ] && [ -s "$tmp/fs.txt" ]; then
  awk '/WrData|write|WRITE/ { for (i=1;i<=NF;i++) if ($i ~ /\//) { n=split($i,p,"/"); c[p[n]]++ } }
       END { for (f in c) printf "fs_writes_%s=%d\n", f, c[f] }' "$tmp/fs.txt" >> "$summary"
fi

exit_code=0
if [ "$crashed" = 1 ]; then
  report=$(ls -t "$HOME/Library/Logs/DiagnosticReports/$app"* 2>/dev/null | head -1)
  add_note "the app quit during the window${report:+: $(basename "$report")}"
  exit_code=5
fi
echo "notes=$notes" >> "$summary"
rm -rf "$tmp"
note_log "summary: $summary"
cat "$summary" | grep -E '^(cpu_avg_app|wakeups_per_s_app|footprint_end_mb|busy_main_samples|notes)=' >&2
exit $exit_code
