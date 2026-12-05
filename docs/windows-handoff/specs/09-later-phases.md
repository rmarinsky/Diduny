# 09. Later phases (P5-P9): orientation

This is a map, not a spec. Each phase gets its own spec before work starts.

DECISIONS #8 names the phases: P5 dictation depth, P6 meeting depth, P7 calendar and views, P8 Papuga, P9 batches, files, URLs, YouTube and grouping. DECISIONS does not list the features inside each phase. The feature lists below are a proposal from the Mac code [unverified: Roman has not confirmed the split].

All later phases use the same proxy contract (spec 07) and the same library format (spec 08). A feature that adds a field to `Recording` adds it as optional.

## P5. Dictation depth

Features:

- Local transcription with no network: Whisper and Parakeet V3.
- Bring-your-own-key provider (ElevenLabs).
- Learned vocabulary and the protected word list.
- Spoken commands in dictation (`SpokenCommandProcessor`) [unverified: which commands exist].
- History palette (Ctrl+Alt+H) and clipboard history [unverified: DECISIONS lists the Ctrl+Alt+H default, so the palette may belong to v1].

Mac source:

- `Core/Whisper/*`, `Core/Services/WhisperTranscriptionService.swift`
- `Core/Providers/ParakeetProvider.swift`, `Packages/FluidAudioLite` (FluidAudio 0.17.7, Core ML)
- `Core/Providers/ElevenLabs/*`, `Core/Providers/ProviderKeyStore.swift`
- `Core/Vocabulary/*`, `Core/Services/ProtectedLexiconService.swift`
- `Core/Services/SpokenCommandProcessor.swift`
- `Features/HistoryPalette/*`, `Features/Clipboard/*`

Windows approach:

- Whisper: whisper.cpp built for Windows (CPU, and Vulkan or CUDA when present) through P/Invoke. Same model files as the Mac catalog.
- Parakeet V3: the Mac uses Core ML through FluidAudio. On Windows use an ONNX export with ONNX Runtime (DirectML for GPU, CPU as fallback) [unverified: which export, and its speed on a common laptop].
- Provider keys go to Credential Manager, like the session (spec 08, section 10).

Main risks:

- ONNX speed and model size on low-end PCs. Measure before you promise "local" in the UI.
- GPU driver differences (DirectML). Keep a CPU path that always works.

## P6. Meeting depth

Features:

- Speaker labels on this PC (diarization) and "me" from a voice profile.
- Speaker names, notes on recordings, agent commands.
- Telegram link (the bot transcribes voice messages): `GET/DELETE /api/v1/telegram/link`, `POST /api/v1/telegram/link-code` (spec 07, section 10).
- Meeting join detection (start recording when a call starts).

Mac source:

- `Core/Services/LocalSpeakerDiarizer.swift` (FluidAudio offline diarizer), `LocalSpeakerLabelService.swift`, `SpeakerLabeling.swift`, `MeetingTracksReader.swift`
- `Core/Storage/VoiceProfileStore.swift`
- `Core/Notes/*`, `Features/Notes/*`
- `Core/Agents/*`
- `Core/Services/AuthService.swift` (Telegram link)
- `Core/Services/MeetingJoinMonitor.swift`

Windows approach:

- Diarization: an ONNX model (for example a pyannote segmentation model plus a speaker embedding model, as sherpa-onnx packs them) on ONNX Runtime [unverified: model choice and licence].
- Use the 2-channel `tracks` file from v1 (mic vs system). It gives "me vs others" with no model at all. Ship that first.
- Meeting join detection: watch audio sessions per process (WASAPI session enumeration) for Teams, Zoom, Meet in a browser [unverified: reliable signal per app].

Main risks:

- Diarization quality differs from the Mac model. Use the same test recordings on both platforms and compare.
- Model download size.

## P7. Calendar and views

Features:

- Link recordings to calendar events, meeting reminders, attendee names as speech context.
- Overview (stats, time saved), full library views and filters.

Mac source:

- `Core/Calendar/CalendarMeeting.swift`, `CalendarConnection.swift`, `SystemCalendarSource.swift` (EventKit)
- `Features/Calendar/*` (`CalendarReminderController.swift`)
- `Features/Overview/*`, `Features/RecordingsLibrary/*`
- `Core/Calendar/Browser/*` is **dropped** on Windows (DECISIONS #7).

Windows approach:

- Microsoft 365 and Outlook.com: Microsoft Graph (`/me/calendarView`) with MSAL, public client, loopback redirect.
- Google Calendar: Google OAuth with PKCE and loopback (the same pattern as sign-in, spec 07, 4.3) and the Calendar API, scope `calendar.readonly`.
- Map both to the existing `CalendarMeeting` shape (spec 08, 3.1). `calendarID` gets a provider prefix so ids from two accounts never collide [unverified: decide the prefix format].
- Tokens in Credential Manager.

Main risks:

- Google verification for a sensitive scope (`calendar.readonly`) can take weeks. Start the review early.
- Company tenants can block user consent in Microsoft Graph. Show a clear message when admin consent is needed.
- Time zones and all-day events: test with events in other zones.

## P8. Papuga (fix text typed in the wrong layout)

Features:

- Fix a word typed in the wrong layout (EN ↔ UA) while typing, typing hints, the swap-selection shortcut, typing stats and the typing test.

Mac source:

- `Packages/PapugaKit` (`Core/*`: scorers, SymSpell, n-grams, auto-fix decisions; `Engine/*`: event tap, controller) and `Packages/PapugaKit/Tests/PapugaKitTests`
- `Core/Typing/*` (`TypingEngineHost.swift`, `TypingConvertMonitor.swift`, `TypingDailyStats.swift`)
- `Features/TypingHints/*`, `Features/TypingTest/*`

Windows approach:

1. **Test corpus first.** Export the PapugaKit test cases (input keys, layout, expected fix or no fix) to JSON in `shared/`. Run them against the Swift code, so the corpus is proven before any port.
2. Port the decision core (`PapugaKit/Core`) to C#. Replace the Apple parts: `AppleNLScorer` and `SpellCheckingClient` (NSSpellChecker) → Windows Spell Checking API (`ISpellChecker`) or the bundled dictionaries; `CLD3Scorer` → CLD3 native library through P/Invoke [unverified: CLD3 build for Windows].
3. The input side is new: a low-level keyboard hook (`WH_KEYBOARD_LL`), `ToUnicodeEx` with the active layout, `SendInput` to replace text, and the layout list from `GetKeyboardLayoutList`.
4. Both platforms run the same corpus in CI.

Main risks:

- Wrong fixes are worse than no fix. Ship with the corpus pass rate equal to the Mac, not lower.
- Hooks and `SendInput` do not reach elevated windows (UIPI). Show that Papuga is off in admin apps.
- Some apps (games, remote desktops, terminals) handle input in their own way. Keep an app deny list, as on the Mac (`AutoFixAppPolicy`).

## P9. Batches, files, URLs, YouTube and grouping (last)

Features:

- Import audio and video files, transcribe many files as one batch, transcribe a URL or a YouTube video, group recordings.

Mac source:

- `Core/Services/FileTranscriptionBatchService.swift`, `Core/Storage/TranscriptionBatchStorage.swift`
- `Core/Services/ImportedMediaAudioPreparer.swift`, `AsyncTranscriptionJobService.swift` (already in v1 for meetings)
- `Core/Services/RemoteMediaService.swift` (yt-dlp with a bundled QuickJS `qjs`), `Core/Models/RemoteMediaModels.swift`
- `Features/Transcription/*` (batches views)

Windows approach:

- Decode files with Media Foundation; use FFmpeg only for formats it cannot read [unverified: which formats need FFmpeg].
- yt-dlp for Windows (`yt-dlp.exe`) plus a JS runtime, signed and shipped with the app, or downloaded on first use with a hash check.
- Reuse `POST /api/v1/jobs` and the SSE stream (spec 07, 6.3).
- `transcription_batches.json` and the batch fields of `Recording` (spec 08) stay the same.

Main risks:

- yt-dlp changes often and YouTube breaks it often. It needs its own update channel, separate from app releases.
- Shipping a third-party exe affects SmartScreen and antivirus reputation (DECISIONS #3). Sign it, or download it on demand.
- Rights to download media: keep the Mac acknowledgement step (`remoteMediaRightsAcknowledged`).
