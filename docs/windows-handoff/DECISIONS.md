# Windows port: decisions

Roman's decisions, 2-3 Dec 2026. Agents treat this file as binding. If a decision blocks the work, ask Roman.

| # | Topic | Decision |
|---|---|---|
| 1 | Stack | C# / .NET 10 / WinUI 3 (Windows App SDK 2.x), unpackaged, self-contained. Win32 through CsWin32 for hooks, overlays, input and audio. |
| 2 | Distribution | Direct download only. Velopack updates from GitHub Releases. No Microsoft Store. |
| 3 | Signing | Signer is a Ukrainian FOP. Use an OV code-signing certificate on a cloud HSM (for example SSL.com eSigner or Certum SimplySign). Sign every exe, dll and installer, each with a timestamp. Before each release, submit the files to Microsoft WDSI as a software developer. |
| 4 | Versions | Separate versions: `v*` for the Mac and `win-v*` for Windows. The proxy gets an `X-App-Platform` header and a minimum version per platform. |
| 5 | Minimum OS | Windows 11 is the main target. Windows 10 22H2 is best effort: full-system loopback, no Mica, no rounded corners. |
| 6 | Repo | Add `windows/` and `shared/`. The Mac app stays in `Diduny/`. |
| 7 | Dropped on Windows | Calendar read from a browser page, Apple Speech, notch mode. A top-center pill is deferred. |
| 8 | Phases | v1 = P0-P4: skeleton, dictation + edge panel + simple Recordings list, voice translation + selection actions, meeting recording, release. Then P5 dictation depth, P6 meeting depth, P7 calendar and views, P8 Papuga, P9 batches, files, URLs, YouTube and grouping. |
| 9 | Shortcut audit | No keymap audit against other apps: conflicts depend on each user. Exclude only system shortcuts (Win+*, Alt+Tab, Ctrl+Alt+Del, Win+Space, Win+H, the Game Bar Win+Alt chords, and the language-switch pair). Every shortcut can be rebound. |
| 10 | Shortcuts (v4) | Modifier gestures are the main way, as on the Mac. See the table below. |
| 11 | UI and motion | Brand, tokens and motion match the Mac. Window behavior follows Windows (caption buttons on the right, close hides to the tray, primary button on the left in dialogs, toasts). Bundle the Inter font, use Fluent System Icons and Diduny's own sounds. |

## Shortcuts v4 (defaults, all can be rebound)

| Action | Mac | Windows default |
|---|---|---|
| Dictation | Right Option: hold, or tap twice | **Right Alt**: hold to talk, or tap twice for hands-free. Fires only when Right Alt is pressed and released with no other key in between, so AltGr+letter still types. If another key arrives after a hold already started dictation (AltGr held over 1 s before the letter), the hook cancels that dictation, discards its audio, pastes nothing and passes the key through. The hook drops the synthetic Left Ctrl that AltGr sends (scancode 0x21D). |
| Instant voice translation | Right Shift tap twice | **Right Shift tap twice** (toggle). No hold: an 8-second Shift hold opens the Filter Keys prompt. |
| Translate in place | ⌥⌘ tap twice | **Left Ctrl + Left Alt tap twice**. AltGr ignored. A menu-mask key is sent so Alt does not open menus or KeyTips. |
| Swap the layout of the selection | ⌥⇧ tap twice | **Ctrl+Shift tap twice**. If Windows uses Ctrl+Shift to switch layouts (`HKCU\Keyboard Layout\Toggle`, missing value = default), the hook swallows the second switch. Convert then sets the foreground window's layout to the converted text's layout itself (`WM_INPUTLANGCHANGEREQUEST`), so the toggles from the taps do not decide the end layout. After 150 ms it reads `GetKeyboardLayout` of the foreground thread; if the window rejected the change, it retries once, then shows the hint "Layout not switched" and logs a count (no text). |
| Cancel | Esc ×3 | **Esc ×3**, observed, never swallowed |
| Meeting | ⌘⌥M | **Ctrl+Alt+M** (physical Left Ctrl + Left Alt through the hook, so AltGr+M still types µ on de-DE) |
| Translate selected text (backend) | ⌘⌥T | Ctrl+Alt+T |
| Meeting translation | ⇧⌥⌘M | No default (panel tile). Long chords are not used. |
| Add chapter | ⌘⌥B | Ctrl+Alt+B, active only while a meeting records |
| History palette | ⌘⌥H | Ctrl+Alt+H |
| Force submit | ⌘↩ | Ctrl+Enter, only while recording. After the paste it sends Enter. It sends Ctrl+Enter only to apps on an allow-list (Outlook sends the mail, Word inserts a page break). |

## Mac parity rules (3 Dec, from the spec review)

Where Roman did not decide otherwise, Windows does what the Mac code does. The spec agents found these points:

| Topic | Rule for Windows |
|---|---|
| Clipboard after dictation | As on the Mac: the text stays on the clipboard, marked so it stays out of clipboard history (Windows: the `ExcludeClipboardContentFromMonitorProcessing` and `CanIncludeInClipboardHistory=0` formats). The clipboard is saved and restored only for translate in place (400 ms) and Convert (500 ms). |
| Diduny's own sounds in meeting audio | As on the Mac: they are not excluded. Full-system loopback is the default on Windows 10 and 11. |
| Sleep during a meeting | As on the Mac: the meeting ends and is marked for recovery. It does not continue after wake. |
| Right Alt and the menu bar | The hook sends the menu-mask key after a Right Alt gesture too, because a lone Alt opens menus on en-US. |
| T, H and B chords | Like M: physical Left Ctrl + Left Alt through the hook, so AltGr+letter still types. |
| Convert in v1 | It works on its own (a character map between the installed layouts). In P8 the Papuga engine takes over the same gesture. |

Open questions with a proposed default are in OPEN-QUESTIONS.md. Agents use the proposed default until Roman answers.
