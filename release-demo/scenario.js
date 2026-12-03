// Release "What's new" montage. Real app frames (release-demo/frames, captured from a demo build with
// demo data only: seeded recordings, the sample clipboard history) + camera moves, screen transitions
// and big UA/EN subtitles.
// Preview: open release-demo/player.html. Render: python3 scripts/render_release_gif.py --fps 10
//
// Rects are [x, y, w, h] in the 1000×712 window space of the frames. "full" = whole window.
// The frames hold no private data, so nothing is masked.
const PALETTE = [270, 95, 460, 420];   // the clipboard history window floats at [290, 112, 420, 488]
const GROUP = [250, 125, 740, 330];    // the group row and its parts in the List
const MODE_ROW = [405, 165, 540, 120]; // the Dictation row with its "how it starts" line
window.SCENARIO = {
  title: "Diduny",
  scenes: [
    {
      frame: "list-collapsed", duration: 2000,
      camera: [[0, "full"]],
      keys: { keys: ["⌥", "⌘", "H"], at: 250 },
      uk: "Історія буфера на ⌥⌘H", en: "Clipboard history on ⌥⌘H",
    },
    {
      frame: "palette-a", duration: 2600, enter: "fade",
      camera: [[0, "full"], [350, PALETTE]],
      uk: "Вікно з тим, що ви копіювали", en: "A window with what you copied",
    },
    {
      frame: "palette-b", duration: 2800, enter: "fade",
      camera: [[0, PALETTE]],
      highlight: { rect: [295, 293, 410, 40], at: 300 },
      tap: { x: 500, y: 313, at: 1700 },
      uk: "Виберіть запис — Diduny вставить його", en: "Pick an item and Diduny pastes it",
    },
    {
      frame: "list-collapsed", duration: 2800, enter: "fade",
      camera: [[0, GROUP]],
      highlight: { rect: [262, 192, 713, 56], at: 500 },
      tap: { x: 286, y: 220, at: 2200 },
      uk: "Група записів — один рядок у Списку", en: "A group of recordings is one row in the List",
    },
    {
      frame: "list-expanded", duration: 2800, enter: "fade",
      camera: [[0, GROUP]],
      highlight: { rect: [290, 249, 685, 170], at: 400 },
      uk: "Розгортається на частини 1, 2, 3", en: "It opens into Part 1, 2, 3",
    },
    {
      frame: "list-select", duration: 2600, enter: "fade",
      camera: [[0, [606, 5, 394, 240]]],
      highlight: { rect: [616, 205, 130, 24], at: 600 },
      uk: "До групи можна додавати записи", en: "You can add recordings to a group",
    },
    {
      frame: "modes", duration: 3400, enter: "fade",
      camera: [[0, "full"], [600, MODE_ROW]],
      highlight: { rect: [418, 238, 512, 32], at: 1100 },
      uk: "Кожен режим пише, як його запустити", en: "Each mode row says how to start it",
      uk2: "Запуск · Стоп · Надіслати", en2: "Start · Stop · Send",
    },
    {
      frame: "modes-open", duration: 3000, enter: "fade",
      camera: [[0, [410, 285, 580, 240]]],
      highlight: { rect: [422, 482, 553, 30], at: 700 },
      uk: "Довгий шорткат — у параметрах режиму", en: "The long shortcut is in the mode's options",
      uk2: "«Додатковий шорткат»", en2: "“Additional shortcut”",
    },
    {
      frame: "detail", duration: 2600, enter: "fade",
      camera: [[0, [606, 120, 394, 150]]],
      highlight: { rect: [616, 187, 164, 22], at: 600 },
      uk: "«Зберегти…» знову поруч із «Копіювати»", en: "Save… sits next to Copy again",
    },
    { end: true, duration: 2000, uk: "Онови Diduny → Check for Updates…", en: "Update: Diduny → Check for Updates…" },
  ],
};
