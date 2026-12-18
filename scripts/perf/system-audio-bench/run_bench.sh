#!/bin/bash
# MEET-6: ScreenCaptureKit vs a Core Audio process tap, CPU of the capture and of the system processes it
# wakes (docs/specs/perf/02-calendar-meetings.md, MEET-6 sections 4-7). Measurement only; no app change.
#
#   scripts/perf/system-audio-bench/run_bench.sh [--seconds N] [--mode sck|tap|both]
#
# Defaults: 1800 s, both modes, one after the other. While each mode runs, the speech fixture plays in a
# loop (afplay, low volume). Writes build/perf/system-audio-bench-<mode>.txt (key=value, README 2.3 style)
# and the WAV next to it. With both modes it also prints the decision rule of spec section 7.
# First run of each mode shows a permission prompt (Screen Recording for sck, System Audio Recording Only
# for tap): run once by hand and allow it. Smoke check: --seconds 10 in both modes, WAV non-empty,
# |drift_pct| <= 1.
# Runs with macOS /bin/bash 3.2.
set -u
HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$HERE/../../.." && pwd)"
PERF_DIR="$ROOT/build/perf"
APP="$PERF_DIR/system-audio-bench/DidunyPerfBench.app"
seconds=1800; modes="sck tap"
while [ $# -gt 0 ]; do
  case "$1" in
    --seconds) seconds="$2"; shift 2 ;;
    --mode) case "$2" in both) modes="sck tap" ;; sck|tap) modes="$2" ;; *) echo "bad mode" >&2; exit 2 ;; esac; shift 2 ;;
    *) sed -n '2,13p' "$0" >&2; exit 2 ;;
  esac
done

[ -x "$APP/Contents/MacOS/DidunyPerfBench" ] || bash "$HERE/build.sh"
bash "$ROOT/scripts/perf/make_audio_fixture.sh" >/dev/null
FIXTURE="$PERF_DIR/fixtures/speech-10min.m4a"

# CPU time of a process in seconds, from `ps -o cputime=` ([[dd-]hh:]mm:ss.ss); 0 when it does not run.
cputime_s() {
  [ -n "$1" ] || { echo 0; return; }
  ps -o cputime= -p "$1" 2>/dev/null | awk '{
    t=$1; d=0; if (index(t,"-")>0) { split(t,a,"-"); d=a[1]; t=a[2] }
    n=split(t,p,":"); s=0; for (i=1;i<=n;i++) s=s*60+p[i]; printf "%.3f", s + d*86400 }' | grep . || echo 0
}
pct() { awk -v a="$1" -v b="$2" -v w="$3" 'BEGIN { printf "%.3f", (b - a) / w * 100 }'; }

on_ac=yes
pmset -g batt | head -1 | grep -q "AC Power" || on_ac=no

for mode in $modes; do
  out="$PERF_DIR/system-audio-bench-$mode.txt"
  wav="$PERF_DIR/system-audio-bench-$mode.wav"
  raw="$PERF_DIR/system-audio-bench-$mode.raw.txt"
  rm -f "$wav" "$raw"
  notes=""
  ( while true; do afplay -v 0.05 "$FIXTURE"; done ) &
  player=$!
  sleep 2
  ws=$(pgrep -x WindowServer | head -1); ca=$(pgrep -x coreaudiod | head -1); rd=$(pgrep -x replayd | head -1)
  ws0=$(cputime_s "$ws"); ca0=$(cputime_s "$ca"); rd0=$(cputime_s "$rd")
  t0=$(date +%s)
  # `open` makes the bundle its own responsible process, so the permission is the bench's, not the shell's.
  open -W -n --stdout "$raw" --stderr "$raw.err" "$APP" --args --mode "$mode" --seconds "$seconds" --out "$wav"
  t1=$(date +%s)
  rd1pid=$(pgrep -x replayd | head -1)
  ws1=$(cputime_s "$ws"); ca1=$(cputime_s "$ca")
  if [ -n "$rd" ] && [ "$rd" = "$rd1pid" ]; then rd1=$(cputime_s "$rd")
  elif [ -n "$rd1pid" ]; then rd0=0; rd1=$(cputime_s "$rd1pid"); notes="${notes}replayd started during the run (pid $rd1pid); "
  else rd1=$rd0; [ -z "$rd" ] && notes="${notes}replayd not running; "; fi
  pkill -P "$player" afplay 2>/dev/null; kill "$player" 2>/dev/null; wait "$player" 2>/dev/null
  [ -s "$raw.err" ] && notes="${notes}bench stderr: $(tr '\n' ' ' < "$raw.err"); "
  wall=$(awk -F= '$1=="wall_s" {print $2}' "$raw"); [ -n "$wall" ] || wall=$((t1 - t0))
  bench_cpu=$(awk -F= '$1=="cpu_s_bench" {print $2}' "$raw"); [ -n "$bench_cpu" ] || bench_cpu=0
  p_bench=$(pct 0 "$bench_cpu" "$wall"); p_ws=$(pct "$ws0" "$ws1" "$wall")
  p_ca=$(pct "$ca0" "$ca1" "$wall"); p_rd=$(pct "$rd0" "$rd1" "$wall")
  total=$(awk -v a="$p_bench" -v b="$p_ws" -v c="$p_ca" -v d="$p_rd" 'BEGIN { printf "%.3f", a + b + c + d }')
  {
    echo "scenario=system-audio-bench"
    echo "mode=$mode"
    echo "seconds=$seconds"
    echo "sha=$(git -C "$ROOT" rev-parse --short HEAD 2>/dev/null)"
    echo "macos=$(sw_vers -productVersion) ($(sw_vers -buildVersion))"
    echo "hw=$(sysctl -n hw.model)"
    echo "on_ac=$on_ac"
    grep -E '^(wall_s|frames|dropouts|drift_pct|cpu_s_bench|footprint_end_mb|wav|bench_notes)=' "$raw"
    echo "cpu_avg_bench=$p_bench"
    echo "cpu_avg_windowserver=$p_ws"
    echo "cpu_avg_coreaudiod=$p_ca"
    echo "cpu_avg_replayd=$p_rd"
    echo "cpu_avg_total=$total"
    echo "notes=$notes"
  } > "$out"
  echo "== $mode"; cat "$out"
done

# Spec section 7: recommend the tap only with >= 30 % relative and >= 0.5 point absolute lower total CPU,
# 0 dropouts and |drift| <= 0.1 %. Even then nothing switches in this PR (owner question).
sck="$PERF_DIR/system-audio-bench-sck.txt"; tap="$PERF_DIR/system-audio-bench-tap.txt"
if [ -f "$sck" ] && [ -f "$tap" ]; then
  v() { awk -F= -v k="$2" '$1==k {print $2}' "$1"; }
  awk -v s="$(v "$sck" cpu_avg_total)" -v t="$(v "$tap" cpu_avg_total)" -v d="$(v "$tap" dropouts)" \
      -v r="$(v "$tap" drift_pct)" 'BEGIN {
    abs = s - t; rel = (s > 0) ? abs / s * 100 : 0; if (r < 0) r = -r
    ok = (rel >= 30 && abs >= 0.5 && d == 0 && r <= 0.1)
    printf "decision: sck_total=%.3f tap_total=%.3f abs_gain=%.3f rel_gain_pct=%.1f tap_dropouts=%s tap_drift=%.4f -> %s\n",
      s, t, abs, rel, d, r, ok ? "tap wins: ask the owner (no switch in this PR)" : "keep ScreenCaptureKit" }'
fi
