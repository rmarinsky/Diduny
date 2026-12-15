// Release "What's new" montage. Real app frames (release-demo/frames) with demo data only, from a Debug
// build with its own bundle ID, so nothing reads or changes the real Diduny DEV or Diduny data
// ("Diduny DEV" ignores every UI-test flag):
//   xcodebuild build -scheme "Diduny DEV" -configuration Debug -destination 'platform=macOS' \
//     -derivedDataPath /tmp/diduny-capture DEV_APP_NAME="Diduny Capture" \
//     DEV_BUNDLE_ID=ua.com.rmarinsky.diduny.dev.capture CODE_SIGN_IDENTITY=- CODE_SIGN_STYLE=Manual DEVELOPMENT_TEAM=
//   open -n "/tmp/diduny-capture/Build/Products/Debug/Diduny Capture.app" --args \
//     -uiStateFixture busy-blocks --ui-testing-window-size=1500x1000 -AppleInterfaceStyle Dark \
//     -onboarding.completed YES -onboarding.version 1
// Fixtures: busy-blocks, calendar-week, history-palette, permission-navigator (demo calendar accounts, the
// sample clipboard history). System Settings shows the Mac's Apple account, so that row is masked.
// 2.30 frames come from window-ID captures only (`screencapture -o -l <id>` of the capture app's windows,
// put together on a plain background or the desktop picture), so no other app is in them:
// selection-actions, selection-word, selection-styles, selection-rewritten (demo "Notes" window with the Diduny
// button and its menu; the last two on a 1000×712 canvas), styles (window 1500×1000, padded), edge-tab,
// edge-home (tab and panel at top center), dictation-limit (--ui-testing-quota=used-up), models,
// account, account-merge (--ui-testing-account-merge=sample, demo accounts at example.com).
// `section` names the article GIF a scene belongs to (release-article/<section>.gif).
// Preview: open release-demo/player.html. Render: python3 scripts/render_release_gif.py --fps 9 (47 s; 10 fps is over 6 MB),
// article GIFs: python3 scripts/render_release_gif.py --section <name> --out release-article/<name>.gif
//
// Rects are [x, y, w, h] in the 1000×712 window space of the frames. "full" = whole window.
const EXAMPLE = [444, 120, 538, 482];
const RULES = [174, 125, 254, 472];
const WEEK = [158, 93, 842, 420];
const PALETTE = [119, 358, 407, 321];
const APPLE_ACCOUNT = [18, 122, 212, 88];
const NOTES = [71, 85, 738, 395];
const WRONG_TEXT = [71, 167, 548, 250];
const WORD_TEXT = [333, 119, 643, 238];
const STYLES_MENU = [300, 110, 640, 420];
const STYLES_PAGE = [178, 20, 520, 370];
const EDGE_PANEL = [175, 59, 650, 448];
const LIMIT_PANEL = [175, 59, 650, 557];
const ACCOUNT_TOP = [171, 40, 420, 290];
const MERGE_SHEET = [327, 202, 346, 309];
const PARAKEET_ROWS = [170, 145, 420, 345];
window.SCENARIO = {
  title: "Diduny",
  scenes: [
    {
      card: "Busy blocks", duration: 2400,
      uk: "Блоки «Busy» між акаунтами календаря",
      en: "Busy blocks across your calendar accounts",
      section: "busy-blocks",
    },
    {
      frame: "busy", duration: 3600, enter: "fade",
      camera: [[0, "full"], [500, EXAMPLE]],
      section: "busy-blocks",
      uk: "Зустріч в одному акаунті — «Busy» в інших",
      en: "A meeting in one account makes the others Busy",
    },
    {
      frame: "busy", duration: 3000,
      camera: [[0, EXAMPLE], [200, RULES]],
      section: "busy-blocks",
      uk: "Куди ставити блоки, нотатка і що не блокувати",
      en: "Where blocks go, a note, and what not to block",
    },
    {
      frame: "week", duration: 3200, enter: "slide",
      camera: [[0, "full"], [500, WEEK]],
      section: "calendar-week",
      uk: "Тиждень усіх акаунтів в одному календарі",
      en: "One week across all your accounts",
    },
    {
      frame: "sel-wrong", duration: 2800, enter: "slide", section: "selection-button",
      camera: [[0, "full"], [400, WRONG_TEXT]],
      uk: "Виділіть текст, і поруч з'явиться Дідуня",
      en: "Select text, and the Diduny button shows up",
    },
    {
      frame: "sel-wrong-menu", duration: 2600, section: "selection-button",
      camera: [[0, WRONG_TEXT]],
      highlight: { rect: [280, 275, 306, 47], at: 200 },
      uk: "Набрали не в тій розкладці? Змінити розкладку",
      en: "Typed in the wrong layout? Switch layout",
    },
    {
      frame: "sel-word", duration: 2200, enter: "slide", section: "selection-button", articleOnly: true,
      camera: [[0, "full"], [300, WORD_TEXT]],
      uk: "Одне слово: переклад або у Словник",
      en: "One word: translate it or add it to Vocabulary",
    },
    {
      frame: "sel-word-menu", duration: 2600, section: "selection-button", enter: "slide", articleOnly: true,
      camera: [[0, WORD_TEXT]],
      uk: "Одне слово: переклад або у Словник",
      en: "One word: translate it or add it to Vocabulary",
    },
    {
      frame: "sel-styles", duration: 2800, enter: "slide", section: "selection-button",
      camera: [[0, STYLES_MENU]],
      highlight: { rect: [625, 430, 254, 25], at: 600 },
      uk: "«Перефразувати»: стилі відкриваються збоку, без кліку",
      en: "Rewrite: the styles open at the side, no click",
    },
    {
      frame: "sel-rewritten", duration: 2600, section: "selection-button",
      camera: [[0, STYLES_MENU]],
      highlight: { rect: [361, 226, 254, 25], at: 500 },
      uk: "Спершу видно результат. «Замінити» ставить його замість виділеного",
      en: "The result shows first. Replace puts it over the selection",
    },
    {
      frame: "styles", duration: 2800, enter: "slide",
      camera: [[0, "full"], [400, STYLES_PAGE]],
      uk: "Сторінка «Стилі»: свої стилі, емодзі та вибір ШІ-провайдера",
      en: "The Styles page: your own styles, emoji and the AI provider",
    },
    {
      frame: "edge-empty", duration: 1400, enter: "slide", section: "edge-tab", articleOnly: true,
      camera: [[0, "full"]],
      uk: "Зупиніть курсор біля краю, і вкладка виїде",
      en: "Rest the pointer on the edge, and the tab slides out",
    },
    {
      frame: "edge-tab", duration: 2000, enter: "slide", section: "edge-tab",
      camera: [[0, "full"]],
      tap: { x: 500, y: 12, at: 300 },
      uk: "Зупиніть курсор біля краю, і вкладка виїде",
      en: "Rest the pointer on the edge, and the tab slides out",
    },
    {
      frame: "edge-home", duration: 2400, section: "edge-tab",
      camera: [[0, EDGE_PANEL]],
      uk: "Тепер вона вгорі по центру, під камерою",
      en: "It now sits at the top center, under the camera",
    },
    {
      frame: "limit", duration: 3000, enter: "slide", section: "offline-engines",
      camera: [[0, "full"], [400, LIMIT_PANEL]],
      highlight: { rect: [192, 152, 514, 58], at: 500 },
      uk: "Хмарний ліміт вичерпано? Диктування йде офлайн",
      en: "Cloud limit used up? The dictation runs offline",
    },
    {
      frame: "models", duration: 3000, enter: "slide", section: "offline-engines",
      camera: [[0, "full"], [400, PARAKEET_ROWS]],
      uk: "Ще п'ять моделей Parakeet у Локальних моделях",
      en: "Five more Parakeet models in Local models",
    },
    {
      frame: "account", duration: 2600, enter: "slide", section: "account-join", articleOnly: true,
      camera: [[0, "full"], [300, ACCOUNT_TOP]],
      uk: "Сторінка акаунта тепер як в онбордингу",
      en: "The Account page now looks like onboarding",
    },
    {
      frame: "merge", duration: 3200, section: "account-join", enter: "slide",
      camera: [[0, "full"], [300, MERGE_SHEET]],
      uk: "Акаунт із Telegram можна об'єднати з основним",
      en: "Join a Telegram-only account into your main one",
    },
    {
      frame: "palette", duration: 3000, enter: "slide",
      camera: [[0, "full"], [350, PALETTE]],
      keys: { keys: ["⌥", "⌘", "H"], at: 250 },
      uk: "Історія буфера — скляне вікно під курсором з прев'ю",
      en: "Clipboard History — a glass window under the pointer, with a preview",
    },
    {
      frame: "navigator", duration: 3200, enter: "slide",
      camera: [[0, "full"]],
      masks: [APPLE_ACCOUNT],
      highlight: { rect: [720, 281, 266, 100], at: 300 },
      uk: "System Settings відкривається з навігатором доступу",
      en: "System Settings opens with a Permission Navigator",
    },
    { end: true, duration: 2000, uk: "Онови Diduny → Check for Updates…", en: "Update: Diduny → Check for Updates…" },
  ],
};
