# Open questions for Roman

Each question has a proposed default. Agents build with the default until Roman answers, and mark the code with `// OPEN-QUESTION Qn`.

| # | Question | Proposed default | Source |
|---|---|---|---|
| Q1 | Force submit: the Mac sends Cmd+Return to every app. On Windows, Ctrl+Enter sends an email in Outlook and inserts a page break in Word. | After the paste, send **Enter**. Ctrl+Enter is sent only to apps on an allow-list that Roman can edit (empty at first). | 01 |
| Q2 | Meeting silence auto-stop: on the Mac it waits while a call or calendar meeting is active, but call detection is P6 and the calendar is P7. | In v1, a meeting does **not** stop after silence (off by default). It turns on with P6. | 03 |
| Q3 | v1 engines: cloud only, or also local Whisper ("On this PC")? | Cloud only in v1. The audio stays in Recordings when there is no internet. Whisper comes in P5. | 00, 04 |
| Q4 | Meeting translation (tile, live panel, recording type) in v1? | Not in v1; it ships in P6. | 04 |
| Q5 | The edge panel's height changes in one step on Windows (acrylic cannot animate a window resize smoothly). | Accept. The content animates inside the window. | 04 |
| Q6 | Tab and panel in one window, or two? | Two windows: a solid tab and an acrylic panel. | 04 |
| Q7 | The keycap text for Stop on Windows. | "Right Alt ×2" / «Правий Alt ×2». | 04 |
| Q8 | The tab grip gradient with a glow. | Keep it as on the Mac. | 04 |
| Q9 | Type scale: Inter 14 body, 13 content, 12 meta and caption, 11 labels. | Accept, then check against the screenshots at 100%, 125% and 150%. | 06 |
| Q10 | Overview, Clipboard history, search in Recordings, billing in v1? | Billing and quota yes (needed for a cloud v1). Overview, Clipboard history and search come in P5/P7. | 05 |
| Q11 | Left click on the tray icon. | Opens the flyout. Right click opens the menu. | 05 |
| Q12 | Delete a recording permanently or to the Recycle Bin? | To the Recycle Bin. | 05 |
| Q13 | Onboarding theme. | Follows the system theme. | 05 |
| Q14 | x64 only, or arm64 too? | Both, from the first release. | 00 |
| Q15 | How CI picks the next `win-v*` version. | The same release labels; the next version is counted from the last `win-v*` tag. | 00 |
| Q16 | Mixed Ukrainian terms («Stop», «Стоп», «зупинки»; "ви" and "ти"). | Windows uses one term per action and the "ти" form. The Mac strings get fixed in a separate PR. | 04 |
| Q17 | The backend must support `X-App-Platform` and a minimum version per platform. | A separate diduny-backend PR, merged before the first Windows release. | 07 |
