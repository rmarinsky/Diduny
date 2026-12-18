<p align="center">
  <a href="https://stand-with-ukraine.pp.ua">
    <img src="https://raw.githubusercontent.com/vshymanskyy/StandWithUkraine/main/banner-direct-single.svg" alt="Stand With Ukraine">
  </a>
</p>

<p align="center">
  <img src="icons/transparent/App Store.png" width="128" height="128" alt="Diduny Icon">
</p>

<h1 align="center">Diduny</h1>

<p align="center">
  <a href="https://stand-with-ukraine.pp.ua"><img src="https://img.shields.io/badge/made_in-ukraine-ffd700.svg?labelColor=0057b7" alt="Made in Ukraine"></a>
  <a href="https://scorecard.dev/viewer/?uri=github.com/rmarinsky/Diduny"><img src="https://api.scorecard.dev/projects/github.com/rmarinsky/Diduny/badge" alt="OpenSSF Scorecard"></a>
</p>

<p align="center">
  A native macOS menu bar app for voice dictation. Record your voice, get it transcribed, and automatically paste the text.
</p>

## Features

- **Voice Dictation** — Press the hotkey (or hold push-to-talk), speak, stop — text appears
- **Menu Bar App** — Lives in your menu bar; a Dock icon shows only while its window is open or a meeting records
- **Global Hotkey** — Default: `Cmd+Opt+D`
- **Push-to-Talk** — Hold or tap twice Right Option (dictation); tap Right Shift twice (voice translation); keys configurable
- **Meeting Recording** — Capture system audio from Zoom, Meet, etc. (`Cmd+Opt+M`)
- **Text Translation** — Translate selected text between languages (`Cmd+Opt+T`)
- **Real-time Transcription** — Live streaming transcription via WebSocket
- **Local Whisper** — On-device transcription with whisper.cpp (Metal GPU)
- **Auto-Paste** — Transcribed text automatically pastes to active app

## Requirements

- macOS 14.0+ (Sonoma)

### Build from Source

- Xcode 17.0+
- [Homebrew](https://brew.sh) (for XcodeGen)

## Build & Install

### 1. Clone the Repository

```bash
git clone https://github.com/rmarinsky/Diduny.git
cd Diduny
```

### 2. Generate Xcode Project

```bash
./scripts/generate_project.sh
```

This installs XcodeGen (if needed) and generates `Diduny.xcodeproj`.

### 3. Build & Install

**Option A: Dev install script**
```bash
./scripts/dev_install.sh
```

**Option B: Open in Xcode**
```bash
open Diduny.xcodeproj
```
Select the **Diduny DEV** scheme and press `Cmd+R`.

## First Launch Setup

### 1. Grant Permissions

The app will request these permissions:

| Permission | Why Needed | How to Grant |
|------------|-----------|--------------|
| **Microphone** | Record your voice | Click "Allow" when prompted |
| **Accessibility** | Auto-paste text (Cmd+V simulation) | System Settings → Privacy & Security → Accessibility → Enable Diduny |
| **Screen Recording** | Meeting recording (system audio) | System Settings → Privacy & Security → Screen Recording → Enable Diduny |

### 2. Sign In

1. Click the menu bar icon → **Settings** → **Account**
2. Sign in with Google, Telegram or an email code
3. The app connects to the proxy server for cloud transcription

## Usage

### Voice Dictation

| Action | Method |
|--------|--------|
| Start/Stop Recording | Menu bar icon → **Dictation** |
| Start/Stop Recording | Press `Cmd+Opt+D` |
| Push-to-Talk | Hold `Right Option` (after 1 s), or tap it twice |

### Translation

| Action | Method |
|--------|--------|
| Voice translation | Tap `Right Shift` twice |
| Translate selected text in place | Tap `Opt+Cmd` twice |
| Open translation window | Press `Cmd+Opt+T` |

### Meeting Recording

| Action | Method |
|--------|--------|
| Start/Stop Meeting Recording | Press `Cmd+Opt+M` |

Records system audio (Zoom, Google Meet, Teams, etc.) and transcribes when stopped.

### Settings

Access via menu bar icon → **Settings**:

- **General** — App language, launch at login, microphone, auto-paste, sounds, where the recording shows
- **Modes & shortcuts** — Engines per mode, global hotkeys, push-to-talk keys
- **Languages** — Recording and translation languages, favorites
- **Mistyping** — Wrong-layout fixes while typing, typing test
- **Meetings** — Calendar, audio source and levels (Audio)
- **Engines** — Local models, providers, benchmark
- **Account** — Sign in, plan and usage
- **About Diduny** — Version and updates

## Troubleshooting

### App doesn't appear in menu bar
- Check if app is running: `ps aux | grep Diduny`
- Try relaunching the app

### Microphone not working
- System Settings → Privacy & Security → Microphone → Ensure Diduny is enabled
- Try selecting a different audio device in Settings → Audio

### Auto-paste not working
- System Settings → Privacy & Security → Accessibility → Enable Diduny
- Restart the app after granting permission

### Meeting recording not capturing audio
- System Settings → Privacy & Security → Screen Recording → Enable Diduny
- Restart the app after granting permission

## Uninstall

```bash
# Remove app
rm -rf /Applications/Diduny.app

# Remove preferences (optional)
defaults delete ua.com.rmarinsky.diduny

# Remove keychain items (optional)
security delete-generic-password -s "ua.com.rmarinsky.diduny" 2>/dev/null
```

## License

Copyright (C) 2025 Roman Marinsky

The source code of the Diduny apps (macOS and Windows) is released under the [GNU General Public License v3.0](LICENSE). You may use, change and share it; versions you distribute must stay open under GPL-3.0.

Code published before this change was released under the MIT License, and those copies stay under MIT.

The app is free. Paid plans give access to some features of the Diduny cloud service. The server is not part of this repository, and the license covers the code here, not access to the cloud service. The name Diduny and its logo are not licensed for use in forks.
