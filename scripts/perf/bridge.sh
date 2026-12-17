#!/bin/bash
# Sends one command to a running Diduny DEBUG app started with --perf-bridge
# (docs/specs/perf/00-README.md section 2.2).
#   scripts/perf/bridge.sh '{"cmd":"perf.state"}'
# Adds "seq", posts the distributed notification with JXA (needs no Accessibility), waits up to
# BRIDGE_WAIT seconds (default 5) for the app's reply file and prints its "lastAction".
# Exit codes: 0 reply received, 2 bad arguments, 4 no reply.
set -u
if [ $# -lt 1 ]; then echo "usage: $0 '<json>'" >&2; exit 2; fi
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
mkdir -p "$ROOT/build/perf"
SEQ_FILE="$ROOT/build/perf/.bridge-seq"
seq=$(cat "$SEQ_FILE" 2>/dev/null || echo 0)
seq=$((seq + 1))
echo "$seq" > "$SEQ_FILE"
json="$1"
case "$json" in
  *\}) json="${json%\}},\"seq\":$seq}" ;;
  *) echo "not a JSON object: $json" >&2; exit 2 ;;
esac
json=$(printf '%s' "$json" | sed 's/{,/{/')
# The app writes its reply here (Diduny/App/PerfBridge.swift); both run as this user with this TMPDIR.
REPLY="${TMPDIR:-/tmp}/diduny-perf-bridge.json"
BRIDGE_JSON="$json" osascript -l JavaScript -e '
  ObjC.import("Foundation"); ObjC.import("stdlib");
  $.NSDistributedNotificationCenter.defaultCenter
    .postNotificationNameObjectUserInfoDeliverImmediately(
      "ua.com.rmarinsky.diduny.dev.bridge", $.getenv("BRIDGE_JSON"), $(), true)' >/dev/null
wait_s="${BRIDGE_WAIT:-5}"
end=$(( $(date +%s) + wait_s ))
while [ "$(date +%s)" -le "$end" ]; do
  if [ -f "$REPLY" ]; then
    got=$(python3 -c 'import json,sys
try:
    d=json.load(open(sys.argv[1])); print(d.get("seq",-1)); print(d.get("lastAction",""))
except Exception: print(-1); print("")' "$REPLY")
    rseq=$(printf '%s\n' "$got" | sed -n 1p)
    if [ "$rseq" = "$seq" ]; then printf '%s\n' "$got" | sed -n 2p; exit 0; fi
  fi
  sleep 0.2
done
echo "no reply for seq $seq" >&2
exit 4
