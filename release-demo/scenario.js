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
// `section` names the article GIF a scene belongs to (release-article/<section>.gif).
// Preview: open release-demo/player.html. Render: python3 scripts/render_release_gif.py --fps 9 (47 s; 10 fps is over 6 MB),
// article GIFs: python3 scripts/render_release_gif.py --section <name> --out release-article/<name>.gif
//
// Rects are [x, y, w, h] in the 1000×712 window space of the frames. "full" = whole window.
const NOTES = [50, 50, 740, 518];
const OFFER = [180, 110, 540, 378];
window.SCENARIO = {
  title: "Diduny",
  scenes: [
    {
      card: "Rewrite after dictation", duration: 2400,
      uk: "Перефразуйте щойно надиктоване однією клавішею",
      en: "Rewrite what you just dictated, with one key",
      section: "rewrite-offer",
    },
    {
      frame: "offer", duration: 3400, enter: "fade", section: "rewrite-offer",
      camera: [[0, NOTES], [600, OFFER]],
      keys: { keys: ["→"], at: 1400 },
      uk: "Дідуня питає «Перефразувати?». Натисніть →",
      en: "Diduny asks “Rewrite?” after the paste. Press →",
    },
    {
      frame: "offer-styles", duration: 3400, section: "rewrite-offer",
      camera: [[0, OFFER]],
      keys: { keys: ["3"], at: 1400 },
      uk: "Ваші стилі для диктовки. Оберіть цифрою або стрілками",
      en: "Your styles for dictation. Choose with a digit or the arrows",
    },
    {
      frame: "offer-done", duration: 3200, section: "rewrite-offer",
      camera: [[0, OFFER], [500, NOTES]],
      uk: "Вставлений текст переписано у стилі зумера",
      en: "The pasted text is rewritten the Gen Z way",
    },
    { end: true, duration: 2000, uk: "Онови Diduny → Check for Updates…", en: "Update: Diduny → Check for Updates…" },
  ],
};
