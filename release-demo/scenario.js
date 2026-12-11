// Release "What's new" montage. Real app frames (release-demo/frames, captured from a demo build with
// demo data only: seeded recordings, the sample clipboard history) + camera moves, screen transitions
// and big UA/EN subtitles.
// Preview: open release-demo/player.html. Render: python3 scripts/render_release_gif.py --fps 10
//
// Rects are [x, y, w, h] in the 1000×712 window space of the frames. "full" = whole window.
// The frames hold no private data, so nothing is masked.
const PALETTE = [270, 95, 460, 420];
window.SCENARIO = {
  title: "Diduny",
  scenes: [
    {
      card: "Permission Navigator", duration: 2800,
      uk: "System Settings відкривається з навігатором доступу",
      en: "System Settings opens with a Permission Navigator",
    },
    {
      frame: "palette-a", duration: 2600, enter: "fade",
      camera: [[0, "full"], [350, PALETTE]],
      keys: { keys: ["⌥", "⌘", "H"], at: 250 },
      uk: "Історія буфера — скляне вікно під курсором",
      en: "Clipboard History — a glass window under the pointer",
    },
    {
      frame: "palette-b", duration: 2800, enter: "fade",
      camera: [[0, PALETTE]],
      highlight: { rect: [295, 293, 410, 40], at: 300 },
      tap: { x: 500, y: 313, at: 1700 },
      uk: "Прев'ю справа, клік — Diduny вставляє запис",
      en: "Preview on the right; a click pastes the item",
    },
    {
      card: "Live transcript", duration: 2600,
      uk: "Змішані мови більше не стирають живий переклад",
      en: "Mixed languages no longer wipe the live translation",
    },
    { end: true, duration: 2000, uk: "Онови Diduny → Check for Updates…", en: "Update: Diduny → Check for Updates…" },
  ],
};
