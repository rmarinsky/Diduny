#!/bin/bash
# Compares two measurements (docs/specs/perf/00-README.md section 2.4).
#   scripts/perf/compare.sh <before> <after>
# Each argument is a summary file (…txt) or a prefix such as build/perf/idle-1a2b3c4d5e-baseline:
# with a prefix every matching "…-rN.txt" counts and the median of each metric is used.
# Prints a Markdown table "metric | before | after | Δ | Δ%" and a last line
# "verdict=ok" or "verdict=regression: <metrics>". Exit 0 ok, 1 regression, 2 bad input.
set -u
[ $# -eq 2 ] || { echo "usage: $0 <before> <after>" >&2; exit 2; }
exec python3 - "$1" "$2" <<'PY'
import glob, os, re, statistics, sys

def files(arg):
    if os.path.isfile(arg):
        return [arg]
    # Only the summaries ("…-r2.txt"), not the samples ("…-r2.sample.txt").
    found = sorted(f for f in glob.glob(arg + "-r[0-9]*.txt") if re.search(r"-r[0-9]+\.txt$", f))
    if not found and os.path.isfile(arg + ".txt"):
        found = [arg + ".txt"]
    return found

def load(path):
    out = {}
    for line in open(path, errors="replace"):
        key, sep, value = line.rstrip("\n").partition("=")
        if not sep:
            continue
        try:
            out[key] = float(value)
        except ValueError:
            pass
    return out

before_files, after_files = files(sys.argv[1]), files(sys.argv[2])
if not before_files or not after_files:
    print(f"no summary files for {sys.argv[1] if not before_files else sys.argv[2]}", file=sys.stderr)
    sys.exit(2)
before_runs = [load(f) for f in before_files]
after_runs = [load(f) for f in after_files]
skip = {"seconds", "run"}

def median(runs, key):
    values = [r[key] for r in runs if key in r]
    return statistics.median(values) if values else None

keys = [k for k in before_runs[0] if k not in skip and all(k in r for r in after_runs[:1])]
# Rule per metric: (relative limit, absolute limit). Higher is worse for all of them.
def limits(key):
    if key.startswith("cpu_avg_"): return 0.10, 0.3
    if key.startswith("wakeups_per_s_"): return 0.10, 2.0
    if key in ("footprint_end_mb", "footprint_peak_mb"): return 0.05, 5.0
    if key == "busy_main_samples": return 0.15, 20.0
    return None

print(f"before: {', '.join(os.path.basename(f) for f in before_files)}  ")
print(f"after: {', '.join(os.path.basename(f) for f in after_files)}")
print()
print("| metric | before | after | Δ | Δ% |")
print("|---|---|---|---|---|")
regressions = []
for key in keys:
    b, a = median(before_runs, key), median(after_runs, key)
    if b is None or a is None:
        continue
    delta = a - b
    pct = (delta / b * 100) if b else float("nan")
    print(f"| {key} | {b:g} | {a:g} | {delta:+.2f} | {pct:+.1f}% |" if b else f"| {key} | {b:g} | {a:g} | {delta:+.2f} | – |")
    rule = limits(key)
    if rule is None:
        continue
    rel, absolute = rule
    if len(before_runs) >= 3:
        values = [r[key] for r in before_runs if key in r]
        spread = max(values) - min(values)
        absolute = max(absolute, spread)
        rel = max(rel, spread / b if b else rel)
    if delta > absolute and (b == 0 or delta / b > rel):
        regressions.append(key)
print()
if regressions:
    print("verdict=regression: " + ", ".join(regressions))
    sys.exit(1)
print("verdict=ok")
PY
