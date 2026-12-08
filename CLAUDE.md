# CLAUDE.md - Project Context for Claude

## Project Overview

**Diduny** is a native macOS menu bar application for voice dictation. It records audio, transcribes it via a cloud proxy, and pastes the result.

- **Platform:** macOS 14.0+ (Sonoma)
- **Language:** Swift / SwiftUI
- **App Type:** Menu bar app (LSUIElement). It shows a Dock icon only while its main window is open, a meeting records, onboarding runs or an update prompt shows.
- **Transcription:** cloud through the Diduny proxy; on-device engines (Apple, Parakeet, Whisper); optional own ElevenLabs key (direct to ElevenLabs)
- **Distribution:** notarized DMG via GitHub Releases + Sparkle auto-update (see Release process)

## Key Architecture

### Entry Point & Orchestration
- `DidunyApp.swift` - SwiftUI app entry point
- `AppDelegate.swift` - Main orchestrator; recording flow in `AppDelegate+Recording.swift`, hotkeys in `AppDelegate+Hotkeys.swift`
- `AppState.swift` - Shared observable state (recording states, preferredDeviceUID, etc.)

### Recording Flow
1. User triggers via:
   - Hotkey (⌘⌥D)
   - Menu bar icon → Dictation (a click on the icon opens the menu)
   - Push-to-talk key (Right Option: hold, or tap twice)
2. `toggleRecording()` (`AppDelegate+Recording.swift`) starts (idle), stops (recording) or cancels (processing)
3. `AudioRecorderService` captures audio to WAV
4. The realtime stream text is used when present; if not, the routed engine transcribes the file (own engine, Whisper, or `CloudTranscriptionService` HTTP)
5. `ClipboardService` copies result and optionally pastes

### Push-to-Talk Mode
- Hold the key to record, release to stop and transcribe; or tap it twice to toggle
- Options: Caps Lock, or left/right Shift, Option, Command, Control (`PushToTalkKey`)
- Dictation default: Right Option (hold starts after 1 s, or tap twice). Voice translation default: Right Shift tapped twice
- Uses global and local `.flagsChanged` monitors (`KeyEventSource`)

### Meeting Recording
- Records system audio for meetings (Zoom, Meet, Teams, etc.)
- Uses ScreenCaptureKit for system audio capture
- Supports long recordings (1+ hour)
- Trigger: ⌘⌥M or menu → Meeting
- Audio sources: System Audio Only or System + Microphone
- Requires Screen Recording permission

### Services (Diduny/Core/Services/)
| Service | Purpose |
|---------|---------|
| `AudioDeviceManager` | Lists input devices, auto-detects best microphone |
| `AudioRecorderService` | Records audio using AVAudioEngine |
| `CloudTranscriptionService` | Proxy-based async transcription |
| `CloudRealtimeService` | Proxy-based realtime WebSocket transcription |
| `WhisperTranscriptionService` | Local on-device transcription using whisper.cpp |
| `ClipboardService` | Copy to clipboard, simulate Cmd+V paste |
| `HotkeyService` | Shortcut names and defaults; registration through the KeyboardShortcuts package (`KeyEventSource`) |
| `PushToTalkService` | Monitor modifier keys for push-to-talk |
| `SystemAudioCaptureService` | Capture system audio using ScreenCaptureKit |
| `MeetingRecorderService` | Orchestrate meeting recording with system audio capture |

### Whisper Local Transcription (Diduny/Core/Whisper/)

| Component | Purpose |
|-----------|---------|
| `WhisperBridge.h` | Bridging header importing whisper.h C API |
| `WhisperContext.swift` | Swift actor wrapping whisper.cpp C API (Metal GPU, greedy sampling) |
| `AudioConverter.swift` | Converts recorded WAV to 16kHz mono Float32 for Whisper |
| `WhisperModelManager.swift` | Model catalog (12 models), download/delete/select, progress tracking |

### Transcription Provider Routing
- `TranscriptionProvider` enum: `.cloud` (default) or `.local`
- `AppDelegate.activeTranscriptionService` routes to the correct service
- Provider-specific validation at recording start (proxy config vs downloaded model)
- Diduny cloud calls go through the proxy; only an own ElevenLabs key calls ElevenLabs directly
- Whisper translates only into English itself; for other targets Diduny translates the text

### Cloud Proxy Integration
- **Proxy URL:** `SettingsStorage.proxyBaseURL` (built-in default; editable in Account only in DEV builds)
- **Auth:** `Authorization: Bearer` session token through `AuthService.performWithAuth` (refreshes and retries on 401)
- **Transcription:** POST /api/v1/transcriptions (multipart)
- **Realtime:** WebSocket /api/v1/realtime
- **Translation:** POST /api/v1/translations (JSON)
- **Config:** GET /api/v1/config
- Also: /api/v1/jobs (meeting jobs), /api/v1/auth/*, /api/v1/usage/me, /api/v1/billing/*

### Storage (Diduny/Core/Storage/)
- `KeychainManager` - generic Keychain store; `SessionKeychainStore` - auth session in one Keychain item
- `SettingsStorage` - UserDefaults for preferences (audio quality, hotkey, auto-paste, proxy config, etc.)

### UI (Diduny/Features/)
- `Main/MainWindowView` - one window with a sidebar of `MainSection` pages: Overview, Recordings, Notes, Clipboard, Vocabulary; settings pages General, Modes & shortcuts, Languages, Mistyping, Meetings, Engines, Account, About. "Settings…" opens this window
- `Settings/` - the settings pages (for example `ModesSettingsView`, `OfflineModelsSettingsView`, `ProvidersSettingsView`, `MeetingSettingsView`)
- `DictationOverlay/` (floating live panel) and `Notch/` - live recording surface, chosen in General → "Show the recording in"
- `MenuBar/MenuBarContentView.swift` - status item menu (`StatusMenuBuilder`)

## State Machine
```
RecordingState: idle → recording → processing → success/error → idle
```
One `RecordingState` enum is used for dictation, voice translation, meeting and meeting translation (`AppState`).

## Key Files to Edit

| Task | Files |
|------|-------|
| Change transcription logic | `CloudTranscriptionService.swift`, `WhisperTranscriptionService.swift` |
| Modify recording behavior | `AudioRecorderService.swift`, `AppDelegate+Recording.swift` |
| Add settings | `SettingsStorage.swift`, relevant settings view |
| Change hotkey | `HotkeyService.swift` (names, defaults), `Settings/Shortcuts/ShortcutsSettingsView.swift` |
| Modify menu bar | `Features/MenuBar/MenuBarContentView.swift` (`StatusMenuBuilder.items()`) |
| Add whisper models | `WhisperModelManager.swift` (availableModels catalog) |
| Change engine and model UI | `ModesSettingsView.swift`, `OfflineModelsSettingsView.swift`, `ProvidersSettingsView.swift` |

## Default Shortcuts
- **Dictation:** ⌘⌥D; push-to-talk Right Option (hold, or tap twice)
- **Voice translation:** no chord; Right Shift tapped twice
- **Meeting:** ⌘⌥M; meeting translation ⌘⌥⇧M; meeting chapter ⌘⌥B
- **Translate selected text:** ⌘⌥T (window); translate in place: ⌥⌘ tapped twice
- **History palette:** ⌘⌥H
- **Force submit:** ⌘↩

## Build Configurations

The project has three build configurations with different app names and bundle IDs:

| Config | Scheme | App Name | Bundle ID | Purpose |
|--------|--------|----------|-----------|---------|
| Debug | Diduny DEV | Diduny DEV | ua.com.rmarinsky.diduny.dev | Local development |
| Test | Diduny TEST | Diduny TEST | ua.com.rmarinsky.diduny.test | Testing/QA distribution |
| Release | Diduny | Diduny | ua.com.rmarinsky.diduny | Production release |

### Development Build (Xcode)
```bash
# Generate project first (from the repo root)
./scripts/generate_project.sh
open Diduny.xcodeproj

# In Xcode: Select "Diduny DEV" scheme → Run
# This installs "Diduny DEV.app" with dev bundle ID
```

### Development Build (Script)
```bash
# Build and install "Diduny DEV" to /Applications
./scripts/dev_install.sh
```

### Test/QA Build
```bash
# Build "Diduny TEST" for distribution testing
./release.sh --test --skip-notarize

# Or with notarization
./release.sh --test
```

### Production Build
```bash
# Build "Diduny" for production release
./release.sh --skip-notarize

# Or with notarization
./release.sh
```

## Release process

**NEVER push directly to `main`** — not commits, not tags. Everything goes through a PR.
**NEVER create or push `v*` tags by hand** — CI does that.
**NEVER hand-edit** `MARKETING_VERSION` in `project.yml` or the Sparkle `appcast.xml`.
**Sparkle is the only distribution channel.** Never use, update or recommend Homebrew (no cask, no `rmarinsky/tap`).

To ship a release:

1. Open a PR into `main`.
2. Every PR must be prepared for a release. Add exactly one label:
   `release:patch` (bug fix / internal), `release:minor` (new user-facing capability),
   or `release:major` (breaking change), and update release highlights
   (`Diduny/Resources/ReleaseHighlights.json`, EN + UA) **and the "What's new" GIF**:
   record the real app (demo recordings only; `screencapture -v -V <sec> -R x,y,w,h -x clip.mov`
   into the gitignored `release-demo/clips/`), cut stills into the gitignored `release-demo/frames/`
   (raw footage may show private notes; only the masked GIF is committed), script the
   montage in `release-demo/scenario.js` (camera moves, transitions, highlights, animated shortcut
   keys, masks over anything private, UA + EN subtitles; preview `open release-demo/player.html`),
   run `python3 scripts/render_release_gif.py` → `Diduny/Resources/ReleaseDemo.gif`, and embed the GIF at
   the top of the PR description. CI requires both files to change (a `release:patch` PR may keep the previous GIF); the GIF ships in the
   app's What's New card and is attached to the GitHub Release as `whats-new.gif`.
   A `release:minor` or `release:major` PR must also update `ReleaseArticle.md` (the blog article,
   UK + EN). Write it with the `release-article` skill (Claude Opus 4.5). Its front matter names the
   features it covers (`features: dictation, layout-fix`, keys in `ARTICLE_FEATURES` in
   `scripts/release_highlights.py`) and may name `platforms: mac, windows`; the site lists the features at
   the top of the article and gives them to search engines. Each feature section shows
   an animated GIF from `release-article/<name>.gif` (render it with
   `python3 scripts/render_release_gif.py --out release-article/<name>.gif`). CI examines the format,
   the GIF files, and that `versions` ends with the next version. The release attaches the article as
   `article.md` with its GIFs. In one hour or less, rmarinsky.com.ua shows it as a draft
   (`/blog/drafts/<slug>/`, not indexed) and opens a "Publish" PR assigned to Roman. Roman merges that PR
   to publish the article.
   Use `release:skip` only if Roman explicitly requests skipping that PR's release.
   Draft status and lack of merge authorization do not justify `release:skip`.
3. Merge the PR.

CI does the rest: `prepare-release.yml` computes the next version from the
latest tag, pushes tag `vX.Y.Z`, and dispatches `release.yml`, which builds,
notarizes, signs, creates the GitHub Release, and updates the Sparkle
`appcast.xml` on the **`gh-pages`** branch. The app version comes **from the
git tag** — `project.yml`'s `MARKETING_VERSION` is only a placeholder.

Workflows: `.github/workflows/release-label-check.yml` (PR gate),
`prepare-release.yml` (tag on merge), `release.yml` (build + publish).
Version math: `scripts/next-version.sh`.

Each release is mandatory. The appcast marks each release
`<sparkle:criticalUpdate/>`. The app installs the update when it does not
record or transcribe. Sparkle does not go back to a previous version. To stop a bad
release, remove its `<item>` from `appcast.xml` on `gh-pages`. This stops new
installs. Then merge a `release:patch` PR that repairs the problem.

## Required Permissions
- Microphone (NSMicrophoneUsageDescription)
- Screen Recording (for meeting audio capture via ScreenCaptureKit)
- Accessibility (for auto-paste Cmd+V simulation)
- Network (for proxy API)
- Calendars (upcoming meetings)
- Speech Recognition (Apple engine)

## Logging
App uses `Log.<category>` (`os.Logger`, `Diduny/Core/Utilities/Logger.swift`), never `NSLog()`.
Mark only IDs, engine names, counts, status codes and error domain/code `privacy: .public`.
Text, file names, device names, URLs and `localizedDescription` stay private.

## Common Issues
- AudioHardware warnings (ID 98) - Harmless CoreAudio cleanup messages
- FBSWorkspaceScenesClient errors - macOS Control Center internal errors, not from this app
