=== UK ===
---
product: diduny
versions: 2.31.1–2.32.0
features: calendar, dictation, meeting-recording, local-models
title: Календар під час налаштування і тихіша робота у фоні
summary: Календар можна під’єднати вже під час першого налаштування, вхід відкривається з панелі диктовки, а у фоні Дідуня забирає менше процесора.
---

Нагадування про зустрічі в Дідуні були, але хто не зазирнув у налаштування, міг про них і не дізнатися. Тепер календар є серед перших екранів. А ще ми довго дивились, чим Дідуня зайнята, коли ви її не чіпаєте, і прибрали зайве.

## Календар на екрані дозволів

Під час першого запуску Дідуня просила тільки мікрофон і доступність. Календар треба було шукати окремо.

Тепер на екрані «Дозвольте Diduny працювати разом із вами» є рядок «Календар». (2.32.0) Із ним Дідуня нагадає за 5 хвилин до зустрічі та коли вона починається.

- Натисніть «Дозволити». Відкриється вікно, де написано, що саме читає Дідуня і що вона робить у ваших календарях.
- Погодьтеся і натисніть «Під’єднати». Після цього macOS попросить доступ до календаря.
- Не хочете зараз? Рядок необов'язковий, налаштування йде далі й без нього. Під’єднати календар можна пізніше в налаштуваннях.

<!-- media: gif | onboarding-calendar.gif | На екрані дозволів показати рядок «Календар», відкрити вікно згоди, погодитися, побачити тиждень у календарі Diduny -->

## Вхід просто з панелі диктовки

Без акаунта і без локальної моделі диктовка не починалась, а панель показувала обрізане повідомлення. Що робити далі, було незрозуміло.

Тепер панель показує повний текст і кнопку «Увійти», яка відкриває сторінку акаунта. (2.32.0) Кнопка є і в панелі біля вирізу екрана, і тоді, коли акаунт потрібен для перекладу.

<!-- media: gif | sign-in.gif | Показати панель диктовки без акаунта з повним повідомленням і кнопкою «Увійти» -->

## Виправлення

- Дідуня менше працює у фоні. У нашому п'ятихвилинному замірі в спокої навантаження на процесор впало з 0,62 % до 0,05 %. (2.32.0)
- «Вивантажувати локальні моделі через» тепер діє для Whisper, Parakeet і моделей розпізнавання мовців. Раніше пам'ять звільняв тільки Whisper. Налаштування є в розділі Рушії. (2.32.0)
- Якщо macOS зберігала одне запрошення двічі, Дідуня ставила два блоки «Busy». Тепер блок один, а зайві вона прибирає сама. (2.32.0)
- Напис «Немає інтернету» лишався на панелі зустрічі, хоча зв'язок уже повернувся. Тепер він зникає. (2.32.0)
- Невидима підказка при друкуванні могла перехоплювати кліки біля тексту. Більше не перехоплює. (2.32.0)
- У Microsoft Teams не з'являлась кнопка «Перефразувати?» та кнопка на виділеному тексті. Тепер працюють. (2.31.1)

## Як оновитися

Diduny оновиться сама, коли не записує. Якщо оновлення не прийшло, відкрийте меню Diduny → Check for Updates…

=== EN ===
---
product: diduny
versions: 2.31.1–2.32.0
features: calendar, dictation, meeting-recording, local-models
title: Connect your calendar during setup, and a quieter background
summary: Connect your calendar during the first setup, open sign-in from the dictation panel, and let Diduny use less of the processor in the background.
---

Diduny could already remind you about meetings, but if you never opened its settings, you might not have known. Now the calendar is part of the first setup. We also took a long look at what Diduny does while you are not using it, and removed what it did not need.

## Calendar on the permissions screen

The first setup asked only for the microphone and Accessibility. You had to find the calendar yourself.

Now the screen "Allow Diduny to work with you" has a Calendar row. (2.32.0) With it, Diduny reminds you 5 minutes before a meeting and when it starts.

- Press Allow. A window tells you what Diduny reads and what it does in your calendars.
- Agree and press Connect. macOS then asks for access to your calendar.
- Not now? The row is optional and setup continues without it. You can connect the calendar later in the settings.

<!-- media: gif | onboarding-calendar.gif | On the permissions screen show the Calendar row, open the consent window, agree, see the week in the Diduny calendar -->

## Sign in from the dictation panel

With no account and no local model, dictation did not start, and the panel showed a message that was cut off. It was not clear what to do next.

Now the panel shows the full message and a Sign in button that opens the account page. (2.32.0) The button is also in the panel at the screen notch, and it shows when a translation needs an account.

<!-- media: gif | sign-in.gif | Show the dictation panel with no account, with the full message and the Sign in button -->

## Fixes

- Diduny does less in the background. In our five-minute measurement at rest, processor use went from 0.62% to 0.05%. (2.32.0)
- "Unload local models after" now works for Whisper, Parakeet and the speaker models. Before, only Whisper freed its memory. The setting is in Engines. (2.32.0)
- When macOS kept one invitation twice, Diduny placed two Busy blocks. Now it places one, and removes the extra ones itself. (2.32.0)
- "No internet" stayed on the meeting panel after the connection came back. Now it goes away. (2.32.0)
- An invisible typing hint could take your clicks near the text. It no longer does. (2.32.0)
- In Microsoft Teams, the "Rewrite?" button and the button on selected text did not show. Now they work. (2.31.1)

## How to update

Diduny updates itself when it is not recording. If the update did not come, open the Diduny menu → Check for Updates…
