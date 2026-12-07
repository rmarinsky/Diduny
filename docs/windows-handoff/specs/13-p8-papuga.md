# 13. P8 Papuga typing engine (v1.4)

Status: draft written by an agent from the Mac code; Roman to confirm.
Phase: P8 (`specs/00-plan.md`, "P8 Papuga typing engine"). Base: branch `claude/windows-p5` at `ff1db02` (P0-P4 implemented in `windows/`).
Source of truth: the Mac code at this commit. PapugaKit paths are relative to `Packages/PapugaKit/Sources/PapugaKit/`, app paths to `Diduny/`, Windows paths to `windows/src/`.
Binding: `../DECISIONS.md`, `windows/AGENTS.md`, `../OPEN-QUESTIONS.md` (defaults apply until Roman answers).

This spec covers the gap between the P2 standalone Convert and the Mac typing engine. Specs 01 (hook), 02 §1.C/§3.4 (Convert), 05 (main window), 06 (motion), 08 (data) and 10 §6 (Vocabulary Words tab) stay valid. Where this spec changes one of them, it says so.

Conventions (as in specs 01 and 10):

- "Mac:" gives the Mac fact and the Swift source. "Win:" gives the Windows rule.
- [unverified] marks a fact this author could not confirm (no Mac, no Windows test install).
- [Win text] marks a string changed for Windows. The Mac string is given next to it.
- Ukrainian strings are the Mac `uk.lproj` strings as found; Q16 (one form, "ти") still applies.

---

## 0. Scope and what already exists

### 0.1 Features and status in `windows/src` at the base commit

| Feature id | Status at base | Gap that P8 fills | Section |
|---|---|---|---|
| typing-engine-autofix | Missing | Port of PapugaKit Core + Engine; key stream from the hook; scorer worker; SendInput writer | 2-6 |
| typing-hint-panel | Partly. `Diduny.Win/Hints/HintWindow.cs` shows one text hint ("Swapped") | Undo, receipt, recovery, chip and proposal hints; caret anchor | 7 |
| typing-undo-hint | Missing. `shared/shortcuts.json` has `undoLayoutFix` (no default) | Undo of the last fix by click and by the recorded shortcut | 8 |
| typing-convert-selection | **Done standalone (P2).** `Core/Typing/ConvertSelectionFlow.cs`, `CharacterMapper.cs`, `TextSwitchSourceLayout.cs`, `LayoutConversion.cs`; `Native/Input/KeyboardLayouts.cs` | Engine takes it over: history record, stats, vocabulary evidence, `noteExternalEdit` | 10 |
| typing-excluded-apps | Missing | App list + `AutoFixAppPolicy` + Windows-only built-in policy | 9 |
| typing-learn-vocabulary | Missing (P5 ships the Vocabulary Words tab, spec 10 §6) | Word evidence from typing, pending items, three manual switches → pending replacement | 11 |
| vocabulary-decisions | Missing | Decisions tab, Replacements list, retention, clear | 11.3 |
| typing-papuga-guard | n/a on Windows | Mac stops when the standalone Papuga app runs. There is no Papuga for Windows: drop the guard and its status line | 0.2 |
| typing-stats-speed | Missing. `typingSpeedWordsPerMinute` is in spec 08 §9 | Daily fix stats, time-saved formula | 12 |
| typing-test | Missing | Typing Speed Test sub-page | 13 |
| overview-stats | Missing (`MainSection.Overview` is `Later`, "P5"; spec 09 puts Overview in P7) | Layout-fix card and layout-fix seconds in time saved; the whole page if P7 has not shipped it (Q80) | 12.3 |

### 0.2 Not in P8, or dropped

- The Papuga guard (`TypingEngineHost.papugaRunning`, bundle ids `ua.com.rmarinsky.papuga[.dev]`): no Windows counterpart. Dropped.
- Accessibility permission status row: Windows needs no permission for a low-level hook. Replaced by the elevated-app notice (6.9).
- CLD3: on the Mac `CLD3Scorer` is a stub that calls `AppleNLScorer` (`Core/CLD3Scorer.swift`). Spec 09 step 2 ("CLD3 through P/Invoke") is not needed. Dropped.
- The "algorithm" picker (`LanguageScorerAlgorithm` appleNL/ngram/cld3): only `appleNL` is implemented and it resolves to `NGramScorer`. Windows has one scorer and no picker.
- `PapugaEventLog` (`events.jsonl`, analytics events): the Diduny Mac host does not upload it [unverified: grep found no reader in `Diduny/`]. Port it as a local log only if a ported test needs it; otherwise drop (Q79).
- `AutoFixReplayCorpusTests` (replays the user's own history, gated by `PAPUGA_REPLAY=1`): a developer tool, not ported in P8.

---

## 1. Test corpus first

00-plan and spec 09 step 1: the corpus is exported and proven before any port.

### 1.1 What the Mac has

The Mac corpus is already JSON: `Packages/PapugaKit/Tests/PapugaKitTests/Fixtures/typing/corpus.json` (60 KB, 280 cases), with a README (`Fixtures/typing/README.md`) that states the rules. It is "a reviewed, literal oracle", not generated from Papuga's output. Fields per case: `id`, `category`, `keys` (physical keys on an ANSI US keyboard, not text), `expectedText`, `expectedLayout` (`com.apple.keylayout.US` = keep, `com.apple.keylayout.Ukrainian-PC` = fix), `observationDelayMS` (100 or 400).

| Category | Cases | Expect | Layer |
|---|---|---|---|
| common | 50 | fix | evaluator |
| short | 28 | fix | evaluator |
| long | 18 | fix | evaluator |
| hyphen | 20 | fix | evaluator |
| apostrophe | 15 | fix | evaluator |
| capitalized | 10 | fix | evaluator |
| punctuation | 14 | fix | evaluator |
| negative (incl. `negative-punctuation.*`, `negative.short.*`, `negative.abbreviation.*`) | 80 | keep | evaluator |
| protected | 20 | keep | evaluator |
| typo (English misspellings) | 17 | keep | evaluator |
| continuous (a following word typed without a pause) | 8 | fix | system harness only |
| **Total** | **280** | 163 fix, 117 keep | 272 evaluator, 8 continuation |

Mac runner: `AutoFixTypingCorpusTests.swift` (22 test functions). `check(category)` runs each case through `AutoFixWordEvaluator.evaluate(keys minus the final space, source: US, targets: [Ukrainian-PC], configuration: .init())` with real Carbon layouts, the default scorer, real system spelling and the bundled frequency lists. Positive cases assert the exact replacement, its target layout, and that it bypasses the incident grace (`AutoFixDecision.shouldBypassLayoutIncidentGrace`). Negative cases assert `replacement == nil` (a non-mutating proposal is allowed). A missing category fails. `test_positiveCorpusTargetsAreExplicitlyAttested` asserts that every positive target is in the bundled `uk` frequency list (`isExplicitlyKnown`).

The same file holds 12 more tests with literal inline tables (source words that must stay with trailing punctuation, physical punctuation keys `nt;` → `теж`, `levf.` → `думаю`, learned abbreviations, a third Russian layout, personal-model ranking). They are ported as C# unit tests (AGENTS "copy the Swift tests"), not exported: they call internal helpers, not the corpus shape.

The `continuous` cases are run on the Mac only by an interactive driver in the separate papuga repo (`mac-apps/papuga/scripts/papuga-autofix-corpus.swift`, TextEdit), not by CI.

### 1.2 Export (done in this commit)

`docs/windows-handoff/tools/export_papuga_corpus.py` (Python 3.9+, no packages, any OS) reads the Mac file and writes:

- `shared/papuga/corpus.json`: all **280** cases (155 evaluator/fix, 117 evaluator/keep, 8 continuation/fix).
- `shared/papuga/convert-selection.json`: **266** Convert cases (133 en→uk and the same 133 back uk→en), see 1.4.

Run `python docs/windows-handoff/tools/export_papuga_corpus.py --check` in CI: it exits 1 when the shared files differ from a fresh export of the Mac file. The Mac file stays the source; nobody edits the shared copies.

Shape of `shared/papuga/corpus.json`:

```json
{
  "schemaVersion": 1,
  "generatedBy": "docs/windows-handoff/tools/export_papuga_corpus.py",
  "source": "Packages/PapugaKit/Tests/PapugaKitTests/Fixtures/typing/corpus.json",
  "sourceSha256": "<hash of the Mac file>",
  "layouts": { "mac": { "source": "com.apple.keylayout.US", "target": "com.apple.keylayout.Ukrainian-PC" },
               "windows": { "source": "00000409", "target": "00020422" } },
  "notes": "...",
  "cases": [
    { "id": "apostrophe.01", "category": "apostrophe", "layer": "evaluator", "expect": "replace",
      "macKeys": "g\\znm ", "macExpectedText": "пʼять ", "macExpectedLayout": "com.apple.keylayout.Ukrainian-PC",
      "winKeys": "g`znm ", "winStrokes": "22 29 2C 31 32 39", "winExpectedText": "п'ять ",
      "winExpectedLayout": "00020422", "observationDelayMS": 100 }
  ]
}
```

- `winStrokes`: set-1 scan codes in hex, `+` = Shift held. The Windows harness sends these through `SendInput` with `KEYEVENTF_SCANCODE`.
- The only Mac/Windows difference: Mac Ukrainian-PC types `ʼ` (U+02BC) on the US `\` key; Windows Ukrainian layouts type `'` (U+0027) on the US `` ` `` key [unverified on a real install]. 16 cases change (15 apostrophe, `continuous.06`). Q70.
- Windows layout ids are KLIDs. The target is Ukrainian (Enhanced) `00020422` by default (Q70).

### 1.3 How the corpus runs on Windows

Three layers:

1. **Core evaluator test** (`tests/Diduny.Win.Core.Tests/Typing/Papuga/CorpusTests.cs`, runs on Linux CI). Port of `AutoFixTypingCorpusTests.check`. Layout maps come from a checked-in snapshot of the Windows maps (`shared/papuga/layouts/00000409.json`, `00020422.json`, `00000422.json`: per scan code × shift state the `ToUnicodeEx` output), produced once by the Native dump tool (stream S1). `FakeLayouts.cs` is not used for the corpus: it is hand-written and its "Enhanced" table puts `\` on 0x2B [unverified which layout it copies]. Every `layer=evaluator` case is an xUnit `[Theory]` row named by its id.
2. **Diff report.** The test writes `artifacts/papuga-corpus-report.json`: per case `{id, expect, actual: replace|suggest|keep, candidate, disposition, scoreOriginal, scoreCandidate}`. CI compares the pass set with `shared/papuga/mac-baseline.json` (Q71). Exit check "same pass rate" = every case the Mac passes also passes on Windows; the diff list is empty.
3. **System harness** (`windows/tools/papuga-corpus/`, interactive, not CI). Port of the papuga repo driver: opens Notepad, switches it to en-US, sends `winStrokes`, waits `observationDelayMS`, reads the text through UIA and the layout through `GetKeyboardLayout`. Runs all 280 cases, including `continuous`. Rules of the Mac README apply: exclusive keyboard focus, restore the starting layout, keep failed documents.

### 1.4 Convert fixture (`shared/papuga/convert-selection.json`)

For the exit check "Ctrl+Shift twice on a selection matches the Mac output". The script keeps a positive case only when mapping its keys 1:1 through the Ukrainian key table (letters, `[ ] ; ' , .`, their Shift forms, `-`, space) gives exactly the reviewed text. Autofix keeps literal punctuation (`(ghbdsn)` → `(привіт)`) but Convert maps every key, so `punctuation` and `apostrophe` cases drop out. Result: 133 cases (common 50, short 28, hyphen 20, long 18, capitalized 10, continuous 7), each also reversed (selection = Ukrainian text, expected = the keys): 266. These cases are derived, not run on a Mac (Q71).

Case: `{ "id": "convert.common.01", "selection": "ghbdsn", "sourceLayout": "00000409", "expectedText": "привіт", "expectedLayout": "00020422" }`. The test runs `LayoutConversion` with installed layouts `[00000409, 00020422]` and the current layout = `sourceLayout`.

### 1.5 The Mac baseline

The Windows pass rate is compared with the Mac's. Nobody has recorded the Mac's number. Before P8 starts, Roman runs on a Mac:

```sh
swift test --package-path Packages/PapugaKit --filter AutoFixTypingCorpusTests
```

and commits `shared/papuga/mac-baseline.json`: `{ "commit": "...", "macOS": "...", "passed": ["common.01", ...], "failed": [...] }` (Q71). Until then, the target is all 272 evaluator cases (the README says each case is asserted).

---

## 2. Architecture on Windows

### 2.1 Threads

Mac: the event tap runs on its own thread (`AutoFixEventTap`, QoS user-interactive) and only reads the event; everything else (`processEvent`, scoring, AX, writes, timers) runs on the main actor (`AutoFixController.swift:237-263`). The original event always passes.

Win:

```
hook thread (KeyboardHook, existing)        typing worker (new, one thread)            UI dispatcher
  KBDLLHOOKSTRUCT ──► TypingKeyEvent ─enqueue─► TypingController.Process (port)  ──post──► hint windows
  (no ToUnicodeEx, no UIA, no locks)          scorer, SymSpell, spell check, UIA,         settings pages
  proposal gate (volatile bool) ─swallow Enter/Esc   SendInput writer, timers
  in-flight gate ─swallow + queue user keys
```

- The hook thread does no scoring, no UIA, no file I/O and no `ToUnicodeEx`. It copies scan code, vk, flags, `dwExtraInfo`, a monotonic time, the modifier state it already tracks, and the foreground HKL (`GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow()))`, cheap user32 calls) into a struct, and writes it into a bounded single-reader channel. Budget: p99 < 1 ms, max < 10 ms over 2 h (exit check). The existing callback adds a `Stopwatch` histogram (`hook_ms` buckets 0.1/0.5/1/2/5/10/50) to diagnostics; no text.
- The typing worker is one dedicated thread with a `SynchronizationContext` (an `AsyncContextThread`-style pump). It plays the Mac main actor: the ported controller has no locks because only this thread touches it. Its timers (grace, commit pause, proposal, chip, recovery) run on it.
- The worker translates key events into text with the cached `KeyboardLayoutMap` of the event's HKL (P2 type, pure lookup). It handles dead keys itself (the map has compositions). Caps Lock state comes with the event (`GetKeyState(VK_CAPITAL)` on the hook thread, cheap).
- UI work (hints) is posted to the dispatcher; the worker never waits for it except for the proposal gate state, which is a volatile flag both sides read.
- Startup: build `NGramScorer` models and the SymSpell indexes on a background task before the worker starts accepting words (Mac `NGramScorer.prepare()`; `HybridSpellChecker.production` loads indexes at utility QoS). Words typed before the load finish: keep (no fix).

### 2.2 Projects and folders

| Windows | Content |
|---|---|
| `Diduny.Win.Core/Typing/Papuga/` | Port of PapugaKit `Core/*` and the pure parts of `Engine/*` (evaluator, decisions, incident tracker, cadence, personal model, history stores, stats, decision log, settings). Plain net10.0, no Windows reference |
| `Diduny.Win.Core/Typing/Papuga/Data/` | Embedded resources: frequency lists, supplement, protected lexicon, Hunspell dictionaries (Q72) |
| `Diduny.Win.Core/Typing/` (existing) | `CharacterMapper`, `TextSwitchSourceLayout`, `LayoutConversion`, `ConvertSelectionFlow` stay; Convert gets the engine hooks (10) |
| `Diduny.Win.Native/Input/Typing/` | `TypingKeySource` (hook side), `TypingWorker`, `TextWriter` (SendInput), `FocusedField` (UIA: password, caret, readback), `MouseHook` (6.5), `ImeState` |
| `Diduny.Win/Typing/` | Hint windows (7), Mistyping page, Typing test page, Decisions tab, Overview additions |

---

## 3. Port map: 1:1 vs replace

Rule (AGENTS): pure Swift logic is copied 1:1 with its tests; the Swift type name goes in a comment above the C# type.

### 3.1 PapugaKit `Core/` (all pure Swift except two Carbon imports)

| Swift file | Windows | Note |
|---|---|---|
| `AutoFixCandidateGenerator`, `AutoFixDecision`, `AutoFixDecisionObservation`, `AutoFixMixedLanguagePolicy`, `AutoFixProposal`, `AutoFixSkipReason`, `AutoFixLayoutSwitchPolicy`, `BufferedToken`, `CustomAutoReplaceRule`, `DictionaryBuilder`, `LayoutIncidentTracker`, `LearnedVocabulary`, `ManualCorrectionTracker`, `NGramScorer`, `PhraseLayoutPolicy`, `ProtectedLexicon`, `ProtectedLexiconPredictionScorer`, `ReplacementHistoryEntry`, `ReplacementHistoryRetention`, `SwitchDirection`, `SymSpell`, `TypingCadenceTracker`, `TypingSettings` (+ `AutoFixSensitivityPreset`), `TypingSpeedTestEngine`, `WordPlausibility`, `LanguageScorer` | 1:1 | `TextSwitchSourceLayout` is already ported (P2) |
| `AutoFixEditingGuard` | 1:1 | Replace `kVK_*` key codes with scan codes (Delete → Backspace 0x0E, Forward Delete 0xE053, arrows, Home/End, PgUp/PgDn) |
| `NarrowTypoCorrector` | 1:1 | The three ANSI rows become scan-code rows: `10-1B`, `1E-28`, `2C-35` |
| `SpellCheckingClient` (protocol) | 1:1 | Implemented by `HunspellSpellChecker` (4.4) |
| `AppleNLScorer` | **replace** | Used only for languages with no bundled n-gram data (4.5) |
| `CLD3Scorer` | **drop** | Stub on the Mac |

String handling: Swift `Character` is a grapheme cluster; C# `char` is UTF-16. Use `StringInfo`/`Rune` where the Swift code counts characters (`count`, `prefix`, `Array(word)`); `precomposedStringWithCanonicalMapping` → `Normalize(NormalizationForm.FormC)`; `lowercased()` → `ToLowerInvariant()`. Edit distances (SymSpell, Damerau-Levenshtein) run on grapheme arrays as in Swift. A ported test failing on a Cyrillic or apostrophe case is the sign of this bug.

### 3.2 PapugaKit `Engine/`

| Swift file | Windows | Note |
|---|---|---|
| `AutoFixController` (131 KB) | Port the logic 1:1 into `TypingController`; replace its host calls (AX, CGEvent, TIS, NSEvent) by ports: `IFocusedField`, `ITextWriter`, `ILayouts`, `IHintPresenter`, `IClock` | The seams already exist on the Mac (`AutoFixHostSeams.swift`, `AutoFixControllerHarness.swift`); port `AutoFixControllerSeamTests` (8) against fakes |
| `AutoFixWordEvaluator`, `AutoFixDecision+Engine`, `AutoFixProposal+Engine`, `AutoFixKeyEventText` | 1:1 | `InputSourceInfo` → `LayoutInfo { Klid/HKL id, LanguageTag, Map }`. Language from the HKL low word (LANGID → `uk`, `en`, ...) instead of `kTISPropertyInputSourceLanguages` |
| `AutoFixAppPolicy` | 1:1 + Windows table (9) | Key = process image name |
| `AutoFixTargetValidator` (67 KB) | **replace** by `FocusedField` + `TextWriter` (6.6-6.7) | Keep its rules (session signature, caret advance, readback, 48-char blind cap), not its AX calls |
| `AutoFixEventTap`, `PapugaSyntheticEvent` | **replace** by the existing hook + `SyntheticMarker` (`Native/Input/RawKeyEvent.cs`, value `0x4449_4455_4E59` "DIDUNY") | Do not add the Mac marker `0x504150554741` |
| `CharacterMapper`, `LayoutManager` | Already ported in P2 (`Core/Typing/CharacterMapper.cs`, `Native/Input/KeyboardLayouts.cs`) | Add `nextLayout`, `layoutOrder`, `disabledLayouts` if missing |
| `HybridSpellChecker` | 1:1 logic, `system` = `HunspellSpellChecker` (+ `WindowsSpellChecker` for third languages, 4.4) | Keep the order: learned → index → system authority; keep the calibration probe |
| `SystemSpellCheckingClient` | **replace** (4.4) | |
| `PersonalLayoutModel`, `ReplacementHistoryStore`, `AutoFixDecisionHistoryStore`, `TypingDecisionLog`, `PapugaDailyStats`, `ManualReplacementSnapshot` (logic) | 1:1 | Files in `%LOCALAPPDATA%\Diduny\Typing\` (15) |
| `TypingEngine` (facade) | 1:1 | `TypingEngineHost` (app side) becomes `Diduny.Win/Services/TypingHost.cs` |
| `TypingHintPresenting` | 1:1 (interface) | 7 |
| `AppContextProvider`, `AppLogger`, `AnalyticsEvent`, `PapugaEventLog` | replace by Windows foreground-app info and `Log.Typing` | 0.2 |

### 3.3 Mac bug found while reading (do not port it as a feature)

`PersonalLayoutModel` counts a `manualSwitch` entry only when `verificationSucceeded == true` (`Engine/PersonalLayoutModel.swift`), but nothing in PapugaKit sets it: `TypingEngine.finishLayoutConversion` records `manualSwitch` with `nil`, and `ManualReplacementSnapshot.capture` is never called. So on the Mac the personal model never learns from Convert. Port the model and its tests 1:1 (the tests set the flag), and keep the Windows Convert behaviour identical (flag `nil`) until Roman decides (Q78).

---

## 4. Scorers and data files

### 4.1 Language scorer (`NGramScorer`, port 1:1)

Mac `LanguageScorerFactory.make(.appleNL)` returns `NGramScorer`. For `en` and `uk` it is purely local:

- Model per language from the bundled frequency list: word counts; character trigrams over `"^^" + word + "$"` weighted by `log1p(count)`.
- Known word: `min(1, 0.9 + log10(1 + count) / 60)`.
- Unknown word: geometric mean of add-0.1 smoothed trigram probabilities (`(triple + 0.1) / (context + 0.1 × (alphabet + 1))`), then `min(0.4, mean × 2)`. An unseen word never outranks an attested one.
- Text: NFC, lowercase, split on whitespace, trim punctuation per word, average of word scores.
- Languages without a model (ru, pl, de, fr, ...): the Mac falls back to `AppleNLScorer` (NLLanguageRecognizer hypothesis for the expected language). Windows: 4.5.

### 4.2 Data files (embed as resources, keep byte-identical to the Mac)

| File | Size | Entries | Source and licence |
|---|---|---|---|
| `Resources/FrequencyWords/frequency_en.txt` | 504 KB | 36,179 | hermitdave/FrequencyWords 50k list at `525f9b5`, filtered (NOTICE.md). **CC BY-SA 4.0** |
| `Resources/FrequencyWords/frequency_uk.txt` | 533 KB | 27,683 | Same, filtered (Russian-contaminated source cleaned by the macOS dictionary). **CC BY-SA 4.0** |
| `Resources/FrequencyWords/frequency_uk_supplement.txt` | 4 KB | 171 | Hand-made by the project (apostrophe forms, tech seed), counts near the median 16. No upstream licence |
| `Resources/FrequencyWords/NOTICE.md` | 3 KB | | Ship as attribution |
| `Resources/ProtectedLexicon/protected-lexicon-core.json` | 14 KB | 29 entries (schema 1, pack 11, version 10) | Project data |

Format of the lists: `word count` per line, UTF-8. `DictionaryBuilder.loadBundledBase(language:)` merges the supplement into `uk`.

Licence duty (CC BY-SA 4.0): name the source and licence in About → Licences (Windows) and keep the filtered lists available under the same licence (they are in the public repo). Q75.

The lists were filtered by the **macOS** dictionary. Windows keeps them as they are: they are shared data, and re-filtering would make the platforms differ.

### 4.3 SymSpell (port 1:1)

`SymSpell(maxDictionaryEditDistance: 2, prefixLength: 7)`; `DictionaryBuilder.build(base:learned:, maxEditDistance: 2, prefixLength: 7)` per language. Lookup in `HybridSpellChecker.rankedGuesses`: `max 6` suggestions, edit distance ≤ 2, ranked by distance then count; system guesses are merged after them with count from the index (0 if absent). Keys are lowercase with `ʼ` and `’` folded to `'` (`vocabularyKey`). The index can only **promote** a word to correct, never demote one (NOTICE.md and `HybridSpellChecker.mappedSpellingStatus`).

Memory on the Mac is not measured; on Windows measure the two indexes at startup and log the count and MB (Q81 budget: ≤ 150 MB working set for both).

### 4.4 Spelling authority (replaces `NSSpellChecker`)

Mac `HybridSpellChecker` order (port 1:1):

1. Learned overlay (allowlist + rule words; Cyrillic → `uk`, else `en`) → correct.
2. Frequency index → correct.
3. System dictionary, only if it supports the language **and** passes the calibration probe (it must call `жцщфґк` misspelled for uk/ru, `qxzvjk` for others; cached per language). Otherwise `mappedSpellingStatus` = `.unavailable` and `isMisspelled` = true (fail closed).

The macOS dictionary is the authority the corpus was reviewed against. Windows options:

| Option | Runs in Linux CI | uk quality | Note |
|---|---|---|---|
| A. Bundled Hunspell `en_US` + `uk_UA` through a managed Hunspell (WeCantSpell.Hunspell) | yes | dict_uk (LibreOffice `uk_UA`) has full inflection and apostrophe forms [unverified: size ~4-6 MB `.dic`, licence of dict_uk and of WeCantSpell.Hunspell to confirm] | Deterministic: the corpus result is the same on every PC |
| B. Windows Spell Checking API (`ISpellCheckerFactory`, `ISpellChecker::Check`) | no (Windows only) | Depends on installed language features; `IsSupported("uk-UA")` [unverified on a clean Windows 11 en-US install] | Corpus result differs per PC |
| C. Frequency lists only | yes | Fails apostrophe and rare inflected forms (NOTICE.md explains why the lists cannot be the authority) | Not acceptable |

Proposed default (Q72): **A** for `en` and `uk` (the corpus languages), behind `SpellCheckingClient`. **B** for any third layout language (`ru`, `pl`, `de`, ...) when `IsSupported` and the calibration probe pass; otherwise `.unavailable` (no automatic fix into that language, as on a Mac without the dictionary). Dictionary versions are pinned and their hashes recorded in `NOTICE.md`.

Risk: Hunspell accepts or rejects some words the macOS dictionary does not. The corpus diff (1.3) shows it. A diff is fixed by data (supplement entries, a Windows-side known-word list in `shared/papuga/`), never by changing expected results (Mac README rule).

### 4.5 Third-language scorer (replaces `AppleNLScorer` fallback)

Used only when a layout language has no n-gram model. Proposed default (Q73): score 0 for such languages in P8 (the evaluator then needs a dictionary-verified target, rule 15 in 5.1, so fixes into those languages still work when the spell checker verifies the word). Option for later: Windows ELS language detection (`MappingRecognizeText` with `ELS_GUID_LANGUAGE_DETECTION`) [unverified quality on single words].

---

## 5. Decision rules (port 1:1; values for the Windows tests)

### 5.1 `AutoFixWordEvaluator.evaluate` in order

Configuration defaults: `minimumLength` 2, `threshold` 0.35, `candidateSeparation` 0.15, typo guard on, typo guard min length 4, max edit distance 1.

1. Protected-lexicon match that protects the source → keep (`mixedLanguageIntentional`).
2. `shouldSkipWord`: email, URL, domain-like, leading `#` or `$`, any digit → keep. Shorter than `minimumLength` → `.shortWord`.
3. No target layout → keep (`noTargetLayout`). No source map or language → keep (`missingMaps`).
4. `scoreOriginal = scorer.score(word, sourceLanguage)`.
5. Per target layout: strip matching outer wrappers `() [] {} "" «» “”` while the inner text is longer than 2; map through the keyboard; check full and core forms with the spell checker; `LayoutInterpretationPolicy.select` picks a plan. An ambiguous trailing key resolves when the token has a leading edge or the full form's log frequency beats the core's by ≥ log10(4) (fourfold). Candidate score = `min(1, score + PersonalLayoutModel.boost)`.
6. Selection: ranked by margin, score, then input order; ambiguous when the top two both clear the threshold within 0.15. A unique learned context preference wins. No best → keep (`identicalCandidate`).
7. Too short → `.shortWord`.
8. Source is a lexical word and not misspelled → `.sourceWord` (keep). Exception: unattested English abbreviation — 2-4 lowercase letters, no `aeiou`, not explicitly known, target log frequency ≥ 3 (≥ 999 occurrences), cross-script.
9. Ambiguous interpretation → `.suggestLayout`.
10. Target spelling gate: `.correct` passes; `.unavailable` with a word-like candidate → proposal; otherwise suppressed, then try in turn: compound spelling (first of top 3 guesses) → `.suggestCompound`; `NarrowTypoCorrector` → `.fixSpelling`; undictionaried layout slip (source ≥ 4, cross-script, word-like candidate, `scoreOriginal ≤ 0.03`, `scoreCandidate ≥ 3 × original + 0.01` or non-word-like source) → `.replace`; else keep (`belowThreshold`).
11. `verifiedLayoutWord`: target `.correct`, ≥ 2 characters, word-like, and cross-script or (source misspelled and the map round-trips).
12. Typo guard (no verified word, or `scoreOriginal ≥ 0.5`): word ≥ 4, right script, cross-script, misspelled, one of the top 8 guesses within distance 1 → `.suggestSpelling`.
13. `ProtectedLexiconPredictionScorer` adjusts score and threshold (`defaultCandidateBoost` 0.24, `defaultBoostedThreshold` 0.12).
14. `AutoFixMixedLanguagePolicy` may return skip-as-intentional → keep.
15. Require `verifiedLayoutWord` or `scoreCandidate − scoreOriginal ≥ threshold`; else `.uncertain`.
16. `isPlausibleAutomaticTarget`: explicitly known, or > 2 letters and word-like; else `.uncertain`.
17. `.replace`, or `.suggestLayout` if the selection was ambiguous.

`WordPlausibility`: vowels `aeiouyAEIOUY` + Cyrillic `аеєиіїоуюяёэы` (both cases); internal connectors `'`, `’`, `ʼ`, `-`.

### 5.2 Sensitivity presets (`AutoFixSensitivityPreset`, Mistyping "How often to fix")

| Preset | minWordLength | threshold | proposalWindow | typo guard min length | typo max distance |
|---|---|---|---|---|---|
| careful (Обережно) | 4 | 0.45 | 0.14 | 3 | 1 |
| **balanced** (default) | 2 | 0.35 | 0.22 | 4 | 1 |
| moreHints | 2 | 0.50 | 0.35 | 4 | 1 |

`moreHints` has the highest threshold and the widest window on purpose (fewer silent fixes, more proposals). Do not "fix" it.

### 5.3 Proposals

- Near threshold: `0 < margin < threshold` and `threshold − margin ≤ proposalWindow`.
- Single-token layout mistake: both ≥ 3 characters, score ≥ 0.64, cross-script, candidate in one script.
- Phrase layout mistake: ≥ 3 words, score ≥ 0.70, ≥ 2 common English words, one word ≥ 5 characters.
- Phrase suppression: EN→uk/ru run of ≥ 3 words where every word is known.
- Compound proposals use a fixed `scoreCandidate` 0.74.
- Accepting a single-word `.detected` proposal creates a custom rule.

### 5.4 Runs (layout incidents) and timers

- Word boundary: Space, Enter, Tab only (by key, not by character). Punctuation is not a boundary.
- A run holds ≤ 30 words, ≤ 300 UTF-16 units (`LayoutIncidentTracker.defaultMaxWords`, `defaultMaxUTF16Length`).
- `.replace` with a dictionary-verified word, or raw candidate score ≥ 0.995, applies at once (bypasses grace).
- Otherwise one strong word waits `singleWordGrace`; printable input before the deadline folds it into a run.
- A run is judged after `commitPause` with no typing, or at once on Enter/Tab, a sentence end (`. ! ?`), the 30-word cap, or a contradicting real word. Then the whole phrase is re-scored: replace, proposal (panel if the run ended idle, chip if mid-flow) or discard.

Cadence (`TypingCadenceTracker`): EMA of key gaps, smoothing 0.1; gaps ≥ 2.0 s ignored; gaps clamped 0.04-0.8 s; default 0.18 s; seeded from the typing test as `60 / (WPM × 5)`; saved on stop to `typing.cadenceAverageGap`.

| Deadline | Formula | Clamp | Fallback |
|---|---|---|---|
| `commitPause` | gap × 4 | 0.45-1.5 s | 0.6 s (`incidentIdleDelay`) |
| `singleWordGrace` | gap × 2 | 0.2-0.6 s | 0.3 s |
| `proposalDuration` | gap × 25 | 4-8 s | |
| `chipTimeToLive` | gap × 60 | 8-15 s | |

### 5.5 Layout switch after a fix

`autoFixLayoutSwitchPolicy`: `alwaysSwitchToReplacementLayout` when `typing.switchLayoutAfterFix` is on (default), else `keepCurrentLayout`. (`adaptive` exists in the core: a phrase always switches, a rule never, a single word after 2 fixes in the same direction; not exposed.) "Switch without replacing" is used when the write failed, the target could not be verified, or the editing guard blocked the fix.

Win: `KeyboardLayouts.Request(id)` (`WM_INPUTLANGCHANGEREQUEST` to the foreground window), then read `GetKeyboardLayout` of the foreground thread after 150 ms, retry once (spec 02 §1.C). Windows keeps the layout per thread (00-plan risk): always target the foreground window's thread, never `ActivateKeyboardLayout` on Diduny's own thread.

---

## 6. Input side on Windows

### 6.1 Key text

Each `TypingKeyEvent` becomes text on the worker through `KeyboardLayoutMap` of its HKL: scan code + Shift + AltGr (+ Caps Lock for letters) → output; dead key + next key → composition. Control characters are dropped except Tab, LF, CR (Mac `AutoFixKeyEventText`, ≤ 8 UTF-16 units). Ctrl or Win held → not printable (Mac: Cmd held → full reset; Windows: Ctrl or Win held → full reset, AltGr's synthetic Left Ctrl 0x21D excluded).

### 6.2 Resets (port of `processEvent`)

- Arrows, Esc, Home, End, PgUp, PgDn → full reset + editing-guard note.
- Backspace with an empty buffer → editing guard (suppress the next token). Backspace also clears `lastFix` (8).
- Ctrl/Win chords → full reset.
- Mouse button down (6.5) not over a hint → drop the chip, full reset, suppress the next word if the conservative editing guard is on.
- Foreground window change (`ForegroundAppWatcher`, existing) → full reset [Win rule; the Mac checks the pid at the boundary].
- A key while a proposal shows: printable without Ctrl → outcome `typedOver` (becomes a chip); else `dismissed`. Recovery hints clear.

### 6.3 Proposal gate (hook thread)

While a proposal panel shows (`TypingProposalKeyGate.arm`), the hook swallows Enter (0x1C), numpad Enter (0xE01C) and Esc (0x01) when no Ctrl, Alt or Win is held, and posts them to the worker (accept / dismiss). Spec 01 says Esc is "observed, never swallowed": this is the one exception, only while the proposal shows, and Esc ×3 cancel counting still sees the press (Q76).

### 6.4 Synthetic input

Every `SendInput` from the typing engine carries `dwExtraInfo = SyntheticMarker.Value`. The hook ignores injected events with that marker for typing (as `KeyboardGestureEngine` already does for gestures).

### 6.5 Mouse

The Mac tap sees mouse-down. Win: a `WH_MOUSE_LL` hook on the same hook thread, button-down only, same budget, enqueues `MouseDown(point)`. Installed only while the typing engine runs.

### 6.6 Focused field (`FocusedField`, UIA on the worker)

- **Password**: UIA `IsPasswordProperty` of the focused element; for Win32 edits also `ES_PASSWORD` in `GWL_STYLE` of the focus window (`GetGUIThreadInfo.hwndFocus`). Checked before the first character is buffered and again at the boundary (Mac does both). Password → reset, never buffer, never learn.
- **Private for learning** (`focusedFieldIsPrivate`): password, or the focused element exposes no readable value/text.
- **Session signature** at the first key: process id, image name, window handle, UIA `ControlType`, `AutomationId`. At the boundary it must be the same; otherwise skip (Mac: same bundle, pid, role, subrole, identifier).
- **Readback**: UIA `TextPattern` (or `TextPattern2.GetCaretRange`): the text before the caret must end with `source + boundary`. This is the "verified anchor". Without `TextPattern`, `ValuePattern.Value` ending with `source + boundary` also counts when the caret is at the end [Win rule].
- UIA calls have a 50 ms budget each (`IUIAutomation6` connection timeout); a timeout counts as "no readback".

### 6.7 Writing the replacement (`TextWriter`, replaces the AX write)

Mac order: AX write, Unicode-event fallback, blind keyboard fallback. Windows has no general "set selected text" through UIA (`ValuePattern.SetValue` replaces the whole field and breaks undo), so:

1. **Verified path** (anchor read back in 6.6): `SendInput` Backspace × (grapheme count of source + boundary), then one `KEYEVENTF_UNICODE` sequence of `replacement + boundary`. Read back (UIA) up to 10 times, 5 ms apart; must end with `replacement + boundary`. Offers undo.
2. **Blind path** (no readable text): only for a Space boundary and a source ≤ 48 characters (`maxUnverifiedDeleteCharacters`). Same keys, no readback, **no undo offered** (Mac rule).
3. Otherwise: switch layout without replacing (5.5) or keep.

Surrogate pairs: one `KEYEVENTF_UNICODE` down/up per UTF-16 unit. Enter as a boundary is re-sent as `VK_RETURN`, Tab as `VK_TAB`, not as Unicode.

**Keys typed during the write** (the Mac continuation race; `continuous` cases): while a write is in flight (≤ 50 ms typical), the hook swallows user key-downs/ups and queues them; after the write and the layout switch the worker re-sends them by scan code (`KEYEVENTF_SCANCODE`, with the marker cleared to a second marker value so the engine still processes them as user text). They then type in the new layout, which is what the `continuous` cases expect (`ghbdsn cdsnt ` → `привіт світе `). Cap: 64 queued events or 300 ms, then the gate opens and the queue flushes [Win design; Q77].

### 6.8 IME and Windows text suggestions

- When the foreground thread has an open IME composition (TSF/IMM: `ImmGetOpenStatus` on `ImmGetContext(hwndFocus)` [unverified across TSF-only apps]) or the layout is an IME (`HKL` high word `0xE0xx`) → the engine stays idle for that window.
- Windows "hardware keyboard text suggestions" can accept a suggestion on Space; then the buffer no longer matches. The readback (6.6) catches it; the blind path may not. Document as a known limit; the Mistyping page shows nothing about it.

### 6.9 Elevated windows (UIPI)

`SendInput` and UIA do not reach a window of higher integrity. When the foreground process is elevated (`OpenProcessToken` + `TokenElevation`, cached per pid) and Diduny is not: the engine is off for that window, `AutoFixAppPolicy` = disabled with reason `elevated`. The Mistyping page shows the line "Fixes are off in apps run as administrator." / «У програмах, запущених від імені адміністратора, виправлення вимкнено.» [Win text, new].

---

## 7. Hint panel (typing-hint-panel)

Mac: `Features/TypingHints/TypingHintPresenter.swift`, `TypingHintPanel.swift`, `TypingHintViews.swift`; protocol `Engine/TypingHintPresenting.swift`. Screenshots: `typing.hint.1` (fix toast with undo), `typing.hint.2` (receipt), `typing.hint.3` (proposal, `ghbdsn` → `привіт`), `typing.hint.4` (proposal, spelling). Recovery and chip rows have no screenshot (INDEX gap).

Win: extend `Diduny.Win/Hints/HintWindow.cs` into three no-activate, topmost, tool windows (`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST`): **toast** (undo, receipt, swapped, recovery share it), **chip**, **proposal**. They never take focus. Click-through (`WS_EX_TRANSPARENT`) for the receipt and swapped hints.

### 7.1 Kinds and timings

| Kind | Content | Time on screen |
|---|---|---|
| undo | logo hint: "Oops, fixed" for 0.6 s, then "Undo fix"; clickable | 2.5 s |
| receipt | fix that cannot be undone (blind path), or "Swapped" | 1.2 s |
| recovery | "Bring back the hint" or "Apply again" | 10 s |
| chip | `original → candidate`, draining bar, ✕ | `chipTimeToLive` (8-15 s) |
| proposal | title, Esc, `src → target` pills, "Never …" link, Enter button | `proposalDuration` (4-8 s) |

Motion: fade-out 0.15 s; logo hints fade in at once (0.01 s) and their words land after 0.2 s; other hints use the `m6PopupOpen` token (spec 06) or the reduced fade with "reduce motion".

### 7.2 Position

- Undo and swapped: right of the text end at the caret (`SelectionAnchor`/caret rect from UIA, then `GetGUIThreadInfo`); no caret → the pointer.
- Others: at the pointer (`GetCursorPos`): x + 14, y below by 6 (8 for the proposal); clamped to the monitor work area with an 8 px margin (per-monitor DPI).
- Widths: undo/swapped/recovery ≤ 320 (+ logo margin); chip 170-360; proposal 260-560.

### 7.3 Behaviour

- The undo and swapped hints are off when `typing.undoHintEnabled` is off.
- Clicking undo hides the toast, then undoes (8).
- A mouse-down over any hint is not "the user moved on" (`isMouseOverToast/Chip/Proposal`).
- Proposal keys (6.3): Enter accepts, Esc dismisses; ignored with Ctrl, Alt or Win held. Outcomes: accepted, dismissed, typedOver, timedOut, neverReplace. "Never replace/fix" adds the word to `typing.neverFixWords`.
- One chip slot: the newest replaces the previous. Clicking a chip applies the deferred fix only if its anchor reads back (6.6); otherwise the chip closes.
- Dismissed or timed-out proposal → 10 s "Bring back the hint" recovery. After undo → 10 s "Apply again".

### 7.4 Strings (EN / UK, Mac `Localizable.strings`)

| EN | UK |
|---|---|
| Oops, fixed | Ой, виправив |
| Undo fix | Скасувати заміну |
| Swapped | Поміняв |
| Bring back the hint | Повернути підказку |
| Apply again | Застосувати знову |
| Possible replacement | Можлива заміна |
| Possible fix | Можливе виправлення |
| Never replace “%@” | Ніколи не замінювати “%@” |
| Never fix “%@” | Ніколи не виправляти “%@” |
| Replace and create a rule. Enter | Замінити й створити правило. Enter |
| Fix this case. Enter | Виправити поточний випадок. Enter |
| Possible replacement of %1$@ with %2$@ | Можлива заміна %1$@ на %2$@ |
| Apply the deferred fix | Застосувати відкладену підказку |
| Close the hint | Закрити підказку |
| Close the hint. You can bring it back within 10 seconds. Esc | (no UK string found [unverified]; proposed: «Закрити підказку. Її можна повернути протягом 10 секунд. Esc») |
| Never suggest this replacement again | Більше не пропонувати цю заміну |
| Replace | Замінити |
| Layout not switched (P2, spec 02) | (P2 string) |

---

## 8. Undo (typing-undo-hint)

Mac: `AutoFixController.undoLastFix` (`:452-506`), `undoFromToast` (`:444-450`), hotkey `undoLayoutFix` (`Core/Services/HotkeyService.swift:21-22`).

- Shortcut: `undoLayoutFix`, **no default** (Mac and Windows, `shared/shortcuts.json`). The user records one on the Mistyping page. `undoLayoutFixHotkeyEnabled` (on when unset), `undoLayoutFixPressCount` (default 1). Registered only while the engine runs.
- The shortcut key passes through to the app, as on the Mac (it is let through so `lastFix` survives until key-up). The controller ignores it as typing input.
- `lastFix` has no time limit. Cleared by: mouse-down, Ctrl/Win chord, reset keys, Backspace, external edit (Diduny's own paste: `noteExternalEdit`), a pause that ends the run, foreground change (Win rule 6.2). The undo toast is offered only when the fix has a verified anchor (6.7 path 1).
- Undo action: rewrite the fixed range back to `original + boundary`. Win: only when the anchor reads back (the text before the caret ends with `replacement + boundary`, plus any characters typed since, which are re-typed after), else do nothing and log `undo_skipped_anchor`. Then switch back to the source layout if the fix switched it, reverse the stats (12.1), record an `autoFixUndone` history entry, show "Apply again" for 10 s.
- Backspace is **not** undo. Two Backspaces with an empty buffer within 6 s of a fix log `auto_fix_retyped_after_fix` (a count only).

---

## 9. Excluded apps and app policy (typing-excluded-apps)

Mac: `typing.disabledApps` (bundle ids, in the order added; **empty by default**) → `autoFixBlocklist`. `AutoFixAppPolicy` (`autoMutate` default, `suggestOnly`, `manualOnly`, `disabled`; nil/empty bundle → `suggestOnly`; overrides `autoFixAppPolicyOverrides`). There is **no** built-in deny list on the Mac and no terminal-specific rule. (Spec 09 says "keep an app deny list, as on the Mac": the Mac list is empty.)

Win:

- App id = process image file name, lowercase (`code.exe`, `telegram.exe`); the display name from the file's `FileDescription`, else the file name. Storage `typing.disabledApps` (array of image names).
- Built-in policy table (Windows only, not user-visible, in `Core/Typing/Papuga/WindowsAppPolicy.cs`), proposed default (Q74):
  - `disabled`: `mstsc.exe`, `msrdc.exe`, `vmconnect.exe` (remote and VM consoles: keys go to another machine), `keepass.exe`, `keepassxc.exe`, `1password.exe`, `bitwarden.exe` (password managers, same names as spec 10 Q26), any elevated window (6.9), Diduny itself.
  - `suggestOnly`: `windowsterminal.exe`, `conhost.exe`, `openconsole.exe`, `wezterm-gui.exe`, `alacritty.exe` (no readback; a wrong blind fix runs a command).
  - Everything else: `autoMutate`.
- Blocklist decisions are never written to decision history (Mac rule).

UI: row "Apps where fixes are off" with "Change"; caption "Fixes work in every app." when empty, else names joined with ", ". Dialog: title "Apps where fixes are off", subtitle "Diduny does not change what you type in these apps", search field, groups "Fixes are off in" and "Other apps"; a tick toggles and saves at once. List = processes with a visible top-level window, then chosen apps not running.

| EN | UK |
|---|---|
| Apps where fixes are off | Програми, де виправлення вимкнено |
| Fixes work in every app. | Виправлення працюють у всіх програмах. |
| Diduny does not change what you type in these apps | У цих програмах Diduny не змінює те, що ви набираєте |
| Fixes are off in | Виправлення вимкнено в |
| Other apps | Інші програми |
| Change | Змінити |

---

## 10. Convert takes over (typing-convert-selection)

P2 Convert (spec 02 §1.C, `ConvertSelectionFlow`) stays: gesture, clipboard round trip (10 × 40 ms poll, 500 ms restore), source detection, target = next layout, layout request and check. P8 adds, as Mac `TypingEngine.finishLayoutConversion` and `TypingEngineHost.convertSelection`:

- Record a `manualSwitch` history entry (original, converted, source and target layout, app; `verificationSucceeded` = null, see 3.3).
- `recordReplacement(original)` → daily stats count the swap as a fix (12.1).
- `noteExternalEdit()` → the engine resets its buffer.
- `VocabularyStore.observeManualSwitch` (11.2).
- The "Swapped" hint follows `typing.undoHintEnabled`.
- Mac runs Convert only while the engine runs (`reconcile`: listens when `running && convertEnabled`). Win keeps P2's rule that Convert works with the engine off (DECISIONS parity table: "In P8 the Papuga engine takes over the same gesture") — Q82.
- Settings: `typing.convertEnabled` (on), `typing.convertPressCount` (2; 2-3) exist. Mac `typing.convertPair` (⌥⇧ / ⌘⇧ / ⌃⇧): Windows has only Ctrl+Shift (DECISIONS v4); the "Keys to convert" menu is not shown.

---

## 11. Learning and vocabulary decisions

### 11.1 What the engine learns

- `typing.neverFixWords` and the speech Vocabulary terms (spec 10 §6) form the allowlist (de-duplicated ignoring case). Allowlist + rule words are the learned-known overlay (4.4); Cyrillic → `uk`, else `en`. The checker is rebuilt when they change (Mac builds once at init; Win rebuilds on the worker when the settings change).
- `PersonalLayoutModel`: newest 2000 history entries of kind `manualSwitch` or `autoFixUndone`; +2 per episode; same app within 60 s de-duplicated; undo cancels earlier evidence; boost 0 below count 3, else `min(0.12, 0.02 × count + 0.03 if context count ≥ 3)`; context preference at count ≥ 6. In memory, rebuilt from history.

### 11.2 Vocabulary learning (Mac `Core/Vocabulary/VocabularyStore.swift`, `VocabularyLearning.swift`)

- On when `typing.learnVocabulary` (default on). Nothing is learned from a private field (6.6). Turning it off deletes the typed-word counters.
- Thresholds: strongCount 3, strongDays 2, autoAddCeiling 250, evidence max age 30 days, max 2000 tokens. Words go to `speechVocabularyTerms` (limit 300, spec 10 §6) or to "Waiting for you".
- Three manual Convert switches of the same token → a pending replacement "Replace “%@” with “%@” as you type".
- Files `vocabulary_extras.json`, `vocabulary_evidence.json` (app data folder).

### 11.3 Vocabulary page: Decisions tab and Replacements (vocabulary-decisions)

Mac: `Features/Settings/Vocabulary/VocabularyDecisionsView.swift`, `VocabularyDecisionsModel.swift`. Screenshot: `settings.vocabulary` (Words tab only).

- Tabs "Words" (Слів) and "Decisions" (Рішення), plus a "Typing settings" button.
- Source: `TypingDecisionLog.load(<app data>\Typing)`, read from disk (works with the engine off).
- Filters: period Today / Week / **Month** (default) / All time; search on original or converted; kind All / Hints / Replacements / Undone.
- Summary cards: Signals (Сигнали) = total, Replaced (Замінено) %, Hints (Підказки) %, Undone by you (Скасовано вами).
- Rows (≤ 200): `original → converted`; "App, time" (date when not today); kind chip Undone / Hint / Rule / Spelling fix / Layout fix; confidence %.
- Row actions: "Make a rule" (Створити правило; hidden for undone, rule-made, or when a rule for that source exists; inserts at index 0 of `typing.customReplaceRules`); "Never fix" (Ніколи не виправляти; adds to `typing.neverFixWords`).
- Footer: "Obvious checks, like a word that is already right, are counted without saving any text."
- "Decisions log": "Keep the log for" 1 week / 1 month / 3 months / Forever (`typing.historyRetention`, default 1 month); "Clear decisions" → "Clear" → inline "Clear everything" / "Keep". Clear deletes the three history files.
- Empty: "No decisions yet." (Рішень ще немає.)
- Replacements group on the Words tab: `typing.customReplaceRules` as "source → target", caption "Typing" (Набір тексту), trash button; empty "No replacements." (Замін немає.); hint "A replacement changes your text as you type or dictate. It is never added without your click."

---

## 12. Stats and Overview

### 12.1 Daily stats (typing-stats-speed)

Mac `Core/Typing/TypingDailyStats.swift`:

- File `typing_stats_daily.json` in the app data folder (spec 08 lists it under `Typing\`): `[{day: "yyyy-MM-dd" local, fixCount, wordCount}]`. Counts only, never text.
- `recordFix(text)`: +1 fix, + `wordCount(text)` (whitespace-separated parts, at least 1). Called for each automatic fix, accepted proposal and Convert.
- `reverseFix(text)` (undo): subtracts the same, floored at 0; creates no row.
- Seconds saved by layout fixes: `fixes × 2.0 + words × 60 / max(WPM, 1)`; WPM = `typingSpeedWordsPerMinute` (default 40, clamped 10-160, rounded).

### 12.2 Typing speed setting

`typingSpeedWordsPerMinute` (spec 08 §9) with the "Typing test" button on the Mistyping page. Caption: "Used to count the time saved in Overview." / «За нею рахується заощаджений час в Огляді.»

### 12.3 Overview (overview-stats)

Mac `Features/Overview/OverviewView.swift`. Screenshot `settings.overview`. If P7 ships Overview, P8 adds only the layout-fix parts (marked **P8**). If not, P8 ships the page (Q80).

- Period picker Week / Month / Year (Тиждень / Місяць / Рік): Week = last 7 days; Month = from the 1st of the month; Year = last 365 days. Previous period = same length before (Month = previous calendar month).
- Hero: "TIME SAVED · THIS %@" (ЗАОЩАДЖЕНИЙ ЧАС · %@), value `%.1f` hrs (год). Total = dictation saved + **P8** layout-fix seconds. Dictation saved = max(words of non-file recordings / WPM × 60 − their duration, 0) + duration of file transcriptions with a readable transcript (`Models/Recording.swift:555-562`).
- Description: total 0 → "Based on %@ WPM typing baseline"; **P8** layout fixes > 0 → "Dictation and %@ of layout fixes. Based on %@ WPM typing baseline"; else "%@ typing · %@ media". Durations "≈ %lld min", or "≈ %.1f hrs" from 60 min.
- Trend: `round((cur − prev) / prev × 100)` "% vs …"; hidden when prev = 0.
- Cards: Recordings (count), Words transcribed (`%.1fk` from 1000), **P8 Layout fixes** (sum of `fixCount`), Typing speed WPM, Streak ("%lld-day streak", "%lld days to milestone" = 14 − streak, or "Start today").
- Chart: "Time saved this week/month/year", "minutes per day" (Year: 12 monthly bars, "minutes per month"); bar = (dictation saved + **P8** layout-fix seconds) / 60; dashed "avg %dm" over non-empty, non-future bars.
- Pending card when vocabulary has pending items: "1 suggestion waits for your decision" / "%lld suggestions wait for your decision", "Found while you typed and dictated.", "Open Vocabulary".

Exit check "Overview numbers match Recordings": Recordings count and words transcribed equal the Recordings list for the same period (same filter: non-deleted rows; file transcriptions counted as Mac does).

| EN | UK |
|---|---|
| Layout fixes | Виправлення розкладки |
| Dictation and %@ of layout fixes. Based on %@ WPM typing baseline | Диктовка і %@ виправлень розкладки. Розраховано для швидкості друку %@ слів/хв |
| Based on %@ WPM typing baseline | За базової швидкості друку %@ слів/хв |
| %@ typing · %@ media | %@ друку · %@ медіа |
| Time saved this week / month / year | Заощаджений час за тиждень / місяць / рік |
| minutes per day / minutes per month | хвилин на день / хвилин на місяць |
| Recordings / Words transcribed / Typing speed WPM | Записи / Транскрибовано слів / Швидкість друку, слів/хв |
| %lld-day streak / %lld days to milestone / Start today | Днів поспіль: %lld / Днів до цілі: %lld / Почніть сьогодні |
| avg %dm | у середньому %d хв |
| 1 suggestion waits for your decision / %lld suggestions wait for your decision | 1 пропозиція чекає на ваше рішення / Пропозицій, що чекають на ваше рішення: %lld |
| Found while you typed and dictated. | Знайдено, поки ви друкували й диктували. |

---

## 13. Typing test (typing-test)

Mac `Features/TypingTest/TypingTestView.swift`, formulas `Core/Models/TypingSpeedMeasurement.swift`, engine `PapugaKit/Core/TypingSpeedTestEngine.swift` (4 tests). Screenshot `settings.typing-test` (sub-page of Mistyping).

- EN/UK segmented picker; switching resets. Timer starts on the first character, stops on an exact match; clearing resets.
- Reference coloured per character: correct green, wrong red, next highlighted. Past the end: "Extra input: %@".
- "Save Baseline" (Mac ⌘↩ → [Win text] Ctrl+Enter) enabled only on an exact match and net WPM ≥ 5; saves `sanitized(netWPM)` to `typingSpeedWordsPerMinute`.
- Formulas: minutes = max(elapsed, 1 s) / 60; gross = (typed chars / 5) / minutes; accuracy = min(current, process); current = correct-position chars / typed chars; process = (insertions − wrong insertions) / insertions; net = gross × accuracy; completion = min(typed / target, 1). Counters: Errors (wrong insertions), Edits (removed chars), Fix time (time with any active mistake).
- Texts: EN "Diduny turns spoken ideas into polished text, so notes, messages, and drafts can move faster without breaking the flow of work." UK tab (hard-coded on the Mac): «Дідуня перетворює голос на охайний текст, щоб нотатки, повідомлення та чернетки з'являлися швидше і не ламали робочий ритм.» The UK text contains `'` (U+0027) — on Windows the Ukrainian layout types `'` too (Q70), so no change.
- The typing test text box is Diduny's own window: the engine skips Diduny (9), so the test measures raw typing.

Strings: Typing Speed Test / Перевірка швидкості друку; Saved baseline: %@ WPM / Збережений результат: %@ слів/хв; Net speed / Чиста швидкість; Accuracy / Точність; Elapsed / Минуло; Fix time / Час виправлень; Errors / Помилки; Edits / Виправлення; Reference / Зразок; %@% complete / %@% завершено; Extra input: %@ / Зайві символи: %@; Input / Введення; Saved / Збережено; %lld active / Активних: %lld; Repeat the reference text exactly / Точно повторіть текст зразка; Reset / Скинути; Save Baseline / Зберегти результат; Exact match. Saving uses net WPM, including corrections. / Текст збігається. Зберігається чиста швидкість у словах за хвилину з урахуванням виправлень.; Fix highlighted characters before saving. / Виправте виділені символи перед збереженням.; Accuracy includes mistyped characters even after they are corrected. / Точність враховує помилково введені символи, навіть якщо їх виправлено.; English / Англійська; Ukrainian / Українська.

---

## 14. Mistyping page (settings)

Mac `Features/Settings/Typing/TypingSettingsView.swift`, `TypingSettingsModel.swift`, `TypingShortcutRows.swift`. Screenshot `settings.typing`. Sidebar "Mistyping" (Одруківки); page title "Layout fixes" (Виправлення розкладки); subtitle "Fixes text typed in the wrong keyboard layout." (Виправляє текст, набраний не в тій розкладці). Win: `MainSection.Typing` becomes `Ready`.

| Key (default) | EN | UK |
|---|---|---|
| `typing.enabled` (true) | Fix wrong-layout text as I type | Виправляти текст у не тій розкладці, поки я набираю |
| `typing.sensitivity` (`balanced`) | How often to fix: Careful / Balanced / More hints. Caption: "Careful fixes only clear cases. More hints asks before unclear ones." | Як часто виправляти: Обережно / Збалансовано / Більше підказок |
| `typing.switchLayoutAfterFix` (true) | Switch the keyboard layout after a fix | Перемикати розкладку клавіатури після виправлення |
| `typing.undoHintEnabled` (true, exists from P2) | Show an undo hint at the cursor | Показувати підказку скасування біля курсора |
| `typing.disabledApps` ([]) | Apps where fixes are off (9) | Програми, де виправлення вимкнено |
| `typing.convertEnabled` (true), `typing.convertPressCount` (2) | Switch layout of selected text. Caption [Win text]: "Ctrl+Shift pressed together. 1× is off for them." (Mac: "Two modifier keys pressed together. 1× is off for them.") | Змінити розкладку виділеного |
| `undoLayoutFixHotkeyEnabled` (on), keys none, press count 1 | Undo the last layout fix. Caption: "No keys by default. Click the field and press the keys you want." | Скасувати останнє виправлення розкладки |
| `typing.learnVocabulary` (true) | Add words I keep typing to Vocabulary. Caption: "Only words seen several times. Nothing from password fields. Sent to Diduny Cloud only as hints for cloud dictation." | Додавати до словника слова, які я часто набираю |
| (read only) | Words and names: "%lld of 300" or "%lld of 300, %lld waiting for you", "Open Vocabulary" | |
| `typingSpeedWordsPerMinute` (40) | Typing speed "N WPM", "Typing test" | Швидкість друку, «Перевірка друку» |

Hidden keys: `typing.historyRetention` (`oneMonth`; set on the Decisions tab), `typing.cadenceAverageGap` (0), `typing.neverFixWords` ([]), `typing.customReplaceRules` ([] JSON). Writes to the last three post no change notification (Mac).

Groups: Apps / Shortcuts / Vocabulary / Typing speed (Програми / Клавіатурні скорочення / Словник / Швидкість друку). Sensitivity, layout switch and undo hint rows are disabled while the main switch is off.

Status rows: Mac Accessibility rows are dropped (0.2). Win keeps one: "Diduny could not start watching the keyboard." / «Diduny не зміг почати стежити за клавіатурою.» with "Try again" / «Спробувати ще раз» (hook install failed), and the elevated line of 6.9.

Engine state (`TypingEngineHost.reconcile` port): runs when `typing.enabled`; re-checked on any `typing.*` change and app activation. States: stopped, running, startFailed.

---

## 15. Data and privacy

Files in `%LOCALAPPDATA%\Diduny\Typing\` (spec 08: `Typing\`):

| File | Content | Caps |
|---|---|---|
| `replacement-history.jsonl` | `ReplacementHistoryEntry` (ISO-8601 dates): id, timestamp, kind (manualSwitch, autoFixApplied, autoRuleApplied, autoFixUndone), original/converted (≤ 80 chars + truncated flag), layouts, app, verificationSucceeded | memory 5000; file 50 MB → trim to 25 MB; retention setting |
| `auto-fix-decisions.jsonl` | full decision observations | memory 5000; 50 MB → half; prune every 6 h |
| `auto-fix-decision-aggregates.json` | per-day counts, no text | 3000 entries, 5 MB |
| `typing_stats_daily.json` (app data root on the Mac; Win: `Typing\`) | counts only | none |
| `vocabulary_extras.json`, `vocabulary_evidence.json` | learning (11.2) | 2000 tokens, 30 days |

The history files hold typed words (≤ 80 chars). They never leave the PC; vocabulary terms reach the cloud only as dictation hints (spec 10 §6). Password fields and blocklisted apps write nothing. Logs (`Log.Typing`): counts, dispositions, scores, layout ids, app image names only; no typed text.

---

## 16. Acceptance checks

Run on Windows 11 with en-US + Ukrainian (Enhanced) installed, and once with Ukrainian (standard) `00000422`; then on Windows 10 22H2 (best effort).

Corpus and core:

1. `dotnet test` Core: `CorpusTests` → every `layer=evaluator` case passes that passes in `mac-baseline.json`; `artifacts/papuga-corpus-report.json` diff is empty.
2. `export_papuga_corpus.py --check` → exit 0.
3. Ported test files → C# test counts per Swift file listed in the PR; each dropped test named with the reason (AX/Carbon-only).
4. Convert fixture → all 266 cases give `expectedText`; applying Convert twice returns the selection.

Typing (Notepad, Telegram Desktop, VS Code, Chrome textarea, Word):

5. en-US active, type `ghbdsn ` → `привіт `; that window's layout is Ukrainian; the undo hint shows at the caret for 2.5 s.
6. Click "Undo fix" → `ghbdsn ` back, layout back to en-US, "Apply again" shows for 10 s.
7. Record an undo shortcut, fix a word, press it → restored. With no shortcut recorded → nothing happens on any key.
8. Type `hello `, `API `, `user@example.com `, `teh ` → unchanged.
9. Type `ghbdsn cdsnt ` without pausing → `привіт світе ` (no lost or reordered keys).
10. Password field (a UIA `IsPassword` field in Chrome and a Win32 `ES_PASSWORD` edit) → never changed, no history line written.
11. Add Notepad to "Apps where fixes are off" → `ghbdsn ` stays.
12. Elevated Notepad → unchanged; the Mistyping page shows the administrator line.
13. Windows Terminal → a proposal, never an automatic change.
14. Japanese IME on → engine idle.
15. Ctrl+Shift ×2 on a selection from `convert-selection.json` (10 random cases) → same output as the fixture; the swap appears in Decisions as a manual switch; the "Layout fixes" card goes up by 1.

Performance:

16. 2-hour typing session (scripted `SendInput` at 8 keys/s with mixed corpus words, plus 15 min of real typing) → hook `hook_ms` max < 10 ms, p99 < 1 ms; no hook removal (`LowLevelHooksTimeout`) in the log.
17. Startup → indexes loaded in < 2 s on a 4-core PC; working set increase ≤ 150 MB (Q81).

UI:

18. Hints, Mistyping page, Typing test, Decisions tab, Overview → `parity-reviewer` against `typing.hint.1-4`, `settings.typing`, `settings.typing-test`, `settings.vocabulary`, `settings.overview` at 100%, 125%, 150%, light and dark.
19. Overview → Recordings count and words transcribed equal the Recordings list for the period; Layout fixes equals the sum in `typing_stats_daily.json`.
20. Log → no typed text (grep the log for every corpus word).

---

## 17. Open questions (new, with proposed defaults)

Agents build with the default and mark code `// OPEN-QUESTION Qn`. Add these to `OPEN-QUESTIONS.md` when Roman reviews this spec.

| # | Question | Proposed default | Section |
|---|---|---|---|
| Q70 | Reference Windows Ukrainian layout for the corpus, and the apostrophe: Mac types `ʼ` (U+02BC) on the US `\` key; Windows Ukrainian types `'` on the US `` ` `` key [unverified]. Keep the layout's character or rewrite `'` to `ʼ`? | Ukrainian (Enhanced) `00020422` as the reference, standard `00000422` also tested. Keep the layout's character (`'`); `winExpectedText` uses `'` | 1.2, 13 |
| Q71 | The Mac pass rate is not recorded, and the Convert fixture is derived, not run on a Mac. | Roman runs the Mac corpus test once and commits `shared/papuga/mac-baseline.json`; until then the target is all 272 evaluator cases. Convert cases are accepted as derived | 1.4, 1.5 |
| Q72 | Spelling authority on Windows (replaces the macOS dictionary). | Bundled Hunspell `en_US` + `uk_UA` (managed Hunspell) for en/uk; Windows `ISpellChecker` only for third languages. Confirm the licences of dict_uk and the Hunspell library before shipping | 4.4 |
| Q73 | Scorer for layout languages without an n-gram model (Mac: Apple NL). | Score 0; fixes into those languages need a dictionary-verified word. ELS language detection later if testers ask | 4.5 |
| Q74 | Windows built-in app policy (the Mac has none). | The table in 9: remote/VM consoles, password managers, elevated windows and Diduny `disabled`; terminals `suggestOnly`; not user-visible | 9 |
| Q75 | CC BY-SA 4.0 attribution for the frequency lists. | About → Licences lists FrequencyWords (source, licence, "filtered") and the Hunspell dictionaries | 4.2 |
| Q76 | The proposal gate swallows Esc while a proposal shows; spec 01 says Esc is never swallowed. | Allow this one exception; Esc ×3 cancel still counts the press | 6.3 |
| Q77 | Keys typed while a replacement is written: swallow, queue and re-send by scan code after the layout switch. | Yes, cap 64 events / 300 ms; the `continuous` cases are the check | 6.7 |
| Q78 | Mac bug: the personal model never learns from Convert (`verificationSucceeded` never set). | Port as is (no learning from Convert); fix on both platforms in a separate PR if Roman wants it | 3.3 |
| Q79 | `PapugaEventLog` (`events.jsonl`) has no reader in Diduny. | Do not port; counts go to `Log.Typing` | 0.2 |
| Q80 | Overview is P7 in spec 09 but an exit check of P8. | If P7 has not shipped Overview when P8 starts, P8 ships the whole page (12.3) | 12.3 |
| Q81 | Memory and startup budget for the two SymSpell indexes and Hunspell. | ≤ 150 MB extra working set, ≤ 2 s load off the UI thread; measure in the PR | 4.3, 16 |
| Q82 | On the Mac, Convert works only while the typing engine runs; on Windows P2 made it standalone. | Keep it standalone (works with fixes off); when the engine runs, it also records history and stats | 10 |

---

## 18. Work split for parallel agents

Five streams start from the same base commit (this branch after this spec), each in its own worktree and PR. Agents (`windows/.claude/agents/`): `core-port`, `windows-native-input`, `winui-dev`, `parity-reviewer`.

### 18.1 Shared files: touch minimally

| File | Rule |
|---|---|
| `Strings/en-US/Resources.resw`, `Strings/uk-UA/Resources.resw` | Keys only, with the stream prefix (`Typing_`, `Hint_`, `Vocab_`, `Overview_`, `TypingTest_`); keep both sides on conflict; `LocalizationParityTests` pass |
| `SettingsStore.Typing.cs` | Owned by S2; others read through it |
| `Native/Input/KeyboardHook.cs` | Owned by S3; one call to `TypingKeySource.OnKey` and the `Stopwatch` histogram; no other edits |
| `Services/AppHost.cs` | Each stream adds its wiring in one block marked `// P8 <stream>` |
| `Diduny.Win.Native/NativeMethods.txt` | Append lines; union on conflict |
| `Main/MainSection.cs` | S4 changes Typing and Overview rows; nobody else |
| `Core/Typing/Papuga/Ports.cs` | Written by S2 in its first commit (interfaces `IFocusedField`, `ITextWriter`, `ILayouts`, `IHintPresenter`, `IClock`, `ITypingHostCalls`); others only implement them |

### 18.2 S1: Corpus, data and spelling (`core-port`)

Owns: `shared/papuga/`, `docs/windows-handoff/tools/export_papuga_corpus.py`, `Core/Typing/Papuga/Data/`, `Core/Typing/Papuga/Spelling/` (SymSpell, DictionaryBuilder, HybridSpellChecker, Hunspell client), `NGramScorer`, `windows/tools/layout-dump/`, CI step for `--check`. Sections 1, 4.

```
Layout dump tool (ToUnicodeEx, all scan codes × 4 shift states, dead keys) → verify: shared/papuga/layouts/00000409.json, 00020422.json, 00000422.json committed; FakeLayouts letters agree with them
Port SymSpell + DictionaryBuilder + their tests → verify: SymSpellTests 7 pass; uk index has 27,683 + 171 words
Port NGramScorer + LanguageScorerTests → verify: scores equal the Swift formulas on 20 sample words (table in the PR)
Hunspell client + pinned en_US/uk_UA + licence notes → verify: "привіт", "п'ять", "сімʼя" correct; "жцщфґк", "qxzvjk" misspelled (calibration)
Port HybridSpellChecker + HybridDictionaryTests → verify: ported tests pass; index-only-promotes test passes
CI: export_papuga_corpus.py --check → verify: a hand edit of shared/papuga/corpus.json fails CI
```

Depends on: nothing. Publish the layout dump (step 1) first; S2 needs it.

### 18.3 S2: Decision core and controller (`core-port`)

Owns: `Core/Typing/Papuga/` except `Data/` and `Spelling/`, `Ports.cs`, `SettingsStore.Typing.cs`, `tests/Diduny.Win.Core.Tests/Typing/Papuga/`. Sections 3, 5, 8 (logic), 10 (engine side), 11.1, 12.1.

```
Ports.cs + TypingSettings + presets → verify: TypingSettingsTests 3 + AutoFixSensitivityPresetTests 4 pass
Port BufferedToken, WordPlausibility, ProtectedLexicon(+Prediction), MixedLanguagePolicy, NarrowTypoCorrector (scan-code rows), CandidateGenerator, Decision, Proposal, PhraseLayoutPolicy → verify: their Swift test counts (12, 8, 6, 6, 3, 7, 36, 11, 7) pass
Port AutoFixWordEvaluator with LayoutInfo over S1 maps and S1 spell checker → verify: CorpusTests: 272 evaluator cases; report diff empty vs baseline (Q71)
Port LayoutIncidentTracker, TypingCadenceTracker, EditingGuard, ManualCorrectionTracker → verify: LayoutIncidentTracker 19 + LayoutIncidentContradiction 5, TypingCadenceTracker 6, AutoFixEditingGuard 9, ManualCorrectionTracker 5 tests pass
Port TypingController (AutoFixController logic) over the ports + seam tests → verify: AutoFixControllerSeamTests 8 + UndoShortcut 7 + DecisionObservation 15 pass with fakes
History stores, PersonalLayoutModel, TypingDecisionLog, daily stats → verify: PersonalLayoutModel 6, TypingDecisionLog 2, TimeSavedConstants 3 pass; files written under a temp Typing\ folder
Convert engine hooks (history, stats, noteExternalEdit, vocabulary) → verify: ConvertSelectionFlowTests extended; convert-selection.json 266 cases pass
```

Depends on: S1 steps 1-5 (use S1's branch for the corpus step; fakes before it).

### 18.4 S3: Windows input side (`windows-native-input`)

Owns: `Native/Input/Typing/` (TypingKeySource, TypingWorker, TextWriter, FocusedField, MouseHook, ImeState, elevation check), the `KeyboardHook.cs` call, `WindowsAppPolicy.cs`, `windows/tools/papuga-corpus/` (system harness). Sections 2.1, 6, 9 (policy), 16 checks 5-17.

```
TypingKeySource on the hook + channel + hook_ms histogram → verify: Native test: 10,000 synthetic keys, max callback < 1 ms, no allocations per key (dotnet-counters)
TypingWorker thread + key text via KeyboardLayoutMap (dead keys, Caps Lock, AltGr) → verify: Native test feeds scan codes for "ghbdsn" on 00000409 and gets "ghbdsn"; "g`znm" on 00020422 gives "п'ять"
FocusedField: password (UIA + ES_PASSWORD), signature, readback, 50 ms budget → verify: harness prints password=true in a Chrome password input and a Win32 password edit; readback works in Notepad, Word, VS Code
TextWriter: verified path, blind path (Space, ≤ 48), unicode surrogates, in-flight queue → verify: Notepad "ghbdsn " → "привіт " through the real controller; continuous.01-08 pass in the harness
MouseHook, foreground reset, IME idle, elevation off, WindowsAppPolicy table → verify: checks 10-14
Layout switch after fix (Request + 150 ms check + retry) → verify: check 5 in Notepad, Telegram, VS Code
System harness over all 280 cases → verify: report committed in the PR; same pass set as CorpusTests plus the 8 continuation cases
2-hour soak → verify: check 16 numbers in the PR
```

Depends on: S2 controller for the end-to-end steps (4 onward); before that a stub controller that echoes words.

### 18.5 S4: Hints and pages (`winui-dev`)

Owns: `Diduny.Win/Hints/` (toast, chip, proposal windows; `IHintPresenter` implementation), `Diduny.Win/Typing/` (Mistyping page, apps dialog, Typing test page), `Diduny.Win/Main/Pages/Vocabulary/Decisions*`, Overview page or its P8 parts, `MainSection.cs` rows. Sections 7, 9 (UI), 11.3, 12.3, 13, 14.

```
IHintPresenter + toast/chip/proposal windows with fake data (UI-test switch like Mac --ui-testing-typing-hints=200,1200) → verify: parity captures vs typing.hint.1-4
Proposal gate wiring (arm/disarm mirrors visibility) → verify: Enter accepts and is not typed into Notepad; Esc dismisses
Mistyping page + apps dialog + status rows → verify: parity capture vs settings.typing; every key in 14 round-trips
Port TypingSpeedTestEngine use + Typing test page → verify: TypingSpeedTestEngineTests 4 pass; parity capture vs settings.typing-test; baseline saves to typingSpeedWordsPerMinute
Decisions tab + Replacements group + retention/clear → verify: with a fixture history file, cards and rows match a hand count; Clear deletes the 3 files
Overview (whole page or P8 parts per Q80) → verify: check 19; parity capture vs settings.overview
```

Depends on: S2 for real decision data (fixture files before that).

### 18.6 S5: Vocabulary learning (`core-port` + `winui-dev`)

Owns: `Core/Vocabulary/Learning*`, `vocabulary_extras.json`/`vocabulary_evidence.json` stores, "Waiting for you" list on the Words tab, the Overview pending card data. Section 11.2.

```
Port VocabularyLearning + VocabularyStore evidence + VocabularyCandidateTests → verify: ported tests pass; thresholds 3 / 2 days / 250 / 30 d / 2000 in a table test
Observe typed words from the controller (private fields skipped) → verify: password field typing adds no evidence (test with fake FocusedField)
Three manual Convert switches → pending replacement → verify: Core test; the item shows in "Waiting for you"
Turning learnVocabulary off deletes the counters → verify: file gone, test
```

Depends on: S2 `ITypingHostCalls.Observe` (fake before).

### 18.7 Merge order and P8 exit

```
Merge S1 → S2 → S5 → S3 → S4 into the integration branch; each later stream merges the earlier ones before its last check → verify: dotnet build and dotnet test of Diduny.Win.sln pass; dotnet format --verify-no-changes passes
Run all section 16 checks on Windows 11 → verify: each passes; Windows 10 22H2 differences written down
parity-reviewer on hints, Mistyping, Typing test, Decisions, Overview → verify: no blocker or high finding left open
Update spec 08 (Typing\ files, typing.* keys), OPEN-QUESTIONS.md (Q70-Q82) → verify: Roman reviews the doc PR
```
