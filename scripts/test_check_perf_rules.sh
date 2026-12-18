#!/bin/bash
# Self-test of scripts/check_perf_rules.sh (docs/specs/perf/00-README.md section 2.8).
# Builds a temporary tree with one hit and one allowed line per rule, then checks exit codes and output.
set -u
HERE="$(cd "$(dirname "$0")" && pwd)"
GUARD="$HERE/check_perf_rules.sh"
T=$(mktemp -d "${TMPDIR:-/tmp}/perf-rules-test.XXXXXX") || exit 2
trap 'rm -rf "$T"' EXIT
mkdir -p "$T/scripts"
fail=0
check() { # description, condition result
  if [ "$2" = 0 ]; then echo "ok   $1"; else echo "FAIL $1"; fail=1; fi
}

# id|file|hit line|line that must not hit
cat > "$T/samples" <<'S'
sc-content|Diduny/Core/Services/Capture.swift|let c = try await SCShareableContent.current|let c = try await ShareableContentCache.shared.content()
task-per-buffer|Diduny/App/Feed.swift|Task { await feed.appendPCM16(buffer) }|feed.appendPCM16(buffer)
poll-loop|Diduny/Core/Services/Poll.swift|while !Task.isCancelled {|for await event in events {
urlsession|Diduny/Core/Net.swift|let s = URLSession(configuration: .default)|let s = LongRunningSessions.shared.upload
readiness-direct|Diduny/Features/Models.swift|let ok = ProviderKeyStore.shared.hasKey(for: id)|let ok = readiness.hasKey(id)
global-monitor|Diduny/Features/Mouse.swift|NSEvent.addGlobalMonitorForEvents(matching: .mouseMoved) { _ in }|NSEvent.addGlobalMonitorForEvents(matching: .leftMouseUp) { _ in }
transcript-access|Diduny/Core/Text.swift|let t = recording.transcriptionText|let t = recording.transcriptionTextLength
sync-hint|Diduny/Core/Storage/Save.swift|saveMetadata()|saveMetadata(changed: [id])
formatter|Diduny/Features/Dates.swift|let f = DateFormatter()|static let f = DateFormatter()
defaults-observer|Diduny/Core/Watch.swift|center.addObserver(forName: UserDefaults.didChangeNotification, object: nil, queue: nil) { _ in }|bus.observe(key)
view-timer|Diduny/Features/Clock.swift|let timer = Timer.publish(every: 1, on: .main, in: .common)|TimelineView(.periodic(from: .now, by: 1)) { _ in }
view-init-work|Diduny/Features/List.swift|@State private var models = WhisperModelManager.discover()|@State private var models: [Model] = []
view-init-default-arg|Diduny/Features/Keys.swift|init(store: ProviderKeyStore = ProviderKeyStore.shared) {}|init(store: ProviderKeyStore) {}
launchservices-in-view|Diduny/Features/Apps.swift|let url = NSWorkspace.shared.urlForApplication(withBundleIdentifier: id)|let name = AppNameCache.shared.name(for: id)
textkit1-access|Diduny/Features/Text.swift|let lm = textView.layoutManager|let lm = textView.textLayoutManager
image-full-decode|Diduny/Features/Clipboard/Preview.swift|let image = NSImage(contentsOf: url)|let image = ImageThumbnailLoader.shared.thumbnail(url)
calendar-fetchedAt-view|Diduny/Features/Week.swift|.task(id: connection.fetchedAt) {}|.task(id: connection.changeRevision) {}
meeting-segments-write|Diduny/Features/Live.swift|store.segments = []|let count = store.segments.count
S

while IFS='|' read -r id file hit miss; do
  mkdir -p "$T/$(dirname "$file")"
  {
    echo "// sample for $id"
    echo "$hit"
    echo "$miss"
    echo "// perf-rule: $id ok — allowed by an inline comment on the line above"
    echo "$hit"
    echo "$hit // perf-rule: $id ok — allowed on the same line"
  } >> "$T/$file"
done < "$T/samples"
mkdir -p "$T/DidunyTests"
echo "let s = URLSession(configuration: .default)" > "$T/DidunyTests/Ignored.swift"

out=$(bash "$GUARD" --root "$T"); code=$?
check "violations exit 1" $([ $code = 1 ]; echo $?)
while IFS='|' read -r id file hit miss; do
  # Rules may overlap (a line can break two rules); count each rule in its own sample file.
  n=$(printf '%s\n' "$out" | grep -c "^$file:[0-9]*: \[$id\]")
  check "rule $id reports exactly one hit in its sample (got $n)" $([ "$n" = 1 ]; echo $?)
done < "$T/samples"
check "DidunyTests/ is not searched" $(printf '%s\n' "$out" | grep -q DidunyTests; [ $? = 1 ]; echo $?)
check "output is path:line: [id] message" $(printf '%s\n' "$out" | grep -qE '^Diduny/Core/Net\.swift:2: \[urlsession\] '; echo $?)

bash "$GUARD" --root "$T" --write-allowlist >/dev/null
out=$(bash "$GUARD" --root "$T"); code=$?
check "after --write-allowlist the guard is clean" $([ $code = 0 ]; echo $?)
check "the count rule is written as count=N" $(grep -qx 'transcript-access|Diduny/Core/Text.swift|count=1' "$T/scripts/perf_rules_allowlist.txt"; echo $?)

printf '%s\n' "// a line with no allowance above the next one" "let u = URLSession(configuration: .ephemeral)" >> "$T/Diduny/Core/Net.swift"
bash "$GUARD" --root "$T" >/dev/null; code=$?
check "a new hit fails" $([ $code = 1 ]; echo $?)
sed -i.bak '$d' "$T/Diduny/Core/Net.swift"; sed -i.bak '$d' "$T/Diduny/Core/Net.swift"

printf '%s\n' "// a line with no allowance above the next one" "let more = recording.transcriptionText" >> "$T/Diduny/Core/Text.swift"
out=$(bash "$GUARD" --root "$T"); code=$?
check "a count above the allowance fails" $([ $code = 1 ] && printf '%s' "$out" | grep -q "allowed 1"; echo $?)
sed -i.bak '$d' "$T/Diduny/Core/Text.swift"; sed -i.bak '$d' "$T/Diduny/Core/Text.swift"

echo "urlsession|Diduny/Core/Gone.swift|let s = URLSession(configuration: .default)" >> "$T/scripts/perf_rules_allowlist.txt"
out=$(bash "$GUARD" --root "$T"); code=$?
check "a stale allowlist line fails" $([ $code = 1 ] && printf '%s' "$out" | grep -q "stale allowlist line: urlsession|Diduny/Core/Gone.swift"; echo $?)
sed -i.bak '$d' "$T/scripts/perf_rules_allowlist.txt"

sed -i.bak 's/let t = recording.transcriptionText$/let t = 0/' "$T/Diduny/Core/Text.swift"
out=$(bash "$GUARD" --root "$T"); code=$?
check "a count below the allowance is stale (ratchet down)" $([ $code = 1 ] && printf '%s' "$out" | grep -q "stale allowlist line: transcript-access"; echo $?)

if [ $fail = 0 ]; then echo "all guard self-tests passed"; fi
exit $fail
