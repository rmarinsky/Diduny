#!/bin/bash
# Performance guard rules (docs/specs/perf/00-README.md section 2.8). Runs in CI (job perf-rules).
#
#   bash scripts/check_perf_rules.sh [--root DIR] [--write-allowlist]
#
# Each rule is one line: id|path ERE|line ERE|message
#   - path ERE may end in "!<name>,<name>": files with those base names are skipped;
#   - a "|" inside parentheses belongs to the ERE, so the path ERE may hold alternatives;
#   - line ERE may end in "!!<ERE>": lines matching that ERE are skipped;
#   - the line ERE may itself contain "|" (everything between the second and the last "|");
#   - an id written "count:<id>" is a count rule: the allowlist holds "id|path|count=N" and a file
#     fails when it has more than N hits (a ratchet: N may go down, never up).
# Hits are searched in Diduny/ (DidunyTests/ is never searched).
# A hit is allowed when scripts/perf_rules_allowlist.txt has "id|path|exact trimmed line text", or
# when the line or the line above holds "// perf-rule: <id> ok — <reason>".
# An allowlist line that matches nothing (or a count above today's count) is stale and fails.
#
# Exit 0 clean, 1 violations or stale lines, 2 script error. Works with BSD and GNU tools.
set -u

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
write_allowlist=0
while [ $# -gt 0 ]; do
  case "$1" in
    --root) ROOT="$(cd "$2" && pwd)" || exit 2; shift ;;
    --write-allowlist) write_allowlist=1 ;;
    *) echo "unknown option: $1" >&2; exit 2 ;;
  esac
  shift
done
ALLOWLIST="$ROOT/scripts/perf_rules_allowlist.txt"
SEARCH_DIRS="Diduny"

# Sources: README = 00-README.md 2.8; 01 = 01-idle.md; 02 = 02-calendar-meetings.md;
# 04 = 04-library-notes-pages.md SET-1 guard list (wins over README for the same id).
rules() {
  cat <<'EOF'
sc-content|^Diduny/!ShareableContentCache.swift|SCShareableContent\.(excludingDesktopWindows|current)|read shareable content through ShareableContentCache
task-per-buffer|^Diduny/|Task \{.*appendPCM16|appendPCM16.*Task \{|no Task per audio buffer
poll-loop|^Diduny/Core/Services/|while !Task\.isCancelled|a new polling loop needs a review; prefer events
urlsession|^Diduny/|URLSession\(configuration:|use the shared long-lived URLSessions
readiness-direct|^Diduny/Features/|ProviderKeyStore\.shared\.(hasKey|key\(for)|use EngineReadinessCache
readiness-direct|^Diduny/!EngineReadinessCache.swift,LiveEngineReadinessSource.swift|LiveEngineReadinessSource\(\)|SFSpeechRecognizer\(|AppleBenchmarkEngine\(\)\.availability\(\)|use EngineReadinessCache
global-monitor|^Diduny/|addGlobalMonitorForEvents.*(\.mouseMoved|\.scrollWheel|\.leftMouseDragged)|no global monitor for mouse moves, drags or scrolls
count:transcript-access|^Diduny/!RecordingDerivedCache.swift|\.(transcriptionText|transcriptSegments|transcriptHistory)([^A-Za-z0-9_]|$)|transcript text read; use the library caching layer
sync-hint|^Diduny/|saveMetadataSynchronously\(\)|saveMetadata\(\)|save with a changed-row hint
formatter|^Diduny/(Features|Core)/|(DateFormatter|ISO8601DateFormatter|NumberFormatter|DateComponentsFormatter|ByteCountFormatter)\(\)|NSRegularExpression\(|NSDataDetector\(!!static (let|var)|formatter created outside a static; use DS.Format
defaults-observer|^Diduny/!DefaultsChangeBus.swift,AgentSettingsSync.swift|UserDefaults\.didChangeNotification|use DefaultsChangeBus (allowed: DefaultsChangeBus.swift, AgentSettingsSync.swift)
view-timer|^Diduny/Features/|Timer\.publish\(|timer in a view; run it only while needed (TimelineView or .task)
view-init-work|^Diduny/Features/|(@State (private )?var|private (static )?let|let) [A-Za-z_]+ *(:[^=]+)?= .*(\.discover\(\)|\.load\(\)|\.bundled\(\)|\.availability\(\)|Data\(contentsOf|FileManager\.default\.|SecItem|ProviderKeyStore\.shared|readFacts\(\))|work in a view property initializer; load in .task
view-init-default-arg|^Diduny/Features/|init\([^)]*= *(ProviderKeyStore\.shared|KeychainManager|SettingsStorage\.shared\.[a-z]+\(|[A-Z][A-Za-z]+\.shared\.[a-z]+\(for)|I/O in a view init default argument
launchservices-in-view|^Diduny/Features/|urlForApplication\(withBundleIdentifier|NSWorkspace\.shared\.urlForApplication|use AppNameCache
textkit1-access|^Diduny/|\.layoutManager([^A-Za-z0-9_]|$)|TextKit 1 fallback; use textLayoutManager
image-full-decode|^Diduny/Features/(HistoryPalette|Clipboard)/|NSImage\(contentsOf:|decode a thumbnail with ImageThumbnailLoader
calendar-fetchedAt-view|^Diduny/Features/|fetchedAt.*(\.task\(id:|reloadKey)|(\.task\(id:|reloadKey).*fetchedAt|use changeRevision (CAL-1)
meeting-segments-write|^Diduny/!LiveTranscriptStore.swift|\.segments[[:space:]]*=[^=]|\.segments\.(append|remove)|segments are private(set) (MEET-1)
EOF
}

TMP=$(mktemp -d "${TMPDIR:-/tmp}/perf-rules.XXXXXX") || exit 2
trap 'rm -rf "$TMP"' EXIT
HITS="$TMP/hits"      # id<TAB>path<TAB>line<TAB>text<TAB>message<TAB>kind
: > "$HITS"

cd "$ROOT" || exit 2
# Rules to fields separated by \037 (an empty field must not collapse as a tab would): id, kind, path ERE, skipped base names, line ERE, skipped-line ERE, message.
rules | awk '
  function field(s,    i, c, depth) {   # up to the first "|" outside parentheses
    depth = 0
    for (i = 1; i <= length(s); i++) {
      c = substr(s, i, 1)
      if (c == "\\") { i++; continue }
      if (c == "(") depth++
      else if (c == ")") depth--
      else if (c == "|" && depth == 0) return i
    }
    return 0
  }
  NF {
    p = index($0, "|"); id = substr($0, 1, p - 1); rest = substr($0, p + 1)
    p = field(rest); path = substr(rest, 1, p - 1); rest = substr(rest, p + 1)
    n = split(rest, parts, "|"); msg = parts[n]; line = substr(rest, 1, length(rest) - length(msg) - 1)
    kind = "hit"; if (id ~ /^count:/) { kind = "count"; id = substr(id, 7) }
    pout = ""; if (index(path, "!")) { pout = substr(path, index(path, "!") + 1); path = substr(path, 1, index(path, "!") - 1) }
    lout = ""; if (index(line, "!!")) { lout = substr(line, index(line, "!!") + 2); line = substr(line, 1, index(line, "!!") - 1) }
    printf "%s\037%s\037%s\037%s\037%s\037%s\037%s\n", id, kind, path, pout, line, lout, msg
  }' > "$TMP/rules.tsv"

while IFS=$'\037' read -r id kind path_in path_out line_in line_out message; do
  for dir in $SEARCH_DIRS; do
    [ -d "$dir" ] || continue
    grep -rnE --include='*.swift' -- "$line_in" "$dir" 2>/dev/null
  done | awk -v id="$id" -v msg="$message" -v kind="$kind" -v pin="$path_in" -v pout="$path_out" -v lout="$line_out" '
    BEGIN { n = split(pout, names, ","); for (i = 1; i <= n; i++) skip[names[i]] = 1 }
    {
      first = index($0, ":"); file = substr($0, 1, first - 1); rest = substr($0, first + 1)
      second = index(rest, ":"); num = substr(rest, 1, second - 1); text = substr(rest, second + 1)
      if (file !~ pin) next
      k = split(file, parts, "/"); if (parts[k] in skip) next
      if (lout != "" && text ~ lout) next
      trimmed = text; sub(/^[ \t]+/, "", trimmed); sub(/[ \t]+$/, "", trimmed)
      printf "%s\t%s\t%s\t%s\t%s\t%s\n", id, file, num, trimmed, msg, kind
    }' >> "$HITS"
done < "$TMP/rules.tsv"

# Inline allowances: "// perf-rule: <id> ok" on the line or the line above.
for dir in $SEARCH_DIRS; do
  [ -d "$dir" ] && grep -rnE --include='*.swift' -- 'perf-rule: [A-Za-z0-9-]+ ok' "$dir" 2>/dev/null
done | awk '{
    first = index($0, ":"); file = substr($0, 1, first - 1); rest = substr($0, first + 1)
    num = substr(rest, 1, index(rest, ":") - 1)
    match(rest, /perf-rule: [A-Za-z0-9-]+ ok/); id = substr(rest, RSTART + 11, RLENGTH - 14)
    printf "%s\t%s\t%s\n", id, file, num
  }' > "$TMP/inline"
awk -F'\t' -v inline="$TMP/inline" 'FILENAME == inline { ok[$1 "\t" $2 "\t" $3] = 1; next }
  (($1 "\t" $2 "\t" $3) in ok) || (($1 "\t" $2 "\t" ($3 - 1)) in ok) { next }
  { print }' "$TMP/inline" "$HITS" > "$TMP/hits2"

if [ "$write_allowlist" = 1 ]; then
  {
    echo "# Performance guard allowlist (scripts/check_perf_rules.sh). One line per allowed hit:"
    echo "#   id|path|exact trimmed line text     or, for count rules,   id|path|count=N"
    echo "# Remove a line when the code it allows is gone (stale lines fail the guard)."
    awk -F'\t' '$6 == "hit" { print $1 "|" $2 "|" $4 }' "$TMP/hits2" | sort -u
    awk -F'\t' '$6 == "count" { c[$1 "|" $2]++ } END { for (k in c) print k "|count=" c[k] }' "$TMP/hits2" | sort
  } > "$ALLOWLIST"
  echo "wrote $(grep -cv '^#' "$ALLOWLIST") lines to scripts/perf_rules_allowlist.txt"
  exit 0
fi

touch "$TMP/allow"
[ -f "$ALLOWLIST" ] && grep -v '^#' "$ALLOWLIST" | grep -v '^[[:space:]]*$' > "$TMP/allow"

awk -F'\t' -v allowfile="$TMP/allow" '
  BEGIN {
    while ((getline l < allowfile) > 0) {
      n = split(l, f, "|")
      key = f[1] "|" f[2]
      textpart = substr(l, length(f[1]) + length(f[2]) + 3)
      if (textpart ~ /^count=[0-9]+$/) { cnt[key] = substr(textpart, 7) + 0; cntline[key] = l }
      else { allow[l] = 1; used[l] = 0 }
    }
    bad = 0
  }
  $6 == "hit" {
    key = $1 "|" $2 "|" $4
    if (key in allow) { used[key] = 1; next }
    printf "%s:%s: [%s] %s\n", $2, $3, $1, $5; bad = 1; next
  }
  $6 == "count" { hits[$1 "|" $2]++; where[$1 "|" $2] = $2 ":" $3; msg[$1 "|" $2] = $5; next }
  END {
    for (k in hits) {
      limit = (k in cnt) ? cnt[k] : 0
      if (hits[k] > limit) { split(k, p, "|"); printf "%s: [%s] %s (%d hits, allowed %d)\n", where[k], p[1], msg[k], hits[k], limit; bad = 1 }
    }
    for (k in cnt) {
      have = (k in hits) ? hits[k] : 0
      if (have < cnt[k]) { printf "stale allowlist line: %s (now %d)\n", cntline[k], have; bad = 1 }
    }
    for (l in used) if (!used[l]) { printf "stale allowlist line: %s\n", l; bad = 1 }
    exit bad
  }' "$TMP/hits2"
status=$?
[ $status -le 1 ] || exit 2
exit $status
