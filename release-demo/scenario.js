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
// 2.31 frames: selection-offer, selection-offer-styles, selection-offer-done (the demo "Notes" window with the
// offer after a pasted dictation, its styles with digit keys, and the replaced text).
// 2.32 frames: perm, consent, consent-ok (the onboarding permissions screen of the Test build,
// --ui-testing-open=onboarding.permissions, and the calendar consent it opens), week (calendar-week fixture),
// signin (the live panel signed out, rendered from LivePanelView; padded to the canvas).
// `section` names the article GIF a scene belongs to (release-article/<section>.gif).
// Preview: open release-demo/player.html. Render: python3 scripts/render_release_gif.py --fps 9 (a 47 s montage at 10 fps is over 6 MB),
// article GIFs: python3 scripts/render_release_gif.py --section <name> --out release-article/<name>.gif
//
// Rects are [x, y, w, h] in the 1000×712 window space of the frames. "full" = whole window.
const ROWS = [190, 100, 620, 300];
const CALENDAR_ROW = [195, 303, 603, 78];
const CONSENT_END = [240, 400, 520, 230];
const SIGN_IN = [240, 140, 520, 432];
window.SCENARIO = {
  title: "Diduny",
  scenes: [
    {
      card: "Calendar from the start", duration: 1300, section: "onboarding-calendar",
      uk: "Календар можна під’єднати одразу, під час налаштування",
      en: "Connect your calendar during setup",
    },
    {
      frame: "perm", duration: 2900, enter: "fade", section: "onboarding-calendar",
      camera: [[0, "full"], [500, ROWS]],
      highlight: { rect: CALENDAR_ROW, at: 1100 },
      uk: "Нагадування за 5 хвилин до зустрічі й на її початку",
      en: "Reminders 5 minutes before a meeting and when it starts",
    },
    {
      frame: "consent", duration: 2200, enter: "fade", section: "onboarding-calendar",
      camera: [[0, "full"], [700, CONSENT_END]],
      uk: "Спершу видно, що саме читає Diduny",
      en: "First you see what Diduny reads",
    },
    {
      frame: "consent-ok", duration: 1900, section: "onboarding-calendar",
      camera: [[0, CONSENT_END]],
      tap: { x: 693, y: 585, at: 900 },
      uk: "Погодьтеся і натисніть «Під’єднати»",
      en: "Agree and press Connect",
    },
    {
      frame: "week", duration: 2400, enter: "slide", section: "onboarding-calendar",
      camera: [[0, "full"]],
      uk: "Ваш тиждень у Diduny",
      en: "Your week in Diduny",
    },
    {
      card: "Sign in from the panel", duration: 1300, section: "sign-in",
      uk: "Потрібен акаунт? Кнопка входу вже в панелі",
      en: "Need an account? Sign in is in the panel",
    },
    {
      frame: "signin", duration: 2600, enter: "fade", section: "sign-in",
      camera: [[0, "full"], [400, SIGN_IN]],
      uk: "Панель пояснює, що зробити, і відкриває вхід",
      en: "The panel says what to do and opens sign-in",
    },
    { end: true, duration: 1400, uk: "Онови Diduny → Check for Updates…", en: "Update: Diduny → Check for Updates…" },
  ],
};
