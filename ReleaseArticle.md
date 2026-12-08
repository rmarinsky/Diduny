=== UK ===
---
product: diduny
versions: 2.25.0–2.28.0
features: telegram, clipboard
title: Telegram-бот для голосових, історія буфера та вхід одним кліком
summary: Diduny тепер розпізнає голосові в Telegram, зберігає історію буфера і дає увійти через Google або Telegram.
---

Diduny навчився працювати з Telegram: бот розпізнає голосові, через нього можна увійти в акаунт і отримувати сповіщення. Ще з'явилася історія буфера обміну та групи записів у списку.

## Telegram-бот для голосових

Хтось надіслав вам голосове на 5 хвилин, а слухати ніколи. Або ви самі записали кружечок і хочете мати текст.

Під'єднайте Telegram у Налаштування → Обліковий запис → Telegram. Після цього надсилайте або пересилайте боту Diduny будь-яке голосове, аудіо чи відеокружечок — він відповість текстом.

Бот витрачає ваші хмарні години Diduny. Від'єднати його можна будь-коли в тому самому місці.

<!-- media: gif | v2.26.0 | Відкрити налаштування, перейти в Account, натиснути Connect Telegram, відкрити бота, надіслати голосове, отримати текст -->

## Вхід через Google і Telegram

Раніше для входу потрібен був email і код. Тепер є два швидші способи.

**Google:** натисніть «Sign in with Google», Diduny відкриє браузер, ви оберете акаунт Google — і все. Програма сама повернеться назад. (2.25.0)

**Telegram:** бот Diduny надсилає код, ви його вводите в програмі. Email на старті не потрібен — його можна додати пізніше, перед першою оплатою. (2.27.0)

Локальні моделі тепер працюють без акаунта взагалі.

<!-- media: gif | v2.25.0 | Натиснути Sign in with Google, обрати акаунт у браузері, повернутися в Diduny -->

## Сповіщення в Telegram

Якщо ви під'єднали Telegram, бот може писати вам:
- коли хмарні години закінчуються або закінчились,
- коли оплата не пройшла або підписка завершується,
- про великі новини.

Кожне сповіщення вмикається окремо в Налаштування → Обліковий запис. (2.27.0)

<!-- media: screenshot | Settings → Account → Notifications, увімкнені перемикачі сповіщень -->

## Історія буфера обміну

Ви скопіювали текст, потім інший, а тепер потрібен перший — і його вже нема.

Натисніть ⌥⌘H. Відкриється вікно з історією буфера. Оберіть потрібний запис, і Diduny вставить його в застосунок, де ви були.

<!-- media: gif | v2.28.0 | Натиснути ⌥⌘H, обрати елемент зі списку, побачити вставлений текст -->

## Групи записів у списку

Кілька записів про одну тему губляться серед інших.

Тепер їх можна об'єднати в групу. Група — один рядок у списку, що розгортається на частини. До неї можна додавати записи й перейменовувати її. Сторінка пам'ятає вигляд: Календар чи Список. (2.28.0)

<!-- media: screenshot | List view із розгорнутою групою записів -->

## Безпека й автооновлення

Продиктований текст тепер не потрапляє в системний журнал і менеджери буфера обміну. Якщо ви перейшли в іншу програму, поки текст готується, він лишається в буфері, а не вставляється кудись не туди. (2.25.0)

Кожна нова версія встановлюється автоматично, але тільки тоді, коли нічого не записується й не розпізнається. (2.25.0)

<!-- media: screenshot | About Diduny з позначкою автооновлення -->

## Зрозуміліші шорткати

Раніше треба було пам'ятати, яка комбінація запускає режим, яка зупиняє, яка вставляє текст.

Тепер рядок кожного режиму в налаштуваннях пише все це одразу. Повзунок більше не тягне вікно за собою, а кнопка «Зберегти» знову поруч із «Копіювати». (2.28.0)

<!-- media: screenshot | Settings → Modes, рядок режиму з трьома шорткатами -->

## Виправлення

- Вхід через Google знову працює: браузер відкривається, а кнопка «Змінити браузер» показує обраний браузер з іконкою. (2.27.1)
- Крок входу в онбордингу вміщається у вікно: поле для коду і кнопки не виштовхують сторінку за межі. (2.27.1)
- Diduny читає Keychain лише після входу і тримає сесію в одному записі замість шести. (2.27.1)
- «Зберегти» експортує версію, що на екрані; скасування «Додати до групи» видаляє лише додане. (2.28.0)
- Поле пошуку в історії буфера одразу приймає клавіші. (2.28.0)

## Як оновитися

Diduny оновлюється автоматично, коли нічого не записується. Якщо ви ще на старій версії, відкрийте Diduny → About Diduny → Check for Updates.

=== EN ===
---
product: diduny
versions: 2.25.0–2.28.0
features: telegram, clipboard
title: Telegram bot for voice, clipboard history, one-click sign-in
summary: Diduny now transcribes voice messages in Telegram, keeps clipboard history, and lets you sign in with Google or Telegram.
---

Diduny now works with Telegram: the bot transcribes voice messages, you can sign in through it, and it sends you notifications. This update also adds clipboard history and recording groups in the list.

## Telegram bot for voice messages

Someone sends you a 5-minute voice message and you never have time to listen. Or you record a video note and want the text.

Connect Telegram in Settings → Account → Telegram. Then send or forward any voice message, audio file, or video note to the Diduny bot—it replies with the text.

The bot uses your Diduny Cloud hours. Disconnect it any time from the same place.

<!-- media: gif | v2.26.0 | Open settings, go to Account, click Connect Telegram, open the bot, send a voice message, receive text -->

## Sign in with Google and Telegram

Before, you needed an email and a code. Now there are two faster ways.

**Google:** click "Sign in with Google," Diduny opens your browser, you pick a Google account—done. The app comes back by itself. (2.25.0)

**Telegram:** the Diduny bot sends a code, you type it in the app. No email needed to start—add one later, before your first payment. (2.27.0)

Local models now work without an account at all.

<!-- media: gif | v2.25.0 | Click Sign in with Google, pick an account in the browser, return to Diduny -->

## Telegram notifications

If you connected Telegram, the bot can message you:
- when cloud hours are running low or run out,
- when a payment fails or a subscription ends,
- about big news.

Turn each notification on or off in Settings → Account. (2.27.0)

<!-- media: screenshot | Settings → Account → Notifications, notification toggles enabled -->

## Clipboard history

You copy some text, then something else, and now you need the first one—but it's gone.

Press ⌥⌘H. A window opens with your clipboard history. Pick an item and Diduny pastes it into the app you were in.

<!-- media: gif | v2.28.0 | Press ⌥⌘H, select an item from the list, see the pasted text -->

## Recording groups in the list

Several recordings on the same topic get lost among the rest.

Now you can combine them into a group. A group is one row in the list that expands into its parts. You can add recordings to it and rename it. The page remembers your view: Calendar or List. (2.28.0)

<!-- media: screenshot | List view with an expanded recording group -->

## Security and auto-updates

Dictated text no longer appears in the system log or clipboard managers. If you switch apps before the text is ready, it stays on the clipboard instead of pasting somewhere wrong. (2.25.0)

Every new version installs automatically, but only when nothing is recording or transcribing. (2.25.0)

<!-- media: screenshot | About Diduny with auto-update indicator -->

## Clearer shortcuts

Before, you had to remember which shortcut starts a mode, which one stops it, and which one sends the text.

Now each mode row in settings shows all three. Dragging a slider no longer moves the window, and Save sits next to Copy again. (2.28.0)

<!-- media: screenshot | Settings → Modes, a mode row with three shortcuts -->

## Fixes

- Sign in with Google works again: the browser opens, and the "Change browser" button shows your chosen browser with its icon. (2.27.1)
- The sign-in step in onboarding fits the window: the email code field and buttons no longer push the page out of view. (2.27.1)
- Diduny reads the Keychain only after you sign in and keeps the session in one item instead of six. (2.27.1)
- Save exports the version on screen; undoing "Add to group" removes only what it added. (2.28.0)
- The search field in clipboard history takes keys right away. (2.28.0)

## How to update

Diduny updates automatically when nothing is recording. If you're still on an older version, open Diduny → About Diduny → Check for Updates.