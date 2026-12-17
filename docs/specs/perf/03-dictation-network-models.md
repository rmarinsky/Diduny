# Perf spec 03: dictation, network, local models

Status: implementation and verification spec. No app code was changed to write it. Repo state read: branch
`fix/calendar-duplicate-invites`, commit `6901b66`. All paths are relative to the repo root. Line numbers are from
that commit; re-check them before you edit.

Sources: `final-plan.md` (packages P08–P14, P17, P24, P25), designs A/B/C, Apple research 1–3. Where the Apple research
and a design disagree, this spec follows the Apple research (marked "Apple"). Every claim that I could not verify in
code is marked **UNVERIFIED**.

Test command (from `.github/workflows/test.yml`), one class:

```bash
xcodebuild test -project Diduny.xcodeproj -derivedDataPath build/DerivedData -scheme "Diduny DEV" \
  -destination "platform=macOS,arch=arm64" DEV_APP_NAME="Diduny Tests" \
  DEV_BUNDLE_ID=ua.com.rmarinsky.diduny.dev.testing CODE_SIGN_IDENTITY=- CODE_SIGN_STYLE=Manual \
  DEVELOPMENT_TEAM= ONLY_ACTIVE_ARCH=YES SKIP_REMOTE_MEDIA_RUNTIME=YES \
  -only-testing:DidunyTests/<ClassName>
```

Swift Testing suites use `-only-testing:DidunyTests/<SuiteName>` the same way.

---

## 0. Index

| Id | Title | Risk | Depends on |
|---|---|---|---|
| DICT-1 | Speech gate analyses only the new chunk | low–medium | — |
| DICT-2 | Realtime session closed when Stop beats the handshake | medium | NET-1 (test server) |
| DICT-3 | Keychain read once per recording in route resolution | medium | MEET-2 (`EngineReadinessCache`, spec 02) |
| NET-1 | Shared long-lived `URLSession`s | medium | — |
| NET-2 | One JSON decode per realtime frame | low | — |
| NET-3 | ElevenLabs reconnect backoff | medium | — |
| NET-4 | Cancel ping loop, sign-in listener, analyzer task, benchmark socket on every terminal path | low | NET-1 (test server) |
| MOD-1 | Parakeet and speaker models unload when idle and under memory pressure | medium | — |
| MOD-2 | Block-wise audio conversion for long files | medium | — |
| MOD-3 | YouTube: cancel, pipe readers, temp audio sweep | low (cancel) / medium (readers) | Roman's approval for the sweep |
| MOD-4 | Batch persistence: checkpoints now, progress debounced | medium | IDLE-7 (`DebouncedFileWriter`, spec 01) |
| SMALL-1 | One `AVAudioConverter` per Apple live session | low | — |
| SMALL-2 | One ordered consumer for Whisper live preview audio | low | — |
| SMALL-3 | Benchmark summary counts errors with two rows | low | — |
| SMALL-4 | Benchmark loads Whisper once per run | — | **Deferred** (needs a decision, see 0.3) |

Recommended commit order (each item is one commit, tests first): NET-2 → NET-4 → NET-1 → DICT-2 → DICT-1 → SMALL-1 →
SMALL-2 → SMALL-3 → NET-3 → MOD-3 (cancel and readers) → MOD-2 → MOD-1 → DICT-3 (after MEET-2) → MOD-4 (after IDLE-7) →
MOD-3 sweep (after approval).

### 0.1 Shared components defined here

| Component | File | Used by |
|---|---|---|
| `IncrementalSpeechDetector` | `Diduny/Core/Services/PreConnectAudioBuffer.swift` | DICT-1 |
| `RealtimeSocketSession` | `Diduny/Core/Services/RealtimeSocketSession.swift` | NET-1, DICT-2, NET-4 (benchmark) |
| `LongRunningSessions` | same file as above | NET-1 |
| `RealtimeFrame` | `Diduny/Core/Services/RealtimeFrame.swift` | NET-2 |
| `ReconnectBackoff`, `NetworkPathTrigger` | `Diduny/Core/Providers/ElevenLabs/ReconnectBackoff.swift` | NET-3 |
| `IdleModelUnloader`, `ModelMemoryPressureMonitor` | `Diduny/Core/Services/IdleModelUnloader.swift` | MOD-1 (Parakeet, diarizer; Whisper gets only the pressure hook) |
| `AudioConverter.samples(from:)` | `Diduny/Core/Whisper/AudioConverter.swift` | MOD-2 |
| `ProcessPipeRunner` | `Diduny/Core/Services/ProcessPipeRunner.swift` | MOD-3 |
| `RemoteMediaTempSweeper` | `Diduny/Core/Services/RemoteMediaTempSweeper.swift` | MOD-3 |
| `OrderedAudioFeed` | `Diduny/Core/Services/OrderedAudioFeed.swift` | SMALL-2 (if spec 02 already defines it, use that one) |
| Test support: `LocalRealtimeServer` (moved from `StopContractServer`), `SuspendingRealtimeService`, `CountingKeychain` | `DidunyTests/Support/` | DICT-2, DICT-3, NET-1, NET-2, NET-4 |

### 0.2 Shared components consumed (defined in other specs)

**`EngineReadinessCache` (spec 02, MEET-2).** DICT-3 uses only these members. If MEET-2 names them differently, use MEET-2's
names; the behaviour below is what DICT-3 needs.

```swift
@MainActor final class EngineReadinessCache: EngineReadinessSource {
    static let shared: EngineReadinessCache
    func readiness(of engine: EngineID) -> EngineReadiness   // memory read, no Keychain
    func hasKey(_ providerID: String) -> Bool                // memory read
    var providersWithKey: Set<String> { get }                // memory read
    func refreshKeys()                                       // re-reads key presence from the Keychain once
}
```

Required behaviour: `ProviderKeyStore.save/delete/remove` invalidate key presence synchronously (no stale window after an
in-app change); `refreshKeys()` does one Keychain read per key-based provider (today only ElevenLabs:
`ElevenLabsModule.requiresKey = true`, `Diduny/Core/Providers/ElevenLabs/ElevenLabsModule.swift:40`).

**`DebouncedFileWriter` (spec 01, IDLE-7).** MOD-4 uses:

```swift
final class DebouncedFileWriter {
    init(url: URL, delay: TimeInterval, queue: DispatchQueue = …,
         write: @escaping (Data, URL) throws -> Void = atomicWrite,
         onFailure: @escaping @MainActor (Error) -> Void)
    func schedule(_ makeData: @escaping () throws -> Data)  // newer snapshot replaces a waiting one
    func flush() throws                                     // synchronous; when it returns, nothing is waiting or in flight
    static func flushAll()                                  // AppDelegate: terminate + willSleep (owned by IDLE-7)
}
```

Required behaviour: while a write waits, sudden termination is disabled; `flush()` returns only after the in-flight write
finished (MOD-4 relies on this to keep write order with its synchronous checkpoint writes); tests can inject `write` and a
delay of 0 or a manual queue. If IDLE-7 does not give "nothing in flight after `flush()`", MOD-4 cannot start.

### 0.3 Deferred, and why

- **SMALL-4 (benchmark Whisper context per clip).** Confirmed: `WhisperBenchmarkEngine.transcribe`
  (`Diduny/Core/Benchmark/BenchmarkEngines.swift:169-174`) builds `WhisperContext(modelPath:)` per clip. But the engine
  reports `loadSeconds` per clip, so the reload is part of what the "load" column shows. Changing it changes reported
  numbers. Final plan O7 recommends no change. Spec for later is in section SMALL-4.
- **TN3151 (Network framework WebSocket).** Not in this PR. See NET-1 step 6.
- **Windowed Whisper for long files** (final plan B12 second half, O9): changes text at window borders. Not in MOD-2.

### 0.4 Measurement script

`scripts/perf/measure.sh <scenario>` with the scenarios `idle`, `audio-playing`, `meeting`, `silent-dictation`,
`library-large` is created by another package (P00). It does not exist in this commit (**UNVERIFIED** flags and output
format). Where no scenario fits (batch, YouTube, long-file transcription) this spec gives the exact command with
macOS tools (`footprint`, `heap`, `leaks`, `lsof`, `fs_usage`, `log stream`). Always measure the DEV build
("Diduny DEV", bundle `ua.com.rmarinsky.diduny.dev`), the same machine, on power, before and after, and put both numbers
in the commit message.

`PID=$(pgrep -x "Diduny DEV")` is used below.

---

## DICT-1. Speech gate analyses only the new chunk

### 1. Problem
`RealtimeSpeechGate.append` (`Diduny/Core/Services/PreConnectAudioBuffer.swift:65-87`) appends the chunk, then calls
`AudioSpeechDetector.hasSpeech(inPCM16: pendingAudio.data)` (line 72). `pendingAudio.data` (lines 25-27) concatenates
every pending chunk (up to 480 000 bytes = 15 s). `hasSpeech(inPCM16:)` (`Diduny/Core/Services/CloudTranscriptionService.swift:469-480`)
copies the bytes to `[UInt8]`, builds a `[Float]` sample by sample, then `detectSpeech` → `buildFrameMetrics`
(lines 482-545) scans every 20 ms frame again. All of this runs under the gate lock on the realtime mic queue
(`RealtimeAudioStreamer`, `Diduny/Core/Services/AudioRecorderService.swift:685-710`) for each chunk (about 10 per second)
until the gate opens. A silent 15 s dictation does about 150 scans of a buffer that grows to 240 000 samples: about
18 million sample reads and 200 MB of short-lived allocations (estimate from the code, not measured).

How detection works today (must be reproduced exactly):
- Frames of 320 samples (20 ms) start at sample 0 of the concatenated pending buffer.
- The last frame is analysed if it has at least 160 samples, else ignored.
- A frame is voiced if `rms >= 0.0015 && peak >= 0.015` (`rms = sqrt(sumSquares / count)`, `peak = max |sample|`,
  sample = `Float(Int16) / 32768`).
- Speech = `voicedFrames >= minSpeechFrames && longestRun >= minConsecutiveFrames` over the whole pending buffer, with
  `minSpeechFrames = max(1, Int(ceil(0.18 * 16000 / 320)))` (= 9) and `minConsecutiveFrames = max(3, minSpeechFrames / 2)` (= 4).
- Byte pairs are read across chunk borders (`stride(from: 0, to: count - 1, by: 2)` over the concatenation); a final odd
  byte is ignored.
- The buffer cap (480 000 bytes) evicts the oldest chunk; the first eviction sets `didOverflow`, which reports the
  no-speech timeout once. After the first eviction the frame grid moves with the evicted chunk sizes (chunks are not
  multiples of 640 bytes: the mic tap gives about 2 730 bytes per chunk at 48 kHz, **UNVERIFIED** exact size).

What happens after the timeout: `speechGatedAudioDelivery` (`Diduny/App/AppDelegate+Recording.swift:1092-1102`) calls
`onNoSpeech`, and every caller's `onNoSpeech` cancels the recording when it is still `.recording`
(`AppDelegate+Recording.swift:908-918`, `AppDelegate+TranslationRecording.swift:755-764`). So analysis after the timeout
only matters for the few chunks that arrive before the cancel reaches the main actor.

### 2. Behaviour that must not change
- The gate opens on the same `append` call as today for every input up to and including the append that reports the
  timeout (equivalence test below).
- When it opens, it returns every pending chunk, in order, including the current one; after that `append` returns
  `[data]` unchanged.
- `consumeNoSpeechTimeout()` returns `true` exactly once, at the append where the buffer first evicts, if the gate is not
  open.
- Empty `Data` returns `[]` and changes nothing.
- Callers (all through `speechGatedAudioDelivery`): dictation cloud, ElevenLabs live, ElevenLabs after-Stop, Parakeet,
  Whisper notch and Whisper live preview (`AppDelegate+Recording.swift:926, 937, 949, 979, 996`); voice translation
  (`AppDelegate+TranslationRecording.swift:774, 782, 788, 803`). Meetings do not use the gate (verified by grep).
- `AudioSpeechDetector.hasSpeech(in:)` (file pre-check for HTTP transcription, `CloudTranscriptionService.swift:294`,
  `AsyncTranscriptionJobService.swift:407`) is not changed.
- `PreConnectAudioBuffer` behaviour used by `CloudRealtimeService` and `ElevenLabsRealtimeService` (FIFO, eviction,
  `didOverflow`, `removeAll`) is not changed.
- The UI message "No speech detected. Recording cancelled." and its timing (15 s of no speech).

Intended difference (state it in the commit): after the timeout append, the gate does not analyse later chunks; they stay
buffered (bounded) and are not delivered. Today a word in the 50–200 ms between the timeout and the cancel could still
open the gate; the recording is cancelled and its audio discarded either way (`cancelRecording(forceDiscardAudio: true)`).

### 3. Safety net before the change
Existing: `DidunyTests/PreConnectAudioBufferTests.swift` (`testRealtimeSpeechGateKeepsSilenceLocalAndTimesOut`,
`testRealtimeSpeechGateReleasesBufferedAudioAfterSpeech`, `testRealtimeSpeechGateOpensWhenSpeechStartsImmediately`,
buffer tests, `testSpeechPrecheck*`); `SilenceAutoStopTests` (uses `speech-tts.m4a`).

Add first, on today's code, new file `DidunyTests/SpeechGateEquivalenceTests.swift` (XCTest):
- Oracle `ReferenceGate` in the test file: a `PreConnectAudioBuffer(maxBytes:)` plus, per append, `AudioSpeechDetector.hasSpeech(inPCM16:)`
  on the concatenation of the buffer's chunks (the test builds the concatenation itself, so it does not need `data`).
  It records, per append: returned chunks, open state, timeout flag. This is today's algorithm verbatim. Keep
  `AudioSpeechDetector.hasSpeech(inPCM16:)` in the app code: it is the oracle and stays the reference.
- Fixtures, generated in the test (deterministic, seeded `SystemRandomNumberGenerator` replacement: a simple LCG so the
  data is the same on every machine), 16 kHz mono Int16:
  1. `silence20s`: 20 s of zeros.
  2. `lowNoise20s`: 20 s uniform noise, amplitude ±0.001 (never voiced).
  3. `loudNoise20s`: 20 s uniform noise, amplitude ±0.02 (voiced today; the gate opens on noise — keep that).
  4. `speech`: `DidunyTests/Fixtures/speech-tts.m4a` through `AudioConverter.convertToWhisperFormat`, then `Int16(clamping: Int(x * 32767))`.
  5. `speechAfter10sSilence`: 10 s zeros + `speech`.
  6. `speechAfter10sNoise`: 10 s `lowNoise` + `speech`.
  7. `speechAfter16sSilence`: 16 s zeros + `speech` (crosses the timeout).
  8. `liveRecording`: `DidunyTests/Fixtures/live-recorded-inflated-duration.m4a` converted like 4 (real mic audio;
     content **UNVERIFIED**, the test only needs it to be deterministic).
  9. Optional `roomNoise`: a 10 s room-noise WAV recorded on the DEV Mac with no speech, added as
     `DidunyTests/Fixtures/room-noise-16k.wav` (record with QuickTime or `ffmpeg -f avfoundation -i ":0" -t 10 -ar 16000 -ac 1`;
     no private speech in it).
- Chunk patterns: (a) 3 200 bytes; (b) alternating 2 730 / 2 732 bytes (48 kHz tap shape); (c) seeded random even sizes
  2…8 000; (d) seeded random sizes 1…8 000 including odd sizes; (e) one chunk with all data.
- Test `test_gateMatchesReferenceOnEveryFixtureAndChunking`: for every fixture × pattern × cap (`480_000` and `64_000`),
  feed the production `RealtimeSpeechGate` and the oracle the same chunks; assert equal returned chunks and equal timeout
  flags for every append **up to and including the timeout append**. Passes on today's code by construction.
- Test `test_goldenOpenIndices`: for the default cap and pattern (a), assert the append index where the gate opens (or
  `nil`) and the timeout index per fixture. The implementer runs it once on today's code, writes the numbers into the
  test, and commits the test before the change. Expected shape: `silence20s` → never opens, timeout at append 151;
  `speech` → opens within the first appends; `speechAfter10sSilence` → opens at about append 100 + k; numbers are
  **UNVERIFIED** until that run.
- Test `test_afterTimeoutGateStaysClosed` is written with the change (it documents the intended difference): fixture 7,
  assert the gate never opens after the timeout append. On today's code it fails; that is expected.

### 4. Implementation
1. In `Diduny/Core/Services/CloudTranscriptionService.swift`, `enum AudioSpeechDetector`: make `frameSize`,
   `minSpeechDurationSeconds`, `minRmsThreshold`, `minPeakThreshold` internal (drop `private`), and add
   `static var minSpeechFrames: Int` and `static var minConsecutiveFrames: Int` that use today's exact expressions
   (lines 487-495). `detectSpeech` uses them. No other change in that enum.
2. In `PreConnectAudioBuffer.swift` add:

```swift
/// Today's whole-buffer speech rule, computed incrementally: each sample is read once.
/// Valid while the pending buffer has never evicted (the frame grid starts at its first sample).
struct IncrementalSpeechDetector {
    private(set) var voicedFrames = 0          // complete frames only
    private(set) var longestRun = 0
    private var currentRun = 0                 // run that ends at the last complete frame
    private var carryByte: UInt8?              // odd byte across chunk borders
    private var tail: [Float] = []             // < frameSize samples, reserved once
    private var scratch: [Float] = []          // reused per chunk
    private(set) var samplesAnalysed = 0       // test/diagnostic counter

    mutating func reset()
    /// Adds the chunk and returns today's `detectSpeech` result for everything added since `reset()`.
    mutating func append(_ data: Data) -> Bool
}
```

   `append`:
   - Prepend `carryByte` if set; if the byte count is odd, keep the last byte as the new `carryByte`.
   - Convert the even part to `Float` once: copy bytes to a reused `[Int16]` with `withUnsafeBytes` + `copyBytes`
     (the `Data` may be unaligned), `vDSP_vflt16` (Accelerate, macOS 10.0+), then `vDSP_vsmul` by `1.0 / 32768`
     (a power of two, so the result equals `Float(Int16) / 32768` exactly).
   - Fill `tail` to 320, then process whole frames of the new samples; for each complete frame compute
     `rms` with `vDSP_rmsqv` and `peak` with `vDSP_maxmgv` (Apple research 3 §2). Voiced rule as today. Update
     `voicedFrames`, `currentRun`, `longestRun`.
   - Keep the remainder (< 320 samples) in `tail`.
   - Decision: if `tail.count >= 160`, compute the tail frame's voiced flag `v` (not committed);
     `voiced = voicedFrames + (v ? 1 : 0)`, `longest = max(longestRun, v ? currentRun + 1 : 0)`.
     Return `voiced >= minSpeechFrames && longest >= minConsecutiveFrames`.
   - Float order: `vDSP_rmsqv` sums in another order than today's scalar loop, so `rms` can differ in the last bit.
     The equivalence test is the gate. If any fixture differs, replace `vDSP_rmsqv` with today's scalar
     `sumSquares` loop per frame (still O(new samples)) and keep vDSP only for the Int16 → Float conversion and peak.
3. `RealtimeSpeechGate`:
   - Add `private var detector = IncrementalSpeechDetector()` and `private var analysing = true`.
   - `append`: if open → `[data]`. Append to `pendingAudio`. If `pendingAudio.didOverflow` became true in this append
     (first eviction): run **one** whole-buffer check exactly as today (concatenate the remaining chunks,
     `AudioSpeechDetector.hasSpeech(inPCM16:)`); if speech → open and release; else report the timeout, set
     `analysing = false`. Else if `analysing`: `detector.append(data)`; if true → open and release all chunks.
     If `!analysing`: return `[]` (data stays buffered, bounded by the cap).
   - The one whole-buffer check at the overflow keeps the result exact at the timeout append, where the grid moves.
4. Remove `PreConnectAudioBuffer.data` (lines 25-27): nothing else uses it after step 3 (verify with
   `grep -rn "\.data\b" Diduny | grep -i pending`). Tell Roman in the PR (rule: remove only code that the change made unused).
   Step 3 needs a way to concatenate once at overflow: add `func concatenated() -> Data` with a reserved capacity, used only there.
5. No setting changes. No new Apple API above macOS 10.x (vDSP).

### 5. Tests for the fix
- `SpeechGateEquivalenceTests` (above) pass unchanged.
- `test_afterTimeoutGateStaysClosed` passes.
- `test_workPerAppendIsBoundedByChunk` (`IncrementalSpeechDetectorTests`, new file): 150 appends of 3 200 bytes →
  `samplesAnalysed == 150 * 1600` (linear, not quadratic).
- `test_oddByteCarry`: chunks of 3, 1, 4 bytes give the same result as one 8-byte chunk.
- `test_performance` with `measure(metrics: [XCTCPUMetric()])`: 150 appends of 3 200-byte silence; record the baseline
  in the PR (no hard threshold in CI).
- Leak check: `weak var gate` built inside `speechGatedAudioDelivery`'s closure; after the closure is released, `gate == nil`.
- Existing `PreConnectAudioBufferTests` pass.

### 6. Manual check (DEV app)
1. Settings → Modes: dictation on Diduny Cloud. Press ⌘⌥D, say nothing for 16 s. Expected: at about 15 s the panel shows
   "No speech detected. Recording cancelled."; no entry in Recordings.
2. Press ⌘⌥D, wait 10 s silent, then speak one sentence, press ⌘⌥D. Expected: the sentence is pasted, including its first word.
3. Same as 2 with Parakeet and with Whisper (live panel on) selected.
4. Hold Right Option, say "test", release. Expected: "test" is pasted.

### 7. Measurement
`scripts/perf/measure.sh silent-dictation` (20 s silent push-to-talk). Expected: CPU time of the
`ua.com.rmarinsky.diduny.realtime.mic` queue thread down by more than 90 % (today grows linearly with the pending buffer;
after: constant per chunk). Allocations: `xcrun xctrace record --template Allocations --attach $PID --time-limit 25s`
during the scenario → bytes allocated by `AudioSpeechDetector.hasSpeech(inPCM16:)` from about 100–200 MB to 0
(estimate, **UNVERIFIED**).

### 8. Done when
- [ ] Equivalence and golden tests committed before the change and green after it.
- [ ] `PreConnectAudioBufferTests`, `SilenceAutoStopTests` green.
- [ ] Manual checks 1–4 pass.
- [ ] `silent-dictation` before/after numbers in the commit message.
- [ ] PR text lists the removed `PreConnectAudioBuffer.data` and the after-timeout difference.

### 9. Risk and rollback
Risk: a frame at the threshold flips because of float order (caught by the equivalence test; fallback in step 2).
Rollback: revert the commit; no stored data or setting is touched.

---

## DICT-2. Realtime session closed when Stop beats the handshake

### 1. Problem
- Voice: `stopVoiceRealtimeSession` (`Diduny/App/AppDelegate+Recording.swift:1104-1135`): when the session is not yet
  enabled, it calls `await dictationRealtimeService?.disconnect()` (line 1133). For Diduny Cloud
  `dictationRealtimeService` is `nil` and the shared `realtimeTranscriptionService` (`AppDelegate.swift:233`) is never
  disconnected. The `defer` cancels `voiceRealtimeConnectTask`, but `CloudRealtimeService.connect` does not check task
  cancellation, and its `proxy_ready` wait (`CloudRealtimeService.swift:312-333`) is a checked continuation that cancel
  does not wake. When `proxy_ready` arrives, the socket is connected, the ping loop runs every 30 s, and nothing uses it
  until the next connect on that service closes it.
- Order: the not-enabled branch disconnects before the `defer` clears the token and cancels the task.
- Translation: `stopTranslationRealtimeSession` (`AppDelegate+TranslationRecording.swift:884-904`) returns `.empty`
  with no disconnect at all (line 902-904). The connect task (lines 849-881) has no token: a late success sets
  `translationRealtimeSessionEnabled = true` after Stop, and a late failure sets `audioRecorder.onRealtimeAudioData = nil`
  — which, if the next recording already started, removes that recording's audio delivery.
- Also: `CloudRealtimeService.connect()` sets `sessionActive = true` (line 170) even when `disconnect()` already ran
  for this recording (connect task not started yet), so a disconnect that runs first does not stop a later connect.

### 2. Behaviour that must not change
- A normal Stop after the session is enabled finalizes and returns the text (voice and translation), with the
  optimistic cleanup path (`AppDelegate+Recording.swift:1137-1200`, `+TranslationRecording.swift:906-…`).
- A quick second recording right after Stop connects and works (shared cloud service).
- Connection failure during recording: status `.failed(...)`, `voiceRealtimeConnectionError` set, usage-limit switch
  (`switchDictationAwayFromUsedUpCloud`) for voice.
- Apple and ElevenLabs live services (`dictationRealtimeService`, `translationRealtimeService`) still get `disconnect()`
  on the not-enabled path (today voice only).
- Meeting sessions (`AppDelegate+MeetingEngineSessions.swift`) are not touched by DICT-2.
- `CloudRealtimeService.disconnect()` stays safe when nothing is connected (it only clears state, lines 548-581).
- Tests: `RealtimeStopContractTests` (`DidunyTests/CloudTranscriptionServiceE2ETests.swift:370-450`, runs by default
  with a local server), `MeetingLiveLibraryRowTests` (usage rejection binding), `VoiceTranslationTests`,
  `TranslationAfterStopTests`, `DictationEngineSwitchTests`.

### 3. Safety net before the change
- Move `StopContractServer` (`CloudTranscriptionServiceE2ETests.swift:452-560`) to
  `DidunyTests/Support/LocalRealtimeServer.swift`, internal, with options: `proxyReadyDelay: Duration?` (`nil` = never
  send), `closeAfterReady: UInt16?` (close code), `sendFinished: Bool`, `extraFrames: [String]`, and
  `openConnections: Int` (count of live server-side connections). `RealtimeStopContractTests` keep passing
  unchanged (characterization of the move).
- `DidunyTests/Support/SuspendingRealtimeService.swift`: a `RealtimeTranscriptionProtocol` fake whose `connect`
  suspends until `releaseConnect(throwing:)`, and counts `connectCalls`, `disconnectCalls`, `clearCallbacksCalls`.
- Characterization on today's code, new `DidunyTests/RealtimeStopBeforeHandshakeTests.swift`:
  - `test_normalStopAfterConnectDisconnectsOnce` (voice, fake service, release connect, wait enabled, stop) →
    `disconnectCalls == 1`, result not `.empty`. Passes today.
  - `test_cloudConnectThenDisconnectClosesServerConnection` (real `CloudRealtimeService` + `LocalRealtimeServer`):
    connect, disconnect → server `openConnections` reaches 0 within 2 s. Passes today.

### 4. Implementation
1. Make `setupVoiceRealtimeTranscriptionIfNeeded` (`+Recording.swift:907`) and `setupRealtimeTranslationIfNeeded`
   (`+TranslationRecording.swift:753`) internal (drop `private`) so tests can call them.
2. Voice stop (`stopVoiceRealtimeSession`): move these out of the `defer` to the top of the not-enabled path, in this
   order: `voiceRealtimeConnectToken = nil`; `voiceRealtimeConnectTask?.cancel()`; `voiceRealtimeConnectTask = nil`;
   then `await rtService.disconnect()` (`rtService` is already resolved at line 1124). Keep the `defer` for the enabled
   path as is (it may repeat the first three; they are idempotent).
3. Translation: add `var translationRealtimeConnectToken: UUID?` next to `translationRealtimeConnectionTask` in
   `AppDelegate.swift`. In `setupRealtimeTranslationIfNeeded` create a token before the task (as voice does at
   `+Recording.swift:1051-1053`) and guard both `MainActor.run` blocks (success and failure) with
   `guard self.translationRealtimeConnectToken == connectToken else { return }`. In `stopTranslationRealtimeSession`:
   clear the token first, cancel the task (already there), and in the not-enabled branch `await rtService.disconnect()`.
4. In both connect tasks, after `connect` returns but the token is stale (the `MainActor.run` guard fails), disconnect
   only a per-recording service: `if rtService !== self.realtimeTranscriptionService { await rtService.disconnect() }`.
   The shared cloud service is handled by step 5 (a stale disconnect on it could close the next recording).
5. `CloudRealtimeService` (`Diduny/Core/Services/CloudRealtimeService.swift`):
   - Add `private var sessionGeneration: UInt64 = 0` (guarded by `lifecycleLock`). `connect()` increments it under the
     lock and keeps `let generation`.
   - In `connect()`, before any state change: `try Task.checkCancellation()`.
   - In `throwIfSessionEnded()` also throw when `Task.isCancelled`.
   - When the `proxy_ready` continuation is installed (lines 314-330): if `!sessionActive` under the same lock, resume
     it with `.failure(connectionFailed("Disconnected while connecting"))` at once. (Today a disconnect between the
     config send and this point leaves connect waiting the full 10 s.)
   - In the `catch` after the `proxy_ready` wait (lines 331-334): call `await disconnect()` only if
     `sessionGeneration == generation` (read under the lock); a newer connect owns the service otherwise.
6. No setting changes.

### 5. Tests for the fix
In `RealtimeStopBeforeHandshakeTests` (use `AppDelegate()` with `realtimeTranscriptionService` replaced by the fake; set
`SettingsStorage.shared.modeDefaults` so dictation and voice translation route to Diduny Cloud, and restore them in
`tearDown`; that default test settings route to cloud is **UNVERIFIED**, so set it explicitly):
- `test_voiceStopDuringConnectDisconnectsSharedService`: setup, stop (`finalize: false`) while `connect` is suspended,
  then release `connect` with success → `disconnectCalls >= 1` before release returns, `voiceRealtimeSessionEnabled == false`,
  and no `.connected` status reaches the panel.
- `test_translationStopDuringConnectDisconnects`: same for translation; additionally
  `translationRealtimeSessionEnabled == false` after the late success.
- `test_lateTranslationFailureDoesNotClearNextRecordingAudio`: start translation A, stop, start translation B (new
  fake call), release A's connect with an error → `audioRecorder.onRealtimeAudioData != nil`.
- `test_cancelledConnectTaskNeverOpensSocket` (real `CloudRealtimeService` + `LocalRealtimeServer` with
  `proxyReadyDelay: .seconds(1)`): start `connect` in a Task, cancel it, call `disconnect()` → `connect` throws within
  1 s; server `openConnections == 0` within 2 s.
- `test_staleConnectFailureDoesNotDisconnectNewerSession`: connect A with `proxyReadyDelay: nil`; disconnect; connect B
  with prompt `proxy_ready` → B stays connected 1 s after A's connect threw.
- Leak check: after `test_voiceStopDuringConnectDisconnectsSharedService`, a `weak` reference to the
  `RealtimeVoiceAccumulator` and to the `RealtimeTokenCoalescer` is `nil`.

### 6. Manual check (DEV app)
1. Dictation on Diduny Cloud. Tap Right Option twice and stop within 0.3 s (before the panel shows "Connected").
   Expected: no error; then `lsof -nP -p $PID -iTCP -sTCP:ESTABLISHED | grep -c <proxy host>` is 0 within 5 s.
2. Start dictation again at once, speak, stop. Expected: text pasted.
3. Voice translation (Right Shift twice), stop within 0.3 s, start again at once, speak. Expected: translated text, and
   the live panel shows words (audio delivery not cleared).

### 7. Measurement
`scripts/perf/measure.sh silent-dictation` variant: 10 short push-to-talk taps (stop before handshake). Count of
established TCP connections to the proxy host 5 s after the last tap: before ≥ 1 (one leaked session on the shared
service), after 0. Ping wakeups: `log stream --predicate 'subsystem == "ua.com.rmarinsky.diduny.dev" AND eventMessage CONTAINS "Ping failed"'`
over 2 minutes after the taps: before ≥ 0 lines with an open socket (ping succeeds silently; **UNVERIFIED** log
visibility), after 0.

### 8. Done when
- [ ] Server move is a separate commit with `RealtimeStopContractTests` green.
- [ ] All new tests green; existing tests in 2 green.
- [ ] Manual checks pass; `lsof` count before/after in the commit message.

### 9. Risk and rollback
Risk: a disconnect from recording N closes recording N+1 on the shared service. Guards: token cleared before the
disconnect; the shared service is never disconnected from a stale connect task; the generation check inside
`CloudRealtimeService`. Pre-existing, not fixed here (**UNVERIFIED** in practice): a second `connect()` on the same
instance while the first waits for `proxy_ready` overwrites `proxyReadyContinuation`, so the first waiter is never
resumed. Rollback: revert the commit.

---

## DICT-3. Keychain read once per recording in route resolution

### 1. Problem
`providerRoutingContext` (`Diduny/App/AppDelegate+ProviderRouting.swift:37-44`) calls `ProviderKeyStore.shared.hasKey`
(an uncached Keychain read, `ProviderKeyStore.swift:37-43` → `KeychainManager.read`) on every access.
`modeRoute(for:)` (lines 8-24) builds a new `LiveEngineReadinessSource()` whose `hasKey` closure
(`LiveEngineReadinessSource.swift:7`) reads the Keychain again for key-based engines. One dictation start and stop reads
these through `onDeviceEngineStartError` (`+Recording.swift:340`), `voiceTranscriptionProvider` (350, 445, 617, 648, 676),
`dictationUsesOwnEngine` (354, 582, 614, 1058, 1143 → `elevenLabsDictationPlan` → `providerRoutingContext`),
`onDeviceSelection` (921, 924), `elevenLabsDictationPlan` (934) and `ProviderKeyStore.shared.key(for:)` (935). Exact
count per dictation: **UNVERIFIED** (depends on route; estimate 5–15 Keychain reads). Translation resolves
`translationByokPlan` once at start (`+TranslationRecording.swift:221-229`) but still reads keys through `modeRoute`.

### 2. Behaviour that must not change
- A key added, replaced or removed in Settings → Engines takes effect for the next recording, with no relaunch.
- A key removed outside the app (Keychain Access, other build) takes effect at the next recording start.
- An on-device choice that is not ready fails at Start with today's messages (`OnDeviceEngines.notReadyMessage`,
  `RunTimeRouting.startError`); never falls back to cloud.
- ElevenLabs live/after-Stop plan selection, `dictationUsesOwnEngine` semantics (selection, not readiness).
- The mid-recording engine switch (`AppDelegate+DictationEngineSwitch.swift:10, 56, 75, 96`) sees the same key state.
- The actual key value is still read from the Keychain when an ElevenLabs service is created
  (`+Recording.swift:935`, `+TranslationRecording.swift:778`, `+ProviderRouting.swift:131`, `+DictationEngineSwitch.swift:75, 96`,
  `ElevenLabsBatchService.swift:23`): the secret is not cached in memory by this item.
- Other `hasKey` users keep their behaviour: `SettingsMigration.swift:16`, `RecordingQueueService.swift:985`,
  `ProvidersSettingsView.swift:13`, `EnginePicker.swift:52`, `TranscribeChooserView.swift:44`, `UITestBridge.swift:245`,
  `BenchmarkEngines.swift:137`.
- UI-test override `--ui-testing-apple-speech` and `ProviderUITesting.keyBackend`.
- Tests: `LiveEngineReadinessSourceTests`, `ProviderKeyStoreTests`, `RunTimeRoutingTests`, `BuiltInProviderRoutingTests`,
  `RecordOnlyRoutingTests`, `ProviderDefaultsTests`, `EngineCapabilitiesTests`.

### 3. Safety net before the change
- `DidunyTests/Support/CountingKeychain.swift`: `AuthTokenStore` fake with `reads`, `saves`, `deletes` counters
  (same shape as `FakeKeychain` in `ProviderKeyStoreTests.swift:5-14`).
- Characterization, new `DidunyTests/RouteKeyReadTests.swift`, on today's code:
  - `test_routingContextListsElevenLabsOnlyWithKey`: with a `ProviderKeyStore(backend: CountingKeychain)` injected
    (see step 1 below for the seam; on today's code use the `ProviderUITesting.keyBackend` DEBUG seam if it can be set
    from tests, **UNVERIFIED**; otherwise test `RoutingContext` building through a new internal static function
    `AppDelegate.routingContext(keyStore:signedIn:)` extracted with no behaviour change in a first commit).
  - `test_keyRemovedInSettingsIsSeenAtNextStart`: save key → plan non-nil; remove → plan nil.

### 4. Implementation
Requires MEET-2 merged.
1. `providerRoutingContext`: `providersWithKey: EngineReadinessCache.shared.providersWithKey` (no filter over modules,
   no Keychain).
2. `modeRoute(for:)`: pass `readiness: EngineReadinessCache.shared` instead of `LiveEngineReadinessSource()` (if MEET-2
   already makes `LiveEngineReadinessSource`'s default closures read the cache, this line stays).
3. Once per recording: call `EngineReadinessCache.shared.refreshKeys()` at the top of `startRecording`
   (`+Recording.swift`, before line 337 `routeAroundUsedUpCloud`), `startTranslationRecording` (before line 210), and
   — if MEET-2 does not already — the meeting and meeting-translation starts. This is the one Keychain read of key
   presence per recording.
4. Do not snapshot the route itself: route building is pure memory work once keys are cached, and the mid-recording
   engine switch must keep reading the live panel state.
5. DEBUG counter for measurement: in `ProviderKeyStore.key(for:)` add
   `#if DEBUG Log.perf.debug("keychain.read provider=\(providerID, privacy: .public)") #endif` (use `Log.app` if
   `Log.perf` does not exist).
6. No setting changes.

### 5. Tests for the fix
- `test_oneDictationStartReadsKeyPresenceOnce`: `CountingKeychain` behind the cache; simulate start resolution
  (`refreshKeys()`, then 20 accesses of `providerRoutingContext`, `elevenLabsDictationPlan`, `modeRoute(for: .dictation)`)
  → `reads == 1` (+1 only for `key(for:)` when an ElevenLabs live service is created).
- `test_saveInvalidatesWithoutRefresh`: `save` then `providersWithKey` contains ElevenLabs with no `refreshKeys()`.
- `test_externalRemovalSeenAfterRefresh`: delete directly on the backend → still listed; `refreshKeys()` → not listed.
- Existing routing tests green.
- Leak check: n/a (no new owner of objects); assert `EngineReadinessCache.shared` holds no strong reference to
  `AppDelegate` (code review).

### 6. Manual check (DEV app)
1. Engines: add an ElevenLabs key; Modes: dictation → ElevenLabs. Dictate: text from ElevenLabs.
2. Remove the key in Settings; dictate at once: today's behaviour (falls to the mode's rule / start error, same as before).
3. Re-add the key; delete it in Keychain Access (`byok.elevenlabs.apiKey`); dictate: same result as before the change.

### 7. Measurement
During one dictation: `log stream --level debug --predicate 'subsystem == "ua.com.rmarinsky.diduny.dev" AND eventMessage BEGINSWITH "keychain.read"' | wc -l`
(stop after the paste). Expected: before 5–15 (**UNVERIFIED**), after 1 (2 with ElevenLabs live). No
`measure.sh` scenario needed; `silent-dictation` CPU is unchanged within noise.

### 8. Done when
- [ ] MEET-2 merged; this commit only touches the files in step 1–5.
- [ ] New and existing routing tests green; manual checks pass; counter before/after in the commit message.

### 9. Risk and rollback
Risk: a stale "has key" answer. Bounded by synchronous invalidation on in-app changes and `refreshKeys()` at every
start. Rollback: revert the commit (MEET-2 can stay).

---

## NET-1. Shared long-lived URLSessions

### 1. Problem
- `CloudRealtimeService.sharedSession()` (`CloudRealtimeService.swift:339-348`) builds
  `URLSession(configuration: .default, delegate: self, delegateQueue: nil)` per instance and never invalidates it. Apple
  (research 3 §4): "The session object keeps a strong reference to the delegate until your app exits or explicitly
  invalidates the session." So every instance and its session live forever. Instances: one app-lifetime
  (`AppDelegate.swift:233`), one per cloud meeting (`+MeetingEngineSessions.swift:403`), one per cloud engine switch
  (`+DictationEngineSwitch.swift:99`), one per benchmark clip (`BenchmarkEngines.swift:62`). Each leak also keeps its
  own TLS session cache and connection pool, so a meeting does not reuse dictation's TLS session.
- `AsyncTranscriptionJobService.longRunningSession` (`AsyncTranscriptionJobService.swift:92-97`, request 1200 s,
  resource 7200 s) and `CloudTranscriptionService.longRunningSession` (`CloudTranscriptionService.swift:17-21`, request
  1200 s) are `lazy var` per instance; instances are made per job (`FileTranscriptionBatchService.swift:1659`,
  `RecordingQueueService.swift:670, 708`). Never invalidated; each job opens new TCP+TLS.
- `ElevenLabsAccountService.settings` (`Features/Settings/Providers/ElevenLabsKeyModel.swift:10-20`) builds a new
  ephemeral `URLSession` per access; it is read in a `@State` initial value (`ProvidersSettingsView.swift:8`), which
  SwiftUI evaluates on every view init, and per popup (`:104-106`).

### 2. Behaviour that must not change
- Realtime: `didOpenWithProtocol` ends the `wsUpgrade` metric; `didCloseWith` drives `handleDisconnect(closeCode:)`
  (1001 = graceful end, no reconnect; 402/426 mapping; reconnect with 2/4/8 s); TLS session reuse between connects
  (gets better: one cache for all instances); `webSocketTask.response` status for 402/426.
- HTTP: bodies ≤ 10 MB use `URLSession.shared`; above use the long-running session; upload timeouts 1200 s; job
  stream request 1200 s and resource 7200 s; `performUploadWithAuth(..., delegate: UploadProgressDelegate)` progress
  per task; `AuthService.performWithAuth` retry on 401.
- ElevenLabs settings: 10 s request timeout, ephemeral (no cookies/cache on disk), DEBUG `ProviderUITesting.accountStub`.
- Tests: `AsyncTranscriptionJobFileUploadTests`, `AsyncJobWaitTests`, `RealtimeStopContractTests`,
  `MeetingLiveLibraryRowTests` (`test_delayedCloudUsageRejection_staysBoundToOriginalMeetingCallback` builds
  `CloudRealtimeService()`), `ElevenLabsBatchServiceTests`, `CloudTranscriptionConfigTests`.

### 3. Safety net before the change
- `LocalRealtimeServer` (from DICT-2 step 3) supports `closeAfterReady: 1001`.
- New `DidunyTests/CloudRealtimeSessionTests.swift`, on today's code:
  - `test_serverClose1001EndsSessionWithoutReconnect`: connect, server closes 1001 → `onSegmentBoundary(.endpoint)` and
    status `.disconnected`, no `.reconnecting`. Passes today (proves `didCloseWith` routing; must still pass with the
    task-level delegate).
  - `test_twoConnectsOnOneServiceWork`: connect, disconnect, connect, disconnect → both reach `.connected`.
- `test_longRunningTimeouts` cannot see private lazy vars today; it is written with the fix (config values below).

### 4. Implementation
1. New `Diduny/Core/Services/RealtimeSocketSession.swift`:

```swift
/// Process-wide sessions (Apple: one long-lived session per purpose). Never invalidated: they live as long as the app.
enum RealtimeSocketSession {
    static let shared = URLSession(configuration: .default)          // no session delegate
}

enum LongRunningSessions {
    /// Cloud file transcription upload + processing (was CloudTranscriptionService.longRunningSession).
    static let upload: URLSession = {
        let config = URLSessionConfiguration.default
        config.timeoutIntervalForRequest = 1200
        return URLSession(configuration: config)
    }()
    /// Async jobs: upload, status, SSE (was AsyncTranscriptionJobService.longRunningSession).
    static let job: URLSession = {
        let config = URLSessionConfiguration.default
        config.timeoutIntervalForRequest = 1200
        config.timeoutIntervalForResource = 7200
        return URLSession(configuration: config)
    }()
}
```

2. `CloudRealtimeService`:
   - `init(..., session: URLSession = RealtimeSocketSession.shared)`; store it; delete `_sharedSession` and
     `sharedSession()` and their comments.
   - After creating the task (`session.webSocketTask(with:)`, line 241) and before `resume()`, set
     `task.delegate = self` (`URLSessionTask.delegate`, macOS 12.0+, fits the macOS 14 target). The class keeps
     `URLSessionWebSocketDelegate` conformance (lines 1111-1137) unchanged. Task-level delegates get the task's delegate
     messages; the task retains its delegate until the task completes (**UNVERIFIED**: that
     `didOpenWithProtocol`/`didCloseWith` are delivered to a task-level delegate — `test_serverClose1001EndsSessionWithoutReconnect`
     proves it).
   - Fallback if that test fails with the task delegate: the router from final plan S6 — `RealtimeSocketSession`
     becomes a `URLSession` with a router delegate that keeps `[taskIdentifier: Weak<CloudRealtimeService>]` under a
     lock, `register(_:for:)` before `resume()`, `unregister` on close; unknown tasks are ignored.
   - Add `deinit { pingTask?.cancel(); receiveTask?.cancel(); reconnectTask?.cancel(); proxyReadyTimeoutTask?.cancel() }`.
3. `AsyncTranscriptionJobService`: delete `longRunningSession` (lines 92-97); use `LongRunningSessions.job` at lines 149,
   473 and 508. `CloudTranscriptionService`: delete lines 17-21; use `LongRunningSessions.upload` at line 435.
4. `ElevenLabsKeyModel.swift`: add `private static let settingsSession: URLSession` (ephemeral, request 10 s) and make
   `settings` return `ElevenLabsAccountService(session: settingsSession)`. Keep the DEBUG stub first.
5. Short-lived sessions: after this item no app code creates a per-use session. Rule for later code: a per-use
   session must call `finishTasksAndInvalidate()` when done (Apple). Add a grep check to the perf rules script if P00
   created one (`URLSession(configuration:` only in `RealtimeSocketSession.swift`, `ElevenLabsKeyModel.swift`,
   and tests); else run `grep -rn "URLSession(configuration" Diduny` in "Done when".
6. TN3151 evaluation (Apple: "Unless you have a specific reason to use URLSession, use Network framework for new
   WebSocket code"). Decision: **keep `URLSessionWebSocketTask` in this PR.** Reasons: this is not new code; the 402
   and 426 handling reads the HTTP status of a refused upgrade from `webSocketTask.response`
   (`CloudRealtimeService.swift:777-786, 850-863`) and `NWConnection` + `NWProtocolWebSocket` has no equivalent field
   that I could confirm (**UNVERIFIED**); the bearer header, request id header and TLS reuse are already correct; a
   port is a rewrite of connect, receive, ping and close (estimate 300+ lines) with new failure modes. The only
   Network-framework gain named by Apple (`autoReplyPing`) does not matter for a client that sends audio continuously.
   Revisit when the minimum macOS is 26 (`NetworkConnection` + `WebSocket`, Swift concurrency).
7. No setting changes.

### 5. Tests for the fix
- `test_serviceIsReleasedAfterDisconnect` (`CloudRealtimeSessionTests`): `weak var weakService`; in a scope create a
  service with the local server, connect, disconnect; after the scope `waitUntil { weakService == nil }` (2 s). Fails
  today (session retains delegate).
- `test_serviceIsReleasedAfterServerClose1001`: same, server closes 1001, then release the service.
- `test_allInstancesShareOneSession`: two services → identical `session` objects (`===`); expose `session` as
  `internal let` for the test.
- `test_longRunningSessionTimeouts`: `LongRunningSessions.upload.configuration.timeoutIntervalForRequest == 1200`;
  `job` 1200 / 7200; identity across two `AsyncTranscriptionJobService` instances (expose the chosen session through an
  internal `static func session(forBodySize:)` used by `session(for:)`).
- `test_elevenLabsSettingsSessionIsReused`: `settingsSession` identity; timeout 10; `configuration.urlCache == nil`
  or ephemeral (**UNVERIFIED** property to assert; use `configuration.identifier`/ephemeral check available).
- Existing tests in 2 green.

### 6. Manual check (DEV app)
1. Record five 10 s cloud meetings (⌘⌥M, speak, ⌘⌥M). Each gives a transcript.
2. Run `heap $PID | grep -E "CloudRealtimeService|NSURLSession"` after each; see 7.
3. Open Settings → Engines several times; the ElevenLabs key test still works ("Works").
4. Transcribe a > 10 MB file in Recordings with cloud: completes.

### 7. Measurement
`scripts/perf/measure.sh meeting` × 5 short meetings, then:
- `heap $PID | grep CloudRealtimeService` instance count: before 6 (1 + 5), after 1 (the app-lifetime one).
- `heap $PID | grep -c "NSURLSession"` (class lines; count of `__NSURLSessionLocal` instances): before grows by 1 per
  meeting, after constant (**UNVERIFIED** exact class name in `heap` output).
- Batch of 10 cloud files ≥ 10 MB: `lsof -nP -p $PID -iTCP | grep -c ESTABLISHED` peak does not grow with job count
  (before: one new pool per job).

### 8. Done when
- [ ] `test_serverClose1001EndsSessionWithoutReconnect` green with the task delegate (or the router fallback is in).
- [ ] Release tests green; heap count before/after in the commit message.
- [ ] `grep -rn "URLSession(configuration" Diduny` shows only `RealtimeSocketSession.swift` and `ElevenLabsKeyModel.swift`.

### 9. Risk and rollback
Risk: delegate callbacks not delivered to a task delegate (test catches it; router fallback). Risk: one shared pool —
HTTP/1.1 per-host connection limit (`httpMaximumConnectionsPerHost` default 6 on macOS, **UNVERIFIED**) now applies
across jobs; batch cloud concurrency is 3 (`FileTranscriptionBatchService.cloudConcurrencyLimit`), so it fits.
Rollback: revert the commit.

---

## NET-2. One JSON decode per realtime frame

### 1. Problem
`CloudRealtimeService.parseResponse` (`CloudRealtimeService.swift:660-754`) runs `JSONSerialization.jsonObject` up to
three times (proxy_ready check, cleaned check, error check) and then `JSONDecoder().decode(RealtimeResponse.self)` —
four parses of every token frame, the most frequent frame. `handleMessage` (lines 645-658) also converts `Data` →
`String` → `Data`.

### 2. Behaviour that must not change
Order and meaning of the checks:
1. `{"type":"proxy_ready"}` (any other keys) → `proxyReady = true`, metric end, resume connect, return.
2. `type == "cleaned"` and `text` is a String → store cleaned text, return. (`type == "cleaned"` without a String
   `text` falls through.)
3. `error` is a String and the key `tokens` is absent (a JSON `null` value counts as present: `json["tokens"]` is
   `NSNull`, not `nil`) → proxy error: resume connect with failure, `onError`, `.failed(errorMsg)`, return.
4. Else decode `RealtimeResponse` (all its key aliases, `RealtimeTranscription.swift:200-275`); server error
   (`errorMessage`) → `onError`, `.failed`; tokens: segment boundary markers split batches, empty text skipped,
   `markTokenArrival`, `onTokensReceived`; `finished` → `markFinishedSignalReceived`, `.endpoint`.
5. Invalid JSON or a non-object → log "Parse error" with the first 200 characters; nothing else.
- Binary frames: decoded as UTF-8 text first; non-UTF-8 binary frames are ignored without a log (today).
- Consumers of the callbacks: voice/translation dictation, meetings (`RealtimeEngineSession`), benchmark
  `TokenCollector`, `RealtimeStopContractTests`.

### 3. Safety net before the change
Commit 1 (pure refactor, no behaviour change): move today's logic into a pure function and test it.
- New `Diduny/Core/Services/RealtimeFrame.swift`:

```swift
enum RealtimeFrame: Equatable {
    case proxyReady
    case cleaned(String)
    case proxyError(String)
    case response(RealtimeResponse)   // make RealtimeResponse and its token Equatable (synthesized)
    case unparseable
    static func classify(_ data: Data) -> RealtimeFrame   // commit 1: today's 3× JSONSerialization + JSONDecoder, verbatim order
}
```
- `parseResponse` becomes `switch RealtimeFrame.classify(data)` with today's side effects per case.
- New `DidunyTests/RealtimeFrameTests.swift` (Swift Testing, parameterized), cases:
  proxy_ready; proxy_ready with extra keys; cleaned with text; cleaned without text (→ `.response`);
  `{"error":"x"}` → proxyError; `{"error":"x","tokens":null}` → `.response`; `{"error":"x","tokens":[]}` → `.response`;
  `{"error":{"code":1}}` → `.response`; `{"error_code":"c","error_message":"m"}` → `.response` with errorMessage;
  `{"message":"m"}` → errorMessage "m"; tokens with `is_final`/`isFinal`/`final`, `word`/`token`/`text`, numeric text,
  speaker aliases; `{"finished":true}`; `{"is_finished":true}`; `[]` → unparseable; `"abc"` → unparseable; empty data.
  Also a recorded real frame set: capture 20 frames from one DEV dictation with
  `log stream --level debug` (`Cloud RT: received text message` gives sizes only, so add a temporary DEBUG dump while
  recording the fixture, then remove it) into `DidunyTests/Fixtures/realtime-frames.jsonl` with no private text
  (replace words with "w1", "w2").
- All cases pass on commit 1.

### 4. Implementation
Commit 2:
1. `classify` decodes once with `JSONDecoder` into a private envelope:

```swift
private struct Envelope: Decodable {
    let type: String?          // decoded with try? (non-String → nil)
    let text: String?          // try?
    let error: String?         // try? — only a String counts, as today
    let hasTokensKey: Bool     // container.contains(.tokens) — true also for null
    let response: RealtimeResponse   // try RealtimeResponse(from: decoder): same decoder, no second parse
}
```
   Mapping: `type == "proxy_ready"` → `.proxyReady`; `type == "cleaned"`, `text != nil` → `.cleaned`;
   `error != nil && !hasTokensKey` → `.proxyError`; else `.response`. Top-level non-object or invalid JSON →
   `.unparseable`. Note: `RealtimeResponse.init(from:)` must not throw for objects (it uses `try?` everywhere except
   `container(keyedBy:)`); verify, else wrap.
2. `handleMessage`: `.string(text)` → `Data(text.utf8)`; `.data(data)` → keep the UTF-8 validity check
   (`String(data:encoding:)` → nil → ignore) to keep today's silent drop, then use `data` directly.
3. The parse-error log builds the 200-character prefix only in the `.unparseable` case.
4. Known difference to check: `JSONSerialization` and `JSONDecoder` may differ on duplicate keys or numbers out of range
   (**UNVERIFIED**). The test set includes a duplicate-key frame; record what commit 1 returns and assert the same.

### 5. Tests for the fix
- `RealtimeFrameTests` unchanged and green on commit 2.
- `test_classifyParsesOnce`: not observable directly; instead `measure(metrics: [XCTClockMetric(), XCTCPUMetric()])`
  of 10 000 token frames (from the fixture), before (commit 1) and after (commit 2); record both in the PR. Expected
  about 3× fewer CPU instructions (estimate).
- `RealtimeStopContractTests`, `CloudRealtimeSessionTests` green.
- Leak check: n/a (pure function).

### 6. Manual check (DEV app)
Cloud dictation: live words appear; Stop pastes cleaned text (server cleanup path, `cleaned` frame). Cloud meeting with
two speakers: speaker labels. Sign out the proxy limit case is not reproducible manually; covered by tests.

### 7. Measurement
`scripts/perf/measure.sh meeting` (10 minutes, continuous speech from a video): Diduny CPU time in
`CloudRealtimeService.parseResponse` frames (Time Profiler: `xcrun xctrace record --template 'Time Profiler' --attach $PID --time-limit 60s`)
down by about two thirds; total app CPU change small (< 1 % of a core, estimate).

### 8. Done when
- [ ] Commit 1 (refactor + tests) green; commit 2 green with the same tests.
- [ ] Time Profiler numbers in the commit message.

### 9. Risk and rollback
Low. A frame shape not in the tests could be routed differently; the recorded fixture lowers that risk. Rollback:
revert commit 2 (commit 1 is a safe refactor).

---

## NET-3. ElevenLabs reconnect backoff

### 1. Problem
`ElevenLabsRealtimeService` (`Diduny/Core/Providers/ElevenLabs/ElevenLabsRealtimeService.swift`):
- `handleDrop` (lines 369-379) calls `reconnect()` at once. `reconnect()` (lines 397-421) resets
  `reconnectAttempts = 0` as soon as `session_started` arrives (line 414). A socket that opens and drops at once
  (server overload, flapping network) reconnects in a tight loop with no delay and never reaches `maxReconnects`
  (meetings use 50, `+ProviderRouting.swift:135`).
- One failed reconnect attempt ends the session (`endSession(.network)`, line 377), so a short network outage during
  a meeting ends live text for the rest of the meeting.
- The injected `sleep` (line 52) is used only by keepalive.

### 2. Behaviour that must not change
- Provider time-limit rollover (`session_time_limit_exceeded`, line 364): reconnect at once, seeded with the last 50
  characters of committed text as `previous_text` on the first chunk only; repeated rollovers keep working
  (`testRepeatedSessionLimitsKeepReconnecting`: 5 rollovers with `maxReconnects: 2`).
- A failed reconnect after a rollover ends the session with `sessionEnded(code:)` (`testConsecutiveFailedReconnectsAreBounded`:
  exactly 2 transports).
- Dictation (`reconnectOnDrop == false`): a drop ends the session with `.network`, no reconnect
  (`testSocketDropKeepsCommittedTextAndDoesNotReconnect`).
- Server error frames end the session with the mapped error and no reconnect
  (`testEachServerErrorEndsSessionWithMappedErrorAndNoReconnect`).
- Committed text is kept across reconnects (`testDropReconnectsWhenEnabledAndKeepsCommittedText`); status
  `.reconnecting(attempt:)` then `.connected`.
- Audio during a reconnect is buffered in `PreConnectAudioBuffer` (15 s cap) and flushed in order.
- `disconnect()` during a backoff wait stops the loop at once (no socket opened after it).
- All tests in `ElevenLabsRealtimeServiceTests.swift` stay green unchanged.

### 3. Safety net before the change
Existing tests above (verified names). Add on today's code:
- `testDropThenFailedReconnectEndsSessionToday` — documents today's single attempt: drop with
  `reconnectOnDrop: true`, next transport refuses (`rate_limited`) → error `.network`... **this test changes with the
  fix** (see 5); write it, run it on today's code, then replace its expectation in the fix commit and say so in the PR.

### 4. Implementation
1. New `Diduny/Core/Providers/ElevenLabs/ReconnectBackoff.swift`:

```swift
/// Exponential backoff with "equal jitter" (Apple publishes no schedule; research 3 §4).
struct ReconnectBackoff {
    var base: TimeInterval = 1
    var cap: TimeInterval = 30
    /// attempt 1 → 0 s (first reconnect stays immediate); n ≥ 2 → d/2 + random(0…d/2), d = min(cap, base·2^(n-2)).
    func delay(forAttempt attempt: Int, random: () -> Double) -> TimeInterval
}

/// Fires when the network path changes to satisfied after it was not. Only a retry trigger, never a precondition (Apple, WWDC18-715).
protocol NetworkPathTrigger: Sendable {
    func pathBecameSatisfied() async   // returns on the next unsatisfied → satisfied change; cancellable
}
final class NWPathMonitorTrigger: NetworkPathTrigger   // NWPathMonitor (macOS 10.14), created per wait, cancelled after
```
2. `ElevenLabsRealtimeService.init` gets three injected values with defaults:
   `now: @escaping @Sendable () -> TimeInterval = { ProcessInfo.processInfo.systemUptime }`,
   `random: @escaping @Sendable () -> Double = { Double.random(in: 0...1) }`,
   `pathTrigger: NetworkPathTrigger = NWPathMonitorTrigger()`. Add `stableAfter: TimeInterval = 30`.
3. Track `connectedAt` (set in `openSession` when `connected = true`).
4. Drop path (`handleDrop`, only when `reconnectOnDrop`): if `now() - connectedAt >= stableAfter`, reset
   `reconnectAttempts = 0` first (the dropped session was stable). Then run `reconnectWithBackoff()`:
   loop while `sessionActive && reconnectAttempts < maxReconnects`: `reconnectAttempts += 1`; status
   `.reconnecting(attempt:)`; wait `delay(forAttempt:)` as a race of `sleep(delay)` and `pathTrigger.pathBecameSatisfied()`
   (task group; the first to finish cancels the other); stop if `!sessionActive`; `openSession()`; on success
   `.connected`, return true (do **not** reset the counter here); on `ElevenLabsError.network` continue the loop; on any
   other error end the session with that error. Loop exhausted → `endSession(.network)`.
5. Time-limit path (`session_time_limit_exceeded`): unchanged semantics — reset the counter (the session reached the
   provider limit, so it was stable), one immediate attempt, failure ends the session with `sessionEnded(code:)`.
6. Cap: 30 s (research: 30–60 s). With meetings' `maxReconnects = 50` the loop can run for about 22 minutes
   (0 + 1 + 2 + 4 + 8 + 16 + 44 × ~30 s, jitter halves the average). See open question Q2.
7. `NWPathMonitorTrigger` runs only during a backoff wait; no monitor while connected.
8. No setting changes.

### 5. Tests for the fix
Use `FakeElevenLabsTransport` and `ManualTicker` (record requested sleep durations), `random: { 1.0 }`, a manual
`now`, and a fake `NetworkPathTrigger` whose `pathBecameSatisfied()` waits on a continuation the test resumes.
- `test_dropAfterUnstableSessionBacksOff`: transports open and drop at once → requested delays `[0, 1, 2, 4, 8, 16, 30, 30]`
  with `random = 1`, and with `random = 0` → `[0, 0.5, 1, 2, …]`; never below d/2.
- `test_stableSessionResetsCounter`: session up 31 s (manual clock), drop → next delay 0 again.
- `test_failedNetworkAttemptsRetryUntilMax`: `maxReconnects: 3`, every reconnect transport throws on receive →
  3 attempts, then `endSession(.network)`, exactly one error callback.
- `test_serverErrorDuringReconnectEndsWithoutRetry`: reconnect transport answers `rate_limited` → session ends with
  `.rateLimited` (mapped error), 1 attempt.
- `test_pathSatisfiedWakesBackoffEarly`: delay 16 s pending; fire the fake trigger → `openSession` called before the
  ticker advances.
- `test_disconnectDuringBackoffStopsLoop`: `disconnect()` while waiting → no new transport made.
- Existing 15+ tests unchanged and green (time-limit tests must not see delays).
- Leak check: after `disconnect()`, `weak var service` → nil once the test releases it (no task holds `self`
  strongly while sleeping: the loop task captures `[weak self]` and re-checks after each wait).

### 6. Manual check (DEV app)
Own ElevenLabs key, Modes: meeting → ElevenLabs live. Start a meeting, speak, turn Wi-Fi off for 20 s, on again,
speak. Expected: panel shows "Reconnecting (n)", then live text continues within about 1 s after Wi-Fi is back (path
trigger); committed text from before the outage stays; Stop gives the full transcript (after-Stop file transcription
unchanged).

### 7. Measurement
No `measure.sh` scenario. Loop test: point ElevenLabs at a refusing host is not possible without code; instead run the
unit test with a real clock variant once and count attempts per minute: before unbounded (tight loop), after ≤ 8 in the
first minute. Manual: `log stream --predicate 'eventMessage CONTAINS "ElevenLabs RT"'` during the Wi-Fi test — count of
"reconnect" lines during 20 s outage: before 1 then session end; after ≤ 5.

### 8. Done when
- [ ] All `ElevenLabsRealtimeServiceTests` green, new tests green.
- [ ] The changed expectation of `testDropThenFailedReconnectEndsSessionToday` is named in the PR.
- [ ] Manual Wi-Fi test passes.

### 9. Risk and rollback
Risk: a meeting keeps retrying for many minutes (status visible; Q2). Live text for gaps longer than 15 s is lost (the
pre-connect buffer cap), today the whole rest is lost. Rollback: revert.

---

## NET-4. Cancel on every terminal path

Four small fixes; one commit each.

### 1. Problem
a. **Ping loop.** `endBufferingSession()` (`CloudRealtimeService.swift:606-612`) does not cancel `pingTask`; the 402,
   426, 1001, `endingSession` and max-reconnect branches of `handleDisconnect` (lines 828-900) call only it. The loop
   (lines 757-769) captures `[weak self]` and keeps sleeping 30 s forever even after `self` is gone
   (`self?.…` is a no-op, the `while` has no exit).
b. **Google sign-in.** `GoogleAuthorizationSession.grant()` (`GoogleSignIn.swift:155-158`) waits on a continuation with
   no limit; the loopback `NWListener` stays open until a later sign-in calls `cancelGoogle()`
   (`AuthService.swift:495-514`). Cancelling the awaiting Swift task does not cancel the session either.
c. **Apple analyzer.** `AnalyzerBackend.start` (`AppleLiveTranscriptionService.swift:168-203`, macOS 26+): if
   `analyzer.start(inputSequence:)` throws (line 202), the `results` task (lines 192-201) keeps running and the input
   continuation is never finished.
d. **Benchmark socket.** `DidunyBenchmarkEngine.transcribe` (`BenchmarkEngines.swift:60-82`): a throw from
   `checkCancellation`, `clock.sleep` or `connect` skips `disconnect()`, so a cancelled benchmark leaves a connected
   socket and its ping loop.

### 2. Behaviour that must not change
- a: a reconnect restarts the ping loop (`connectWebSocket` → `startPingLoop`); pings every 30 s while connected;
  `disconnect()` cancels it.
- b: a sign-in completed in the browser within 10 minutes works; explicit cancel (`cancelGoogle`) gives
  `GoogleSignInError.cancelled`; `isWaitingForGoogle` returns to false; UI catches `.cancelled` silently
  (`AccountSignInView.swift:279`, `GoogleAccountViews.swift:207`). Tests: `AuthServiceTests`
  (`test_cancelWhileWaitingForGoogleKeepsTheUserSignedOut`, Google sign-in tests), `GoogleAuthorizationSessionTests`.
- c: normal start, finish and cancel of Apple live transcription; `AppleLiveTranscriptionServiceTests`.
- d: benchmark results (text, seconds, language) for completed clips; `BenchmarkRunner` cancel behaviour.

### 3. Safety net before the change
- a: `CloudRealtimeSessionTests.test_reconnectRestartsPing` (local server drops the TCP connection once without a close
  frame → `.reconnecting(1)` then `.connected`; `isPingLoopRunningForTesting == true` after). Needs the internal
  read-only `var isPingLoopRunningForTesting: Bool { pingTask != nil }`; add it in the safety-net commit.
- b: existing `AuthServiceTests` Google tests.
- c: none possible without a fake analyzer (macOS 26 API); code review + manual.
- d: none today (no seam).

### 4. Implementation
a. In `endBufferingSession()`: `pingTask?.cancel(); pingTask = nil` (outside the lock, like `disconnect()` does). In
   `startPingLoop`: `guard let self else { break }` inside the loop before sending.
b. `AuthService.init` gets `googleSignInTimeout: Duration = .seconds(600)` (final plan O8: 10 minutes). In
   `googleGrant`, after `google.open(in:)`: start `let timeout = Task { @MainActor in try? await Task.sleep(for: googleSignInTimeout); if !Task.isCancelled { google.cancel() } }`,
   `defer { timeout.cancel() }`; wrap `try await google.grant()` in
   `withTaskCancellationHandler { … } onCancel: { Task { @MainActor in google.cancel() } }`.
   `google.cancel()` finishes with `.cancelled` and closes the listener (`GoogleSignIn.swift:160-162, 186-192`).
c. In `AnalyzerBackend.start`: `do { try await analyzer.start(inputSequence: stream) } catch { continuation.finish(); results.cancel(); await analyzer.cancelAndFinishNow(); throw error }`.
d. `DidunyBenchmarkEngine`: add `var makeService: @Sendable () -> RealtimeTranscriptionProtocol = { CloudRealtimeService() }`;
   wrap the body after `connect` starts in `do { … } catch { await service.disconnect(); throw error }`, so every
   exit path disconnects once.
No setting changes. User-visible: a Google sign-in left open more than 10 minutes ends as cancelled.

### 5. Tests for the fix
- a: `test_pingLoopStopsAfter1001Close`, `test_pingLoopStopsAfter426` (server answers the upgrade with 426, if
  `LocalRealtimeServer` can; else only 1001), `test_pingLoopStopsAfterMaxReconnects` → `isPingLoopRunningForTesting == false`.
  `test_reconnectRestartsPing` green. Leak: after server close 1001 and release, `weak service == nil`.
- b: `test_googleSignInTimesOutAndClosesSession` (`AuthServiceTests`): `googleSignInTimeout: .milliseconds(50)`,
  `FakeGoogleSession(result: nil)` → throws `.cancelled`, `isWaitingForGoogle == false`; add a `cancelCount` to the fake.
  `test_cancellingTheSignInTaskCancelsTheSession`: cancel the awaiting Task → `.cancelled`, `cancelCount == 1`.
  Leak: `weak var google` nil after the test releases the service.
- c: code review only (state it in the PR).
- d: `test_cancelledBenchmarkClipDisconnects`: engine with `makeService` = `SuspendingRealtimeService` (connect returns
  at once), 2 s WAV fixture, cancel the Task after 150 ms → `disconnectCalls == 1`. Also connect throwing → 1 disconnect.

### 6. Manual check (DEV app)
- a: none practical (needs a server close); covered by tests.
- b: Account → Sign in with Google, close the browser tab, wait 10 minutes (or a DEBUG build with a 30 s timeout via a
  launch argument, if added — not required). Expected: the "waiting for Google" state ends; signing in again works.
- c: macOS 26 Mac: Modes → dictation Apple, set an unsupported language hint, dictate. Expected: error shown; Activity
  Monitor shows no growing CPU after it.
- d: Benchmark → run with Diduny engine, press Stop during the first clip. Expected: `lsof -nP -p $PID -iTCP` shows no
  proxy connection 5 s later.

### 7. Measurement
`scripts/perf/measure.sh idle` after a cancelled benchmark and a 1001 close: wakeups per second of the app — before one
extra wakeup per 30 s per leaked ping loop, after none (small; mainly a correctness fix).

### 8. Done when
- [ ] Four commits, each with its tests green; `AuthServiceTests`, `GoogleAuthorizationSessionTests`,
  `AppleLiveTranscriptionServiceTests` green.

### 9. Risk and rollback
Low. b changes visible behaviour after 10 minutes only. Rollback: revert the single commit.

---

## MOD-1. Parakeet and speaker models unload when idle and under memory pressure

### 1. Problem
- `ParakeetModelStore` (`Diduny/Core/Benchmark/BenchmarkEngines.swift:180-275`) keeps `loadedModel` (the
  `AsrManager` with its Core ML models), `ctcModels` and `boosting` until the selection changes or the model is deleted
  (`unload(keeping:)`, `delete`). The Local Models download path also loads it
  (`ParakeetModelController.swift:49` → `loaded(model, progress:)`), so a download alone keeps the model in memory
  for the life of the app.
- `LocalSpeakerDiarizer.preparation` (`Diduny/Core/Services/LocalSpeakerDiarizer.swift:51-68`) keeps the
  `OfflineDiarizerManager` forever; cleared only after a failure.
- Whisper already unloads after the "Unload the model after" interval (`WhisperTranscriptionService.swift:236-279`,
  policy `WhisperModelUnloadPolicy`, key `whisperModelUnloadPolicy`, default 1 minute, `SettingsStorage.swift:739-751`).
- No model reacts to system memory pressure (no `DispatchSource.makeMemoryPressureSource` in the app, verified by grep).
- FluidAudio has `AsrManager.cleanup()` (drops all Core ML models) and `AsrModels.download(...)` (download only) —
  verified in the package checkout.

### 2. Behaviour that must not change
- One Parakeet model in memory at a time; selecting another unloads the old one (`LocalModelStores.swift:118`).
- Delete removes files; the vocabulary model goes with the last Parakeet model.
- The first transcription after an unload works and reports its load time (`BenchmarkOutput.loadSeconds`).
- Parakeet dictation Stop → text latency stays as today when the recording is at least as long as the model load
  (preload during recording, step 5).
- Two diarization callers at once share one preparation (`LocalSpeakerLabelService.swift:25, 131`,
  `SpeakerLabelsSection.swift:435`).
- Whisper: holds (`beginRecordingHold`, `prepareForStreaming`), its timer and its `SharedLoadRegistry` are not changed.
- "Keep loaded" means never unload on a timer.
- The stored key `whisperModelUnloadPolicy` and its raw values (`"30"`, `"60"`, `"120"`, `"300"`, `"600"`, `"never"`)
  stay; the UI test identifier `models.whisper.unload` (`DidunyUITests/LocalModelsUITests.swift:62`) stays.
- Tests: `ParakeetModelStoreTests` (Swift Testing), `ModelTableModelTests`, `LocalSpeakerDiarizerIntegrationTests`,
  `LocalModelsUITests`, `LocalizationParityTests`.

### 3. Safety net before the change
- Existing tests above.
- New `DidunyTests/IdleModelUnloaderTests.swift` is written with the new type (no current equivalent).
- Characterization on today's code: `test_parakeetStaysLoadedAfterTranscription` cannot run in CI without the model
  (Apple Silicon + 600 MB download); write it as a skip-unless-downloaded test (`XCTSkipUnless(ParakeetModel.selected.isDownloaded)`)
  that asserts the store reports a loaded model after `loaded()`; it documents today's state for local runs.

### 4. Implementation
1. New `Diduny/Core/Services/IdleModelUnloader.swift`:

```swift
/// Idle timer + use counter for one local model, from Whisper's unload policy (key `whisperModelUnloadPolicy`).
final class IdleModelUnloader: @unchecked Sendable {
    init(name: String,
         interval: @escaping @Sendable () -> TimeInterval? = { SettingsStorage.shared.whisperModelUnloadPolicy.timeInterval },
         sleep: @escaping @Sendable (TimeInterval) async throws -> Void = { try await Task.sleep(for: .seconds($0)) },
         unload: @escaping @Sendable () async -> Void)
    func beginUse()                 // uses += 1, cancels the timer (lock)
    func endUse()                   // uses -= 1; at 0 schedules the timer
    func beginHold() / endHold()    // recording hold, same counter; endHold without beginHold is a no-op
    var isIdle: Bool { get }        // uses == 0 (lock); the unload closure re-checks it inside the owner actor
    func modelLoaded()              // schedules the timer if idle (after a load outside a use, e.g. download)
    func unloadNowIfIdle(force: Bool) async   // memory pressure; force = ignore "Keep loaded"
}

/// One app-wide memory-pressure source (Apple: DispatchSource.makeMemoryPressureSource, macOS 10.6+).
final class ModelMemoryPressureMonitor {
    static let shared: ModelMemoryPressureMonitor   // starts its source lazily on first register
    func register(_ handler: @escaping @Sendable (_ critical: Bool) -> Void)
}
```
   The timer task captures `[weak self]`; observe `.whisperModelUnloadPolicyChanged` and reschedule when idle.
   Memory pressure: source with `[.warning, .critical]` on a utility queue, `activate()` (Apple: the source starts
   inactive). On `.warning`: unload idle models unless the policy is "Keep loaded". On `.critical`: unload idle models
   also with "Keep loaded" (Q3). Never unload a model in use.
2. `ParakeetModelStore`:
   - `static let unloader = IdleModelUnloader(name: "parakeet") { await ParakeetModelStore.shared.unloadIfIdle() }`.
   - `func unloadIfIdle()`: `guard Self.unloader.isIdle, let loaded = loadedModel else { return }`;
     `await loaded.manager.cleanup()`; `loadedModel = nil; ctcModels = nil; boosting = nil`; log
     "Parakeet model unloaded after inactivity". (`vocabularyFetch` is not touched.)
   - Register the pressure handler once (`static let` initializer).
3. Use brackets:
   - `ParakeetBenchmarkEngine.transcribe` (`BenchmarkEngines.swift:293-306`): `ParakeetModelStore.unloader.beginUse()`
     before `loaded(model)`, `defer { ParakeetModelStore.unloader.endUse() }`.
   - Download path (`ParakeetModelController.swift:49`): keep `loaded(model, progress:)` (it compiles and caches the
     Core ML model on disk, so the first transcription is fast) inside begin/end use. The model then unloads after the
     interval like any other use. (`AsrModels.download` exists, but download-only would move the compile cost to the
     first dictation; not taken.)
4. `LocalSpeakerDiarizer`: `static let unloader = IdleModelUnloader(name: "diarizer") { await LocalSpeakerDiarizer.shared.unloadIfIdle() }`;
   `unloadIfIdle()` sets `preparation = nil` only if `isIdle` and the preparation task finished; bracket
   `prepareModels()`, `diarize(fileURL:)`, `dominantVoiceEmbedding(samples:)` with begin/end use (`#if arch(arm64)` parts).
5. Parakeet recording hold (keeps dictation latency): where Whisper's hold starts and ends, do the same for Parakeet:
   - start: in `setupVoiceRealtimeTranscriptionIfNeeded` Parakeet branch (`+Recording.swift:924-931`) and
     `setupRealtimeTranslationIfNeeded` Parakeet branch (`+TranslationRecording.swift:772-777`):
     `ParakeetModelStore.unloader.beginHold()` and `Task { try? await ParakeetModelStore.shared.loaded() }` (preload).
   - end: next to `whisperTranscriptionService.endRecordingHold()` in `handleRecordingStateChange` and
     `handleTranslationStateChange` (`AppDelegate.swift:1456, 1478`): `ParakeetModelStore.unloader.endHold()`.
   - Meetings: no hold (the after-Stop transcription of a meeting already waits for a long job).
6. Whisper: add `func unloadIfIdleForMemoryPressure(force: Bool)` that calls its existing `unloadModel()` (which already
   checks holds); for `force == false` respect `.keepLoaded`. Register it with `ModelMemoryPressureMonitor` in `init`.
   Whisper's timer code stays (final plan S7).
7. Settings (relabel, key kept):
   - `WhisperOptionsSection.swift:33-36`: title and picker label "Unload the model after" → "Unload local models after";
     caption "Frees memory when you are not recording." → "Whisper, Parakeet and speaker models. Frees memory when
     you are not recording." Add both strings in `Diduny/Resources/en.lproj/Localizable.strings` and
     `uk.lproj/Localizable.strings` (Ukrainian text from Roman or the localization guide `docs/localization.md`).
   - The row stays in the "Whisper options" section in this PR (moving it is a design change; Q4).
   - Default (1 minute) unchanged.

### 5. Tests for the fix
`IdleModelUnloaderTests` (manual sleep: a fake that suspends until the test advances; counter of `unload` calls):
- `test_unloadsAfterInterval`: `modelLoaded()` → advance → `unload` called once.
- `test_neverUnloadsDuringUse`: `beginUse()`; advance past interval → 0 calls; `endUse()`; advance → 1 call.
- `test_holdBlocksUnload` and `test_endHoldWithoutBeginIsNoOp`.
- `test_keepLoadedNeverSchedules`: interval `nil` → 0 calls after any advance.
- `test_policyChangeReschedules`: post `.whisperModelUnloadPolicyChanged` with a new interval → timer uses it.
- `test_memoryPressureWarningRespectsKeepLoaded`, `test_memoryPressureCriticalUnloadsIdle`,
  `test_memoryPressureNeverUnloadsInUse` (call the registered handler directly).
- `test_unloadClosureRechecksIdle`: `unload` closure that calls `beginUse()` before the owner's re-check → owner does
  nothing (simulate with a fake owner).
- Leak: `weak var unloader` nil after release while a timer is pending (timer task holds it weakly).
- Parakeet integration (skip unless downloaded, Apple Silicon): transcribe the 2 s fixture, wait interval 30 s policy →
  `loadedModel == nil` (expose `var isLoadedForTesting: Bool`); transcribe again works and reports `loadSeconds > 0`.
- `LocalSpeakerDiarizerIntegrationTests` green; add `test_preparationReleasedAfterIdle` (skip unless models downloaded).
- `LocalizationParityTests` green with the new strings; `LocalModelsUITests` green (identifier unchanged).

### 6. Manual check (DEV app)
1. Settings → Engines → Local models: the row reads "Unload local models after", caption names the three models; set
   30 seconds.
2. Modes: dictation → Parakeet. Dictate 5 s. `footprint $PID` → note. Wait 60 s. `footprint $PID` → lower by the model
   size. Dictate again for 5 s: text arrives without a visible extra wait (preload during recording).
3. Set "Keep loaded": after 60 s footprint stays.
4. Speaker labels on (Meetings settings), record a 1-minute two-voice meeting, wait 60 s after labels appear: footprint drops.
5. Memory pressure: `sudo memory_pressure -S -l warn` (simulate) with "5 minutes" set and Parakeet idle → model
   unloaded (log line "Parakeet model unloaded"); with "Keep loaded" → stays; `-l critical` → unloaded.

### 7. Measurement
`scripts/perf/measure.sh idle` for 15 minutes after one Parakeet dictation and one diarized meeting, default policy:
`footprint $PID` phys_footprint at the end — before: Parakeet (about 400–600 MB, **UNVERIFIED**) and diarizer (about
50–100 MB, **UNVERIFIED**) still resident; after: both freed (footprint back near the idle baseline). Also
`footprint` after 15 minutes `idle` with no local engine use: unchanged.

### 8. Done when
- [ ] Unloader tests green; Parakeet/diarizer skip-unless-downloaded tests run green on Roman's Mac.
- [ ] Manual 1–5 pass; footprint before/after in the commit message.
- [ ] EN + UK strings added; Q3 and Q4 answered or defaults kept as written.

### 9. Risk and rollback
Risk: reload cost after idle (seconds) for the first transcription that has no hold (file transcription, benchmark).
Risk: `AsrManager.cleanup()` while a transcription holds the manager — prevented by the use counter and the re-check in
the actor. Rollback: revert; the stored key is unchanged, so no migration.

---

## MOD-2. Block-wise audio conversion for long files

### 1. Problem
`AudioConverter.convertToWhisperFormat(audioData:)` (`Diduny/Core/Whisper/AudioConverter.swift:7-112`):
writes the `Data` to a temp file, reads the **whole** file into `sourceBuffer` (Float32 processing format), converts
into a full `outputBuffer`, then copies it into an `Array` (`bufferToFloatArray`). For a 60-minute 48 kHz stereo file
the source buffer alone is about 1.38 GB, plus 230 MB output buffer, plus 230 MB array, plus the caller's `Data`
(estimate from the formats). Callers that have a URL first load it as `Data` and the converter writes it to disk
again: `WhisperBenchmarkEngine` / `ParakeetBenchmarkEngine` / `DidunyBenchmarkEngine` (`BenchmarkEngines.swift:61, 170, 296`
— the Parakeet engine is also the on-device engine for dictation and meetings through `OnDeviceEngines`),
`FileTranscriptionBatchService.swift:1676-1682` (local batch → `WhisperTranscriptionService.transcribeDetailed(audioData:)`),
`transcribeWithOwnEngine` (`+ProviderRouting.swift:102-106`, writes a temp WAV then calls the engine with the URL).

Today's conversion details that the new code must reproduce:
- Fast path: processing format already 16 kHz mono Float32 → read and return.
- Else one `AVAudioConverter(from: processingFormat, to: 16 kHz mono Float32 non-interleaved)`, `downmix = true`.
- Output capacity `ceil(length × 16000 / sourceRate)`; one `convert(to:error:withInputFrom:)` call; the input block
  gives the whole buffer once, then `.noDataNow` — never `.endOfStream`, so the converter's tail is not flushed.

### 2. Behaviour that must not change
- Output samples identical to today's for every test file (bit-exact target; see 3).
- Stereo is downmixed (both channels), not channel 0 (`AudioConverterDownmixTests`).
- The 16 kHz mono Float32 fast path.
- Errors: `WhisperError.audioConversionFailed` for unreadable input; `TranscriptionError.emptyTranscription` handling in callers.
- `convertToWhisperFormat(audioData:)` keeps its signature and result for callers with only `Data`
  (`WhisperTranscriptionService.performTranscription`, `AudioSpeechDetector.hasSpeech(in:)`, tests
  `RecordingsStorageOptimizationTests.swift:349`, `SilenceAutoStopTests.swift:79`).
- File-type detection by magic bytes for `Data` input.
- Files with a wrong header length (fixture `live-recorded-inflated-duration.m4a`): output as today.
- Whisper progress callback, translate flag, Parakeet vocabulary boosting (uses `samples`).

### 3. Safety net before the change
New `DidunyTests/AudioConverterGoldenTests.swift` (Swift Testing), on today's code:
- Fixtures generated into a temp folder in the test (deterministic): (1) 3-minute 48 kHz stereo Float32 WAV, tone on L,
  noise on R; (2) 3-minute 44.1 kHz stereo AAC m4a (written with `AVAudioFile` AAC settings); (3) 3-minute 16 kHz mono
  Int16 WAV (dictation format); (4) 30 s 16 kHz mono Float32 WAV (fast path); (5) `speech-tts.m4a`;
  (6) `live-recorded-inflated-duration.m4a`; (7) 0-length WAV (error); (8) 22.05 kHz mono Int16 WAV with a length that
  is not a multiple of any block.
- Golden: for each fixture compute today's `convertToWhisperFormat(audioData:)` output and store its count and a
  SHA-256 of the raw Float bytes as constants in the test (implementer runs once on today's code and commits the
  numbers before the change). AAC decode determinism on the same OS is assumed (**UNVERIFIED**); if the AAC hash
  differs between two runs on today's code, use count + max-abs-diff ≤ 1e-6 against a same-run reference for that
  fixture only.
- Existing: `AudioConverterDownmixTests`, `Mono16kConverterTests`.

### 4. Implementation
1. Add to `AudioConverter`:

```swift
/// 16 kHz mono Float32 samples of an audio file, converted block by block: peak memory ≈ output only.
static func samples(from url: URL, blockSeconds: Double = 15) throws -> [Float]
```
   - Open `AVAudioFile(forReading: url)` (errors → `WhisperError.audioConversionFailed`, same log line).
   - `var output: [Float] = []`; `output.reserveCapacity(min(estimated, 16_000 * 3600 * 4))` with
     `estimated = Int(ceil(Double(file.length) * 16000 / sourceRate))` (cap protects against inflated headers).
   - Fast path (same condition as today): read blocks of `blockSeconds × 16000` frames into one reused buffer until a
     read returns 0 frames; append each block's `floatChannelData[0]` to `output`.
   - Converter path: one converter, `downmix = true`. Reused `inBlock` (capacity `blockSeconds × sourceRate`) and
     `outBlock` (capacity `ceil(inBlock × ratio) + 4096`). Loop: read the next block (`file.read(into: inBlock)`; stop when
     `inBlock.frameLength == 0`); call `convert(to: outBlock, error:)` with an input block that returns `inBlock` once
     (`.haveData`) then `.noDataNow`; append `outBlock`'s samples; reset `outBlock.frameLength = 0`. Never send
     `.endOfStream` (today's tail behaviour). Wrap each iteration in `autoreleasepool { }` (Apple research 3 §5).
   - Output must not be smaller because a block's output did not fit: if `convert` returns `.haveData` (output full),
     call it again with an input block that returns `.noDataNow` until the status is `.inputRanDry`, appending each time.
2. `convertToWhisperFormat(audioData:)`: keep the temp-file write (it needs a file) and the magic-byte extension, then
   `return try samples(from: tempURL)`. Delete the old whole-file body and `bufferToFloatArray` if unused.
3. Callers with a URL use `samples(from:)` directly:
   - `BenchmarkEngines.swift:61, 170, 296` → `try AudioConverter.samples(from: url)`.
   - `WhisperTranscriptionService`: add `func transcribeDetailed(audioURL: URL) async throws -> GeneratedTranscript`
     (same as `performTranscription` but `samples(from:)`); `FileTranscriptionBatchService.swift:1676-1682` uses it
     instead of loading `Data`.
   - `transcribeWithOwnEngine`: unchanged (it has `Data`; the engine now reads the temp file once).
4. Conversion runs off the main actor as today (callers are already detached or in actors; verify
   `WhisperTranscriptionService` call sites do not run on main — **UNVERIFIED** for the batch local path).
5. No setting changes. APIs: `AVAudioFile`, `AVAudioConverter` (macOS 10.11+).

### 5. Tests for the fix
- `AudioConverterGoldenTests`: every fixture's count and SHA-256 equal the golden values (bit-exact). If a fixture is
  not bit-exact, the commit does not merge; report max-abs-diff and count diff to Roman (Q5).
- `test_blockSizeDoesNotChangeOutput`: `samples(from:blockSeconds:)` with 0.1, 1, 15, 600 s → identical arrays.
- `test_samplesFromURLEqualsDataPath` for all fixtures.
- `test_peakMemoryIsOutputOnly`: `measure(metrics: [XCTMemoryMetric()])` converting fixture (1) extended to 20 minutes
  → physical memory delta < 2 × output size (record the value in the PR; XCTMemoryMetric is available on macOS per the
  SDK header, research 3 §6).
- `AudioConverterDownmixTests`, `Mono16kConverterTests`, `SilenceAutoStopTests`, `RecordingsStorageOptimizationTests`,
  `FileTranscriptionBatchServiceTests` (local path) green.
- Leak: n/a (no retained objects); `leaks --atExit` not needed.

### 6. Manual check (DEV app)
1. Recordings → import a 60-minute stereo meeting file → Transcribe with Whisper (local). Expected: transcript as before
   (compare with a transcript made on the old build: same text).
2. Same with Parakeet.
3. Dictation with Parakeet: text unchanged in quality.
4. Benchmark: run Whisper and Parakeet on 3 clips: rates equal to a run on the old build.

### 7. Measurement
No `measure.sh` scenario fits. Command: start the transcription of a 60-minute 48 kHz stereo WAV in the DEV app with
Whisper, and in another shell `while sleep 1; do footprint -p $PID | grep -E "phys_footprint(_peak)?:"; done`.
Expected `phys_footprint_peak` above the pre-transcription value: before about 1.9 GB + model, after about 0.25 GB +
model (estimate). Put both numbers in the commit message.

### 8. Done when
- [ ] Golden test committed before the change; bit-exact after.
- [ ] All listed tests green; manual 1–4 pass; footprint numbers in the commit message.

### 9. Risk and rollback
Risk: converter tail or block border changes the last samples (golden test catches it). Rollback: revert; no format or
setting change.

---

## MOD-3. YouTube: cancel, pipe readers, temp audio sweep

### 1. Problem
a. **Cancel during captions still downloads.** In `FileTranscriptionBatchService.processRemote`, the caption step's
   catch-all (`FileTranscriptionBatchService.swift:1191-1196`) also catches `CancellationError`, marks a caption error,
   and goes on to `downloadAudio`. The captions-only branch catch-all (lines 1135-1142) turns a cancel into
   `.partialResult`. In the runner (`RemoteMediaService.swift:968-1065`), `onCancel` (lines 1060-1064) terminates the
   process only if it is already running; a cancel that arrives before `process.run()` is lost, and the process runs
   to the end.
b. **Pipe readers block the cooperative pool.** Two `Task.detached` per run (lines 1000-1005) sit in blocking
   `FileHandle.read(upToCount:)` (`readAll`, line 1089) for the whole yt-dlp run. Swift concurrency's pool has about one
   thread per core; with 2 remote acquisitions (`AsyncPermitPool(limit: 2)`) that is 4 blocked pool threads.
   Starvation is plausible, not measured (final plan U6).
c. **Temp audio left after failure.** Downloads go to `$TMPDIR/diduny-youtube-audio-<UUID>/`
   (`RemoteMediaService.swift:843-849`). The `defer` in `processRemote` (lines 1084-1092) removes them only when
   `recordingID != nil`; `resetFinishedBatchIfNeeded` (lines 749-757) drops items without cleanup. No launch sweep exists
   (verified by grep). A failed item keeps its download as a retry checkpoint (`downloadedAudioURL`) — intended.

### 2. Behaviour that must not change
- Progress lines reach `onProgress` (download percent in the batch UI).
- A caption failure that is not a cancel falls back to audio download with "Source captions could not be retrieved."
- Browser-cookie recovery errors rethrow (`requiresBrowserRecovery`); the public-access fallback for cookie database
  failures (`isBrowserCookieDatabaseFailure`) still retries once.
- Exit status ≠ 0 → `classifyFailure(stderr)`; the full stderr must be read before classification (output complete
  before the status is used).
- Retry of a failed item reuses its downloaded audio (`downloadedAudioURL` checkpoint); `isValidDownloadedArtifactPath`
  rules; batch deletion removes downloads (`TranscriptionBatchStorage.swift:419-450`).
- `cancelAll()` marks items `.cancelled` (`test_cancelAllCancelsCurrentAndPendingItems`, `test_stopBatch*`).
- Tests: `FileTranscriptionBatchServiceTests` (cancel, caption, resume tests listed in 3), `ImportedMediaAudioPreparerTests`.

### 3. Safety net before the change
Existing: `test_stopBatchDuringRemotePreflightMarksItemsCancelledWithoutAcquisition`, `test_stopBatchCancelsMetadataRequestsWaitingForPermit`,
`test_remoteCaptionSurvivesGeneratedTranscriptFailureAsPartialResult`, `test_remoteCaptionRetryDoesNotRegenerateCompletedTranscript`,
`test_cancelAllCancelsCurrentAndPendingItems`, `test_resumePersistedBatchReusesPreparedRecordingCheckpoint`.
Add on today's code:
- `test_captionFailureFallsBackToAudioDownload` (fake extractor throws a generic error from `retrieveCaption` →
  `downloadAudio` called once, `captionErrorMessage` set). Passes today.
- New `DidunyTests/ProcessPipeRunnerTests.swift` after the extraction commit (step b1): `/bin/sh -c 'printf "a\nb\n"; printf "err" >&2; exit 3'`
  → stdout "a\nb\n", stderr "err", status 3; 1 MB of stdout (`head -c 1048576 /dev/zero`) → exactly 1 048 576 bytes;
  progress lines delivered in order. Run them on the extracted-but-unchanged reader (commit b1) first.

### 4. Implementation
a. Cancel:
   1. In both caption catch-alls add, before them, `catch is CancellationError { throw CancellationError() }` (and
      `catch let error as URLError where error.code == .cancelled` → rethrow as `CancellationError`, if the extractor
      can surface it — **UNVERIFIED**). After the caption step, `try Task.checkCancellation()`.
   2. The outer `processRemote` cancel handling (lines ~1300-1306) already marks `.cancelled`; verify the rethrown
      error reaches it.
   3. Runner: a small lock-protected state `ProcessCancellation { cancelled, started }`. `onCancel`: set `cancelled`;
      if `started`, `process.terminate()`. Right after `try process.run()`: set `started`; if `cancelled`,
      `process.terminate()`. (Note: yt-dlp may start child processes that keep the pipes open after `terminate()`;
      **UNVERIFIED**; if so, EOF waits for them. Check with `pgrep -P` in the manual test.)
b. Pipe readers:
   1. Commit b1: extract today's process start + readers into `ProcessPipeRunner.run(executableURL:arguments:environment:currentDirectory:onProgress:) async throws -> (status: Int32, stdout: Data, stderr: Data)`
      in `Diduny/Core/Services/ProcessPipeRunner.swift`, unchanged logic. `BundledRemoteMediaExtractor.run` keeps the
      temp folder, environment, cookie fallback and failure classification and calls it.
   2. Commit b2: replace the two `Task.detached` readers with `FileHandle.readabilityHandler` (Foundation, macOS 10.7+;
      runs on a system dispatch queue, not the Swift cooperative pool). Each handler appends `availableData` to a
      lock-protected buffer and splits progress lines as `readAll` does; empty `availableData` = EOF → set the handler to
      `nil` and resume a `CheckedContinuation` once. `run` awaits termination **and** both EOF continuations before
      returning, so output is complete before the status is read. On cancel after termination, the EOFs still arrive.
c. Sweep (only after Roman approves deletion — Q1; final plan O5 recommends yes):
   1. New `RemoteMediaTempSweeper`:

```swift
enum RemoteMediaTempSweeper {
    /// Deletes $TMPDIR/diduny-youtube-audio-* folders older than `maxAge` that no stored batch item references.
    static func sweep(temporaryDirectory: URL = FileManager.default.temporaryDirectory,
                      referencedPaths: Set<String>, now: Date = Date(), maxAge: TimeInterval = 24 * 3600,
                      fileManager: FileManager = .default) -> (removed: Int, bytes: Int64)
}
```
   2. Age = the folder's newest content modification date (a download in progress keeps it fresh).
   3. `referencedPaths` = `downloadedAudioURL?.deletingLastPathComponent().standardizedFileURL.path` of every work item
      in every batch of `TranscriptionBatchStorage.shared.batches` — open or closed (a closed batch can still be resumed
      for its failed items; keep all references, the 24 h rule covers the rest).
   4. Also skip folders of items in `FileTranscriptionBatchService.shared.items` (in-memory current batch).
   5. Call once at launch, after storage load, off the main actor: one line in `applicationDidFinishLaunching`
      (`AppDelegate.swift:278`) — `Task.detached(priority: .background) { … }` with the paths collected on main first.
   6. Log counts only (`removed`, `bytes`, public); never paths.
   7. If Roman answers "no": skip c entirely; a and b ship.
No setting changes.

### 5. Tests for the fix
- `test_cancelDuringCaptionsDoesNotDownloadAudio` (`FileTranscriptionBatchServiceTests`): fake `retrieveCaption`
  suspends; `cancelAll()` → item `.cancelled`, `downloadAudio` call count 0.
- `test_cancelInCaptionsOnlyModeIsCancelledNotPartial`.
- `test_captionFailureFallsBackToAudioDownload` still green.
- `ProcessPipeRunnerTests`: the b1 tests green on b2; plus `test_cancelBeforeStartTerminatesWithinOneSecond`
  (`/bin/sh -c 'sleep 30'`, cancel the task before `run()` is reached — use a test hook `beforeRun` closure) → returns
  `CancellationError` within 1 s and `pgrep -f "sleep 30"` count 0; `test_cancelWhileRunning`; `test_readersDoNotUsePoolThreads`:
  start 16 concurrent runs of `sleep 2` and, during them, a Task that must complete a trivial `await Task.yield()` loop
  within 100 ms (fails with blocking readers on a machine with ≤ 16 cores — **UNVERIFIED** threshold; keep as a
  diagnostic, not a CI gate, if flaky).
- `RemoteMediaTempSweeperTests`: temp root with folders: old unreferenced → removed; old referenced → kept; fresh
  unreferenced → kept; a non-matching name (`diduny-extractor-x`) → kept; a file (not folder) matching the prefix →
  kept; returns counts.
- Leak: `weak var runner` objects n/a (static); after a cancelled run, no `FileHandle.readabilityHandler` remains set
  (assert via the runner's handles' handler == nil, exposed for test).

### 6. Manual check (DEV app)
1. Recordings → YouTube URL of a long video with captions → start; press Stop while the status is "Retrieving captions".
   Expected: item "Cancelled"; `ls $TMPDIR | grep diduny-youtube-audio` shows no new folder; `pgrep yt-dlp` empty within 1 s.
2. Start again; let it complete: transcript and captions saved; temp folder removed.
3. Make one item fail (disconnect network during download): folder kept; Retry reuses it (no new download in the log).
4. With approval: create `mkdir $TMPDIR/diduny-youtube-audio-test && touch -t 202001010000 $TMPDIR/diduny-youtube-audio-test`,
   relaunch → folder gone; the failed item's folder from step 3 is kept.

### 7. Measurement
No `measure.sh` scenario. Disk: `du -sh $TMPDIR/diduny-youtube-audio-* 2>/dev/null | tail -n +1` before and after a
relaunch on Roman's Mac (expected: orphan folders older than 24 h gone). Cancel: seconds from Stop to `pgrep yt-dlp`
empty — before: until the download ends (minutes), after: < 1 s.

### 8. Done when
- [ ] a, b1, b2 commits with tests green; c only with Roman's written approval in the chat.
- [ ] Manual 1–3 (and 4 with approval) pass.

### 9. Risk and rollback
Risk (b2): truncated output if EOF handling is wrong → the 1 MB test. Risk (c): deleting a download a batch still
needs → referenced paths + 24 h age. Rollback: revert the commit; the sweep is one launch line.

---

## MOD-4. Batch persistence: checkpoints now, progress debounced

### 1. Problem
`FileTranscriptionBatchService.update` (`FileTranscriptionBatchService.swift:1594-1604`) calls `persistWorkItems()` on
every status change; `persistWorkItems` (1606-1615) → `TranscriptionBatchStorage.replaceWorkItems`
(`TranscriptionBatchStorage.swift:327-334`) → `mutateAndSave` → `save()` (467-472): encodes **all** batches (work items
carry `transcriptionText` and caption artifacts) and writes the file atomically, on the main actor. An item passes
about 8–10 statuses (queued, checkingLink, checkingDuplicate, retrievingCaptions, downloading, preparing,
uploading/processing, finalizing, completed); most are not resume points. Progress fields that change without a status
change (bytes, fraction) are not persisted (verified).

How launch treats a non-terminal item (final plan U5, read in code): there is no automatic resume at launch. The user
resumes a batch with `resume(batch:)` (lines 648-676): every non-terminal item (and `.authorizationPaused`) becomes
`.failed`, then the selected items are retried. So the exact intermediate status in the file is never a resume input;
the resume inputs are the checkpoint fields: `recordingID`, `downloadedAudioURL`, `cloudJobID`, `sourceCaptionArtifacts`,
`transcriptionText`, `remoteMetadata` and the terminal status. The batch list shows the stored status of a crashed run
until it is resumed (**UNVERIFIED**: the exact label shown for a non-terminal stored item in `TranscriptionBatchesView`).

### 2. Behaviour that must not change
- A relaunch after a crash finds the batch and every item; each item resumes from its last checkpoint (job id reused
  without upload: `test_retryResumesSubmittedCloudJobWithoutUploadingAgain`; prepared recording reused:
  `test_resumePersistedBatchReusesPreparedRecordingCheckpoint`).
- A finished item (terminal status) is never lost; batch close writes at once.
- A checkpoint write failure: today `replaceWorkItems` rolls back the storage's memory and the service sets
  `batchError = "Could not save the transcription batch."` — keep for checkpoints.
- Deletion paths (`removeRecordingReferences`, `delete`, `restoreSnapshot`, used by `RecordingsLibraryStorage` delete
  and its journal recovery) write synchronously and are never overwritten by an older pending write.
- `RecordingsLibraryStorage.allowsMutations` gate (recovery in progress blocks writes).
- The file format (`transcription_batches.json`) and its location; nothing else reads it (verified: no reader in
  `DidunyCLI`, `Packages`).
- Tests: `TranscriptionBatchStorageTests`, `FileTranscriptionBatchServiceTests`, `ProcessingReliabilityTests`.

### 3. Safety net before the change
On today's code, add to `FileTranscriptionBatchServiceTests`:
- `test_killAndReloadResumesFromCheckpoints`: real `TranscriptionBatchStorage(baseDirectory: temp)` as persistence;
  run a remote item through download (fake extractor) and a cloud job submit (fake transcriber that suspends after
  `onSubmitted(jobID)`); then create a **new** `TranscriptionBatchStorage` on the same folder (simulated relaunch) →
  the item has `downloadedAudioURL`, `cloudJobID`, `recordingID`; `resume(batch:)` on a new service reuses the job
  (no upload) and the download (no `downloadAudio`).
- `test_writeCountPerItem` (counting persistence fake: `BatchTestPersistence` gets `replaceCount`): one local item
  through to completed → record today's count (expected about 5–8; write the actual number in the test).

### 4. Implementation
Requires IDLE-7.
1. `TranscriptionBatchStorage`:
   - `enum BatchWriteDurability { case checkpoint, progress }` (final plan S5).
   - `func replaceWorkItems(_ items:, in batchID:, durability: BatchWriteDurability = .checkpoint) throws`.
     `.checkpoint` = today (synchronous, rollback on failure) but first `try writer.flush()`.
     `.progress` = update memory, then `writer.schedule { try encoder.encode(snapshot) }` with the value snapshot of
     `batches` taken now (arrays are copy-on-write; no deep copy). Same `allowsMutations` and `loadErrorMessage` checks
     before the memory change.
   - `private lazy var writer = DebouncedFileWriter(url: metadataURL, delay: 0.5, onFailure: { error in Log.app.error(...) ; self.lastProgressWriteFailed = true })`.
   - Every other mutating method (`mutateAndSave` callers) calls `try writer.flush()` before its synchronous `save()`,
     so a pending older snapshot can never land after a newer synchronous write.
   - `func flush() throws { try writer.flush() }` — called by `FileTranscriptionBatchService` when a batch closes, and by
     IDLE-7's `flushAll()` at terminate and before sleep (the writer registers itself).
2. `FileTranscriptionBatchPersisting.replaceWorkItems` gains the `durability` parameter (default `.checkpoint` in an
   extension for callers); update `BatchTestPersistence` (`FileTranscriptionBatchServiceTests.swift:2373`) to record it.
3. `FileTranscriptionBatchService.update`: compute before/after a `CheckpointKey` of the item:
   `recordingID, downloadedAudioURL, cloudJobID, sourceCaptionArtifacts.count, transcriptionText != nil, status.isTerminal, status == .authorizationPaused`.
   If the key changed → `.checkpoint`; else if the status changed → `.progress`; else no write (today).
   `persistWorkItems(_ durability: = .checkpoint)`; all explicit calls (lines 713, 744, 1088, 1442, 1476, 1489, 1504)
   stay `.checkpoint`.
4. `finalizePersistentBatchIfFinished` and `closeBatch`: checkpoint (synchronous) — already through `mutateAndSave`.
5. Final plan O10 (an intermediate status may be written up to 0.5 s late) applies; tell Roman in the PR.
6. No setting changes.

### 5. Tests for the fix
- `test_progressStatusesCoalesce` (`TranscriptionBatchStorageTests`, injected `write` counter, delay 0.5 s, manual
  queue): 30 `.progress` updates within 1 s → ≤ 3 writes; the file content equals the last snapshot after `flush()`.
- `test_checkpointIsOnDiskBeforeReturn`: `.checkpoint` → read the file right after the call → contains the value.
- `test_checkpointAfterPendingProgressKeepsOrder`: `.progress` (value A), then `.checkpoint` (value B) → final file B,
  write order [A, B] or [B] only.
- `test_deleteAfterPendingProgressIsNotOverwritten`: `.progress` then `delete(batchID:)` → after `flush()` the batch is
  absent in the file.
- `test_checkpointFailureRollsBack` (injected failing write): memory unchanged, error thrown.
- `test_killAndReloadResumesFromCheckpoints` green; `test_writeCountPerItem` now asserts the checkpoint count only
  (status-only changes no longer write synchronously; record the new number).
- `FileTranscriptionBatchServiceTests`, `TranscriptionBatchStorageTests`, `ProcessingReliabilityTests` green.
- Leak: `weak var storage` (test instance) nil after release with a pending write → the writer holds the snapshot data,
  not the storage (closure captures only the snapshot and the encoder).

### 6. Manual check (DEV app)
1. Transcribe a batch of 10 local files; batch page shows each status change live (UI reads memory, not the file).
2. During the batch, `kill -9 $PID` while an item is "Uploading" (cloud) → relaunch → batch page shows the batch; Resume
   → that item reuses its cloud job (log "resuming job", no upload progress).
3. Delete a finished batch while another batch is running → deleted batch does not come back after relaunch.

### 7. Measurement
No `measure.sh` scenario fits. `sudo fs_usage -w -f filesys $PID | grep transcription_batches.json` during a 20-item
local batch: count of writes — before about 8 per item (160), after about 3 per item (checkpoints) plus ≤ 2 per second
of progress (estimate). Main-thread time in `TranscriptionBatchStorage.save` (Time Profiler) down by the same ratio.
With a large stored history, `library-large` scenario's batch file size makes each save slower; run the 20-item batch
with that fixture loaded for the before/after.

### 8. Done when
- [ ] IDLE-7 merged with the "nothing in flight after `flush()`" guarantee.
- [ ] Safety-net tests committed first and green before and after.
- [ ] Manual 1–3 pass; write counts in the commit message.

### 9. Risk and rollback
Risk: a misclassified field loses a resume point (only status-only changes are `.progress`; every checkpoint field is
in `CheckpointKey`). Risk: a crash loses up to 0.5 s of status labels (O10). Rollback: revert; file format unchanged.

---

## SMALL-1. One AVAudioConverter per Apple live session

### 1. Problem
`AppleLiveTranscriptionService.buffer(from:format:)` (`AppleLiveTranscriptionService.swift:115-140`) creates a new
`AVAudioConverter` for each chunk when the analyzer format differs from 16 kHz mono Int16. Used by
`AnalyzerBackend.append` (line 205-208, macOS 26+ only). Whether the formats differ at run time depends on
`SpeechAnalyzer.bestAvailableAudioFormat` (**UNVERIFIED**; log it once). A per-chunk converter also loses resampler
history between chunks (Apple research 3 §3: create one converter and reuse it).

### 2. Behaviour that must not change
Text quality and timing of Apple live dictation and meetings; macOS 14–25 `RecognizerBackend` path (not touched);
`AppleLiveTranscriptionServiceTests`.

### 3. Safety net
`AppleLiveTranscriptionServiceTests` (existing). Add `test_bufferConvertsInt16ToFloat48k`: static function, one chunk
of 1 600 frames → 4 800 ± 16 frames (passes today).

### 4. Implementation
`AnalyzerBackend` gets `private let converter: AVAudioConverter?` created in `start` when `format != source`, and
`append` calls a new `static func buffer(from:format:converter:)` that reuses it (input block returns the chunk once,
then `.noDataNow`). The old static function stays as a wrapper for tests. Log the chosen format once
(`Log.transcription.info`, public: sample rate, channels, common format).

### 5. Tests
`test_reusedConverterFrameCount`: two consecutive 1 600-frame chunks through one converter → total output
9 600 ± 16 frames. Existing tests green. Leak: n/a.

### 6. Manual check
macOS 26 Mac: Apple dictation, 30 s of speech: text as before; log shows the analyzer format.

### 7. Measurement
`measure.sh meeting` with Apple engine (macOS 26): CPU of Diduny down slightly (estimate < 1 %); allocations of
`AVAudioConverter` objects per minute: before ≈ 600, after 1.

### 8. Done when
Tests green; manual check on macOS 26 (if no macOS 26 Mac is available, say so in the PR).

### 9. Risk and rollback
Low. Rollback: revert.

---

## SMALL-2. One ordered consumer for Whisper live preview audio

### 1. Problem
`AppDelegate+Recording.swift:979-982` and `AppDelegate+MeetingEngineSessions.swift:98`:
`Task { await stream.appendPCM16(data) }` per audio buffer (about 10 per second). Unstructured tasks have no order, so
buffers can reach the `LocalWhisperStreamingService` actor out of order; each buffer costs a task allocation.
`appendPCM16` itself is fast (inference runs in a separate task, `WhisperTranscriptionService.swift:316-353`).

### 2. Behaviour that must not change
Preview text arrives in the live panel (dictation compact panel; meetings with Whisper); Stop releases the Whisper
hold (`endStreamingHold`); the saved audio is not affected; `LocalWhisperStreamingServiceTests`, `MeetingSwitchingTests`.

### 3. Safety net
`LocalWhisperStreamingServiceTests` (existing). If spec 02 already defines `OrderedAudioFeed` for the meeting site,
use it and do only the dictation site here.

### 4. Implementation
New `Diduny/Core/Services/OrderedAudioFeed.swift`:

```swift
final class OrderedAudioFeed: Sendable {
    init(capacity: Int = 100, sink: @escaping @Sendable (Data) async -> Void)  // AsyncStream .bufferingNewest(capacity), one consumer Task
    func yield(_ data: Data)
    func finish()                                                               // ends the consumer after draining
}
```
Dictation: create the feed with `sink: { [weak stream] in await stream?.appendPCM16($0) }`, deliver with `feed.yield`,
store it next to `localVoiceStreamingService`, `finish()` in `stopVoiceRealtimeSession` before `stream.stop()`.
Meeting `WhisperEngineSession`: same, `finish()` in `finish(cap:)`. With capacity 100 (10 s) a stalled actor drops the
oldest preview audio (final plan O2: allowed; preview only).

### 5. Tests
`OrderedAudioFeedTests`: 1 000 numbered chunks yielded from a concurrent queue in order of `yield` calls → sink gets
them in that order; after `finish()` the consumer task ends (`await feed.finished` or a flag); capacity 3 with a
blocked sink → oldest dropped. Leak: `weak var feed` nil after `finish()` and release.

### 6. Manual check
Whisper dictation with the compact panel: preview words appear while speaking; Stop pastes. Whisper meeting: preview.

### 7. Measurement
`measure.sh silent-dictation` with Whisper + compact panel: task allocations per second (Swift Concurrency instrument,
`xctrace --template 'Swift Concurrency'`) from ~10/s to ~0.

### 8. Done when
Tests green; manual check passes.

### 9. Risk and rollback
Low. Rollback: revert.

---

## SMALL-3. Benchmark summary counts errors with two rows

### 1. Problem
`BenchmarkRun.summary(for:strict:)` (`Diduny/Core/Benchmark/BenchmarkRunner.swift:55-69`) runs `WordDiff.compare` for
every clip, which allocates an (n+1)×(m+1) `[[Int]]` and builds the ops (`WordDiff.swift:38-79`); the view calls
`summary` per engine on every render (`BenchmarkView.swift:312, 333`). The summary needs only the error count.

### 2. Behaviour that must not change
Rates equal to the last digit; the coloured diff for an opened cell (`BenchmarkView.swift:301-304, 482`);
`WordDiffTests`. The view-side changes (memoizing the opened diff, `LazyVStack`) belong to the pages spec (final plan
ES3); not here.

### 3. Safety net
`WordDiffTests` (7). Add `test_errorsMatchCompareOnRandomLists` (seeded, 500 pairs, strict and relaxed) asserting
`compare(...).errors` — on today's code compare with itself as the reference value table built by the test.

### 4. Implementation
`static func errorCount(_ hypothesis: String, reference: String, strict: Bool) -> (errors: Int, referenceWords: Int)`
with the same `pairs`/`key` normalisation and a two-row Levenshtein (O(m) memory). `summary` uses it:
`errors += r.errors; refWords += r.referenceWords` (today: `Int((rate * words).rounded())` = `dist[n][m]` exactly,
since rate = errors / n; for n == 0 today adds 0 words — keep).

### 5. Tests
`test_errorCountEqualsCompare` on fixtures and 500 random pairs (strict and relaxed); `summary` of a fixture run equals
the old computation (keep a test-local copy of the old loop). Leak: n/a.

### 6. Manual check
Benchmark page with an existing run: the rate column shows the same numbers as before.

### 7. Measurement
`measure(metrics: [XCTClockMetric()])` of `summary` on a 30-clip × 6-engine fixture run with 300-word transcripts:
expected several times faster; numbers in the PR.

### 8. Done when
Tests green; rates identical.

### 9. Risk and rollback
Low. Rollback: revert.

---

## SMALL-4. Benchmark loads Whisper once per run — DEFERRED

Confirmed: `WhisperBenchmarkEngine.transcribe` (`BenchmarkEngines.swift:169-174`) creates `WhisperContext(modelPath:)`
per clip and bypasses `WhisperTranscriptionService.contexts`. Deferred because it changes what the "load" column
reports (final plan O7). If Roman decides to do it: take the context from `WhisperTranscriptionService.contexts`
(`SharedLoadRegistry`) once per run and model, report the load time on the first clip and 0 on later clips, and rename
the column tooltip to "first load". Test: two clips → one load (`SharedLoadRegistry` call count).

---

## Open questions for Roman

- **Q1 (MOD-3c):** may the app delete `$TMPDIR/diduny-youtube-audio-*` folders older than 24 h that no stored batch
  references, at launch? Recommendation: yes (they are downloads, not recordings). Without a yes, MOD-3c is not built.
- **Q2 (NET-3):** a live ElevenLabs meeting keeps retrying a lost connection with backoff up to 50 attempts (about 20
  minutes, status "Reconnecting (n)"). Recommendation: keep 50; the recording is never affected.
- **Q3 (MOD-1):** on *critical* memory pressure, unload idle local models also when "Keep loaded" is set?
  Recommendation: yes (warning respects "Keep loaded").
- **Q4 (MOD-1):** the unload setting row stays under "Whisper options" with the new label "Unload local models after";
  moving it to a general "Local models" group is a design change for later. Recommendation: keep it in place now.
  Ukrainian text for the two new strings is needed.
- **Q5 (MOD-2):** if a fixture is not bit-exact after block-wise conversion (difference ≤ 1e-6), is that acceptable?
  Recommendation: no merge until explained; report the numbers first.
