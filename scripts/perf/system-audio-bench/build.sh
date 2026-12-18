#!/bin/bash
# Builds the MEET-6 bench (docs/specs/perf/02-calendar-meetings.md) into an ad-hoc signed app bundle:
#   build/perf/system-audio-bench/DidunyPerfBench.app   (bundle id ua.com.rmarinsky.diduny.perfbench)
# The bundle gives the bench its own Screen Recording and System Audio Recording permissions; it never
# touches Diduny's app, folders or settings. Not copied to /Applications.
set -eu
HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$HERE/../../.." && pwd)"
APP="$ROOT/build/perf/system-audio-bench/DidunyPerfBench.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS"
cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key><string>ua.com.rmarinsky.diduny.perfbench</string>
  <key>CFBundleName</key><string>DidunyPerfBench</string>
  <key>CFBundleExecutable</key><string>DidunyPerfBench</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>1.0</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <key>LSUIElement</key><true/>
  <key>NSAudioCaptureUsageDescription</key><string>Measures the CPU cost of capturing system audio (Diduny perf bench).</string>
  <key>NSScreenCaptureUsageDescription</key><string>Measures the CPU cost of capturing system audio (Diduny perf bench).</string>
</dict>
</plist>
PLIST
swiftc -parse-as-library -O -target "$(uname -m)-apple-macos14.0" "$HERE/bench.swift" \
  -o "$APP/Contents/MacOS/DidunyPerfBench"
codesign --force -s - "$APP"
echo "built $APP"
