#!/bin/bash
# Replays a generated meeting into the live meeting panel of "Diduny Perf" and measures it
# (docs/specs/perf/00-README.md section 2.6).
#   scripts/perf/replay_meeting_tokens.sh [hours=3] [speed=60] [--label L] [--run N]
# Prints p50/p95 handle_ms for turns 0-100, 500-700 and 1600-1800, and footprint_end_mb.
set -u
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
PERF_DIR="$ROOT/build/perf"
hours="${1:-3}"; speed="${2:-60}"
shift $(( $# >= 2 ? 2 : $# ))
label=""; run=""
while [ $# -gt 0 ]; do
  case "$1" in --label) label="$2"; shift ;; --run) run="$2"; shift ;; *) echo "unknown option $1" >&2; exit 2 ;; esac
  shift
done
APP="Diduny Perf"
[ -d "/Applications/$APP.app" ] || { echo "/Applications/$APP.app is not installed" >&2; exit 2; }
mkdir -p "$PERF_DIR"
sha=$(git -C "$ROOT" rev-parse --short=10 HEAD)
[ -n "$(git -C "$ROOT" status --porcelain --untracked-files=no)" ] && sha="$sha-dirty"
base="live-replay-$sha${label:+-$label}${run:+-r$run}"
csv="$PERF_DIR/$base.replay.csv"
rm -f "$csv"
duration=$(python3 -c "print(int($hours * 3600 / $speed) + 10)")

osascript -e "quit app \"$APP\"" >/dev/null 2>&1; sleep 3; pkill -x "$APP" 2>/dev/null; sleep 1
open -n -a "/Applications/$APP.app" --args --perf-bridge "--perf-replay-meeting=$hours,$speed,$csv"
i=0; while [ $i -lt 30 ] && ! pgrep -x "$APP" >/dev/null; do sleep 1; i=$((i + 1)); done
sleep 2
"$ROOT/scripts/perf/measure.sh" live-replay "$duration" --no-launch --app "$APP" ${label:+--label "$label"} ${run:+--run "$run"}
status=$?
i=0
while [ $i -lt 120 ] && ! tail -1 "$csv" 2>/dev/null | grep -qx end; do sleep 1; i=$((i + 1)); done
osascript -e "quit app \"$APP\"" >/dev/null 2>&1; sleep 3; pkill -x "$APP" 2>/dev/null
summary="$PERF_DIR/$base.txt"
python3 - "$csv" "$summary" <<'PY'
import statistics, sys
csv, summary = sys.argv[1], sys.argv[2]
rows = []
for line in open(csv):
    parts = line.strip().split(",")
    if len(parts) == 4 and parts[0].isdigit():
        rows.append((int(parts[1]), float(parts[3])))
def pct(values, p):
    if not values: return float("nan")
    values = sorted(values); k = (len(values) - 1) * p
    lo = int(k); hi = min(lo + 1, len(values) - 1)
    return values[lo] + (values[hi] - values[lo]) * (k - lo)
out = []
for lo, hi in ((0, 100), (500, 700), (1600, 1800)):
    vals = [ms for turns, ms in rows if lo <= turns < hi]
    out.append(f"replay_p50_ms_{lo}_{hi}={pct(vals, .5):.3f}")
    out.append(f"replay_p95_ms_{lo}_{hi}={pct(vals, .95):.3f}")
out.append(f"replay_batches={len(rows)}")
with open(summary, "a") as f:
    f.write("\n".join(out) + "\n")
print("\n".join(out))
PY
grep '^footprint_end_mb=' "$summary"
exit $status
