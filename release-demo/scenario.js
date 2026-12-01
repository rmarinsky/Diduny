// Release "What's new" montage. Real app frames (release-demo/frames, captured from the Diduny TEST build
// with a demo account only) + camera moves, screen transitions and big UA/EN subtitles.
// Preview: open release-demo/player.html. Render: python3 scripts/render_release_gif.py
//
// Rects are [x, y, w, h] in the 1000×712 window space of the frames. "full" = whole window.
window.SCENARIO = {
  title: "Diduny",
  scenes: [
    {
      frame: "onb-signin", duration: 4200,
      camera: [[0, "full"], [600, [150, 60, 700, 360]]],
      highlight: { rect: [206, 168, 590, 70], at: 1300 },
      tap: { x: 696, y: 205, at: 2900 },
      uk: "Вхід через Google", en: "Sign in with Google",
      uk2: "один клік у вашому браузері", en2: "one click in your browser",
    },
    {
      frame: "onb-google", duration: 3200, enter: "fade",
      camera: [[0, [150, 60, 700, 360]]],
      highlight: { rect: [206, 158, 590, 90], at: 500 },
      uk: "Ім'я та фото з Google", en: "Your name and photo from Google",
      uk2: "а локальні моделі працюють і без акаунта", en2: "and local models work without an account",
    },
    {
      frame: "acc-email", duration: 4000, enter: "slide",
      camera: [[0, "full"], [500, [240, 100, 740, 300]]],
      masks: [[250, 350, 730, 340]],
      highlight: { rect: [256, 274, 712, 62], at: 1200 },
      tap: { x: 901, y: 302, at: 2800 },
      uk: "Увійшли через пошту? Прив'яжіть Google", en: "Signed in by email? Link Google",
      uk2: "Settings → Account → Sign-in methods", en2: "Settings → Account → Sign-in methods",
    },
    {
      frame: "acc-google", duration: 3400, enter: "fade",
      camera: [[0, [240, 100, 740, 300]]],
      masks: [[250, 350, 730, 340]],
      highlight: { rect: [256, 290, 712, 46], at: 500 },
      uk: "Далі вхід одним кліком", en: "From now on, one click to sign in",
      uk2: "код з листа працює, як і раніше", en2: "the email code still works",
    },
    { end: true, duration: 2400, uk: "Онови Diduny → Check for Updates…", en: "Update: Diduny → Check for Updates…" },
  ],
};
