import Foundation

/// One way to rewrite text (Settings > Styles): an emoji, a name and the instruction the model gets.
struct RewriteStyle: Codable, Equatable, Identifiable, Sendable {
    var id: String
    var emoji: String
    var name: String
    var instruction: String
    /// Listed under Rewrite in the selected-text menu.
    var showsInMenu = true
    /// One of the styles Diduny ships; "Restore standard styles" brings these back.
    var isStandard = false
    /// A `RewriteProvider` raw value; nil uses the provider chosen for all styles.
    var provider: String?

    static let newEmoji = "✍️"

    /// A style with no instruction is never offered.
    var isUsable: Bool { !instruction.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }

    var copy: RewriteStyle {
        var style = self
        style.id = UUID().uuidString
        style.name = String(format: String(localized: "%@, copy"), name)
        style.isStandard = false
        return style
    }

    /// The standard styles with their first text, then the person's own styles.
    static func restoringStandard(_ styles: [RewriteStyle], ukrainian: Bool) -> [RewriteStyle] {
        standard(ukrainian: ukrainian) + styles.filter { !$0.isStandard }
    }

    // swiftlint:disable line_length
    static func standard(ukrainian: Bool) -> [RewriteStyle] {
        let rows: [(id: String, emoji: String, uk: (String, String), en: (String, String))] = [
            ("fix", "✅",
             ("Виправити помилки", "Виправ орфографічні, пунктуаційні та граматичні помилки й одруківки. Більше нічого не змінюй: залиш слова, тон і порядок речень автора. Лапки, тире й апострофи не чіпай, якщо вони не помилкові."),
             ("Fix mistakes", "Fix spelling, punctuation and grammar mistakes and typos. Change nothing else: keep the author's words, tone and sentence order. Leave quotation marks, dashes and apostrophes as they are unless they are wrong.")),
            ("professional", "💼",
             ("Діловий", "Перепиши в діловому тоні: ввічливо, чітко й по суті, без канцеляризмів і зайвих слів. Збережи кожне прохання, термін і домовленість. Збережи форму оригіналу: якщо в ньому не було привітання чи підпису, не додавай їх. Звертайся на «ви», якщо в оригіналі не було «ти»."),
             ("Professional", "Rewrite in a professional tone: polite, clear and direct, without bureaucratic phrases or filler. Keep every request, deadline and agreement. Keep the form of the original: if it had no greeting or signature, add none.")),
            ("softer", "🕊️",
             ("Мʼякше", "Зроби тон спокійнішим і шанобливішим. Прибери звинувачення, сарказм і тиск, але кожне прохання й термін залиш такими ж твердими. Не вибачайся там, де автор не вибачався."),
             ("Softer", "Make the tone calmer and more respectful. Remove blame, sarcasm and pressure, but keep every request and deadline as firm as it was. Do not apologize where the author did not.")),
            ("friendly", "👋",
             ("Дружній", "Перепиши так, як пишуть добре знайомому колезі: тепло, просто, короткими реченнями й звичайними словами. Без сленгу, якого не було в автора, і без емодзі, якщо їх не було в тексті. Звертайся на «ти», якщо в оригіналі не було «ви»."),
             ("Friendly", "Rewrite the way people write to a colleague they know well: warm, simple, short sentences, everyday words. No slang the author did not use, and no emoji unless the text had them.")),
            ("shorter", "✂️",
             ("Коротше", "Скороти текст приблизно вдвічі. Прибери повтори, вступи й слова без змісту. Збережи кожен факт, прохання й термін. Не перетворюй речення на список."),
             ("Shorter", "Make the text about half as long. Cut repeats, introductions and words that carry no meaning. Keep every fact, request and deadline. Do not turn sentences into a list.")),
            ("millennial", "😅",
             ("Міленіал", "Перепиши так, як пише міленіал у месенджері: тепло й трохи самоіронічно, повними реченнями, зі звичними слівцями на кшталт «ну таке», «капець», «лол». Обовʼязково заверши одне з речень дужкою «)» або «))» і додай одне емодзі з цих: 😅 😂 🙈 🥲 🙌 ❤️. Три крапки та знак оклику дозволені. Збережи всі факти й прохання."),
             ("Millennial", "Rewrite the way a millennial writes in a messenger: warm and a bit self-ironic, full sentences, with familiar words like \"lol\", \"honestly\", \"so yeah\". Always end one sentence with \":)\" and add one emoji from these: 😅 😂 🙈 🥲 🙌 ❤️. Three periods and an exclamation mark are fine. Keep every fact and request.")),
            ("genz", "💀",
             ("Зумер", "Перепиши так, як пише зумер у чаті: коротко, з малої літери, без крапки в кінці. Вживай сучасний сленг там, де він доречний: «крінж», «вайб», «імба», «рил». Обовʼязково постав одне або два іронічні емодзі з цих: 💀 😭 🌚 🫠 🥀 🙏. Не вживай 😂, 🙂 і 👍. Без знаків оклику. Збережи всі факти й прохання."),
             ("Gen Z", "Rewrite the way Gen Z writes in a chat: short, lowercase, no period at the end. Use current slang where it fits: \"fr\", \"ngl\", \"lowkey\", \"vibe\". Always add one or two ironic emoji from these: 💀 😭 🌚 🫠 🥀 🙏. Do not use 😂, 🙂 or 👍. No exclamation marks. Keep every fact and request.")),
        ]
        return rows.map { row in
            let text = ukrainian ? row.uk : row.en
            return RewriteStyle(id: "standard." + row.id, emoji: row.emoji, name: text.0, instruction: text.1, isStandard: true)
        }
    }
    // swiftlint:enable line_length
}
