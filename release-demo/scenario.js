// Release "What's new" montage. Real app frames (release-demo/frames), captured from a DEV build with demo
// data only: `-uiStateFixture busy-blocks | calendar-week | history-palette | permission-navigator`
// (demo calendar accounts, the sample clipboard history). System Settings shows the Mac's Apple
// account, so that row is masked.
// Preview: open release-demo/player.html. Render: python3 scripts/render_release_gif.py
//
// Rects are [x, y, w, h] in the 1000×712 window space of the frames. "full" = whole window.
const EXAMPLE = [444, 120, 538, 482];
const RULES = [174, 125, 254, 472];
const WEEK = [158, 93, 842, 420];
const PALETTE = [119, 358, 407, 321];
const APPLE_ACCOUNT = [18, 122, 212, 88];
window.SCENARIO = {
  title: "Diduny",
  scenes: [
    {
      card: "Busy blocks", duration: 2400,
      uk: "Блоки «Busy» між акаунтами календаря",
      en: "Busy blocks across your calendar accounts",
    },
    {
      frame: "busy", duration: 3600, enter: "fade",
      camera: [[0, "full"], [500, EXAMPLE]],
      uk: "Зустріч в одному акаунті — «Busy» в інших",
      en: "A meeting in one account makes the others Busy",
    },
    {
      frame: "busy", duration: 3000,
      camera: [[0, EXAMPLE], [200, RULES]],
      uk: "Куди ставити блоки, нотатка і що не блокувати",
      en: "Where blocks go, a note, and what not to block",
    },
    {
      frame: "week", duration: 3200, enter: "slide",
      camera: [[0, "full"], [500, WEEK]],
      uk: "Тиждень усіх акаунтів в одному календарі",
      en: "One week across all your accounts",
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
