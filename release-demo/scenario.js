// Release "What's new" montage. Card scenes need no screenshots.
// Preview: open release-demo/player.html. Render: python3 scripts/render_release_gif.py
window.SCENARIO = {
  title: "Diduny",
  scenes: [
    {
      card: "Вхід через Google", duration: 3400,
      uk: "Один клік у вашому браузері", en: "One click in your browser",
      uk2: "Diduny сам повертається назад", en2: "Diduny comes back by itself",
    },
    {
      card: "Оновлений старт", duration: 3200, enter: "fade",
      uk: "Локальні моделі працюють без акаунта", en: "Local models work without an account",
      uk2: "акаунт вмикає Diduny Cloud", en2: "an account turns on Diduny Cloud",
    },
    {
      card: "Безпечніший Diduny", duration: 3000, enter: "fade",
      uk: "Текст не потрапляє в системний журнал", en: "Your text stays out of the system log",
    },
    {
      card: "Автооновлення", duration: 2800, enter: "fade",
      uk: "Коли нічого не записується", en: "When nothing is recording",
    },
    { end: true, duration: 2200, uk: "Оновіться і пробуйте", en: "Update and try it" },
  ],
};
