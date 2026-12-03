# 06 Design system and motion

The Windows app uses the same brand, tokens and motion as the Mac app (DECISIONS #11). Window behaviour follows Windows. This file gives every token value. The machine-readable copy is [`shared/tokens.json`](../../../shared/tokens.json). Generate the XAML resource dictionary from that file. Do not type values by hand.

Sources:

- `Diduny/Features/DesignSystem/DesignTokens.swift` (`DS.*`)
- `Diduny/Features/DesignSystem/MotionPolicy.swift`
- `Diduny/Resources/Assets.xcassets/*.colorset`
- `Diduny/Features/DesignSystem/PickerField.swift` (`DS.Field`), `PickerMenu.swift` (`DS.Menu`), `PopupShell.swift` (`DS.Popup`)
- `Diduny/Features/PasteMark/LogoBadgeView.swift` (the two springs)

Related specs: [04](04-edge-panel-and-live-panel.md) uses these tokens for the panels. [05](05-recordings-and-main-window.md) uses them for the main window and the tray.

## 1. Units

- A Mac point (pt) is one Windows effective pixel (epx). At 100% scale 1 epx = 1 physical pixel.
- WinUI XAML works in epx. Use the numbers as they are.
- Win32 calls (`SetWindowPos`, `SetWindowRgn`, hit tests) work in physical pixels. Multiply by `GetDpiForWindow(hwnd) / 96`. Round the result to whole pixels.
- The Mac has some fractional sizes (23.4, 14.8, 17.2). On Windows round them to whole epx (23, 15, 17). Keep the total of a stacked field at 42.
- Durations are milliseconds.

## 2. Colours

Each role has a light and a dark value. The app follows the Windows app theme (`Application.RequestedTheme` from `UISettings.GetColorValue(UIColorType.Background)`), unless Settings overrides it [unverified: the Mac has no theme override in v1 pages].

### 2.1 Roles from the colour assets

| Role (`DS.Palette`) | Asset | Light | Dark | Use |
|---|---|---|---|---|
| `accent` | BrandAccentDeep | `#C42A4D` | `#E8486B` | Accent glyphs, status dot, level meter, progress fill |
| `accentFill` | BrandAccentFill | `#C42A4D` | `#D2365A` | Any fill with white text or glyph: primary button, Stop, icon tile, selected sidebar row |
| `accentText` | BrandAccentText | `#AE2143` | `#FF8FA6` | Accent text, links, chevrons, speaker labels |
| `tint` (= `tintSoft`) | BrandTintSoft | `#FCEDF1` | `#3A2129` | Tile hover, waveform circle, notice row, command highlight |
| `tintBorder` | BrandTintBorder | `#E73B5E` at 18% | `#FF5C7E` at 25% | Edge tab border, logo disc border |
| `window` | SurfaceWindow | `#F6F6F8` | `#232326` | Main window content |
| `sidebar` | SurfaceSidebar | `#E6E6EA` | `#2A2A2D` | Main window sidebar |
| `panel` | SurfacePanel | `#F4F4F6` | `#2B2B2E` | Edge panel, live panel, popups |
| `chip` | SurfaceChip | `#E4E4E8` | `#3A3A3E` | Secondary buttons, icon buttons, segment track, skeleton, progress track |
| `box` | SurfaceBox | `#EBEBEF` | `#202023` | Transcript, calm and result boxes, popup body |
| `card` | SurfaceCard | `#FFFFFF` | `#2F2F32` | Menus, command tiles, shortcut field |
| `line` | Hairline | `#D9D9DE` | `#3A3A3E` | 1 pt borders |
| `text` | TextPrimary | `#1D1D1F` | `#F5F5F7` | Primary text |
| `secondary` | TextSecondary | `#63636A` | `#A6A6AD` | Secondary text, captions, field labels |
| `ok` | StatusOk | `#1B7A35` | `#4CC270` | Success text and glyph |
| `okFill` | StatusOkFill | `#1B7A35` | `#1F8A3E` | Fill behind a white check |
| `no` | StatusNo | `#B02A22` | `#FF8075` | Error text and glyph |
| `warn` | StatusWarn | `#8F5600` | `#E3A53A` | Warning lines, silence countdown, mic notice |
| (PRO badge) | ProBadgeBg / ProBadgeText | `#F7ECD4` / `#9A7B24` | `#3A331F` / `#E0C36A` | Sidebar PRO badge |
| (app accent) | AccentColor | `#E73B5E` | `#FF5C7E` | Asset accent. On Windows do not use the user's system accent colour for brand parts. Use these tokens. |

XAML needs `#AARRGGBB`. `tokens.json` has an `argb` field for each value. For example `tintBorder` light is `#2EE73B5E`.

### 2.2 Derived and system colours

| Role | Mac | Light | Dark | Note |
|---|---|---|---|---|
| `cardBorder` | `Color.primary.opacity(0.08)` | black 8% `#14000000` | white 8% `#14FFFFFF` | Settings cards |
| `separator` | `Color.primary.opacity(0.08)` | black 8% | white 8% | Separators, command home border |
| `cardFill` | `NSColor.controlBackgroundColor` | `#FFFFFF` | `#1E1E1E` [unverified] | Settings card fill |
| Live red dot | `Color.red` | `#FF3B30` | `#FF453A` [unverified] | Minimized-live dot on the edge tab |

### 2.3 Recording type colours

From `Recording.RecordingType.brandColor` (`Core/Models/Recording.swift`). The Mac uses Apple system colours. The hex values are the documented Apple values [unverified: check against a screenshot].

| Type | Mac | Light | Dark |
|---|---|---|---|
| voice | `BrandAccentDeep` | `#C42A4D` | `#E8486B` |
| translation | `.teal` | `#30B0C7` | `#40C8E0` |
| meeting | `.orange` | `#FF9500` | `#FF9F0A` |
| meetingTranslation | `.blue` | `#007AFF` | `#0A84FF` |
| fileTranscription | `.brown` | `#A2845E` | `#AC8E68` |
| YouTube source | `.red` | `#FF3B30` | `#FF453A` |

### 2.4 High contrast

When `AccessibilitySettings.HighContrast` is true, do not use the brand palette. Map each role to a system colour resource. WinUI updates these when the theme changes.

| Role | High contrast resource |
|---|---|
| `window`, `sidebar`, `panel`, `box`, `card`, `chip` | `SystemColorWindowColor` |
| `text`, `secondary` | `SystemColorWindowTextColor` (no grey text) |
| `line`, `separator`, `cardBorder`, `tintBorder` | `SystemColorWindowTextColor`, 1 epx |
| `accentFill` (primary button, Stop, selected row, icon tile) | `SystemColorHighlightColor` fill, `SystemColorHighlightTextColor` text and glyph |
| `accent`, `accentText`, links | `SystemColorHotlightColor` |
| `tint` (hover) | `SystemColorHighlightColor` with `SystemColorHighlightTextColor` |
| Secondary button | `SystemColorButtonFaceColor` fill, `SystemColorButtonTextColor` text, 1 epx border |
| Disabled | `SystemColorGrayTextColor` |
| `ok`, `no`, `warn` | `SystemColorWindowTextColor`. The state must also show as a glyph or a word, never by colour only. |
| Acrylic | Off. Use a solid `SystemColorWindowColor` fill. |
| Edge tab grip gradient, live red dot | Solid `SystemColorHighlightColor` |
| Shadows | None |

Focus visuals stay on in high contrast (WinUI draws them in `SystemColorHighlightColor`).

## 3. Spacing, radii and sizes

### 3.1 Spacing (`DS.Space`)

Only these steps: `xs` 4, `sm` 8, `md` 12, `lg` 16, `xl` 24.

### 3.2 Radii (`DS.Radius`)

The Mac draws every radius with `style: .continuous` (a squircle). WinUI `CornerRadius` is circular. Use the same numbers. The small shape difference is accepted.

| Token | Value | Token | Value |
|---|---|---|---|
| card | 12 | panelButton | 8 |
| sidebarRow | 6 | stopGlyph | 2 |
| panel | 12 | keycap | 5 |
| popup | 12 | iconButton | 7 |
| iconTile | 8 | tile | 8 |
| field | 8 | headerLink | 6 |
| menu | 8 | progressBar | 2 |
| menuRow | 5 | notice | 8 |
| segmentTrack | 8 | searchField | 6 |
| segment | 6 | shortcutField | 6 |
| box | 8 | smallButton | 6 |
| keyInput | 7 | cloudColumnHeader | 8 |
| sidebarFooter | 8 | previewTile | 8 |
| levelBar | 3 | previewDrawing | 6 |
| edge tab (not in DS) | 10 | | |

Windows rule for top-level surfaces: the edge panel window uses the system corner, 8 px (`DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND`). The Mac panel radius 12 is not used for that window. Small overlays (edge tab, paste mark, picker menus, popups) are transparent windows that draw their own shape with the Mac radius. See 04 section 9.

### 3.3 Control sizes (`DS.Size`)

| Token | Value | Token | Value |
|---|---|---|---|
| fieldInline | 30 | menuRow | 25 |
| fieldStacked | 42 (5 + 15 label + 17 value + 5) | menuRowWithSubline | 38 |
| segmentTrack | 34 (2 + 30 + 2) | menuRowWithTwoLineSubline | 51 |
| segment | 30 | menuGroupHeader | 23 (Mac 23.4) |
| panelButton | 38 | searchField | 27 |
| iconButton | 26 | tileOneLine | 47 |
| iconTile | 28 | tileTwoLines | 62 |
| badge | 14, offset -4 right and bottom | headerLink | 23 |
| waveformCircle | 38 | shortcutFieldHeight / MinWidth | 25 / 58 |
| keycapHeight | 20 | expander | 26 |
| statusDot | 7 | trash | 24 |
| progressBar | 4 | keyInput | 30 |
| panelHitTarget | 38 | sidebarFooter | 32 |
| transcriptDictation | 120 | micLevel | 90 x 6 |
| transcriptMeeting | 170 | mark / legendMark | 20 / 16 |
| resultMaxHeight | 170 | boxPadding | 10 |
| calmDetailMaxWidth | 230 | stopGlyph | 10 |

Glyph sizes (`DS.Size.symbol*`): tile 16, header 15, home header 14, small 12, icon button 11, badge 10, chevron 9. On Windows use the Fluent icon size nearest above: 16 for 14-16, 12 for 9-12 [unverified: Fluent ships 10, 12, 16, 20, 24, 28, 32, 48].

### 3.4 Panel, field, menu, popup, layout

| Group | Values |
|---|---|
| Panel (`DS.Panel`) | width 364, padding 12, block gap 10, border 1 (inside the shape), content width 338 |
| Field (`DS.Field`) | inline side padding 10; stacked padding 5 vertical, 9 horizontal; in a pair 8 horizontal; column gap 4; chevron 9; disabled opacity 0.5 |
| Pair layout | two fields at 0.95 : 1.05, gap 6 |
| Menu (`DS.Menu`) | width 262, max height 320, padding 4, row width 252, row padding 5 vertical, gap to trigger 4, screen inset 16 |
| Popup (`DS.Popup`) | width 460, body max height 300, body padding 10, list max height 260, gap to trigger 8, screen inset 16 |
| Layout (`DS.Layout`) | sidebar 238, page padding 24, column max 840 (outer 888), wide column max 1200, setting row min height 44 |

## 4. Type

The Mac uses SF Pro at 13 pt body. Windows uses the bundled Inter font (DECISIONS #11). Inter at the same size looks larger than SF Pro, but Windows body text is 14 and Windows has no half sizes. The Windows scale below is a re-tune, not a copy [unverified: check each row on the reference screenshots].

Rules:

- Weights 400 (Regular) and 600 (SemiBold) only.
- No .5 sizes on Windows.
- Body 14.
- SF Pro Rounded (keycap, shortcut field) becomes Inter with tabular numbers (`tnum`). Inter has no rounded design.
- Use the line heights below with `LineStackingStrategy="BlockLineHeight"`.

| Style (`DS.Font`) | Mac size / weight | Windows size / weight / line height | Where |
|---|---|---|---|
| settingsTitle | 20 / 600 | 20 / 600 / 28 | Settings page title |
| groupHeading | 15 / 600 | 16 / 600 / 22 | Settings group heading |
| headline | 13 / 600 | 14 / 600 / 20 | Panel title, panel buttons |
| body | 13 / 400 (lead line 19.5) | 14 / 400 / 20 | Body text, calm box title |
| content | 12.5 / 400 (line 18.1; popup lists 21.25) | 13 / 400 / 19 | Transcript, result, menu rows, popup lists, search |
| contentStrong | 12.5 / 600 | 13 / 600 / 19 | Stacked field value, tile title |
| callout | 12 / 400 | 13 / 400 / 18 | Notice row text |
| calloutStrong | 12 / 600 | 13 / 600 / 18 | Settings buttons, status words, table header |
| shortcutField | 12 / 600 rounded | 13 / 600 / 18, `tnum` | Shortcut field |
| meta | 11.5 / 400 (line 16.7) | 12 / 400 / 17 | Caption line, warning, inline field label, popup foot |
| segment | 11.5 / 600 | 12 / 600 / 16 | Mode segments |
| caption | 11 / 400 | 12 / 400 / 16 | Status line, timer, tile caption, markers |
| captionStrong | 11 / 600 | 12 / 600 / 16 | Speaker label, column headers |
| fieldLabel | 10.5 / 400 | 11 / 400 / 15 | Stacked field label, segment group caption |
| footnote | 10 / 400 | 11 / 400 / 14 | Cancel hint under Stop |
| keycap | 10 / 600 rounded | 11 / 600 / 14, `tnum` | Stop keycap |

Risk: the larger Windows sizes must still fit the 364-wide panel. The Mac width was set so that "Копіювати нове ⌄" and "Зупинити · Скасувати: Esc ×3 · ⌥⌘M" fit (comment on `DS.Panel.width`). Spec 04 acceptance check 24 tests this.

## 5. Motion

### 5.1 Curves

| Id | Cubic bezier | Mac | WinUI Composition |
|---|---|---|---|
| easeOut | (0.23, 1, 0.32, 1) | `DS.Motion.easeOut(_:)` | `compositor.CreateCubicBezierEasingFunction(new(0.23f, 1f), new(0.32f, 1f))` |
| easeInOut | (0.77, 0, 0.175, 1) | `DS.Motion.easeInOut(_:)` | `CreateCubicBezierEasingFunction(new(0.77f, 0f), new(0.175f, 1f))` |
| frameEase | (0.32, 0.72, 0, 1) | window frame moves only (not an M token) | `CreateCubicBezierEasingFunction(new(0.32f, 0.72f), new(0f, 1f))` |
| linear | - | `.linear` | `compositor.CreateLinearEasingFunction()` |

Create each easing function once per compositor and reuse it.

`reduced` = linear opacity fade, 120 ms (`DS.Motion.reduced`). This is what "opacity fade" means in the table below.

### 5.2 Motion tokens M1-M18

Parameters: `slideOffset` 16, `popScale` 0.95, `pulseScale` 1.15, `pressScale` 0.97, `fieldPressScale` 0.99, `copiedHold` 1200 ms.

| Id | Name | Duration | Curve | Reduce motion | What moves |
|---|---|---|---|---|---|
| M1 | contentSwap | 220 | easeOut | opacity fade | Panel content swap (home, prompt, live, outcome). New content moves `slideOffset` from the docked edge to 0 and fades in. Old content leaves at once. |
| M2 | panelHeight | 220 | easeInOut | instant | Panel height during M1. The docked edge stays fixed. See 04 section 8.3 for the Windows rule. |
| M3 | inPlaceChange | 0 | instant | instant | Same content redrawn: Stop to progress row, picker change, sign-in toggle |
| M4 | menuOpen | 180 | easeOut | opacity fade | Picker menu: opacity 0 to 1, scale `popScale` to 1, centre point at the trigger corner |
| M5 | menuClose | 0 | instant | instant | Picker menu close |
| M6 | popupOpen | 200 | easeOut | opacity fade | Popup: opacity and scale from `popScale`, centre point at the trigger centre |
| M7 | popupClose | 150 | easeOut | opacity fade | Popup: opacity and scale to `popScale`, then remove |
| M8 | successPulse | 400 | easeOut | skip | Scale 1 to 1.15 (200 ms) to 1 (200 ms) |
| M9 | segmentSelection | 180 | easeOut | instant | Segment fill and text colour cross-fade |
| M10 | switch | native | native | native | WinUI `ToggleSwitch` animates itself |
| M11 | press | 120 | easeOut | skip | Press scale 0.97 (picker fields 0.99) |
| M12 | tileHover | 150 | easeOut | same | Tile fill `card` to `tint` |
| M13 | hover | 0 | instant | instant | Field border, link underline, menu row hover |
| M14 | expander | 180 | easeOut | instant | Chevron rotation 0 to 180 degrees |
| M15 | levelMeter | 100 | easeOut | instant | Level bars follow the real level |
| M16 | progress | 200 | linear | same | Progress bar width per update |
| M17 | copyLabel | 160 | easeOut | instant | "Copy" to "Copied" label |
| M18 | rowStates | 0 | instant | instant | Local model rows and key popup states |

Reduce motion values: "same" = same animation; "opacity fade" = 120 ms linear opacity only; "instant" = no animation; "skip" = the effect does not show; "native" = the control decides.

### 5.3 The two springs

Both are in the logo badge (`LogoBadgeView.swift`). The badge shows in the outcome header and in the meeting landing header (04 section 5.5).

| Id | Mac | Use | Windows |
|---|---|---|---|
| logoAppear | `.bouncy(duration: 0.28, extraBounce: 0.2)` | Badge appears: scale 0.4 to 1, opacity 0 to 1. Hide is easeIn 150 ms. Reduce motion: easeInOut 150 ms opacity only. | `SpringVector3NaturalMotionAnimation` on `Scale`, `Period` 280 ms, `DampingRatio` 0.5 [unverified] |
| logoPhase | `.bouncy(duration: 0.3, extraBounce: 0.15)` | Phase to done: scale 1 to 1.15, check badge scales in from 0.2. Reduce motion: instant. | `SpringVector3NaturalMotionAnimation`, `Period` 300 ms, `DampingRatio` 0.55 [unverified] |

[unverified] SwiftUI `.bouncy` has bounce 0.3 plus `extraBounce`. Damping ratio is taken as 1 - bounce. Check by side-by-side video.

Use `SpringScalarNaturalMotionAnimation` for opacity if you animate it with the spring. Opacity is not springy on the Mac; use the easeOut curve for opacity.

### 5.4 Other timings in the panels

These are not M tokens but they are in code. They are in `tokens.json` under `motion.panelTimings`.

| Timing | Value | Source |
|---|---|---|
| Tab to panel cross-fade | 200 ms easeOut | `EdgeCommandPanelContentView.setExpanded` |
| Tab to panel frame morph | 340 ms frameEase | `morphPanel` |
| Collapsed tab re-dock move | 240 ms frameEase | `position()` |
| Conceal (auto-hide) / reveal | 250 ms / 150 ms opacity | `concealPanel`, `revealPanelIfConcealed` |
| Live content reveal cascade | 220 ms easeOut, 40 ms between blocks, rise 4 pt; hide 100 ms | `LivePanelView.reveal` |
| Skeleton fade | 200 ms easeOut | `LivePanelView` |
| Logo entrance (path morph) | 240 ms easeOut; logo fade 140 ms | `EdgeCommandPanelLogoEntrance` |
| Stop fold delay | 100 ms | `dismissLiveFeedback` |
| Hover-out collapse delay | 450 ms | `setHovering(false)` |
| Tab auto-hide | 3000 ms | `EdgeCommandPanelAutoHidePolicy.delay` |
| Outcome auto-hide after paste | 800 ms; "Copied" stays | `outcomeAutoHideDelay` |
| Error / info auto-hide | 3000 / 1500 ms | `showError`, `showInfo` |
| Background hand-off | 2000 ms | `showBackgroundHandoff` |
| Header landing dismiss | 680 ms | `PasteMarkPlan.timeline.fadeStart` |
| Dictation progress fill | 1400 ms to 95% | `StopProgressTiming` |
| "Show original" fade | 150 ms easeOut | `TranslateMeetingPanelContent` |
| Copy new chevron | 220 ms easeInOut | `CopyNewButton` |
| Paste mark timeline | appear 180, ring close 200, glide 220, pulse 400, fade start 680, fade 150 (reduced: 120, 120, 0, 0, 680, 150) | `PasteMarkPlan.timeline` |

### 5.5 WinUI implementation

- Run all motion on the Composition layer (`ElementCompositionPreview.GetElementVisual`). Do not use Storyboards for these tokens. Composition runs off the UI thread, so a busy UI thread (audio start) does not freeze it. This matches the Mac reason for Core Animation in `EdgeCommandPanelLogoEntrance`.
- Durations: `animation.Duration = TimeSpan.FromMilliseconds(token.durationMs)`.
- Translation: enable `ElementCompositionPreview.SetIsTranslationEnabled(element, true)` and animate `Translation`.
- Scale with a centre point: set `visual.CenterPoint` to the anchor (trigger corner for M4, trigger centre for M6) before the animation.
- Opacity, scale, translation: `ScalarKeyFrameAnimation` / `Vector3KeyFrameAnimation` with two key frames and the token's easing.
- M8: one `Vector3KeyFrameAnimation`, 400 ms, key frames at 0.5 (1.15) and 1.0 (1.0), easeOut on each.
- M9, M12: colour change. Use `ColorKeyFrameAnimation` on a `CompositionColorBrush`, or a XAML `BrushTransition` with the same duration [unverified: BrushTransition has no custom easing].
- M14: `RotationAngleInDegrees` key frames 0 to 180.
- M15: `ScalarKeyFrameAnimation` on each bar's `Scale.Y`, restarted on each level update.
- Path morphs: the logo entrance (circle to rounded rectangle) uses `CompositionPathGeometry` and a `PathKeyFrameAnimation` on `Path`. Both paths need the same number and kind of segments. Build both as 4 cubic Bézier arcs plus 4 lines (a circle is the rounded rectangle with radius = half the side) [unverified: Win2D `CanvasGeometry` builds them]. Apply it as a `CompositionGeometricClip` on the panel's root visual.
- Two springs: `SpringVector3NaturalMotionAnimation` (section 5.3).
- Interruption: a new animation on the same property replaces the old one from the current value. Do not snap back to the start value.

### 5.6 Reduce motion

- Read `new Windows.UI.ViewManagement.UISettings().AnimationsEnabled`. False means reduce motion. (Settings > Accessibility > Visual effects > Animation effects.)
- Read it again on `WM_SETTINGCHANGE` with `SPI_SETCLIENTAREAANIMATION`, and on `UISettings.ColorValuesChanged` [unverified: no direct change event].
- One source, like `MotionPreference.current` on the Mac. Pass the value into views and controllers so tests can set it.
- Debug and test builds accept `--ui-testing-reduce-motion` (same name as the Mac).
- Apply the per-token rule from 5.2. For panel timings in 5.4: cascade, morph and logo entrance become a 120-150 ms opacity fade. Springs follow 5.3.

## 6. Icons

The Mac uses SF Symbols. Windows uses Fluent System Icons (DECISIONS #11). Use the `Microsoft.FluentUI.System.Icons` font or the `FluentIcons.WinUI` package [unverified: pick one; the font is the smaller dependency].

Rules:

- Regular style by default. Use Filled where the SF Symbol is `.fill`.
- Size per section 3.3 glyph sizes.
- Colour from tokens, never from the icon.
- Every Fluent name below is a proposal. Check each name in the Fluent catalogue before use [unverified].

### 6.1 Panels (04)

| SF Symbol | Where | Fluent |
|---|---|---|
| `mic` | Home header tile, Transcribe tile, dictation live header | Mic Regular |
| `mic.fill` | Voice recording type | Mic Filled |
| `globe` | Translate tile, translation header, globe badge | Globe Regular |
| `person.2` | Meeting tiles, meeting prompt header | People Regular |
| `laptopcomputer` | Meeting live header (`RecordingMode.icon`) | Laptop Regular |
| `captions.bubble.fill` | Translate meeting live header | ClosedCaption Filled |
| `tray.full` | Batch action (P9) | Tray Item Add Regular [unverified] |
| `xmark` | Close icon button | Dismiss Regular |
| `minus` | Minimize icon button | Subtract Regular |
| `chevron.down` | Picker fields, Copy new, links | Chevron Down Regular |
| `checkmark` | Waveform circle after paste, menu row selected | Checkmark Regular |
| `exclamationmark` | Waveform circle on error | Error Circle Regular |
| `checkmark.circle.fill` | Logo badge done | Checkmark Circle Filled |
| `exclamationmark.triangle.fill` | Warning lines | Warning Filled |
| `wifi.exclamationmark` | Offline notes | Wifi Warning Regular |
| `magnifyingglass` | Menu search field | Search Regular |

### 6.2 Main window, tray, Recordings, onboarding, settings (05)

| SF Symbol | Where | Fluent |
|---|---|---|
| `square.grid.2x2` | Overview | Grid Regular |
| `waveform` | Recordings; processing tray state | Sound Wave Circle Regular [unverified] |
| `gearshape` | General | Settings Regular |
| `slider.horizontal.3` | Modes & shortcuts | Options Regular |
| `calendar` | Meetings | Calendar Regular |
| `waveform.and.mic` | Audio | Mic Sparkle Regular [unverified] |
| `cpu` | Engines | Developer Board Regular |
| `key.horizontal` | Providers | Key Regular |
| `person.crop.circle` | Account | Person Circle Regular |
| `info.circle` | About | Info Regular |
| `doc.text`, `doc.on.clipboard`, `text.book.closed`, `keyboard`, `chart.bar.xaxis` | Deferred sections | Document Text, Clipboard, Book Open, Keyboard, Data Bar Vertical |
| `waveform.badge.mic` | Tray: dictation recording | Mic Pulse Regular [unverified] |
| `character.bubble.fill` | Tray: translation recording | Translate Regular |
| `laptopcomputer.and.arrow.down` | Tray: meeting recording | Laptop Regular plus record dot [unverified] |
| `person.3.fill` | Meeting recording type | People Team Filled |
| `doc.fill`, `doc.richtext.fill` | File type | Document Filled |
| `play.fill` / `pause.fill` | Playback | Play Filled / Pause Filled |
| `trash` | Delete | Delete Regular |
| `doc.on.doc` | Copy | Copy Regular |
| `arrow.clockwise`, `arrow.triangle.2.circlepath` | Retry, process again | Arrow Clockwise, Arrow Sync |
| `arrow.uturn.backward` / `.forward` | Undo / redo | Arrow Undo / Arrow Redo |
| `xmark.circle.fill`, `xmark.circle` | Clear field, error | Dismiss Circle Filled / Regular |
| `checkmark.circle` | Done step | Checkmark Circle Regular |
| `exclamationmark.circle` | Error note | Error Circle Regular |
| `hand.raised` | Permission step | Hand Left Regular |
| `record.circle` | Record | Record Regular |
| `cloud` | Cloud engine | Cloud Regular |
| `link`, `arrow.up.right.square` | External link | Link, Open Regular |
| `plus` | Add | Add Regular |
| `clock` | Time | Clock Regular |
| `person.crop.circle.badge.exclamationmark` | Signed-out account | Person Warning Regular |
| `text.cursor` | Paste target | Text Cursor Regular [unverified] |
| `line.3.horizontal` | Drag handle | Re Order Dots Vertical Regular |
| `chevron.left` / `chevron.right` | Back, disclosure | Chevron Left / Chevron Right |

Dropped with their Windows features: `accessibility` (no Accessibility step on Windows), `macwindow`, notch icons.

### 6.3 Tray icon sizes

The tray icon is a bitmap, not a font glyph.

| Scale | Size |
|---|---|
| 100% | 16 x 16 |
| 125% | 20 x 20 |
| 150% | 24 x 24 |
| 200% | 32 x 32 |
| 250% | 40 x 40 |
| 300% | 48 x 48 |

- Ship one `.ico` per state with all six frames. Load it with `LoadIconMetric(..., LIM_SMALL, ...)` so Windows picks the frame for the current DPI.
- Make a light-taskbar set and a dark-taskbar set. Read `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\SystemUsesLightTheme` and change the set on `WM_SETTINGCHANGE`.
- In high contrast use a single-colour set (white on black, black on white).
- States and their order are in 05 section 2.

## 7. Acceptance checks

1. Generate the XAML resource dictionary from `shared/tokens.json` → each colour, radius, size and type style in this file is present with the same value.
2. Light theme, open the edge panel → panel fill is `#F4F4F6`, border `#D9D9DE`, primary text `#1D1D1F` (pixel pick at 100% scale, acrylic off).
3. Dark theme → panel fill `#2B2B2E`, Stop fill `#D2365A`, link text `#FF8FA6`.
4. Turn on a high contrast theme → no brand colour shows; the primary button uses the Highlight colours; text is never grey.
5. Measure the panel at 100% scale → 364 px wide; at 150% → 546 px wide.
6. Measure a stacked picker field → 42 epx high; a panel button → 38 epx; the waveform circle → 38 epx.
7. Body text in Settings → Inter 14 Regular. Panel title → Inter 14 SemiBold. No text uses a .5 size.
8. Stop keycap and shortcut field → digits use tabular figures (`tnum`).
9. Record M1 at 60 fps → content moves 16 epx from the docked edge in 220 ms with the easeOut curve; old content is gone in the first frame.
10. Open a picker menu → it scales from 0.95 at the trigger corner in 180 ms; close → it is gone in the next frame.
11. Copy in the live panel → the label changes in 160 ms; the meeting Copy button reads "Copy new" again after 1.2 s.
12. Settings > Accessibility > Animation effects off → M1 is a 120 ms fade, M8 does not play, the logo entrance is a fade, the springs do not overshoot.
13. Load the UI thread with a 2 s busy loop during a content swap → the Composition animation still runs smoothly.
14. Outcome after a paste → the logo badge appears with a visible overshoot (spring) and then pulses once (M8).
15. Tray at 100%, 150% and 200% → the icon is sharp, with no scaling blur; light and dark taskbars use their own set.
16. Each icon in section 6 → the Fluent glyph exists in the shipped icon font (build-time check).
