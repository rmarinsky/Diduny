using Diduny.Win.Core.Dictation;

namespace Diduny.Win.Core.Tests.Dictation;

// Port of: SpokenCommandProcessorTests (DidunyTests/SpokenCommandProcessorTests.swift),
// TranscriptCleanupServiceTests.chatMessageFormatting (DidunyTests/TranscriptCleanupServiceTests.swift),
// ForceSubmitPolicyTests (DidunyTests/ForceSubmitPolicyTests.swift).
// Skipped: ForceSubmitPolicyTests.submitKey (Command-Return is Mac only; Windows sends Enter) and the armed-flag
// tests of ForceSubmitService (service, not policy).
public sealed class TextPipelineTests
{
    [Theory]
    [InlineData("Hello, period. How are you question mark", "Hello. How are you?")]
    [InlineData("Wait comma really exclamation point", "Wait, really!")]
    [InlineData("It ends here Full Stop then more", "It ends here. Then more")]
    [InlineData("Items colon milk", "Items: milk")]
    [InlineData("Привіт кома як справи знак питання", "Привіт, як справи?")]
    [InlineData("перше крапка з комою друге крапка", "перше; друге.")]
    [InlineData("Список двокрапка молоко знак оклику", "Список: молоко!")]
    [InlineData("Кінець Крапка далі", "Кінець. Далі")]
    [InlineData("Cześć przecinek co słychać kropka nowa linia dzięki wykrzyknik", "Cześć, co słychać.\nDzięki!")]
    [InlineData("Lista dwukropek mleko znak zapytania", "Lista: mleko?")]
    [InlineData("Raz nowy akapit dwa usuń to", "Raz\n\n")]
    [InlineData("First line, new line. second line", "First line\nSecond line")]
    [InlineData("перший новий абзац другий", "перший\n\nДругий")]
    [InlineData("Done period new line next", "Done.\nNext")]
    [InlineData("Scratch that, hello there.", "Hello there.")]
    [InlineData("First sentence. Second wrong scratch that third.", "First sentence. Third.")]
    [InlineData("Привіт. Це помилка, видали це. Все добре.", "Привіт. Все добре.")]
    [InlineData("Один. Два. скасуй це", "Один.")]
    [InlineData("Line one\nline two scratch that line three", "Line one\nLine three")]
    [InlineData("The commander saw a periodic комар", "The commander saw a periodic комар")]
    [InlineData("двокрапкаx and colonel", "двокрапкаx and colonel")]
    [InlineData("For the period of time we wait period", "For the period of time we wait.")]
    [InlineData("Тут ця кома зайва крапка", "Тут ця кома зайва.")]
    [InlineData("Amount is 3.14 scratch that use 3.15", "Use 3.15")]
    [InlineData("Just a normal sentence, nothing to do here.\nSecond line.", "Just a normal sentence, nothing to do here.\nSecond line.")]
    [InlineData("", "")]
    public void Spoken_commands(string input, string expected) =>
        Assert.Equal(expected, SpokenCommandProcessor.Apply(input));

    [Theory]
    [InlineData(" Так, добре. Зараз перевірю. ", "так, добре. Зараз перевірю")]
    [InlineData("Роман перевірить.", "роман перевірить")]
    [InlineData("API готовий.", "api готовий")]
    [InlineData("ТАК.", "так")]
    [InlineData("Так?", "так?")]
    [InlineData("Так!", "так!")]
    [InlineData("Це я.", "це я")]
    [InlineData("Буду о 5.", "буду о 5")]
    [InlineData("Підпис Р.", "підпис Р")]
    [InlineData("https://example.com", "https://example.com")]
    [InlineData("`Hello.world.`", "`hello.world.`")]
    [InlineData("Так...", "так...")]
    [InlineData("Так.\n\nДобре.", "Так.\n\nДобре.")]
    [InlineData("Dr.", "dr")]
    [InlineData("Bonjour Marie.", "bonjour Marie")]
    [InlineData("Übermorgen geht es los.", "übermorgen geht es los")]
    [InlineData("«Роман перевірить?»", "«роман перевірить?»")]
    [InlineData("你好。", "你好")]
    [InlineData("こんにちは．", "こんにちは")]
    [InlineData("شکریہ۔", "شکریہ")]
    [InlineData("你好？！", "你好？！")]
    [InlineData("Так…", "так…")]
    [InlineData("", "")]
    public void Chat_messages_lowercase_the_first_word_and_drop_one_full_stop(string input, string expected) =>
        Assert.Equal(expected, MessageFormatting.PreparedMessageText(input, isMessage: true, MessageFormattingMode.Chat));

    [Fact]
    public void Normal_mode_long_text_and_meetings_keep_their_formatting()
    {
        Assert.Equal("Так.", MessageFormatting.PreparedMessageText("Так.", isMessage: true, MessageFormattingMode.Normal));
        Assert.Equal("Так.", MessageFormatting.PreparedMessageText("Так.", isMessage: false, MessageFormattingMode.Chat));
        var longText = "Так, " + string.Concat(Enumerable.Repeat("довге повідомлення ", 20)) + "готове.";
        Assert.Equal(longText, MessageFormatting.PreparedMessageText(longText, isMessage: true, MessageFormattingMode.Chat));
    }

    [Fact]
    public void Empty_dictation_is_an_error()
    {
        Assert.Throws<EmptyTranscriptionException>(() => MessageFormatting.RequireNonempty(" \n"));
        Assert.Equal("так", MessageFormatting.RequireNonempty("так"));
    }

    [Theory]
    [InlineData(true, true, true, true, true)]
    [InlineData(false, true, true, true, false)]
    [InlineData(true, false, true, true, false)]
    [InlineData(true, true, false, true, false)]
    [InlineData(true, true, true, false, false)]
    public void Force_submit_only_after_a_successful_paste(bool armed, bool autoPaste, bool hasText, bool pasted, bool expected) =>
        Assert.Equal(expected, ForceSubmitPolicy.ShouldSubmit(armed, autoPaste, hasText, pasted));
}
