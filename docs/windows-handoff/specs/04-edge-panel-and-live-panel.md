# 04 Edge panel and live panel

The edge panel is a small surface docked to a screen edge. It has five contents: the collapsed tab, the command home, the meeting prompt, the live panel (one per recording mode) and the outcome card. They all live in one window. This spec describes the Mac behaviour and the Windows implementation.

Sources (Mac):

- `Diduny/Features/EdgeCommandPanel/*` (controller, placement, model, home, tab, outcome, meeting prompt, logo entrance)
- `Diduny/Features/DictationOverlay/*` (`LivePanelView`, `LivePanelState`, `DictationLiveContent`, `MeetingLiveContent`, `TranslateMeetingPanelContent`, `LivePanelPieces`, `DictationOverlayController`)
- `Diduny/Features/DesignSystem/FloatingSurfacePanel.swift`, `FloatingSurfacePresenter.swift` (picker menus and popups)
- `Diduny/Resources/en.lproj`, `uk.lproj` (labels)

Tokens: names only here. Values are in [06](06-design-system-and-motion.md) and `shared/tokens.json`. Shortcuts: `shared/shortcuts.json`.

Scope: v1 (P1-P3). Batch files & URLs is P9. Notch mode is dropped (DECISIONS #7). Rows marked "open question" depend on Roman's answers at the end.

## 1. Content states

```mermaid
stateDiagram-v2
    [*] --> Tab
    Tab --> Hidden: 3 s idle, pointer not on tab
    Hidden --> Tab: pointer touches the docked edge (2 epx)
    Tab --> Home: pointer enters tab
    Home --> Tab: pointer leaves, 450 ms later
    Home --> Tab: close button
    Home --> Live: tile click
    Tab --> Live: recording starts (hotkey)
    Hidden --> Live: recording starts
    Tab --> Prompt: meeting detected
    Prompt --> Live: Start recording
    Prompt --> Tab: Not now / close / Esc
    Live --> LiveTab: minimize
    LiveTab --> Live: click on red-dot tab
    LiveTab --> LiveTabHidden: 3 s idle
    LiveTabHidden --> LiveTab: pointer touches the docked edge
    Live --> Outcome: Stop, result ready
    Live --> Landing: Stop, meeting saving
    Landing --> Tab: 680 ms after done
    Outcome --> Tab: 800 ms after paste / close / New recording
    Live --> Tab: cancel (Esc x3)
    Live --> Error: failure
    Error --> Tab: 3 s
```

Which content shows (`EdgeCommandExpandedView.contentState`), first match wins:

1. A meeting suggestion is held → **prompt**.
2. An outcome is held, the live view is up and the phase is `pasted` → **outcome**.
3. Live feedback is on → **live**.
4. Otherwise → **home**.

Collapsed (tab) is a separate presentation of the same window.

## 2. Window and sizes

| Presentation | Size (epx) | Mac source |
|---|---|---|
| Tab, dock left or right | 14 x 64 | `collapsedSize` |
| Tab, dock top or bottom | 64 x 14 | `collapsedSize` |
| Home, signed in | 364 x fitting (fallback 326) | `fallbackHeight` |
| Home, signed out | 364 x fitting (fallback 250) [unverified: the sign-in notice adds height, so signed-out should be taller; the fallback is used only until the content reports its height] | |
| Live dictation / translation | 364 x 312 | design-spec 10.3 (311.7) |
| Live meeting | 364 x 417 | |
| Live translate meeting | 364 x 362 | |
| Meeting prompt | 364 x 229 | `MeetingSuggestionView` comment |
| Outcome, dictation, one-line result | 364 x 169 | `EdgeCommandOutcomeView` comment |
| Outcome, meeting | 364 x 117 | |

- Width is `DS.Panel.width` (364) in every expanded state.
- Home, prompt and outcome take their measured content height, capped at the work-area height.
- Live panels use the fixed heights above. The meeting landing header uses its measured height.
- Padding `DS.Panel.padding` 12. Block gap `DS.Panel.blockGap` 10. Border 1 epx `line` inside the shape. (Home uses `separator` for the border.)

## 3. Docking

### 3.1 Dock model

- A dock is an edge (`left`, `right`, `top`, `bottom`) and an offset. The offset is the centre of the panel along that edge.
- Default: right edge, vertical centre of the work area.
- Persist edge and offset (`edgePanelDockEdge`, `edgePanelDockOffset` on the Mac).
- Windows: also persist the monitor (device name from `MONITORINFOEX.szDevice`). Store the offset in epx from the work-area start of that monitor, not in global coordinates. Global coordinates change when monitors move. [new]
- If the saved monitor is gone, use the monitor under the pointer and clamp the offset.
- The Mac uses a bottom-left origin. Windows uses top-left. Convert `top`/`bottom` and `minY`/`maxY` when porting the formulas.

### 3.2 Frame from dock

For a panel of size (w, h) in the work area (`MONITORINFO.rcWork`, never the full monitor):

| Edge | x | y |
|---|---|---|
| left | work.left | clamp(offset - h/2, work.top, work.bottom - h) |
| right | work.right - w | clamp(offset - h/2, work.top, work.bottom - h) |
| top | clamp(offset - w/2, work.left, work.right - w) | work.top |
| bottom | clamp(offset - w/2, work.left, work.right - w) | work.bottom - h |

The panel touches the work-area edge. There is no gap. The taskbar is outside the work area, so a bottom dock sits on the taskbar.

### 3.3 Drag to re-dock

- Drag starts on the tab, on the home header, on the live header or on the prompt header, after 2 epx of movement.
- During the drag the window follows the pointer. The cursor offset in the window stays the same. Phase updates must not move the window during a drag.
- On release: pick the nearest edge of the work area of the monitor under the pointer (smallest distance from each panel side to the matching work-area side). The offset becomes the panel centre along that edge. Save it. Then place the window with 3.2.
- The collapsed tab moves to the new place with a 240 ms frameEase move. Expanded panels snap. On Windows both may snap if a moved window flickers [unverified].
- A drag never collapses the panel and never auto-hides the tab.
- Tooltip on the live header: "Drag to attach to another screen edge" / "Перетягніть до іншого краю екрана".

### 3.4 Monitors and DPI

- The panel opens on the monitor under the pointer when no dock is saved; otherwise on the saved monitor.
- Process DPI awareness: per-monitor v2 (`DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2`) in the app manifest.
- On `WM_DPICHANGED` use the suggested rect for one frame, then compute the frame again with 3.2 at the new scale.
- On `WM_DISPLAYCHANGE` and on work-area change (`WM_SETTINGCHANGE` with `SPI_SETWORKAREA`, taskbar moved or auto-hidden), compute the frame again.

## 4. Edge tab (collapsed)

Anatomy:

| Part | Spec |
|---|---|
| Shape | Rounded on the side away from the edge, radius 10; square on the docked side (flush) |
| Fill | Mac `.regularMaterial`. Windows: solid `panel` at 92% opacity [unverified value], drawn by the app (see 9.2) |
| Border | 0.5 pt `tintBorder` (Windows: 1 epx) |
| Grip (idle) | Capsule 3 x 24 (vertical dock) or 24 x 3 (horizontal dock). Mac fill: gradient `accent` to system pink, with an `accent` glow (45%, radius 5). Windows: solid `accentFill` [proposal: the gradient and glow read as decoration; open question 6] |
| Red dot (live minimized) | Circle 8, `Color.red`, glow red 45% radius 4. Replaces the grip. |
| Accessibility name | Idle: "Open Diduny quick actions" / "Відкрити швидкі дії Diduny". Live minimized: "Show live recording panel" / "Показати панель поточного запису" |
| Tooltip | Idle: "Open Diduny quick actions". Live minimized: "Click to restore live transcript" / "Натисніть, щоб повернути транскрипцію наживо" |
| AutomationId | `commandPanel.tab` |

Behaviour:

- Pointer enters the idle tab → home opens (hover expand). Click does the same.
- Pointer enters the red-dot tab → nothing. Only a click restores the live panel. (`EdgeCommandPanelMinimizedLivePolicy`.)
- The tab never takes keyboard focus and never shows a focus ring (mouse only).
- Press feedback: M11.

### 4.1 Auto-hide and edge reveal

- 3 s after the tab shows, it hides (`EdgeCommandPanelAutoHidePolicy.delay`). This applies to the idle tab and the red-dot tab.
- It does not hide when: the pointer is over it, a drag runs, the panel is expanded, the live panel is expanded, or a picker menu or popup is open. Then it checks again after another 3 s.
- Hide = fade to opacity 0 in 250 ms and ignore the mouse. The Mac does not order the window out, because that loses the material mask. Windows: fade with the layered-window alpha or the Composition root opacity, then `ShowWindow(SW_HIDE)` [proposal: Windows has no such mask problem].
- Reveal: when the tab is hidden, watch the pointer. If the pointer is within 2 epx of the docked edge of the monitor where the tab was (full monitor rect, not work area), show the tab again (fade in 150 ms) and start the 3 s timer again.
- A hidden red-dot tab comes back as the red-dot tab, never as the idle tab.
- Windows pointer watch: a 50 ms timer with `GetCursorPos` while hidden [proposal]. Do not install a `WH_MOUSE_LL` hook for this. Stop the timer when the tab shows.

## 5. Anatomy

All labels: EN / UK from `Localizable.strings`. "[new]" = no UK string yet, translation proposed. "[missing UK]" = the Mac has the English key but no UK entry.

### 5.1 Shared parts

| Part | Spec |
|---|---|
| Panel header | Icon tile 28 (`iconTile`, radius 8, `accentFill`, white glyph 15), title `headline` in `text`, status line `caption` under it, trailing controls |
| Status line | Live: 7 epx `accent` dot + text in `text`. Plain: `secondary`, no dot. Error: `no` |
| Icon button | 26 x 26, radius 7, `chip` fill, glyph 11 semibold `secondary` (hover `text`). Kinds: close (`xmark`, name "Close" / "Закрити"), minimize (`minus`, name "Hide recording panel" / "Приховати панель запису") |
| Header link | 23 high, radius 6, `accentText`, `meta` [unverified font] |
| Picker field, stacked | 42 high, radius 8, label `fieldLabel` `secondary`, value `contentStrong`, chevron 9 `accentText`. Inside a pair: value 12, side padding 8 |
| Picker field, static | Same look, no chevron, not a button |
| Panel button | 38 high, radius 8, `headline`. Primary: `accentFill`, white text. Secondary: `chip`, `text` |
| Stop button | 38 high, `accentFill`. Left: white square 10 (radius 2), "Stop" / "Зупинити" `headline`, under it the cancel hint `footnote` ("Cancel: Esc ×3" / "Скасувати: Esc ×3"). Right: keycap 20 high, radius 5, `keycap` font (shortcut that also stops) |
| Copy button | Secondary panel button. "Copy" / "Копіювати" → "Copied" / "Скопійовано" (M17) |
| Copy new (meetings) | Split button: "Copy new" / "Копіювати нове" + chevron menu with "Copy all" / "Копіювати все". After a copy: "Copied" for 1.2 s, then "Copy new". With nothing new: accessibility value "Nothing new" / "Нічого нового" |
| Progress row | 38 high (replaces the controls row after Stop). Line in `meta` `secondary`, bar 4 high, radius 2, track `chip`, fill `accent` (M16) |
| Transcript box | `box` fill, radius 8, padding 10, `content` text, fixed height (120 dictation, 170 meeting), scrolls, text selectable |
| Calm box | Same box, centred title `body` + detail `meta` `secondary` (max width 230) |
| Result box | Same box, grows with the text up to 170, then scrolls |
| Waveform circle | 38 circle, `tint` fill. Recording: 5 level bars (3 wide, base heights 8/13/18/13/8, gap 3, `accent`, unlit bars 35% opacity, M15). Other phases: phase glyph 15 semibold `accent` (`checkmark` after paste, `exclamationmark` on error, else the mode icon). Name "Audio level" / "Рівень звуку" |
| Timer | `caption` `secondary`, "mm:ss". Silence countdown replaces it in `warn`: "Stopping in 5s" / "Зупинка через 5 с" |
| Notice row | `tint` fill, radius 8, text `callout`, small accent button |
| Warning line | `meta` `warn` text + bold `accentText` link |

### 5.2 Command home (`commandPanel.home`)

Reference screenshot: `panel.home`.

Top to bottom:

1. **Header**: tile with `mic` (glyph 14), title "Diduny". Trailing: link "Recordings" / "Записи" (opens main window, Recordings), link "Settings" / "Налаштування" (opens Settings > Modes), close icon button (tooltip "Hide quick actions" / "Приховати швидкі дії"; collapses to the tab). The header is a drag handle.
2. **Fields row** (two stacked pickers, gap 8):
   - "Engine" / "Рушій". After a pick in this menu the label is "Engine, this session" / "Рушій, цей сеанс". Value: the picked engine, else the Transcribe default.
   - "Translate into" / "Перекласти на". Value: language name. Default from Settings; English if not one of the 60 cloud languages. Menu opens to the right edge (trailing).
3. **Sign-in notice** (signed out only): "Sign in to use Diduny Cloud." / "Увійдіть, щоб користуватися Diduny Cloud." + button "Sign in" / "Увійти" (opens Account).
4. **Tiles** 2 x 2, gap 8. Each tile: `card` fill, radius 8, padding 9 x 10, glyph 16 `accent`, title `contentStrong`, caption `caption` `secondary`. Hover fill `tint` (M12). Press M11. If the tile's engine differs from the Engine field, the caption names it.

   | Tile | EN / UK | Glyph | Caption EN / UK | AutomationId |
   |---|---|---|---|---|
   | Transcribe | Transcribe / Транскрибувати | `mic` | Voice → text / Голос → текст | `commandPanel.tile.transcribe` |
   | Translate | Translate / Перекласти | `globe` | Voice → {language} / Голос → {мова} | `commandPanel.tile.translate` |
   | Record meeting | Record meeting / Записати зустріч | `person.2` | System + mic / Система + мікрофон | `commandPanel.tile.recordMeeting` |
   | Translate meeting | Translate meeting / Перекладати зустріч | `person.2` | Live · EN ↔ UK / Наживо · EN ↔ UK, or After Stop · EN ↔ UK / Після Stop · EN ↔ UK | `commandPanel.tile.translateMeeting` |

   A tile click while that mode records toggles it (stops).
5. **Batch files & URLs** link (centred) / "Пакет файлів і посилань". P9: hide in v1.
6. **Update row** (only while an update downloads or waits): status text `meta` `secondary`, and "Restart to update" / "Перезапустити й оновити" primary button. Windows: Velopack status [unverified wording].

Engine menu groups (`CommandHome.engineMenu`):

| Group | Rows |
|---|---|
| (none) | "As in Settings" / "Як у Налаштуваннях", subline "Each mode uses its own default" / "Кожен режим має свій типовий" |
| "Cloud" / "Хмара" | Cloud engines. Disabled rows say why: "Diduny quota used up" / "Квоту Diduny вичерпано" |
| "On this Mac" / "На цьому Mac" | Local engines. Windows: "On this PC" / "На цьому ПК" [new]. Open question 3 (local engines in v1). Disabled: "Not on this Mac" → "Not on this PC" / "Недоступно на цьому ПК" [new] |
| (none) | "Providers..." / "Провайдери...", subline "Compare engines, add a key" / "Порівняти рушії, додати ключ". Opens Settings > Providers |

Rules: an engine that needs a key it does not have, or needs other hardware, has no row. The pick lives in memory only. It never writes Settings. A pick that stops being usable goes back to "As in Settings". Apple Speech is not on Windows (DECISIONS #7).

Translate into menu: "Your languages" group, then all 60 cloud languages A-Z, with a search field (`PickerMenuModel.languages`).

### 5.3 Meeting prompt (`commandPanel.prompt`)

Reference screenshot: `panel.prompt`. Size 364 x 229. Accessibility name "Meeting recording suggestion" / "Пропозиція запису зустрічі".

1. Header: tile `person.2`, title "Looks like a meeting started" / "Схоже, почалася зустріч", status "Record it?" / "Записати її?", close button (= Not now). Drag handle.
2. Segments (track 34, segments 30): "Local" / "Локально", "Cloud" / "Хмара", "Record only" / "Лише запис". Cloud is disabled when the cloud is not available. Preset from Settings > Modes > Meeting "Starts in"; Cloud falls back to Local when not available. A pick here does not write Settings.
3. Engine field, stacked: "Engine" / "Рушій", or "Transcript after Stop" / "Транскрипт після зупинки" on Record only. Static when only one engine fits.
4. Switch row (23 high): "Keep suggesting when a meeting starts" / "Пропонувати запис, коли починається зустріч" (`meta` `secondary`) + toggle (M10). This writes the setting.
5. Buttons: "Not now" / "Не зараз" (secondary, Esc), "Start recording" / "Почати запис" (primary, Enter).

v1 note: the Mac detects meetings from the calendar and from running apps. Calendar is P7 [unverified: which detector feeds the prompt in Windows v1 is defined in the meeting spec].

### 5.4 Live panel (`commandPanel.live`)

Shell, top to bottom: header, mode content, optional mic notice (`meta` `warn`), optional "Paste and close automatically" / "Автоматично вставити й закрити" checkbox (only after paste), controls row.

Header (all modes): tile with the mode glyph (translate meeting adds the globe badge 14 at -4/-4), title, status, timer, minimize button (tooltip "Hide to edge tab" / "Згорнути до бічної вкладки"). After paste the timer and minimize go away.

Controls row (weights 1 : 1.2): Copy (meetings: Copy new) + Stop. After paste, or during the background hand-off, Stop becomes "Close" / "Закрити". After Stop, while finishing, the row becomes the progress row (M3).

Titles (`LivePanelState.title`):

| Mode | Title EN / UK | Glyph | AutomationId |
|---|---|---|---|
| Dictation | Dictating / Диктування | `mic` | `livePanel.dictation` |
| Dictation with translation output | Translating / Переклад | `globe` | `livePanel.dictationTranslation` |
| Meeting | Recording meeting / Запис зустрічі | `laptopcomputer` | `livePanel.meeting` |
| Translate meeting | Translating meeting / Переклад зустрічі | `captions.bubble.fill` + globe badge | `livePanel.meetingTranslation` |

Status line (`LivePanelState.status`, meeting from `MeetingPanelState.status`):

| Phase / connection | Status EN / UK | Style |
|---|---|---|
| starting | Starting / Запуск | plain |
| recording, connected | Recording live / Запис наживо | live (dot) |
| recording, connecting | Connecting / Підключення | plain |
| recording, reconnecting | Reconnecting / Повторне підключення | plain |
| recording, failed | Recording offline / Запис без мережі | plain |
| recording, disconnected | Recording / Запис | plain |
| recording, engine has no live text | Recording · no live text / Запис · без живого тексту (meeting: "Recording, no live text" / "Запис, без живого тексту") | plain |
| translate meeting, connecting | Recording · connecting... / Запис · підключення... | plain |
| finalizing | Finalizing / Завершення | plain |
| processing | Formatting / Форматування | plain |
| pasted | Complete / Завершено | plain |
| error | the error message | error (`no`) |
| info | the info message | plain |

Progress line after Stop: dictation "Finishing the last words..." / "Дописуємо останні слова..."; meetings "Saving the recording..." / "Зберігаємо запис...". Dictation has no real fraction: the bar fills linearly over 1.4 s and waits at 95% until the text arrives.

#### 5.4.1 Dictation and dictation translation

Reference screenshots: `live.dictation`, `live.translation`.

1. Row: waveform circle 38 + pair of fields (0.95 : 1.05, gap 6):
   - "Output" / "Результат": "Original" / "Оригінал" or a language. Menu: "Original" (subline "Your words, no translation" / "Ваші слова, без перекладу"), "Translate into: your languages" / "Перекласти: ваші мови", then all languages A-Z, with search. Static after Stop.
   - "Engine" / "Рушій": the session engine. A pick switches the engine and keeps the text so far. Static when switching is not possible.
2. Caption line (`meta` `secondary`), from `EngineCaptions.dictationPanelCaption`. Translation examples: "Live translation" / "Переклад наживо"; "Text and translation by Diduny after Stop" / "Текст і переклад від Diduny після Stop"; "You see your words. The translation by Diduny is pasted after Stop" / "Ви бачите свої слова. Переклад від Diduny вставляється після Stop". When the preview passed its limit: "Translation after Stop" / "Переклад після Stop". After a voice command: "Set by voice ·" / "Задано голосом ·" + link "Undo" / "Скасувати".
3. Engine switch line (when switching): "Connecting to {engine}..." / "Підключення до {engine}...", "The rest of the text comes after Stop." / "Решта тексту з'явиться після «Стоп».", "The rest is translated after Stop." / "Решту буде перекладено після «Стоп».".
4. Transcript box 120. Empty: "Listening…" / "Слухаємо…" in `secondary`. A spoken command is highlighted (`accentText` on `tint`, bold). Lines "Command:" / "Команда:" and, after paste, "Removed command:" / "Прибрана команда:".
   - Calm box instead when the engine has no live text and there is no text yet: "Recording" / "Запис" + "No live text with {engine}. The text is pasted after Stop." / "{engine} не показує текст наживо. Текст вставиться після «Стоп»."
5. Controls: Copy (enabled when there is text) + Stop. Stop keycap = the dictation shortcut (Windows default "R-Alt ×2" [unverified label format]); translation keycap "R-Shift ×2" [unverified]. Stop accessibility hint: "Stop and process recording. {keycap} also stops. Esc ×3 cancels" / "Зупинити й обробити запис. …".

#### 5.4.2 Meeting

Reference screenshots: `live.meeting.cloud`, `live.meeting.local`.

1. Row: waveform circle + two captioned segment groups. Group "Live text" / "Текст наживо" (caption `fieldLabel`): "Local" / "Локально", "Cloud" / "Хмара". Group "After Stop" / "Після Stop": "Record only" / "Лише запис". A segment switch during recording changes the engine from now on.
2. Engine block: stacked field "Engine" / "Рушій" (Record only: "Transcript after Stop" / "Транскрипт після зупинки"). With meeting translation on, a "Translate" / "Перекласти" field sits next to it (value a pair or "Off" / "Вимкнено"). Caption under it (`meta`): segment caption, or "Live · both directions · speaker labels" / "Наживо · в обидва боки · мітки мовців".
   - Engine menu on Record only: "On this Mac, recommended" (Windows: "On this PC, recommended" / "На цьому ПК, рекомендовано" [new]) and "Cloud".
3. Warning lines (any that apply):
   - Battery: "On battery, live text on this Mac drains it fast." + "Use Cloud" / "Перейти на Хмару". Windows text: "On battery, live text on this PC drains it fast." [new]
   - Offline: "No internet. Recording continues." / "Немає інтернету. Запис триває." + "Use Local" / "Перейти на Локально".
   - Quota: "Diduny quota used up. Recording continues without live text." / "Квоту Diduny вичерпано. Запис триває без тексту наживо."
   - Switch failed: "Couldn't switch. Still on {segment}." / "Не вдалося перемкнути. Режим лишається: {segment}." + "Try again" / "Спробувати ще раз". Also the sign-in, key and no-model variants in `MeetingSwitchText.swift`.
4. Transcript box 170. Lines: speaker label ("Speaker 1" / "Мовець 1", `captionStrong` `accentText`), text, markers (`caption` `secondary`, for example "12:04 · now Cloud"), gap notes ("No live text for 2 min. It goes into the transcript after Stop."). Calm box on Record only with no text: "Recording without live text" / "Запис без живого тексту" + "Pick Local or Cloud to see text from now on." / "Вибери Локально або Хмару, щоб бачити текст відтепер."
5. Controls: Copy new + Stop (keycap "Ctrl+Alt+M").

Keyboard in the segment groups: arrows move focus only (a switch may cut live text or open a socket). Space or Enter commits. Arrow past the end moves to the next group.

#### 5.4.3 Translate meeting

Open question 5 (v1 or later).

1. Row: waveform circle + "Between" / "Між" (pair, 0.475 of the width) and "Engine" (0.525).
2. Caption line + link "Show original text" / "Показати оригінал" ↔ "Hide original text" / "Сховати оригінал" (150 ms easeOut fade of the original lines).
3. Transcript box 170 with speaker turns, translated text, optional original lines; or calm box "Recording" + detail.
4. Controls: Copy new + Stop.

### 5.5 Outcome card (`commandPanel.outcome`)

The outcome replaces the live view when the recording reaches `pasted`. It swaps in at once (no M1 slide), so both button sets never show together.

1. Header: the logo badge (disc 28) instead of an icon tile. Title and subtitle below. Close button.
   - Logo: dictation → done (check badge, M8 pulse on appear). Meeting → ring spins while the transcript is made, then closes with one pulse when ready. Error → red ring.
2. Dictation: result box (up to 170) + Copy and "New recording" / "Новий запис".
3. Meeting: progress bar (subtitle as label) + "Open recording" / "Відкрити запис" (primary; disabled without a recording id) and "New recording".
4. Header only: when there is nothing more to say than "done".

Titles:

| Flow / delivery | EN / UK |
|---|---|
| dictation, pasted | Dictated and pasted / Надиктовано і вставлено |
| translation, pasted | Translated and pasted / Перекладено і вставлено |
| meeting, pasted | Meeting ended and pasted / Зустріч завершено і вставлено |
| meeting, copied | Meeting saved / Зустріч збережено |
| dictation or translation, copied | Copied / Скопійовано |
| error | Meeting stopped / Зустріч зупинено |

Subtitles: "7 s · also in Recordings" / "7 с · також у Записах"; "Translated into English · 7 s" / "Перекладено: English · 7 с"; "6 min 22 s · making the transcript..." / "6 хв 22 с · готуємо транскрипт..."; "… · transcript ready" / "… · транскрипт готовий"; "… · transcript ready, translated EN ↔ UK" / "… · транскрипт готовий, переклад EN ↔ UK". A notice text replaces the subtitle and then the card stays until closed.

Lifetime: after a paste the card closes in 800 ms. "Copied" (auto-paste off or paste failed) stays until close, New recording or the next recording. A notice stays until closed.

Meeting landing (instead of the card when a meeting is saved and the header logo lands): header only, status "Saving the recording..." with the logo rim arc, then the done line ("Transcribing in background" / "Транскрибуємо у фоні" or the outcome title), one pulse, and the panel goes 680 ms later.

Background hand-off: status "Transcribing in background", transcript area "The transcript will appear in Recordings." / "Транскрипт з'явиться в Записах.", right button "Close", closes after 2 s.

### 5.6 Error and info

- Error: status line in `no` with the message, waveform circle shows `exclamationmark`. Closes after 3 s.
- Info: plain status with the message, 1.5 s, then back to the earlier phase if a recording runs.
- Mid-recording info while minimized does not restore the panel.

## 6. Behaviour rules

- **Hover expand**: pointer enters the idle tab → home. Pointer leaves the expanded home → wait 450 ms; if the pointer is still outside, no drag runs and no picker menu or popup is open, collapse to the tab.
- **After a menu closes**: if the pointer is already outside the panel, run the collapse check, because no "leave" event will come.
- **Live and prompt never collapse on hover.**
- **Recording start** (hotkey or tile): the full live panel shows at once. The Mac does not morph here, because the microphone start can block the main thread for up to 10 s. Then the logo entrance plays (6.1). On Windows the audio start must not run on the UI thread; keep the same visual rule.
- **Start minimized**: if Settings says the live transcript modal is off, the recording starts as the red-dot tab (`shouldStartLiveFeedbackMinimized`) [unverified: setting names on Windows are in the settings spec].
- **Minimize**: the live panel folds to the red-dot tab. Recording goes on. Only a click restores it; the restore is the tab-to-panel morph.
- **Stop**: content fades (100 ms), then the panel folds to the tab, unless an outcome card takes over.
- **Minimized and done**: if the panel is minimized and the result is not pasted, the panel just closes to the idle tab (no stuck red dot).
- **Notch**: not on Windows. Ignore every `recordingFeedbackSurface == .notch` branch.

### 6.1 Logo entrance

At a recording's start (`entrance == .immediate`) only:

- The panel is fully drawn first.
- A mask grows from a 28 epx circle over the header icon tile (12, 12 from the top-left) to the full rounded rectangle, 240 ms easeOut.
- The app logo on a disc (window background colour, 0.5 border `tintBorder`, logo 18/28 of the disc) sits on top and fades out in 140 ms.
- Reduce motion: an opacity fade 0 to 1 in 120 ms instead.
- A resize or hide during the entrance ends it at once.
- Windows: `CompositionPathGeometry` + `PathKeyFrameAnimation` as a geometric clip on the content root (06 section 5.5).

## 7. Keyboard

The panel is pointer-first. The person is dictating into another app, so the panel must never take focus by accident.

| Key | Where | Effect | Mac source |
|---|---|---|---|
| Esc ×3 | Global (hook, observed, not swallowed) | Cancels the recording | shortcuts.json `cancel` |
| Dictation / translation / meeting shortcuts | Global | Stop the running mode (the keycap on Stop shows which) | shortcuts.json |
| Ctrl+Enter | Global, only while recording | Force submit: stop, paste, then Enter | DECISIONS |
| Ctrl+Alt+B | Global, only while a meeting records | Add chapter (marker line) | DECISIONS |
| Tab / Shift+Tab | In the panel after the person activated it | Moves focus. The focus ring shows only after Tab was pressed (`KeyboardFocusRing`); a click hides it | `KeyboardFocusRing.swift` |
| Enter / Esc | Meeting prompt, when it has focus | Start recording / Not now | `.keyboardShortcut(.defaultAction/.cancelAction)`, `onExitCommand` |
| Up / Down / Enter / Esc | Open picker menu | Move, pick, close. Typing goes to the search field. IME composition is not broken by these keys | `FloatingSurfacePanel.sendEvent` |
| Arrows, Space/Enter | Meeting segments | Arrows move focus; Space or Enter commits | `MeetingLiveContent` |

Windows rules:

- A click on a panel button does not activate it (`WS_EX_NOACTIVATE`, `MA_NOACTIVATE`). Buttons work on the first click. (The Mac needed `acceptsFirstMouse` for the same reason.)
- Opening a picker menu that has a search field activates the menu window only, so typing reaches the search. On close, give the foreground back to the window that had it before (`GetForegroundWindow` saved at open, `SetForegroundWindow` at close) [unverified: foreground lock rules allow it because the user clicked].
- Keyboard activation: a click on a non-button area of the meeting prompt or the home panel activates the panel for the keyboard (save `GetForegroundWindow`, `SetForegroundWindow` on the panel). Enter and Esc then act on the prompt, and Tab moves through the home. Clicks on buttons (tiles, Copy, Stop, close) never activate. Never activate while dictation records. If dictation starts while the panel is active (tile or hotkey), give the foreground back to the saved window first, then capture the paste target, then start recording. When the panel collapses or the prompt closes, give the foreground back to the saved window. [proposal]
- Alt access keys are not used in the panel (Alt is a dictation gesture key).
- Narrator: each control has `AutomationProperties.Name` from the labels above and `AutomationProperties.AutomationId` from the Mac identifiers (`commandPanel.*`, `livePanel.*`, `prompt.*`, `outcome.*`). Status changes raise a live-region notification (`AutomationProperties.LiveSetting="Polite"`) on the status line.

## 8. Motion per state change

| Change | Motion | Values |
|---|---|---|
| Tab → home (hover) | Cross-fade tab out, panel in; window grows from the tab frame | 200 ms easeOut cross-fade; frame 340 ms frameEase. Windows: see 8.3 |
| Home → tab | Cross-fade; frame back to the tab | same |
| Home ↔ prompt ↔ live ↔ home (content swap) | M1 + M2 | 220 ms easeOut, offset 16 from the docked edge; height 220 ms easeInOut |
| Live content first show | M1 does not run for live (it could freeze half way). Blocks reveal: header, content, controls rise 4 and fade in | 220 ms easeOut, 40 ms apart; skeleton fades 200 ms |
| Recording start | Logo entrance | 6.1 |
| Live → outcome | Instant swap (no M1) | - |
| Outcome appears | Logo spring appear + M8 pulse | 06 section 5.3 |
| Stop → progress row | M3 instant; bar M16 | 200 ms linear per update |
| Copy → Copied | M17 | 160 ms easeOut |
| Copy new chevron in/out | move from trailing + fade | 220 ms easeInOut |
| Segment change | M9 | 180 ms easeOut |
| Picker menu open / close | M4 / M5 | 180 ms easeOut, scale 0.95 at trigger corner / instant |
| Popup open / close | M6 / M7 | 200 / 150 ms |
| Tile hover | M12 | 150 ms easeOut |
| Any press | M11 | 120 ms, 0.97 |
| Level meter | M15 | 100 ms easeOut |
| Show original toggle | fade | 150 ms easeOut |
| Collapsed re-dock after drag | move | 240 ms frameEase |
| Auto-hide / reveal | opacity | 250 / 150 ms |
| Stop fold | content fade, then collapse | 100 ms delay |

### 8.1 Reduce motion

M1 becomes a 120 ms fade with no offset. M2 is instant. The tab-to-panel morph becomes a direct show with a 150 ms opacity fade. The reveal cascade is a 120 ms fade. The logo entrance is a 120 ms fade. Springs and M8 do not play. Read `UISettings.AnimationsEnabled` (06 section 5.6).

### 8.2 What never animates

Live panel content updates (new transcript text, status text, timer) redraw in place. The outcome replacing the live view is instant.

### 8.3 Windows rule: fixed window, motion inside

The Mac animates the window frame (M2, the 340 ms tab morph). On Windows, animating `SetWindowPos` frame by frame stutters and fights DWM. Rule:

- The window changes size only in one step, at the start of a change. The docked edge stays where it is.
- All motion runs inside the window on the Composition layer: M1 translation and opacity, the reveal cascade, the logo entrance clip, the springs.
- Growing (for example tab → home): the window takes the new size at once. The content animates in from the docked edge (M1 offset + opacity). The panel surface itself fades in 150 ms.
- Shrinking (for example home → tab): the content animates out (opacity 150 ms), then the window takes the small size.
- M2 (animated height) is not used on the acrylic edge panel. The height changes in one step, as with Reduce Motion on the Mac. [Open question 1: accept this, or ask for an inner clip animation, which shows plain acrylic outside the clip during the 220 ms.]
- The small overlays (tab, paste mark) are transparent windows sized to their largest state, so their shape can animate freely inside.

## 9. Windows implementation

### 9.1 Edge panel window

- One top-level window for tab, home, prompt, live and outcome, like the Mac (`EdgeCommandPanel`). [Alternative: a separate small window for the tab, because the tab and the panel use different materials (9.2). Open question 2.]
- Extended styles: `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST`. Style `WS_POPUP`. No caption, no taskbar button, not in Alt+Tab.
- Show with `ShowWindow(hwnd, SW_SHOWNOACTIVATE)` and `SetWindowPos(hwnd, HWND_TOPMOST, ..., SWP_NOACTIVATE)`. Never `Activate()`.
- Handle `WM_MOUSEACTIVATE` → `MA_NOACTIVATE`.
- WinUI 3: create the `Window`, get the HWND (`WindowNative.GetWindowHandle`), set the styles before the first show, set `AppWindow.IsShownInSwitchers = false`, use `OverlappedPresenter` with `SetBorderAndTitleBar(false, false)`, `IsResizable = false`, `IsAlwaysOnTop = true` [unverified: WinUI may reset ex-styles on show; set them again after the first `SW_SHOWNOACTIVATE`].
- Stays above full-screen apps? The Mac uses `.fullScreenAuxiliary`. Windows: topmost stays above maximized windows; above exclusive full-screen games it does not show [accepted].
- Per-monitor DPI v2 (3.4).
- Hit testing: the whole window is the panel, so no click-through is needed for expanded states. The tab window is exactly the tab size.
- The pointer leave check uses `TrackMouseEvent(TME_LEAVE)` plus the 450 ms timer.

### 9.2 Materials

| Surface | Windows material | Radius |
|---|---|---|
| Edge panel (home, prompt, live, outcome) | Acrylic: `SystemBackdrop = new DesktopAcrylicBackdrop()` (or `DesktopAcrylicController` with tint `panel`, tint opacity 0.85, luminosity 0.9 [unverified values]) | 8 px system corner (`DWMWCP_ROUND`) |
| Edge panel inner parts (boxes, tiles, buttons) | Solid tokens over the acrylic | Mac radii |
| Edge tab, paste mark, other small overlays | Transparent window (no backdrop), the shape drawn by the app with a solid semi-opaque `panel` fill (about 92% [unverified]) | Own radius (tab 10, flush on the docked side) |
| Picker menu | Transparent window, solid `card` fill, 1 epx `line` border, shadow | 8 (`menu`) |
| Popup | Transparent window, solid `panel` fill, 1 epx `line` border, shadow | 12 (`popup`) |
| Windows 10 | No acrylic backdrop on this window kind and no rounded corners (DECISIONS #5): solid `panel` fill, square corners | 0 |
| High contrast or "Transparency effects" off | Solid fill (06 section 2.4) | as above |

The Mac panel itself uses a solid `panel` fill, not a material. Acrylic on Windows is a platform choice (DECISIONS #11, window behaviour follows Windows). Text contrast over acrylic must still meet 4.5:1; the high tint opacity gives that [unverified: measure on a white and a black wallpaper].

Read "Transparency effects" from `UISettings.AdvancedEffectsEnabled`. When off, use the solid fill.

### 9.3 Picker menus and popups

- Own transparent `WS_EX_TOOLWINDOW | WS_EX_TOPMOST` window, placed with `FloatingSurfacePlacement`: menu 4 epx below the trigger (above if there is no room), aligned to the trigger's leading or trailing edge, 16 epx from the work-area edges.
- Close on: pick, Esc, click on the trigger, click elsewhere in the app, click in another app, focus loss, another surface opens.
- While a menu or popup is open, the panel never collapses or auto-hides.

### 9.4 Threads

- UI thread: layout and input only. Audio start, sockets and file work run elsewhere.
- Animations run on the Composition thread, so a busy UI thread does not freeze them (the Mac moved the logo entrance to Core Animation for the same reason).
- The keyboard hook posts to the UI thread and never waits on it (`shared/shortcuts.json` rules).

## 10. Acceptance checks

Run each at 100% and 150% scale, light and dark, EN and UK, on Windows 11. Run 1-12 on Windows 10 22H2 too and write down what differs.

1. First launch → the tab shows on the right edge, centred in the work area, 14 x 64 epx, flush with the edge.
2. Wait 3 s with the pointer away → the tab fades out. Move the pointer to the right screen edge → the tab comes back within 100 ms.
3. Hover the tab → home opens, 364 epx wide; the caret stays in Notepad; Notepad still has focus (`GetForegroundWindow`).
4. Move the pointer away from home → it collapses 450 ms later. Move back in within 450 ms → it stays open.
5. Open the Engine menu, move the pointer outside the panel → the panel stays open. Close the menu with Esc → the panel collapses.
6. Drag the home header to the top edge and release → the panel docks to the top, flush; after restart the tab is on the top edge at the same place.
7. Drag to a second monitor with another scale and release → the tab docks there at the right size; unplug that monitor → the tab moves to the main monitor, inside the work area.
8. Move the taskbar to the left → a left-docked tab sits right of the taskbar, not under it.
9. Press the dictation gesture in Notepad → the live dictation panel shows at once with the logo entrance; Notepad keeps focus; dictated text pastes into Notepad.
10. While dictating, click Copy → the label reads "Copied"; Notepad keeps focus.
11. Click minimize → the panel becomes the red-dot tab; recording goes on; hover the tab → nothing; click it → the live panel comes back with the text so far.
12. Leave the red-dot tab 3 s → it hides; touch the edge → the red-dot tab (not the idle tab) comes back.
13. Stop with auto-paste on → outcome "Dictated and pasted" shows with the logo spring and pulse, and closes after 800 ms.
14. Stop with auto-paste off → outcome "Copied" stays until close or New recording.
15. Start a meeting (Ctrl+Alt+M) → "Recording meeting" panel 364 x 417; segments "Local", "Cloud", "Record only" with group captions; Stop keycap shows Ctrl+Alt+M.
16. Disconnect the network during a cloud meeting → status "Recording offline" or "Reconnecting"; warning line "No internet. Recording continues." with "Use Local".
17. Use an account with no quota → the Engine menu shows Diduny Cloud disabled with "Diduny quota used up"; the meeting warning line shows the quota text.
18. Press Esc three times during a recording → the recording is cancelled; the app under the panel got all three Esc.
19. Meeting prompt shows → click "Not now" → it goes and "Keep suggesting" keeps its value; next time click into the prompt and press Enter → recording starts.
20. Tab through the home after clicking in it → a focus ring appears only after the first Tab; a click hides it.
21. Narrator on → each tile, field and button reads its name from section 5; status changes are announced.
22. Animation effects off → no slide, no spring, no logo mask; all changes are fades of 150 ms or less.
23. High contrast on → the panel is a solid system colour; text is never grey; the tab grip is solid Highlight.
24. UK language → no label in the panel is cut or wraps to a third line at 364 epx (especially "Копіювати нове ⌄", the Stop cancel hint and the tile captions).
25. Busy UI thread for 2 s during a content swap (test hook) → the swap animation still runs smoothly.
26. Compare screenshots with the reference ids `panel.home`, `panel.prompt`, `panel.tab`, `live.dictation`, `live.translation`, `live.meeting.cloud`, `live.meeting.local` → layout, sizes and colours match within 2 epx (fonts differ: Inter vs SF Pro).

Reference ids not captured yet (proposed for `WindowsHandoffScreenshotTests`): `panel.home.signedOut`, `panel.tab.live`, `live.meetingTranslation`, `live.meeting.recordOnly`, `live.dictation.progress`, `live.error`, `outcome.dictation`, `outcome.meeting`.

## 11. Open questions

1. Accept that the acrylic edge panel changes height in one step on Windows (no M2), with motion only inside (8.3)?
2. One window for tab and panel (as on the Mac), or a separate tab window so the tab keeps its own solid shape while the panel uses acrylic (9.1, 9.2)?
3. Local engines in the v1 Engine menu ("On this PC")? (Same as 05 open question 3.)
4. Translate meeting tile and live panel in v1? (Same as 05 open question 5.)
5. Stop keycap text on Windows: "R-Alt ×2", "Right Alt ×2" or a key glyph? The UK strings mix "Stop", «Стоп» and «зупинки» for the same button, and mix "ви" and "ти" forms ("Увійди…", "Вибери…"). Fix on Windows or keep the Mac strings?
6. The idle tab grip uses a gradient (accent to pink) with a glow. Keep it on Windows, or use a solid `accentFill` grip?
7. Which meeting detector feeds the meeting prompt in Windows v1, since the calendar is P7?
