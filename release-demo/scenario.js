// Release "What's new" montage. Real app frames (release-demo/frames, captured from the Diduny DEV build
// and Telegram Desktop) + camera moves, screen transitions and big UA/EN subtitles.
// Preview: open release-demo/player.html. Render: python3 scripts/render_release_gif.py
//
// Rects are [x, y, w, h] in the 1000×712 window space of the frames. "full" = whole window.
// Private data (email, Telegram username, chat list, sender names) is blurred in the frames and masked here.
const ACCOUNT_MASKS = [[300, 176, 260, 34], [258, 327, 230, 20]];
const CHAT_MASKS = [[0, 0, 362, 712]];
window.SCENARIO = {
  title: "Diduny",
  scenes: [
    {
      frame: "acc-telegram", duration: 3800,
      camera: [[0, "full"], [600, [240, 300, 760, 300]]],
      masks: ACCOUNT_MASKS,
      highlight: { rect: [252, 452, 728, 44], at: 1300 },
      tap: { x: 907, y: 473, at: 2900 },
      uk: "Голосові з Telegram — у текст", en: "Telegram voice messages to text",
      uk2: "Settings → Account → Connect Telegram", en2: "Settings → Account → Connect Telegram",
    },
    {
      frame: "tg-connected", duration: 3400, enter: "slide",
      camera: [[0, "full"], [500, [362, 380, 420, 300]]],
      masks: [...CHAT_MASKS, [382, 478, 306, 33], [382, 596, 306, 33]],
      highlight: { rect: [372, 588, 326, 76], at: 1200 },
      uk: "Бот відкривається в Telegram", en: "The bot opens in Telegram",
      uk2: "Start — і Telegram підключено", en2: "Press Start and you're connected",
    },
    {
      frame: "acc-connected", duration: 2600, enter: "fade",
      camera: [[0, [240, 300, 760, 300]]],
      masks: [...ACCOUNT_MASKS, [258, 473, 78, 20]],
      highlight: { rect: [252, 452, 728, 44], at: 500 },
      uk: "Готово: бот підключено", en: "Done: the bot is connected",
    },
    {
      frame: "tg-voice", duration: 2800, enter: "slide",
      camera: [[0, "full"], [500, [362, 380, 420, 300]]],
      masks: [...CHAT_MASKS, [382, 339, 306, 33], [382, 457, 306, 33], [382, 597, 318, 20]],
      highlight: { rect: [456, 532, 292, 52], at: 1000 },
      uk: "Надішліть або перешліть голосове", en: "Send or forward a voice message",
    },
    {
      frame: "tg-voice", duration: 3800, enter: "fade",
      camera: [[0, [362, 380, 420, 300]]],
      masks: [...CHAT_MASKS, [382, 339, 306, 33], [382, 457, 306, 33], [382, 597, 318, 20]],
      highlight: { rect: [372, 590, 336, 76], at: 500 },
      uk: "Бот відповідає текстом", en: "The bot replies with text",
      uk2: "за ваші хмарні години", en2: "using your cloud hours",
    },
    { end: true, duration: 2400, uk: "Онови Diduny → Check for Updates…", en: "Update: Diduny → Check for Updates…" },
  ],
};
