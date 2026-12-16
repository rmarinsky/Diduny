# Diduny Motion System

Source of truth for SwiftUI and AppKit motion tokens in `Diduny/Features/DesignSystem/DesignTokens.swift` (`DS.Motion`) and `MotionPolicy.swift`.

## Tokens

| Token | Curve | Duration | Reduced Motion |
|---|---|---|---|
| `DS.Motion.easeOut` | `cubic-bezier(0.23, 1, 0.32, 1)` | 100 to 220 ms | `DS.Motion.reduced` (120 ms opacity fade) |
| `DS.Motion.easeInOut` | `cubic-bezier(0.77, 0, 0.175, 1)` | 220 ms | Instant |
| `DS.Motion.popScale` | Scale 0.95 to 1.0 | 180 to 220 ms | Opacity only |
| `DS.Motion.pressScale` | Scale 0.97 on press | 120 ms | Skip |
| `DS.Motion.pulseScale` | Scale 1.0 to 1.15 to 1.0 (single pulse) | 400 ms | Skip |

## Animation Register

| ID | Surface / Task | Trigger | Motion | Reduced Motion |
|---|---|---|---|---|
| M1 | Command panel content swap | Mode or state change | Slide `slideOffset` (16 pt) + fade, 220 ms `easeOut` | 120 ms opacity fade |
| M2 | Panel window height morph | Content height change | 220 ms `easeInOut`, docked edge fixed | Instant |
| M3 | In-place redraw | Picker update, Stop to progress | Instant | Instant |
| M4 / M5 | Picker menu open / close | Button click or keyboard | Open: 180 ms `easeOut` from `popScale` at trigger; Close: instant (0 ms when opened by keyboard) | Opacity fade / instant |
| M6 / M7 | Floating popup open / close | Button click | Open: 200 ms `easeOut` from `popScale`; Close: 150 ms `easeOut` | Opacity fade |
| M8 | Success checkmark (`PanelIconTile` `.ok`) | Dictation pasted, meeting saved, permission granted | Single pulse `1.0 -> 1.15 -> 1.0`, 400 ms `easeOut` (never loops) | Skip |
| M9 | Mode segment selection | Segment press | 180 ms `easeOut` cross-fade | Instant |
| M10 | Native switch | Toggle press | System native | System native |
| M11 | Press feedback | Primary/secondary button press | `scale(0.97)` (`fieldPressScale` 0.99), 120 ms `easeOut` | Skip |
| M12 / M13 | Hover feedback | Pointer hover | Tile: 150 ms `easeOut`; Field/row/link: instant | Same / instant |
| M14 | Disclosure expander chevron | Toggle details (including 5-min meeting reminder) | Rotate 0 to 180 deg, 180 ms `easeOut` | Instant |
| M15 | Live audio level meter | Real microphone level update | Bar height 100 ms `easeOut` | Instant |
| M16 | Progress bar | Progress update | 200 ms linear | Same |
| M17 | Copy confirmation label | Copy press | 160 ms `easeOut` | Instant |
| M18 | Table / key row state | Async state change | Instant | Instant |
| M19 | Floating 5-min reminder & Permission Navigator entrance | Reminder due / System Settings opened | Scale `0.95 -> 1.0` + fade (+ 6 pt slide for top-right reminder), 220 ms `easeOut` | 120 ms opacity fade |
| M20 | Edge tab reveal / retreat (`slideTabIn` / `slideTabOut`) | Pointer rests 150 ms on the docked screen edge (300 ms when the menu bar is hidden: full screen); pointer leaves tab and edge for 450 ms | In: slide out from the edge + fade, 220 ms `easeOut`; out: slide back + fade, 180 ms `easeOut`. No reveal while a mouse button is held | 120 ms opacity fade |
| M21 | → key in the rewrite offer after a paste (`ArrowKey`) | The offer opens next to the pasted text | Two pulses `1.0 -> 1.15 -> 1.0`, 400 ms `easeOut` each, then rest (never loops) | Skip |
| - | Clipboard History palette (`Shift+Cmd+V`) | Keyboard shortcut | Instant (0 ms; high-frequency keyboard task) | Instant |
