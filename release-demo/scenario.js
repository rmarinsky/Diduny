// Release "What's new" montage. Real app frames (release-demo/frames, captured from the Diduny DEV build
// and Telegram Desktop) + camera moves, screen transitions and big UA/EN subtitles.
// Preview: open release-demo/player.html. Render: python3 scripts/render_release_gif.py
//
// Rects are [x, y, w, h] in the 1000×712 window space of the frames. "full" = whole window.
// Private data (Telegram username, chat list, earlier messages, the code) is painted over in the frames
// and masked again here.
const SIGNED_IN_MASKS = [[300, 176, 110, 22], [260, 488, 76, 18]];
const TG_MASKS = [[0, 25, 392, 687], [404, 60, 330, 435], [414, 543, 280, 15], [528, 572, 52, 18]];
window.SCENARIO = {
  title: "Diduny",
  scenes: [
    {
      frame: "acc-signed-out", duration: 3800,
      camera: [[0, "full"], [600, [240, 120, 760, 300]]],
      highlight: { rect: [252, 172, 728, 56], at: 1300 },
      tap: { x: 876, y: 201, at: 2900 },
      uk: "Вхід через Telegram", en: "Sign in with Telegram",
      uk2: "Settings → Account → Continue with Telegram", en2: "Settings → Account → Continue with Telegram",
    },
    {
      frame: "tg-code", duration: 3600, enter: "slide",
      camera: [[0, "full"], [500, [392, 470, 390, 210]]],
      masks: TG_MASKS,
      highlight: { rect: [404, 536, 302, 132], at: 1200 },
      uk: "Бот надсилає 6-значний код", en: "The bot sends a 6-digit code",
      uk2: "Copy — і код у буфері", en2: "Tap Copy",
    },
    {
      frame: "acc-code-entry", duration: 3000, enter: "slide",
      camera: [[0, [240, 120, 760, 300]]],
      highlight: { rect: [598, 187, 146, 31], at: 500 },
      uk: "Вставте код — і ви в акаунті", en: "Paste the code and you're in",
    },
    {
      frame: "acc-signed-in", duration: 3600, enter: "fade",
      camera: [[0, "full"], [500, [240, 160, 760, 260]]],
      masks: SIGNED_IN_MASKS,
      highlight: { rect: [252, 306, 728, 58], at: 1100 },
      uk: "Без email? Додайте його кодом", en: "No email? Add one with a code",
      uk2: "для чеків і щоб повернути доступ", en2: "for receipts and to get back in",
    },
    {
      frame: "acc-notifications", duration: 3800, enter: "fade",
      camera: [[0, "full"], [500, [240, 270, 760, 300]]],
      masks: [[260, 229, 76, 18]],
      highlight: { rect: [252, 300, 728, 256], at: 1100 },
      uk: "Сповіщення в Telegram", en: "Notifications in Telegram",
      uk2: "години, оплата, підписка, новини", en2: "cloud hours, payments, subscription, news",
    },
    { end: true, duration: 2400, uk: "Онови Diduny → Check for Updates…", en: "Update: Diduny → Check for Updates…" },
  ],
};
