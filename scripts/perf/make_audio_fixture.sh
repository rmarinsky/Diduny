#!/bin/bash
# Makes build/perf/fixtures/speech-10min.m4a (00-README.md section 2.3, audio-playing) from
# scripts/perf/fixtures/speech.txt with the system speech voice. Run once; measure.sh calls it.
set -eu
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
OUT="$ROOT/build/perf/fixtures"
mkdir -p "$OUT"
[ -f "$OUT/speech-10min.m4a" ] && { echo "$OUT/speech-10min.m4a exists"; exit 0; }
voice=""
for v in Samantha Daniel Alex Lesya Milena; do
  if say -v '?' | awk '{print $1}' | grep -qx "$v"; then voice="$v"; break; fi
done
say ${voice:+-v "$voice"} -f "$ROOT/scripts/perf/fixtures/speech.txt" -o "$OUT/speech.aiff"
afconvert -f m4af -d aac "$OUT/speech.aiff" "$OUT/speech.m4a"
dur=$(afinfo "$OUT/speech.m4a" | awk '/estimated duration/ {print int($3)}')
if command -v sox >/dev/null 2>&1 && [ "${dur:-0}" -gt 0 ]; then
  reps=$(( (600 + dur - 1) / dur ))
  sox "$OUT/speech.aiff" "$OUT/speech-long.aiff" repeat $((reps - 1))
  afconvert -f m4af -d aac "$OUT/speech-long.aiff" "$OUT/speech-10min.m4a"
else
  # No sox: measure.sh plays the file in a loop, so a shorter file is enough.
  cp "$OUT/speech.m4a" "$OUT/speech-10min.m4a"
fi
echo "made $OUT/speech-10min.m4a (voice ${voice:-default}, ${dur:-?} s per pass)"
