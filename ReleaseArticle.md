=== UK ===
---
product: diduny
versions: 2.30.0
features: calendar, layout-fix, text-translation, vocabulary, local-models, telegram
title: Блоки «Busy», кнопка на виділеному тексті і нові офлайн-моделі
summary: Зустріч в одному акаунті робить час зайнятим в інших. Виділений текст отримав кнопку Дідуні, а вичерпаний ліміт хмари більше не зупиняє запис.
---

Реліз великий. Календарі ваших акаунтів тепер знають один про одного. Виділений текст у будь-якій програмі отримав кнопку Дідуні. А коли закінчився ліміт хмари, запис іде далі на моделі цього Mac.

## Блоки «Busy»

Зустріч у робочому календарі не видно тим, хто бронює вас через особистий або клієнтський. Тепер Diduny додає подію «Busy» на той самий час в основний календар інших ваших акаунтів.

Увімкніть у Meetings → Busy blocks. Праворуч є приклад вашого наступного дня із зустрічами: видно, які блоки з'являться і що побачить людина, яка відкриє блок. Нічого не пишеться, поки ви не підтвердите.

- Для кожного акаунта можна обрати, в які інші акаунти йдуть його блоки.
- Блок може бути лише «Busy» або «Busy» з короткою нотаткою. Нотатку можна написати свою.
- Вільні події, події на весь день і відхилені запрошення можна не блокувати. Окрему зустріч теж.
- Блоки ставляться на 1–8 тижнів наперед. Вони переносяться і зникають разом із зустріччю.
- Вимкнення прибирає всі блоки Diduny. Залишки, наприклад з іншого Mac, прибирає кнопка «Remove…».

Блоки оновлюються, лише поки Diduny працює. Гостей у блоках немає, тож запрошень ніхто не отримує.

<!-- media: gif | busy-blocks.gif | Відкрити Meetings → Busy blocks, побачити приклад дня з трьома акаунтами і блоками «Busy», показати напрямки й правила -->

## Тиждень у Calendar

Щоб побачити, де ви зайняті, доводилось гортати кілька календарів. Тепер у бічній панелі є Calendar: зустрічі всіх акаунтів на одному тижні, разом із записами.

Кольорова мітка під зустріччю показує, в яких акаунтах для неї стоїть блок. Якщо дві зустрічі з різних акаунтів перетинаються, зверху з'являється попередження про конфлікт.

<!-- media: gif | calendar-week.gif | Відкрити Calendar у бічній панелі, побачити тиждень із зустрічами трьох акаунтів -->

## Кнопка на виділеному тексті

Набрали фразу не в тій розкладці, і далі ручна робота: виділити, стерти, перемкнути, набрати знову. Тепер, коли ви виділяєте текст у будь-якій програмі, поруч з'являється логотип Дідуні.

Спершу він каже «Ідеї?», а для тексту, набраного не в тій розкладці, «Ой, не та розкладка». Після 20 показів лишається тільки логотип. Наведіть на нього курсор: кнопка більшає, і відкривається меню.

- «Змінити розкладку»: лише для тексту не в тій розкладці. Під назвою видно, що вийде.
- «Миттєвий переклад»: швидкий, дослівний. Переклад стає на місце виділеного тексту.
- «Перекласти» з позначкою «ШІ»: природніший, з вашим словником.
- «Перефразувати» з позначкою «ШІ»: стилі, про них наступний розділ.
- «Додати у словник»: коли виділене одне слово.
- «Копіювати».

Під «…» є «Сховати в <програма>» і «Налаштування…».

Виділяти можна мишею або Shift зі стрілками. Кнопка працює і під час диктування чи зустрічі, і в живому транскрипті зустрічі. Там текст не замінити, тож «Миттєвий переклад» показує переклад у картці з кнопкою «Копіювати».

Вимкнути кнопку можна в Одруківки → «Показувати кнопку, коли я виділяю текст». Там же список програм, де її немає. Від початку це Terminal, iTerm2, 1Password і Keychain Access. У полях паролів кнопка не з'являється.

<!-- media: gif | selection-button.gif | Виділити фразу, набрану не в тій розкладці, побачити «Ой, не та розкладка», відкрити меню зі «Змінити розкладку»; виділити одне слово, побачити «Ідеї?» і меню з «Миттєвий переклад» і «Додати у словник» -->

## Стилі: перефразувати виділене

Лист вийшов різким, а повідомлення в чат задовгим. Раніше це означало копіювати текст у чат зі ШІ й назад. Тепер у меню кнопки є «Перефразувати».

Наведіть курсор на «Перефразувати», і збоку відкриється список стилів, клікати не треба. Стандартних сім, серед них «Діловий», «Мʼякше», «Коротше», «Міленіал» і «Зумер». Оберіть стиль: спершу результат видно в меню. «Замінити» ставить його замість виділеного, «Інший стиль» повертає до списку, «Копіювати» лишає оригінал на місці.

Стилі живуть на новій сторінці «Стилі» в налаштуваннях. Кожен стиль має емодзі, назву й інструкцію. Стандартні можна змінити, продублювати, сховати з меню або видалити, а «Новий стиль» додає свій. «Відновити стандартні стилі» повертає сім стандартних, ваші власні лишаються.

Пункти з позначкою «ШІ» надсилають текст мовній моделі. Її запускає програма на вашому Mac: Claude Code, Codex, Gemini CLI або Ollama. Оберіть провайдера й модель на сторінці «Стилі». Окремому стилю можна дати свого провайдера. «Тримати провайдера напоготові» запускає його разом із Diduny, тож перший запит не чекає старту.

Диктуєте багато? «Стиль після диктовки» перефразовує розпізнаний текст перед вставленням.

<!-- media: gif | styles.gif | Виділити речення, навести на «Перефразувати», побачити список стилів збоку, обрати «Зумер», побачити результат і «Замінити»; відкрити сторінку «Стилі» зі стандартними стилями й вибором провайдера ШІ -->

## Вкладка панелі вгорі по центру

Щоб відкрити панель Дідуні, треба було влучити курсором у вузьку вкладку. Тепер весь край екрана, де стоїть вкладка, працює як одна велика зона. Затримайте на ньому курсор на мить, і вкладка виїде. Панель відкривається з вкладки.

Нове місце за замовчуванням: угорі по центру головного екрана, на Mac з вирізом під камерою. З цим оновленням вкладка один раз переїде туди в усіх. Перетягнете її деінде, і вона там залишиться.

На краю, спільному з іншим монітором, зони немає. Поки затиснута кнопка миші, вкладка теж не виїжджає.

<!-- media: gif | edge-tab.gif | Порожній верх екрана, курсор зупиняється біля верхнього краю, вкладка виїжджає по центру, відкривається панель Дідуні -->

## Ліміт хмари і моделі на цьому Mac

Хвилини Diduny Cloud закінчились посеред місяця, а вам треба надиктувати лист. Тепер, якщо на старті диктування чи зустрічі ліміт уже вичерпано, Дідуня бере першу готову модель цього Mac: Parakeet, потім Whisper, потім Apple Speech. Вгорі панелі написано, що сталося, і є посилання «Плани». Якщо моделі на Mac немає, там буде «Завантажити Parakeet».

Хмара відмовила посеред диктування або після Stop? Запис розпізнається на Mac, а не падає з помилкою. Голосовий переклад переходить на Whisper, якщо Whisper перекладає саме у вашу мову. Якщо ні, Дідуня скаже про це на старті.

Слова зі Словника тепер допомагають Apple Speech і Parakeet. Для Parakeet Дідуня докачує модель словника, приблизно 103 МБ, і тільки коли у вас є слова. Але є нюанс: модель вчили на англійській, тож найкраще вона підтягує слова латиницею.

У Рушії → Локальні моделі тепер шість моделей Parakeet. Ultra і Redux знають 25 мов, разом з українською. V2, Phonon-2 і 110M розуміють лише англійську. Кожну можна завантажити, видалити, обрати і прогнати в Бенчмарку. Redux і Phonon-2 потребують macOS 15.

<!-- media: gif | offline-engines.gif | Почати диктування з вичерпаним лімітом, побачити вгорі панелі «Ліміт хмари вичерпано» і Parakeet V3 як рушій; відкрити Рушії → Локальні моделі зі списком моделей Parakeet -->

## Об'єднання акаунтів

Раз увійшли через Telegram, раз через email, і в Diduny тепер два акаунти з різними хвилинами. Тепер їх можна об'єднати в один.

Якщо email або Google, які ви додаєте, уже належать іншому вашому акаунту, після коду чи входу з'явиться кнопка «Об'єднати акаунти…». Вікно показує обидва акаунти. Акаунт із планом обрано заздалегідь, але можна обрати інший.

- Способи входу обох акаунтів відкриватимуть той, що лишиться.
- Хвилини другого акаунта переходять туди ж. Його план теж, якщо в першого плану немає.
- Другий акаунт закривається.
- Зустрічі й нотатки лишаються на Mac, на сервері їх немає.

З Telegram порядок такий: підтвердіть об'єднання в боті, і сторінка акаунта сама відкриє це вікно. Тоді лишається акаунт, у який увійшли на цьому Mac. Якщо в обох акаунтах платний план, Дідуня їх сам не об'єднує, щоб не згоріли оплачені хвилини. Натисніть «Написати в підтримку», і ми об'єднаємо їх вручну.

Сама сторінка «Обліковий запис» тепер схожа на онбординг: хто ви і який план, далі способи входу з однією дією «Відв'язати», далі оплата.

<!-- media: gif | account-join.gif | Відкрити Обліковий запис, побачити ім'я, email і способи входу; відкрити вікно «Об'єднайте два свої акаунти Diduny» з акаунтом на email і акаунтом з Telegram -->

## Виправлення

- Історія буфера (⌥⌘H) і навігатор доступу з 2.29 тепер показані правильно у вікні «Що нового». (2.30.0)
- Під час живого перекладу оригінальний текст лишається видимим, поки не прийде переклад. (2.30.0)
- Вікно більше не лишається широким, коли ви переходите на вузьку сторінку. (2.30.0)
- Розгорнута група «Диктовок: N» наприкінці дня в Записах більше не обрізається. (2.30.0)

## Як оновитися

Diduny оновлюється автоматично, коли нічого не записується. Якщо ви ще на старій версії, відкрийте Diduny → About Diduny → Check for Updates.

=== EN ===
---
product: diduny
versions: 2.30.0
features: calendar, layout-fix, text-translation, vocabulary, local-models, telegram
title: Busy blocks, a button on selected text, and more offline models
summary: A meeting in one account makes that time busy in the others. Selected text gets a Diduny button, and a used-up cloud limit no longer stops a recording.
---

This is a big release. Your calendar accounts now know about each other. Selected text in any app gets a Diduny button. And when the cloud limit runs out, the recording goes on with a model on your Mac.

## Busy blocks

People who book you through your personal or client calendar cannot see your work meetings. Diduny now adds a "Busy" event at the same time to the main calendar of your other accounts.

Turn it on in Meetings → Busy blocks. On the right, an example of your next day with meetings shows which blocks appear and what a person sees when they open one. Nothing is written until you confirm.

- For each account, choose which other accounts get its blocks.
- A block is only "Busy", or "Busy" with a short note. You can write your own note.
- Free events, all-day events and declined invitations can stay unblocked. So can a single meeting.
- Blocks go 1–8 weeks ahead. They move and disappear with their meeting.
- Turning it off removes every Diduny block. Leftovers, for example from another Mac, go with "Remove…".

Blocks update only while Diduny runs. They have no guests, so nobody gets an invitation.

<!-- media: gif | busy-blocks.gif | Open Meetings → Busy blocks, see the example day with three accounts and Busy blocks, show the directions and rules -->

## Week view in Calendar

To see when you are busy, you had to flip through several calendars. The sidebar now has Calendar: the meetings of all your accounts in one week, with their recordings.

The colored marks under a meeting show which accounts hold a block for it. When two meetings in different accounts overlap, a conflict banner appears on top.

<!-- media: gif | calendar-week.gif | Open Calendar in the sidebar, see one week with the meetings of three accounts -->

## A button on selected text

You typed a sentence in the wrong keyboard layout, and now it's manual work: select, delete, switch, type it again. Now, when you select text in any app, the Diduny logo shows up next to it.

At first it says "Ideas?", or "Oops, wrong keyboard" for text typed in the wrong layout. After 20 times only the logo stays. Move the pointer onto it: the button grows and a menu opens.

- "Switch layout": only for text in the wrong layout. The line under it shows the result.
- "Instant Translate": fast, word for word. The translation replaces the selected text.
- "Translate" marked "AI": more natural, and it uses your vocabulary.
- "Rewrite" marked "AI": the styles, see the next section.
- "Add to vocabulary": when you selected one word.
- "Copy".

"…" has "Hide in <app>" and "Settings…".

Select with the mouse or with Shift and the arrow keys. The button also works during a dictation or a meeting, and in the live meeting transcript. That text can't be replaced, so "Instant Translate" shows the translation in a card with "Copy".

Turn the button off in Mistyping → "Show a button when I select text". The same page lists the apps where it stays off. Out of the box these are Terminal, iTerm2, 1Password and Keychain Access. It never shows in password fields.

<!-- media: gif | selection-button.gif | Select a sentence typed in the wrong layout, see "Oops, wrong keyboard", open the menu with "Switch layout"; select one word, see "Ideas?" and the menu with "Instant Translate" and "Add to vocabulary" -->

## Styles: rewrite what you selected

The email came out harsh, or the chat message is too long. Before, that meant copying the text into an AI chat and back. Now the button's menu has "Rewrite".

Move the pointer onto "Rewrite" and the list of styles opens at the side, no click needed. There are seven standard ones, among them "Professional", "Softer", "Shorter", "Millennial" and "Gen Z". Pick a style: the result shows in the menu first. "Replace" puts it over the selection, "Another style" goes back to the list, "Copy" leaves the original in place.

The styles live on the new Styles page in the settings. Each style has an emoji, a name and an instruction. You can change, duplicate, hide or delete the standard ones, and "New style" adds your own. "Restore standard styles" brings back the seven standard ones; your own styles stay.

Items marked "AI" send the text to a language model. An app on your Mac runs it: Claude Code, Codex, Gemini CLI or Ollama. Choose the provider and the model on the Styles page. One style can have its own provider. "Keep the provider ready" starts it together with Diduny, so the first request does not wait for the start.

Dictate a lot? "Style after dictation" rewrites the recognized text before it is pasted.

<!-- media: gif | styles.gif | Select a sentence, move the pointer onto "Rewrite", see the list of styles at the side, pick "Gen Z", see the result and "Replace"; open the Styles page with the standard styles and the AI provider -->

## The panel tab at the top center

To open the Diduny panel, you had to hit a thin tab with the pointer. Now the whole screen edge where the tab sits is one big zone. Rest the pointer on it for a moment, and the tab slides out. The panel opens from the tab.

The new default place is the top center of the main display, under the camera on a Mac with a notch. This update moves everyone's tab there once. Drag it somewhere else, and it stays there.

An edge shared with another display has no zone. The tab also stays in while a mouse button is held down.

<!-- media: gif | edge-tab.gif | The top of an empty screen, the pointer rests at the top edge, the tab slides out at the center, the Diduny panel opens -->

## Cloud limit and the models on your Mac

Your Diduny Cloud minutes ran out mid-month, and you need to dictate an email. Now, if the limit is already used up when a dictation or a meeting starts, Diduny takes the first ready model on your Mac: Parakeet, then Whisper, then Apple Speech. The top of the panel says what happened and links to "Plans". With no model on the Mac, it offers "Download Parakeet".

The cloud refused in the middle of a dictation or after Stop? The recording is transcribed on your Mac instead of failing. Voice translation switches to Whisper when Whisper translates into your target language. If it can't, Diduny tells you at the start.

Your Vocabulary words now help Apple Speech and Parakeet. For Parakeet, Diduny downloads a vocabulary model of about 103 MB, and only when you have words. One catch: the model was trained on English, so it helps most with words in Latin script.

Engines → Local models now lists six Parakeet models. Ultra and Redux know 25 languages, Ukrainian included. V2, Phonon-2 and 110M are English only. Each one can be downloaded, deleted, selected and run in the Benchmark. Redux and Phonon-2 need macOS 15.

<!-- media: gif | offline-engines.gif | Start a dictation with the cloud limit used up, see "Cloud limit used up" at the top of the panel and Parakeet V3 as the engine; open Engines → Local models with the list of Parakeet models -->

## Join two accounts

You signed in once with Telegram and once with email, and now Diduny has two accounts with different minutes. Now you can join them into one.

If the email or Google account you add already belongs to another account of yours, "Join accounts…" appears after the code or the sign-in. The sheet shows both accounts. The one with a plan is selected, and you can pick the other one.

- The sign-in methods of both accounts open the one you keep.
- The minutes of the other account move to it. So does its plan, if the kept account has none.
- The other account closes.
- Meetings and notes stay on your Mac. They are not on the server.

With Telegram, confirm the join in the bot, and the Account page opens the same sheet. Then the account signed in on this Mac stays. If both accounts have a paid plan, Diduny does not join them on its own, so no paid time is lost. Click "Write to support", and we join them for you.

The Account page itself now looks like onboarding: who you are and your plan, then your sign-in methods with one "Unlink" action, then billing.

<!-- media: gif | account-join.gif | Open Account, see the name, email and sign-in methods; open the "Join your two Diduny accounts" sheet with an email account and a Telegram account -->

## Fixes

- The What's New card now shows Clipboard History (⌥⌘H) and the Permission Navigator from 2.29 correctly. (2.30.0)
- During live translation, the original text stays visible until its translation arrives. (2.30.0)
- The window no longer stays wide when you go to a narrow page. (2.30.0)
- An open "N dictations" group near the end of the day in Recordings is no longer cut off. (2.30.0)

## How to update

Diduny updates on its own when nothing is recording. If you are still on an older version, open Diduny → About Diduny → Check for Updates.
