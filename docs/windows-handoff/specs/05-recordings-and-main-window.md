# 05. Main window, tray, Recordings, onboarding and settings (v1)

Scope: Windows v1 only (P0-P4 in [DECISIONS.md](../DECISIONS.md) #8). The Mac app is the reference. [DECISIONS.md](../DECISIONS.md) is binding.

Related specs:

- [04-edge-panel-and-live-panel.md](04-edge-panel-and-live-panel.md): the edge panel, the live panel and the recording overlay.
- [06-design-system-and-motion.md](06-design-system-and-motion.md): token values. This file uses token names only (`DS.Layout.sidebarWidth`, `DS.Palette.window`, `DS.Motion.m11Press` = M11, and so on). Do not copy values from here into code. Take them from 06.

Conventions in this file:

- Sizes are in pt. 1 pt = 1 epx (effective pixel) at 100% scale on Windows.
- "EN" strings come from `Diduny/Resources/en.lproj/Localizable.strings`. "UK" strings come from `Diduny/Resources/uk.lproj/Localizable.strings`. Use the same keys in the Windows `.resw` files.
- [unverified] = not confirmed in the Mac code, or a new Windows item that needs Roman's approval.
- [new] = a string that does not exist on the Mac. EN and UK are proposals.
- Icons: the Mac uses SF Symbols. Windows uses Fluent System Icons (DECISIONS #11). The Fluent names in this file are proposals [unverified]. The engineer confirms each name in the icon font.

---

## 1. Main window shell

Sources: `Diduny/Features/Main/MainSection.swift`, `SidebarView.swift`, `MainWindowView.swift`, `MainWindowController.swift`.

### 1.1 Window

| Property | Mac (source) | Windows v1 |
|---|---|---|
| Default size | 1000 x 680 pt (`MainWindowController.defaultContentSize`) | 1000 x 680 epx |
| Minimum size | 1000 x 680 pt (`contentMinSize = defaultContentSize`, and `.frame(minWidth: 1000, minHeight: 680)` in `MainWindowView`) | 1000 x 680 epx. Set it through `OverlappedPresenter.PreferredMinimumWidth/Height` (Windows App SDK 1.6+) or `WM_GETMINMAXINFO` [unverified API choice]. |
| Position | Centered on first open. Size and position are saved (`frameAutosaveName = "DidunyMainWindow"`). | Center on first open. Save the size, position and maximized state. Restore them on the next open. |
| Off-screen | `clamp(_:to:)` fits the frame inside the visible screen. If no screen shows it, it centers. | Clamp to the monitor work area (`DisplayArea.GetFromRect(...).WorkArea`). If no monitor shows the window, center it on the primary monitor. |
| Title | "Diduny", title hidden, transparent title bar, content under the title bar. | `ExtendsContentIntoTitleBar = true`. Caption buttons (minimize, maximize, close) on the right. The sidebar is the drag region on the left. Window title "Diduny" (for Alt+Tab and Narrator). |
| Backdrop | `DS.Palette.window` (page), `DS.Palette.sidebar` (sidebar) | Same tokens. Windows 11: Mica under the sidebar is allowed only if 06 says so [unverified]. Windows 10: solid colors (DECISIONS #5). |
| Close | Closes the window. The app stays in the menu bar. Before close, `RecordingTrimNavigation.requestLeave()` can stop the close. | Close hides to the tray. See section 6.2. |

### 1.2 Layout

```
+---------------- sidebar: DS.Layout.sidebarWidth (238) ----------------+-0.5 pt line-+------ page -------+
| brand tile (top inset 34 pt on Mac)                                   |             | page content       |
| main rows                                                             |             | (DS.Palette.window)|
| "Settings" caption                                                    |             |                    |
| settings rows                                                         |             |                    |
| footer button "Start recording"  + shortcut text                      |             |                    |
+-----------------------------------------------------------------------+-------------+--------------------+
```

- Sidebar width: `DS.Layout.sidebarWidth`. Fixed. The page takes the rest (`MainWindowColumns`).
- Separator: 0.5 pt, separator color at 35% opacity (`MainWindowView.swift`). On Windows use 1 epx with the `DS.Palette.line` token [unverified: 06 decides].
- Top inset: 34 pt on the Mac (`MainWindowLayout.sidebarTopInset`) to clear the traffic lights. On Windows the caption buttons are on the right, so the sidebar top inset is the title bar height only (32 epx default) [unverified].
- Brand tile: 30 x 30 tile, radius 8 (`DS.Radius.iconTile`), fill `BrandTintSoft`, mic glyph 13 pt semibold in `BrandAccentDeep`. Text "Diduny" 14 pt bold. "PRO" badge 9 pt bold, colors `ProBadgeText` / `ProBadgeBg`, capsule.
- Sidebar row: height min 28, padding 5 vertical, 8 horizontal, icon 13 pt in an 18 pt column, label 13 pt, radius `DS.Radius.sidebarRow`. Selected: fill `DS.Palette.accentFill`, white icon and text. Not selected: icon secondary, text primary. Row spacing 3. Press: M11 (`DS.Motion.m11Press`).
- Footer button: height `DS.Size.sidebarFooter`, radius `DS.Radius.sidebarFooter`, fill `DS.Palette.accentFill`, white text "Start recording" (EN) / "Почати запис" (UK), mic glyph, and the dictation shortcut text on the right. Action: toggle dictation. On Windows the shortcut text is "Right Alt" (DECISIONS shortcuts v4) [unverified: exact text format].
- Sub-pages show a back button "‹ <parent sidebar label>" at the top left of the page (`MainWindowView.backButton`). The sidebar keeps the parent row selected (`MainSection.parent`).

### 1.3 Sidebar sections

Order is from `MainSection.mainItems` and `MainSection.settingsItems`. A "Settings" caption (EN "Settings", UK "Налаштування") sits between the two groups.

Phase codes: v1 = in P0-P4. P5-P9 per DECISIONS #8. In v1, do not show a row for a deferred section. Do not show an empty page.

**Main group**

| # | Section (`rawValue`) | Sidebar label EN | UK | SF Symbol | Fluent proposal [unverified] | Phase |
|---|---|---|---|---|---|---|
| 1 | `overview` | Overview | Огляд | `square.grid.2x2` | `Grid` | v1? [unverified] (open question 1) |
| 2 | `recordings` | Recordings | Записи | `waveform` | `SoundWaveCircle` | **v1** (simple list) |
| 3 | `notes` | Notes | Нотатки | `doc.text` | `DocumentText` | P6 (meeting depth) [unverified] |
| 4 | `clipboard` | Clipboard | Буфер обміну | `doc.on.clipboard` | `Clipboard` | Not in DECISIONS phases [unverified] (open question 2) |
| 5 | `vocabulary` | Vocabulary | Словник | `text.book.closed` | `BookOpen` | P5 (dictation depth) [unverified] |

**Settings group**

| # | Section | Sidebar label EN | UK | Page title EN / UK (if different) | SF Symbol | Fluent proposal [unverified] | Phase |
|---|---|---|---|---|---|---|---|
| 6 | `general` | General | Загальні | same | `gearshape` | `Settings` | **v1** |
| 7 | `modes` | Modes & shortcuts | Режими та шорткати | same | `slider.horizontal.3` | `Options` | **v1** |
| 8 | `languages` | Languages | Мови | same | `globe` | `Globe` | **v1** (voice translation) |
| 9 | `typing` | Mistyping | Одруківки | Layout fixes / Виправлення розкладки | `keyboard` | `Keyboard` | P8 (Papuga) |
| 10 | `meetings` | Meetings | Зустрічі | same | `calendar` | `Calendar` | **v1**, Recording tab only (Calendar tab P7, Notes tab P6) |
| 11 | `models` | Engines | Рушії | Local models / Локальні моделі | `cpu` | `DeveloperBoard` | Open question 3 |
| 12 | `account` | Account | Обліковий запис | same | `person.crop.circle` | `PersonCircle` | **v1** |
| 13 | `about` | About Diduny | Про Diduny | About Diduny / Про Diduny (`PageScaffold(title: "About Diduny")`) | `info.circle` | `Info` | **v1** |

**Sub-pages** (no sidebar row; `MainSection.parent`)

| Section | Label EN / UK | Parent | SF Symbol | Phase |
|---|---|---|---|---|
| `typingTest` | Typing test / Перевірка друку | `typing` | `keyboard` | P8 |
| `audioDictation` | Audio / Аудіо | `meetings` | `waveform.and.mic` | **v1** (devices and system audio test) |
| `providers` | Providers / Способи обробки | `models` | `key.horizontal` | Later [unverified] |
| `benchmark` | Benchmark / Бенчмарк | `models` | `chart.bar.xaxis` | Later [unverified] |

**v1 sidebar on Windows** (if open questions 1-3 keep the defaults): Overview, Recordings, then "Settings": General, Modes & shortcuts, Languages, Meetings, Account, About Diduny.

Default section when the window opens: `overview` on the Mac (`requestedSection ?? .overview`). On Windows use `overview` if it ships in v1, otherwise `recordings`.

Leaving a page: the Mac asks `RecordingTrimNavigation.requestLeave()` before a section change. Trim is not in v1, so Windows v1 changes the section at once.

---

## 2. Tray icon

Sources: `Diduny/Features/MenuBar/MenuBarIconView.swift`, `MenuBarContentView.swift` (`StatusMenuController`, `StatusMenuBuilder`).

### 2.1 Icon states

The Mac shows one glyph. Priority is from top to bottom (`MenuBarIconView.statusIconName`). The first match wins.

| Priority | Condition | SF Symbol (Mac) | Windows tray icon [unverified asset names] | Tooltip EN / UK [new] |
|---|---|---|---|---|
| 1 | Meeting translation is recording | `globe` | `tray-meeting-translate` | Diduny: translating a meeting / Diduny: переклад зустрічі |
| 2 | Meeting translation is processing | `waveform` | `tray-processing` | Diduny: processing / Diduny: обробка |
| 3 | Meeting is recording | `laptopcomputer.and.arrow.down` | `tray-meeting` | Diduny: recording a meeting / Diduny: запис зустрічі |
| 4 | Meeting is processing | `waveform` | `tray-processing` | Diduny: processing / Diduny: обробка |
| 5 | Translation recording / processing / success / error | `character.bubble.fill` / `waveform` / `checkmark` / `xmark` | `tray-translate` / `tray-processing` / `tray-success` / `tray-error` | Diduny: translating / … |
| 6 | Dictation recording / processing / success / error | `waveform.badge.mic` / `waveform` / `checkmark` / `xmark` | `tray-dictation` / `tray-processing` / `tray-success` / `tray-error` | Diduny: listening / Diduny: слухаю |
| 7 | Dictation idle, and a meeting (or meeting translation) ended with success / error | `checkmark` / `xmark` | `tray-success` / `tray-error` | — |
| 8 | All idle | custom image `MenuBarIcon` | `tray-idle` (brand mark) | Diduny |

Windows rules:

- Ship each icon as `.ico` with 16, 20, 24, 32 and 48 px frames (100% to 300% scale). Load with `LoadIconMetric` for the current DPI [unverified API choice].
- Make two sets: light taskbar and dark taskbar. Watch `SystemUsesLightTheme` (HKCU `...\Themes\Personalize`) and swap the set when it changes [unverified].
- Use `Shell_NotifyIcon` with `NIF_TIP | NIF_SHOWTIP`. Tooltip max 127 characters. Update the tooltip with the icon.
- The Mac also shows the next calendar meeting next to the icon (`CalendarMenuLabel`). Windows does not (calendar is P7, and the tray has no text).
- Success and error icons stay until the state goes back to idle. The state machine is in `AppState` (see the Mac CLAUDE.md: idle → recording → processing → success/error → idle).

### 2.2 Clicks

| Input | Mac | Windows v1 |
|---|---|---|
| Left click | Opens the menu (`statusItem.menu`). Note: the Mac CLAUDE.md says left click toggles recording; the code does not do that. | Opens the main window on the last section [unverified] (open question 4). |
| Right click | Opens the menu | Opens the tray menu (section 2.3) at the cursor. |
| Keyboard (Win+B, arrows, Enter / Shift+F10) | n/a | Enter = left click action. Shift+F10 or the Menu key = open the tray menu. Handle `NIN_SELECT` and `NIN_KEYSELECT` with `NOTIFYICON_VERSION_4`. |
| Double click | n/a | Same as left click. Do not run the action twice. |

Implementation note: use a Win32 popup menu (`TrackPopupMenuEx`) or a WinUI `MenuFlyout` in a hidden window. Call `SetForegroundWindow` before the menu opens so it closes on an outside click [unverified choice; 04 or 01 may decide].

### 2.3 Tray menu items

The Mac builds the menu again each time it opens (`menuNeedsUpdate`). Do the same on Windows.

Mac order (`StatusMenuBuilder.items()`):

1. Calendar block (timeline, next meeting card, agenda) — dropped on Windows v1 (P7).
2. Separator (only if the calendar block shows).
3. Recording items: Dictation, Translation, Meeting, Meeting Translation.
4. "Working on" block (only while work runs).
5. Separator, Input submenu, separator.
6. Open Diduny, Recordings, Notes, Clipboard submenu, Batch Files and URLs…
7. Separator, Check for Updates…, Settings…, Quit.

Windows v1 menu:

| # | Item | EN (idle / recording / processing) | UK | Shortcut hint (Windows, DECISIONS v4) | Access key [new] | v1 |
|---|---|---|---|---|---|---|
| 1 | Dictation | Dictation / Stop Dictation / Processing Dictation… | Диктування / Зупинити диктування / Обробка диктування… | Right Alt ×2 (or hold) | D | yes |
| 2 | Translation | Translation %@ / Stop Translation / Processing Translation… (`%@` = target language code in upper case, for example "EN") | Переклад %@ / Зупинити переклад / Обробка перекладу… | Right Shift ×2 | T | yes |
| 3 | Meeting | Meeting / Stop Meeting / Processing Meeting… | Зустріч / Зупинити зустріч / Обробка зустрічі… | Ctrl+Alt+M | M | yes |
| 4 | Meeting Translation | Meeting Translation %@ / Stop Meeting Translation / Processing Meeting Translation… (`%@` = pair label) | Переклад зустрічі %@ / Зупинити переклад зустрічі / Обробка перекладу зустрічі… | none (DECISIONS: no default) | — | open question 5 |
| — | separator, then section header "Working on" / "Зараз у роботі" | one row per recording in work: `ProcessingBoard.line(work, title:)`; title cut at 40 characters with "…". Click opens that recording. Icon: `waveform` (transcription) or `list.bullet.rectangle` (notes). | | | | yes, only while work runs |
| — | separator | | | | | |
| 5 | Input submenu | Input: %@ · %@ (microphone name · Cloud or Local) | Введення: %@ · %@ | | I | yes |
| 5a | header "Processing" / "Обробка" | Cloud / Хмара (check mark when on), Local / Локально | | | | Local: open question 3 |
| 5b | header "Microphone" / "Мікрофон" | System Default / Як у системі, then each device. Device label: name, " (transport)" if not built-in, " — Default" if default. | | | | yes |
| — | separator | | | | | |
| 6 | Open Diduny | Open Diduny | Відкрити Diduny | | O | yes |
| 7 | Recordings | Recordings | Записи | | R | yes |
| — | Notes, Clipboard, Batch Files and URLs… | dropped in v1 (P6, open question 2, P9) | | | | no |
| — | separator | | | | | |
| 8 | Check for Updates… | Check for Updates… | Перевірити оновлення… | | U | yes (Velopack) |
| 9 | Settings… | Settings… | Налаштування… | | S | yes, opens `general` |
| 10 | Quit | Quit (Mac) → Windows: "Exit" [new] | Mac: Завершити роботу → Windows: "Вийти" [new] | | X | yes |

Rules from the Mac code:

- An idle recording item is disabled while another mode records or processes (`isBlocked`).
- Cloud: if the user is not signed in, show the overlay message "Log in to use cloud processing" and open `account` (`inputItem`). Do not switch.
- Shortcut hints show the current binding, not the default. If the user removed the binding, show no hint.
- Windows menu text shows the hint after a tab character (`"Dictation\tRight Alt ×2"`) [unverified format: "×2" vs "twice"].
- UK access keys: pick letters from the UK labels. Each key must be unique in the menu [unverified].

Screenshot id: `tray.menu`.

---

## 3. Recordings (simple list)

Sources: `Diduny/Features/RecordingsLibrary/RecordingsLibraryView.swift`, `RecordingsLibraryView+Actions.swift`, `RecordingRowView.swift`, `AudioPlaybackControlView.swift`, `RecordingDetailView.swift`, `RecordingResultView.swift`; model `Diduny/Core/Models/Recording.swift`; storage `Diduny/Core/Storage/RecordingsLibraryStorage.swift`.

### 3.1 v1 scope

| Mac feature | Windows |
|---|---|
| Flat list of recordings, newest first | v1 |
| Row play, copy, transcribe, delete | v1 |
| Recovery rows (needs processing, recovered) | v1 |
| Detail pane with player and transcript, copy, transcribe again, delete | v1 |
| Search field | open question 6 |
| Segments All / Meetings / Dictations / Files and links (Усі / Зустрічі / Диктовки / Файли й посилання) | open question 6 |
| Day view with calendar events (`RecordingsDayView`, `RecordingsDay`) | P7 |
| Calendar filter, attach / detach event | P7 |
| Meeting notes section (`RecordingNotesSection`) | P6 |
| Organize: project, tags, people (`RecordingOrganizeSection`) | P6/P7 [unverified] |
| Trim (`RecordingTrimEditorView`, `AudioTrimEditorState`) | P6 [unverified] |
| Selection mode, multi-delete | later [unverified] |
| Batches, groups, files, URLs, YouTube, captions | P9 |
| Transcript versions, translate a transcript (`RecordingResultView`) | P6 [unverified]; v1 shows the current transcript only |
| Engine chooser (`TranscribeChooserView`, `TranscribeChoice`) | v1 uses the default engine of the mode [unverified] |

### 3.2 Recording types

From `Recording.RecordingType` (`Recording.swift`). Brand colors come from `libraryBrandColor`; 06 maps them to tokens.

| Type | Label EN / UK | SF Symbol | Fluent proposal [unverified] | Color | v1 |
|---|---|---|---|---|---|
| `voice` | Voice / Голос | `mic.fill` | `Mic` (filled) | `BrandAccentDeep` | yes |
| `translation` | Translation / Переклад | `globe` | `Globe` | teal | yes |
| `meeting` | Meeting / Зустріч | `person.3.fill` | `PeopleTeam` (filled) | orange | yes |
| `meetingTranslation` | Meeting Translation / Переклад зустрічі | `captions.bubble.fill` | `ClosedCaption` | blue | open question 5 |
| `fileTranscription` | File Transcription / Транскрипція файлу | `doc.fill` | `Document` (filled) | brown | P9 |

The row shows the type as a text badge (`typeBadge` uses `libraryDisplayName`), not as the icon. The icon (`libraryIconName`) is used in other views.

### 3.3 Statuses

From `Recording.ProcessingStatus`.

| Status | Label EN / UK | Row badge | Row preview line (EN / UK) | Row action |
|---|---|---|---|---|
| `unprocessed` | Unprocessed / Не оброблено | — | "No transcription yet" / "Транскрипції ще немає" | Transcribe |
| `processing` | Processing / Обробка | small spinner (14 x 14) | "Queued" / "У черзі", or "Transcribing..." / "Транскрипція…", or a progress line with a bar (M16) | none |
| `transcribed` | Transcribed / Транскрибовано | — | first line of the transcript | Copy |
| `translated` | Translated / Перекладено | — | first line of the translation | Copy |
| `failed` | Failed / Помилка | — | `errorMessage` or "Transcription failed" / "Не вдалося виконати транскрипцію", in red | Transcribe |
| `partiallyRecovered` | Partially Recovered / Частково відновлено | — [unverified: no badge in the row code] | as transcribed / unprocessed | Copy or Transcribe |
| `recording` | Recording / Запис | green "Recording" / "Запис" | `statusDetail` (for example "Reconnecting…") or "Recording…" / "Запис…" | none; delete is blocked by storage |
| `needsRecovery` | Needs Processing / Потребує обробки | red "Needs processing" / "Потребує обробки" | `recoveryFailureMessage` (red) or "Needs processing — recover audio from this session" / "Потрібна обробка: відновіть аудіо цього сеансу" | "Process recovery" / "Обробити відновлений запис", "Save audio only" / "Зберегти лише аудіо" |

"Recovered" badge: orange "Recovered" / "Відновлено". It shows when `recoverySource != nil` (value `orphanedSession`: audio put together from an in-progress session after a crash, force-quit or sleep). It is never cleared. It can show with any status.

Badge style: 11 pt medium, padding 7 x 2, capsule, text color with the same color at 12% opacity as fill.

### 3.4 Row anatomy

From `RecordingRowView`. Padding 16 horizontal, 11 vertical. Spacing 12. Row selected in the detail pane: fill `DS.Palette.tint`.

```
[ play 32 ] [ title (13 semibold) + type badge + recovered / needs processing / recording badges + spinner ] [ copy|transcribe 28 ] [ delete 28 ]   [ 1:23   ]
            [ preview line (12, secondary or red) or progress line + bar                                   ]                                   [ Today, 14:05 ]
```

| Part | Spec |
|---|---|
| Play button | Circle 32, fill quaternary label at 12%. Glyph `play.fill` / `pause.fill` 11 pt bold, `BrandAccentDeep`; secondary when audio is not playable. Disabled when `hasPlayableAudio` is false; tooltip "Audio not ready yet" / "Аудіо ще не готове". Name: "Play recording" / "Відтворити запис", or "Pause recording" / "Призупинити запис". One recording plays at a time (`AudioPlaybackService.shared`). |
| Title | `specificTitle` (user title, meeting title, file name). Else "<Type> — HH:mm–HH:mm": "Voice note", "Translation", "Meeting", "Meeting translation", "File". While recording: "HH:mm–…". 1 line, truncate. [unverified: the Mac builds this string without `String(localized:)`; the UK file has `"Voice note — %@" = "Голосова нотатка - %@"`. Windows localizes it.] |
| Calendar line | P7. Not in v1. |
| Action buttons | Circle 28, fill quaternary label at 10%, glyph 12 pt semibold. Tint `BrandAccentDeep`; delete is red. Hidden in selection mode. |
| Primary action | `primaryAction(for:)`: hidden while processing, recording or needs recovery; Copy if there is transcript text; else Transcribe ("Transcribe recording" / "Транскрибувати запис", glyph `text.bubble`). |
| Copy | Glyph `doc.on.doc`. Name "Copy transcript" / "Копіювати транскрипцію". After a click: glyph `checkmark`, name "Copied" / "Скопійовано" for 1.2 s, then back. Motion M17 (`DS.Motion.m17CopyLabel`). Copy uses the type's clipboard behavior (`clipboardCopyBehavior`). |
| Delete | Glyph `trash`, red. Name "Delete recording" / "Видалити запис". Opens the confirm dialog (3.6). |
| Meta column | Width 76, right aligned. Duration 12 pt medium monospaced: "m:ss" or "h:mm:ss" (uses trimmed duration). Date 11 pt secondary: "Today, HH:mm" / "Сьогодні, %@", "Yesterday" / "Учора", weekday short if under 7 days, else short date. Use the Windows culture of the app language for dates. |
| Click on the row body | Opens the detail pane for that recording. Press: M11. |
| Read-only rows | The Mac marks rows from the other build (DEV/TEST/Release) as read-only (`isOtherBuildRecording`). Windows v1: not needed [unverified]. |

Windows keyboard: the list is a `ListView` with single selection. Up/Down move. Enter opens detail. Space plays or pauses. Ctrl+C copies the transcript. Delete opens the delete dialog [new; unverified].

### 3.5 Playback

From `AudioPlaybackControlView` (detail pane) and the row play button.

- Play/pause button 28 x 28, glyph `play.fill` / `pause.fill`.
- Slider over 0…duration. Drag seeks; while dragging, `isSeeking = true` so the time does not jump. Narrator name: "Playback position" / "Позиція відтворення".
- Time "m:ss / m:ss", caption size, secondary, monospaced digits, min width 70.
- Playback respects `trimRange` (trim is later; v1 recordings have no trim).
- Windows: use `MediaPlayer` (Windows.Media.Playback) or NAudio [unverified]; owned by spec 02/03.

### 3.6 Delete

From `RecordingsDeletionSheet` and `RecordingsLibraryStorage.deleteRecordings`.

- Always confirm. Title: "Delete this recording?" / "Видалити цей запис?" (many: "Delete %lld recordings?" / "Видалити записи (%lld)?").
- Body: "These are deleted with their audio, transcripts and translations. This cannot be undone." / "Видаляються разом з аудіо, транскриптами й перекладами. Це не можна скасувати."
- List of the recordings: title and date, max height 220.
- Buttons: "Delete" / "Видалити" (destructive) and "Cancel" / "Скасувати".
- Windows: `ContentDialog`. `PrimaryButtonText` = Delete (left), `CloseButtonText` = Cancel (right). `DefaultButton = Close`, so Enter does not delete. Esc = Cancel. Width 420.
- Delete is permanent. No Recycle Bin. Usage numbers stay (the Mac archives `UsageStatRow` first, then deletes). If the delete fails, nothing changes; show "The recordings and their files were left unchanged." in an error dialog.
- A recording with status `recording` cannot be deleted.
- If the deleted recording plays, stop playback. If it is open in the detail pane, close the pane.

### 3.7 Empty states

| State | Icon | Title EN / UK | Message EN / UK |
|---|---|---|---|
| No recordings | `waveform.circle` | No Recordings Yet / Записів ще немає | Mac: "Start a meeting with Option Command M, or add files and links with the plus button." Windows [new]: "Press Right Alt twice to dictate, or Ctrl+Alt+M to record a meeting." / "Двічі натисніть правий Alt, щоб диктувати, або Ctrl+Alt+M, щоб записати зустріч." |
| No search results | `magnifyingglass` | No Results / Немає результатів | — (only if search ships) |

The Windows message must show the user's current bindings, not fixed text [unverified].

### 3.8 Detail pane (v1 subset)

From `RecordingDetailView` and `RecordingResultView`. On the Mac it is an inspector on the right of the list.

Layout (top to bottom): header (padding 16/16/10/16), player (padding 16, bottom 10), divider, scrolling content (padding 16, spacing `DS.Space.md`).

| Block | v1 content |
|---|---|
| Header | Title (editable on the Mac; v1: read-only [unverified]). Meta line: "<date>. <duration>" plus ". Recovered from an interrupted session" if recovered. "More" menu with "Save transcript as TXT…" / "Зберегти транскрипт як TXT…" and "Delete recording…" / "Видалити запис…". Close button; Esc closes. |
| Player | `AudioPlaybackControlView` (3.5). |
| Recording in progress | "Recording in progress — playback and transcription become available once it's finalized." / "Триває запис. Відтворення й транскрипція стануть доступними після завершення." Live text, if present. |
| Recovery | Title "This recording was interrupted" / "Цей запис перервано". Steps: 1 Recover the audio, 2 Choose how to transcribe. Buttons: "Recover audio" / "Відновити аудіо", "Recover and transcribe now" / "Відновити й одразу транскрибувати", "Discard…" / "Відкинути…" (confirm: "The saved pieces of audio are deleted. This cannot be undone."). Failure text on the Mac says "on this Mac"; Windows says "on this PC" [new]. |
| Processing | "Queued" / "У черзі" or "Transcribing..." / "Транскрипція…", progress bar (M16), "You can leave this screen." |
| Failed | Error text with a warning glyph, then "Try again" / "Спробувати ще раз". |
| No transcript | "Make a transcript" / "Зробити транскрипт" button. |
| Transcript | Text, selectable. Buttons "Copy" / "Копіювати" and "Transcribe again" / "Транскрибувати знову". Meetings: segments with "[mm:ss] Speaker N: text" (`TimedTranscriptSegment.formattedLine`). Source line: "Cloud transcript" or "On this Mac, <model>" (Windows: "On this PC" [new]). |
| Later | Previous versions, translate transcript, description, calendar event, notes, organize, trim, YouTube, captions, batches. |

Screenshot ids: `recordings.list`, `recordings.detail`, plus `recordings.empty` and `recordings.delete` [new ids].

---

## 4. Onboarding

Sources: `Diduny/Features/Onboarding/OnboardingWindow.swift`, `OnboardingManager.swift`, `OnboardingParakeetOffer.swift`.

### 4.1 Mac today

Window: 1040 x 700, min 900 x 650, max 1600 x 1100, title "Welcome to Diduny" / "Вітаємо в Diduny", always dark (`preferredColorScheme(.dark)`). Progress: "Step %d of %d" / "Крок %d із %d" (AutomationId `onboarding.progress`).

UI screens (`OnboardingScreen`, in order):

| # | Screen | Heading EN / UK | Primary button EN / UK |
|---|---|---|---|
| 1 | `welcome` | Meet Diduny / Знайомтеся — Diduny | Get started / Почати |
| 2 | `signIn` | Sign in / Увійти. Secondary: "Use local models without an account" / "Користуватися локальними моделями без акаунта" | Continue / Продовжити (enabled when signed in) |
| 3 | `capturePanel` | One control for your voice work / Одна панель для роботи голосом | Continue / Продовжити |
| 4 | `permissions` | Allow Diduny to work with you / Дозвольте Diduny працювати разом із вами. Rows: Microphone / Мікрофон, Accessibility / Доступність. Screen Recording is asked at the first meeting. | Continue (enabled when all granted) |
| 5 | `practice` | Changes with state: "Try a short dictation", "Now speak", "Transcribing…", "That worked", "Let's try again" | Try a dictation / Спробувати диктування |
| 6 | `plans` | Billing section (only after the first dictation, only when signed in) | Compare… / Continue with current plan / Continue to WayForPay |
| 7 | `ready` | Diduny is ready / Diduny готова | Open Diduny / Відкрити Diduny |

Footer: "Set up later" / "Налаштувати пізніше" (hides setup for this launch, does not mark it done) and "Back" / "Назад".

Completion: `OnboardingManager.didSaveSuccessfulDictation` marks onboarding done after the first saved, non-empty dictation, with the required permissions. `onboarding.version = 1`.

Legacy persisted enum `OnboardingStep` (welcome, microphonePermission, accessibilityPermission, screenRecordingPermission, shortcutSetup, apiSetup, complete) is kept only for stored state. Windows does not copy it.

Note: the Mac onboarding text says "Double Shift" to dictate and "Double Option" to translate. DECISIONS says Right Option for dictation and Right Shift ×2 for translation. Windows uses DECISIONS (open question 7).

### 4.2 Windows v1 steps

Dropped: Accessibility (Windows needs no grant for `SendInput`), Screen Recording (WASAPI loopback needs no grant). Added: microphone privacy, pin the tray icon.

| # | Step id | Content | Primary button | Can continue when |
|---|---|---|---|---|
| 1 | `welcome` | Same as Mac. | Get started | always |
| 2 | `signIn` | Same as Mac. "Use local models without an account" only if local models ship (open question 3). | Continue | signed in, or the secondary link |
| 3 | `capturePanel` | The edge panel (see 04) and the shortcuts: "Right Alt ×2 — Dictate", "Right Shift ×2 — Translate" [new labels]. | Continue | always |
| 4 | `microphone` [new] | Heading: "Allow the microphone" / "Дозвольте мікрофон" [new]. Detail: "Records your voice for dictation and meetings." (Mac string). Button "Open Windows settings" / "Відкрити параметри Windows" [new] → `ms-settings:privacy-microphone`. Status shows when access is on. | Continue | microphone access works (see below) |
| 5 | `pinTray` [new] | Heading: "Keep Diduny in sight" / "Тримайте Diduny на виду" [new]. Text: "Turn on Diduny under Other system tray icons. Then its icon shows the recording state." [new]. Button "Open taskbar settings" / "Відкрити параметри панелі завдань" [new] → `ms-settings:taskbar`. Picture of the setting. | Continue | always (cannot be checked for sure) |
| 6 | `practice` | Same as Mac. Text names Right Alt. | Try a dictation | microphone works |
| 7 | `plans` | Same as Mac, if billing ships on Windows (open question 8). | as Mac | as Mac |
| 8 | `ready` | Same as Mac. Shortcut badges show Windows bindings. | Open Diduny | always |

Microphone check [unverified]: read `HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone\Value` (global switch) and its `NonPackaged\Value` (desktop apps). Both must be "Allow". Also try to open the default capture device; an access error means "denied". Check again when the window gets focus.

Tray pin check [unverified]: Windows 11 stores per-icon state in `HKCU\Control Panel\NotifyIconSettings\<id>\IsPromoted`. Use it only to show a check mark. Never write it.

Window on Windows: 1040 x 700 default, min 900 x 650. Dark only, like the Mac [unverified: or follow the system theme]. Close = "Set up later".

Capture panel (Roman, after the manual test): above the badges, a 250 epx area plays the Mac `OnboardingPanelReveal`: an accent capsule (8 x 72) at the trailing edge and a cursor that moves to it (800 ms easeInOut), then after 900 ms the real panel home (in the signed-in look, its 364 epx layout scaled into 286 x 250) fades in and scales 0.96 to 1 from the top-right corner (spring 350 ms, damping 0.86). Reduce motion: shown at once. A tile or a header link in the preview moves to Microphone. From Capture panel on, the real edge tab stays on screen (no auto-hide) until the guide closes.

Resume (Mac `OnboardingManager.currentStep`): `onboarding.screen` stores the furthest screen reached. An unfinished guide opens there at the next launch; "Set up later" and Back keep it. Signed in, it never opens on Welcome or Sign in (Capture panel instead). Plans and Ready reopen as Practice (the guide completes only after the first dictation).

```mermaid
flowchart LR
  W[welcome] --> S[signIn]
  S --> C[capturePanel]
  C --> M[microphone]
  M -->|"Open Windows settings"| MS[(ms-settings:privacy-microphone)]
  MS -->|focus back, check again| M
  M --> T[pinTray]
  T -->|"Open taskbar settings"| TS[(ms-settings:taskbar)]
  T --> P[practice]
  P -->|first saved dictation, signed in, billing on| PL[plans]
  P -->|first saved dictation, else| R[ready]
  PL --> R
  R -->|"Open Diduny"| MW[main window]
  W & S & C & M & T & P -.->|"Set up later" or close| X[hidden for this launch]
```

Screenshot ids: `onboarding.welcome`, `onboarding.signIn`, `onboarding.capturePanel`, `onboarding.microphone`, `onboarding.pinTray`, `onboarding.practice`, `onboarding.plans`, `onboarding.ready`.

---

## 5. Settings pages in v1

Sources: `Diduny/Features/Settings/*.swift`. Each page uses `PageScaffold(title:subtitle:)`, groups (`GeneralGroup(heading:)`) and rows (`SettingsLineRow`, min height `DS.Layout.settingRowMinHeight`). Page padding `DS.Layout.pagePadding`, column max width `DS.Layout.columnMaxWidth`.

| Page | Title EN / UK | Subtitle EN | v1 groups and rows |
|---|---|---|---|
| General (`GeneralSettingsView.swift`) | General / Загальні | How the app behaves, whatever the mode. | **Top**: App language / Мова застосунку; Launch at login / Запускати під час входу в систему (Windows: HKCU `Run` key [unverified]). **Microphone** / Мікрофон: Input (System Default + devices). **After a recording** / Після запису: Paste the text where I was typing / Вставляти текст туди, де я друкував; Play a sound when done / Грати звук після завершення; Message style (Normal / For chat). **While recording** / Під час запису: "Show the recording in" — Windows has only the edge panel in v1 (notch dropped, pill deferred), so hide this row [unverified]; Open the panel when a recording starts. **History** / Історія: Keep dictation and translation / Зберігати диктування й переклад; Keep meeting recordings / Зберігати записи зустрічей; Expired history → "Delete now". **Permissions**: Mac row (Screen Recording "Ask again") is dropped; Windows row [new]: "Microphone access" → "Open Windows settings" (`ms-settings:privacy-microphone`). **Help** / Довідка: Setup guide / Посібник із налаштування. **Clipboard** group: open question 2. |
| Modes & shortcuts (`ModesSettingsView.swift`, `Modes/*`, `Shortcuts/*`) | Modes & shortcuts / Режими та шорткати | What runs each mode by default, how you start it, and the other shortcuts. | "Use one engine for everything"; grid Mode / Engine / Shortcut for v1 modes (Dictation, Translation, Meeting; Translate in place, Swap layout and selection actions per DECISIONS P2); shortcut recorder for every binding (DECISIONS #9, #10). Link "Compare engines in Providers": later. |
| Languages (`LanguagesSettingsView.swift`) | Languages / Мови | The languages you speak and the ones you translate into. | Your languages (Add a language); Translate into, by default; Pair for both directions; Translate by voice / Перекладати голосом; Listen for the command; Languages you can ask for. |
| Meetings (`MeetingSettingsView.swift`) | Meetings / Зустрічі | Calendar, recording and notes for a meeting. | Tabs Calendar / Recording / Notes on the Mac. v1: Recording tab only, so no tab bar [unverified]. Rows: Engine / Рушій (Meeting engine), speaker labels (`SpeakerLabelsSection`) [unverified v1]. Link to Audio. |
| Audio (sub-page of Meetings, `AudioSettingsView.swift`) | Audio / Аудіо | Devices and levels. | Meetings: Record — "System audio only" / "Лише системний звук", "System + microphone" / "Система й мікрофон"; Test system audio; Sound; input level meter (M15). |
| Account (`AccountSettingsView.swift`, `AccountSignInView.swift`, `GoogleAccountViews.swift`) | Account / Обліковий запис | Sign-in, plan and privacy. | Sign-in methods; Without an account; Cloud usage / Використання хмари (Refresh); Usage; Privacy / Приватність; Plan / План (open question 8). Proxy URL and Test Connection rows are dev-only on the Mac [unverified]. |
| About Diduny (`AboutSettingsView.swift`) | About Diduny / Про Diduny | — | Version (Windows: `win-v*`, DECISIONS #4), Check for updates (Velopack), author links. **Agents** group (command line tool, "Teach agents about Diduny"): later [unverified]. |

Not in v1: Vocabulary (P5), Layout fixes / Mistyping (P8), Engines / Local models (open question 3), Providers, Benchmark, Typing test, Telegram and Notifications sections [unverified phase].

Screenshot ids: `settings.general`, `settings.modes`, `settings.languages`, `settings.meetings`, `settings.audio`, `settings.account`, `settings.about`.

---

## 6. Windows conventions

### 6.1 Caption and chrome

- Caption buttons on the right (system). Do not draw Mac traffic lights.
- The title bar zone over the page holds the back button for sub-pages. Mark it as a non-drag region (`InputNonClientPointerSource.SetRegionRects` with `Passthrough`) [unverified API].
- Snap layouts work on the maximize button (keep the system caption buttons).

### 6.2 Close hides to tray

```mermaid
flowchart TD
  A[User clicks Close, Alt+F4 or Ctrl+W] --> B{Exit in progress?}
  B -->|yes| Z[Close the window and exit]
  B -->|no| C[Cancel close: AppWindow.Closing Cancel = true]
  C --> D[Hide window: AppWindow.Hide]
  D --> E{closeToTrayToastShown?}
  E -->|no| F[Show toast once, then set the flag]
  E -->|yes| G[Nothing else]
  F --> G
  G --> H[Recording, hotkeys and the tray keep working]
```

- Toast text [new]: "Diduny is still running. Find it in the tray to open it or exit." / "Diduny далі працює. Відкрийте або закрийте його через значок у треї."
- The flag is a per-user setting. It is never reset by an update.
- Exit only from the tray menu "Exit" (or the installer / updater). On exit while a recording runs: confirm first [unverified; the Mac `terminate` path has its own recording guard].
- Minimize goes to the taskbar as usual. The taskbar button shows only while the main window is visible [unverified: matches the Mac `.regular` / `.accessory` switch].

### 6.3 Dialogs

- Use `ContentDialog`. Primary button on the left, Close (Cancel) on the right. This is the reverse of the Mac order (Mac: Cancel, then Delete on the right).
- For a destructive action, `DefaultButton = Close`. For a safe action, `DefaultButton = Primary`.
- Esc always means Cancel.

### 6.4 Toasts

- Use `Microsoft.Windows.AppNotifications.AppNotificationManager`. Unpackaged: call `AppNotificationManager.Default.Register()` at start and `Unregister()` at exit; set an AUMID and a display name "Diduny" and icon [unverified].
- v1 toasts: close-to-tray (once); "Recording recovered. Transcription can be retried from Recordings." (Mac `AppDelegate` recovery message; click opens that recording) — the UK string is not in `uk.lproj` [unverified; add it]; update ready (Velopack) [unverified].
- Do not use toasts for dictation results. The overlay and edge panel show those (04).

### 6.5 Access keys

- Every menu item and every dialog and page button gets an access key (`AccessKey` in WinUI, `&` in Win32 menus). Alt shows KeyTips.
- Keys must be unique per scope. EN and UK keys are separate resources.
- Note DECISIONS: the Translate-in-place hook sends a menu-mask key so Left Ctrl + Left Alt does not open KeyTips.

### 6.6 Narrator

- Map each Mac `accessibilityLabel` to `AutomationProperties.Name` and each `accessibilityIdentifier` to `AutomationProperties.AutomationId`. Tests use the AutomationIds.

| Control | Name (EN) | AutomationId (from Mac) |
|---|---|---|
| Sidebar row | section sidebar label; selected state through `SelectionItemPattern` | `Sidebar <label>` |
| Page container | page title | `section.<rawValue>` |
| Back button | parent sidebar label | `section.back` |
| Footer button | "Start recording", HelpText = shortcut | `Start Recording` |
| Row play | "Play recording" / "Pause recording" / "Audio not ready yet" | same as Name |
| Row copy | "Copy transcript" / "Copied" | same as Name |
| Row transcribe | "Transcribe recording" | same as Name |
| Row delete | "Delete recording" | same as Name |
| Delete dialog list / confirm | — / "Delete" | `recordings.delete.list` / `recordings.delete.confirm` |
| Playback slider | "Playback position" | [new] `recordings.playback.slider` |
| Onboarding progress | "Onboarding progress", value "Step %d of %d" | `onboarding.progress` |
| Settings page button | "Settings" | `page.settings.<rawValue>` |
| General: delete expired | "Delete now" | `general.deleteExpired` |
| Tray icon | tooltip text (2.1) | n/a |

- A list row reads as one item: "<title>, <type>, <status badge if any>, <duration>, <date>" [unverified wording].
- Live changes (copy → Copied, processing → done) raise `RaiseNotificationEvent` [unverified].

---

## 7. Reference screenshots

Take them from the Mac app (Release build, demo data only) for the visual target. Store them in `docs/windows-handoff/screenshots/` (empty today). File name = id + `.png`.

| Id | What |
|---|---|
| `recordings.list` | Recordings with at least: voice, translation, meeting, one processing, one needs processing, one recovered |
| `recordings.detail` | Detail pane of a meeting with a transcript |
| `recordings.empty` [new] | Empty state |
| `recordings.delete` [new] | Delete dialog |
| `tray.menu` | Mac menu bar menu, idle (calendar off) |
| `settings.general`, `settings.modes`, `settings.languages`, `settings.meetings`, `settings.audio`, `settings.account`, `settings.about` | Each v1 settings page |
| `onboarding.welcome`, `onboarding.signIn`, `onboarding.capturePanel`, `onboarding.permissions` (Mac only), `onboarding.practice`, `onboarding.plans`, `onboarding.ready` | Mac onboarding screens |
| `onboarding.microphone`, `onboarding.pinTray` | Windows-only steps: design in the Windows build, no Mac source |

---

## 8. Acceptance checks

Main window

1. Start the app for the first time, open the main window → window is 1000 x 680 epx at 100% scale, centered on the primary monitor.
2. Drag the window edge to make it smaller → it stops at 1000 x 680.
3. Resize, move, close, open again → same size and position.
4. Move the window to a second monitor, unplug that monitor, open the window → it shows on the primary monitor, inside the work area.
5. Look at the sidebar → width is `DS.Layout.sidebarWidth`; rows and order match 1.3 "v1 sidebar"; no deferred rows.
6. Set app language to Ukrainian → every sidebar label matches the UK column in 1.3.
7. Click "Start recording" in the sidebar footer → dictation starts; the footer shows the current dictation binding.
8. Open Audio → back button "‹ Meetings" shows; Meetings row stays selected; click back → Meetings page.

Tray

9. Idle → tray shows the idle brand icon at 16 px (100%) and 32 px (200%), sharp; tooltip "Diduny".
10. Start dictation → icon changes to the dictation icon; stop → processing icon; result → success icon; then idle.
11. Start a meeting, then try dictation from the tray menu → Dictation item is disabled while the meeting records.
12. Right click the tray icon → menu items and order match 2.3; shortcut hints show current bindings.
13. Rebind dictation, open the menu again → the hint shows the new binding.
14. Left click the tray icon → main window opens (per open question 4).
15. Press Alt+D in the open tray menu (EN) → Dictation runs.
16. Signed out, choose Input → Cloud → message "Log in to use cloud processing"; Account page opens; mode does not change.
17. Switch the taskbar to light mode → tray icon set changes to the light set.

Recordings

18. Make one dictation → a row shows: play, title "Voice note — HH:mm–HH:mm", "Voice" badge, transcript preview, copy, delete, duration, "Today, HH:mm".
19. Click copy → clipboard has the transcript; the glyph shows a check and the name is "Copied" for 1.2 s.
20. Click play → audio plays and the glyph shows pause; click play on another row → the first stops.
21. Kill the process during a meeting, start again → the row shows "Needs processing" and "Recovered"; "Process recovery" and "Save audio only" show; a toast says the recording was recovered.
22. Click "Process recovery" → status goes to processing, then transcribed; "Recovered" badge stays.
23. Click delete → dialog with Delete on the left, Cancel on the right; press Enter → nothing is deleted.
24. Click Delete in the dialog → the row is gone; the audio file is gone from disk; Overview totals do not drop.
25. Delete every recording → empty state "No Recordings Yet" with the Windows message and current bindings.
26. Open a meeting recording → detail pane shows player, transcript with "[mm:ss] Speaker N: text", Copy, Transcribe again; Esc closes it.
27. Turn Narrator on and Tab through a row → each button reads its Name from 6.6.

Onboarding

28. Fresh install, first launch → onboarding opens with 8 steps (or 7 without plans); no Accessibility or Screen Recording step.
29. Turn off "Let desktop apps access your microphone", reach the microphone step → Continue is disabled; "Open Windows settings" opens Settings > Privacy & security > Microphone.
30. Turn access on, go back to Diduny → the step shows granted; Continue is enabled.
31. Pin-tray step, click "Open taskbar settings" → Settings > Personalization > Taskbar opens.
32. Complete the practice dictation → onboarding is marked done; the recording is in Recordings; the next launch does not show onboarding.
33. Click "Set up later" → window closes; the next launch shows onboarding again.

Windows conventions

34. Click Close on the main window → window hides; a toast shows once; the tray icon stays; the dictation hotkey still works.
35. Close the window a second time → no toast.
36. Tray → Exit → the process ends; the tray icon is gone.
37. Press Alt on a settings page → KeyTips show for the buttons.

---

## 9. Open questions for Roman

1. Overview page: is it in v1 (and what does it show), or does the window open on Recordings?
2. Clipboard history (page, tray submenu, General "Clipboard" group): which phase? DECISIONS #8 does not list it.
3. Local models (Whisper / Parakeet) on Windows: v1 or later? This decides the Engines page, "Local" in the tray Input menu, and the sign-in step's "without an account" link.
4. Tray left click: open the main window (Windows habit), open the menu (Mac code), or toggle dictation (Mac CLAUDE.md text)?
5. Meeting translation (tray item and `meetingTranslation` recording type): v1 (P3 meeting recording) or later?
6. Recordings v1: include search and the All / Meetings / Dictations / Files segments, or a plain list only?
7. Mac onboarding says "Double Shift" to dictate and "Double Option" to translate; DECISIONS says Right Option and Right Shift ×2. Is the Mac text old? Windows will use Right Alt and Right Shift ×2.
8. Billing (plans step, Account "Plan", WayForPay checkout) on Windows v1: yes or no?
9. Tray "Quit" → "Exit" / "Вийти" on Windows: OK?
10. Delete: keep permanent delete with confirm (as Mac), or move files to the Recycle Bin on Windows?
11. Onboarding window: dark only (as Mac) or follow the Windows theme?
