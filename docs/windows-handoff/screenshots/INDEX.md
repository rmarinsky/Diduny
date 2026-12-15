# Reference screenshots (macOS app)

Visual reference for the Windows port. Every screen comes from the Test build's UI-test
fixtures (fake signed-in user `tester@example.com`, stub engines, scripted transcript,
sample clipboard history, fake microphones). No user data.

File name: `<id>--<light|dark>--<en|uk>.png`. Each id has four files (Light/Dark × English/Ukrainian).
Captured 2026-12-03 from `claude/windows-handoff` at 1x (one window per file, no shadow). 148 files, about 12 MB.

Notes on what you see:

- The setup guide (`onboarding.*`) is always dark (`OnboardingWindow` sets `.preferredColorScheme(.dark)`), so its light and dark files look the same.
- The History palette and the Translate window are translucent HUD panels; their background is what was behind them on the screen.
- The proxy points at `http://127.0.0.1:9` (nothing listens), so cloud-backed parts show their "could not connect" state: plan and usage on Account, the result in the Translate window.
- The main window also opens at launch; the capture takes only the window named in the row.

## Captured

All rows use the common arguments below plus the row's own arguments.

| id | What it shows | Launch arguments (besides the common ones) | Files |
|----|---------------|--------------------------------------------|-------|
| settings.overview | Main window, Overview: permissions card, What's new card, time saved | `--ui-testing-open=settings.overview` | 4 |
| recordings.list | Recordings library, empty state (no seeding path, see below) | `--ui-testing-open=settings.recordings` | 4 |
| settings.notes | Notes, empty state | `--ui-testing-open=settings.notes` | 4 |
| settings.clipboard | Clipboard history with the sample fixture (text, images, dictated, translated) | `--ui-testing-open=settings.clipboard --ui-testing-clipboard=sample` | 4 |
| settings.vocabulary | Vocabulary: words, topic, glossary, replacements | `--ui-testing-open=settings.vocabulary` | 4 |
| settings.general | General: app language, launch at login, microphone, after/while recording | `--ui-testing-open=settings.general` | 4 |
| settings.modes | Modes & shortcuts | `--ui-testing-open=settings.modes` | 4 |
| settings.modes-meeting | Modes & shortcuts with the Meeting row expanded | `--ui-testing-open=settings.modes.meeting` | 4 |
| settings.languages | Languages | `--ui-testing-open=settings.languages` | 4 |
| settings.typing | Mistyping (layout fixes) settings | `--ui-testing-open=settings.typing` | 4 |
| settings.typing-test | Mistyping test page (sub-page of Mistyping) | `--ui-testing-open=settings.typingTest` | 4 |
| settings.meetings | Meetings: calendar not connected, browser calendar | `--ui-testing-open=settings.meetings` | 4 |
| settings.audio | Meetings → Audio sub-page: source, levels, speaker labels | `--ui-testing-open=settings.audioDictation --ui-testing-audio-devices=Test Mic A,Test Mic B` | 4 |
| settings.models | Engines → Local models table | `--ui-testing-open=settings.models` | 4 |
| settings.benchmark | Engines → Benchmark sub-page | `--ui-testing-open=settings.benchmark` | 4 |
| settings.providers | Engines → Providers sub-page (no ElevenLabs key) | `--ui-testing-open=settings.providers` | 4 |
| settings.account | Account: signed in, sign-in methods, plan (offline) | `--ui-testing-open=settings.account` | 4 |
| settings.about | About: version/update card, agents, sibling apps | `--ui-testing-open=settings.about` | 4 |
| panel.tab | Edge command panel, collapsed tab on the right screen edge | (no open target) | 4 |
| panel.home | Edge command panel expanded: engine, translate target, four action tiles, batch link | `--ui-testing-open=commandPanel.home` | 4 |
| panel.prompt | Edge panel meeting suggestion (Zoom detected) | `--ui-testing-open=commandPanel.prompt` | 4 |
| live.dictation | Live panel, dictation, live text from the script | `--ui-testing-open=livePanel.dictation --ui-testing-transcript-emit=4` | 4 |
| live.translation | Live panel, dictation with translation | `--ui-testing-open=livePanel.dictationTranslation --ui-testing-transcript-emit=4` | 4 |
| live.meeting.cloud | Live panel, meeting, Cloud live text, speaker labels | `--ui-testing-open=livePanel.meeting.cloudLive --ui-testing-transcript-emit=4` | 4 |
| live.meeting.local | Live panel, meeting, This Mac live text | `--ui-testing-open=livePanel.meeting.localLive --ui-testing-transcript-emit=4` | 4 |
| live.meeting.record-only | Live panel, meeting, record only (transcribe after Stop) | `--ui-testing-open=livePanel.meeting.recordOnly --ui-testing-transcript-emit=4` | 4 |
| live.meeting-translation | Live panel, translating meeting UK ↔ EN, both directions | `--ui-testing-open=livePanel.meetingTranslation --ui-testing-transcript-emit=4` | 4 |
| onboarding.welcome | Setup guide, step 1 Welcome | `--ui-testing-open=onboarding`, without `-onboarding.completed` | 4 |
| onboarding.sign-in | Setup guide, Sign in, signed out (Telegram, Google, email code) | `--ui-testing-open=onboarding.signIn --ui-testing-signed-out`, without `--ui-testing-signed-in` and `-onboarding.completed` | 4 |
| onboarding.sign-in-done | Setup guide, Sign in, already signed in | `--ui-testing-open=onboarding.signIn`, without `-onboarding.completed` | 4 |
| onboarding.ready | Setup guide, last step Ready | `--ui-testing-open=onboarding.ready`, without `-onboarding.completed` | 4 |
| palette.history | History palette (⌥⌘H), empty | no open target; bridge `{"cmd":"hotkey","keys":"cmd+opt+h"}` | 4 |
| translate.window | Translate selected text window (⌥⌘T), source from a stubbed selection, server unreachable | no open target; bridge `{"cmd":"selection.set","text":"Good morning, let's start the review."}` then `{"cmd":"hotkey","keys":"cmd+opt+t"}` | 4 |
| typing.hint.1 | Typing hint: layout-fix receipt toast with undo (clickable) | `--ui-testing-typing-hints=200,1200` | 4 |
| typing.hint.2 | Typing hint: layout-fix receipt toast (not clickable) | `--ui-testing-typing-hints=200,1200` | 4 |
| typing.hint.3 | Typing hint: proposal, wrong layout `ghbdsn` → `привіт` | `--ui-testing-typing-hints=200,1200` | 4 |
| typing.hint.4 | Typing hint: proposal, spelling correction | `--ui-testing-typing-hints=200,1200` | 4 |

Common arguments (profile `P-STD` from `DidunyUITests/Support/LaunchProfile.swift`, plus reduce motion):

```
-AppleLanguages (en|uk) -AppleLocale en_US|uk_UA -proxyBaseURL http://127.0.0.1:9 -SUEnableAutomaticChecks NO
--ui-testing-reset -onboarding.completed YES -onboarding.version 1
--ui-testing-signed-in --ui-testing-quota=available --ui-testing-stub-engines --ui-testing-stub-paste
--ui-testing-fixed-clock=2026-11-06T10:00:00Z --ui-testing-command-panel-pinned --ui-testing-power=ac
--ui-testing-parakeet=downloaded --ui-testing-whisper-models=ggml-large-v3-turbo:active
--ui-testing-elevenlabs-key=absent --ui-testing-apple-speech=available --ui-testing-input-bridge
--ui-testing-probe --ui-testing-reduce-motion
```

Light: `-NSRequiresAquaSystemAppearance YES`. Dark: `-AppleInterfaceStyle Dark`
(`-AppleInterfaceStyle Light` does not override a Dark system).
Environment: `DIDUNY_UI_TEST_SEED={"defaults":{"edgePanelDockEdge":"right","recordingFeedbackSurface":"compactPanel"}}`.

## Not captured

| id | Reason |
|----|--------|
| recordings.detail | No seeding path for the Recordings library (no `DIDUNY_UI_TEST_SEED` key or flag writes recordings), so there is no row to open. `recordings.list` shows the empty state. |
| tray.menu | The menu bar menu opens only on a click on the status item. This capture launched the app directly (see below), without UI automation, so nothing could click. |
| onboarding.capture-panel, onboarding.permissions, onboarding.practice, onboarding.plans | No open target; they are reached only by clicking Continue (needs UI automation). Practice also needs real microphone and Accessibility permission; Plans needs the billing server. |
| typing.hint (recovery and deferred chip rows) | `TypingHintsUITestPreview` asks for 7 rows; only 4 windows appeared (two receipt toasts, two proposals). The "bring back proposal", "apply again" and deferred-chip rows did not show. |
| PasteMark | No test entry point; it needs a real caret in another app. |
| Dynamic Notch recording surface | Not in the fixtures (`recordingFeedbackSurface` is `compactPanel`); not a v1 target for Windows. |
| Live panel end states (processing, success, error) | No open target or bridge command for them. |

## How to re-run

The capture launches the DEV build directly with the arguments in the table and saves each window with
`screencapture -o -l<windowID>`. XCUITest is not used, because macOS UI Automation Mode needs an
administrator authentication on this Mac. The tools are in `docs/windows-handoff/tools/`.

1. Build the Debug configuration with ad-hoc signing and its own name and bundle ID. The capture resets
   the app's data, and "Diduny DEV" ignores every UI-test flag, so only this copy is changed:

   ```sh
   ./scripts/generate_project.sh
   xcodebuild build -project Diduny.xcodeproj -scheme "Diduny DEV" -configuration Debug \
     -destination "platform=macOS,arch=arm64" -derivedDataPath build/DerivedData \
     DEV_APP_NAME="Diduny Capture" DEV_BUNDLE_ID=ua.com.rmarinsky.diduny.dev.capture \
     CODE_SIGN_IDENTITY=- CODE_SIGN_STYLE=Manual DEVELOPMENT_TEAM= ONLY_ACTIVE_ARCH=YES
   ```

2. Build the two helpers (`wins` lists the windows of a process, `bridge` sends a UI-test bridge command):

   ```sh
   cd docs/windows-handoff/tools && swiftc wins.swift -o wins && swiftc bridge.swift -o bridge && cd -
   ```

3. Capture (the terminal needs the Screen Recording permission). Groups: main, panel, live, onboarding, signedout, other. No group means all:

   ```sh
   python3 docs/windows-handoff/tools/capture.py "build/DerivedData/Build/Products/Debug/Diduny Capture.app" docs/windows-handoff/screenshots
   ```

Light appearance needs `-NSRequiresAquaSystemAppearance YES`; `-AppleInterfaceStyle Light` does not override a dark system.
The signed-out run must drop `--ui-testing-signed-in`, because it wins over `--ui-testing-signed-out`.
