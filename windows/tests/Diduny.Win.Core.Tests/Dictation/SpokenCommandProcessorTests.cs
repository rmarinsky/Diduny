using Diduny.Win.Core.Dictation;

namespace Diduny.Win.Core.Tests.Dictation;

// Port of: SpokenCommandProcessorTests (DidunyTests/SpokenCommandProcessorTests.swift), one test per Swift test.
public sealed class SpokenCommandProcessorTests
{
    [Fact]
    public void English_punctuation_with_punctuation_the_model_attached()
    {
        Assert.Equal("Hello. How are you?", SpokenCommandProcessor.Apply("Hello, period. How are you question mark"));
        Assert.Equal("Wait, really!", SpokenCommandProcessor.Apply("Wait comma really exclamation point"));
        Assert.Equal("It ends here. Then more", SpokenCommandProcessor.Apply("It ends here Full Stop then more"));
        Assert.Equal("Items: milk", SpokenCommandProcessor.Apply("Items colon milk"));
    }

    [Fact]
    public void Ukrainian_punctuation_semicolon_before_period_and_comma()
    {
        Assert.Equal("Привіт, як справи?", SpokenCommandProcessor.Apply("Привіт кома як справи знак питання"));
        Assert.Equal("перше; друге.", SpokenCommandProcessor.Apply("перше крапка з комою друге крапка"));
        Assert.Equal("Список: молоко!", SpokenCommandProcessor.Apply("Список двокрапка молоко знак оклику"));
        Assert.Equal("Кінець. Далі", SpokenCommandProcessor.Apply("Кінець Крапка далі"));
    }

    [Fact]
    public void Polish_punctuation_and_line_breaks()
    {
        Assert.Equal("Cześć, co słychać.\nDzięki!", SpokenCommandProcessor.Apply("Cześć przecinek co słychać kropka nowa linia dzięki wykrzyknik"));
        Assert.Equal("Lista: mleko?", SpokenCommandProcessor.Apply("Lista dwukropek mleko znak zapytania"));
        Assert.Equal("Raz\n\n", SpokenCommandProcessor.Apply("Raz nowy akapit dwa usuń to"));
    }

    [Fact]
    public void New_line_and_new_paragraph_capitalize_what_follows()
    {
        Assert.Equal("First line\nSecond line", SpokenCommandProcessor.Apply("First line, new line. second line"));
        Assert.Equal("перший\n\nДругий", SpokenCommandProcessor.Apply("перший новий абзац другий"));
        Assert.Equal("Done.\nNext", SpokenCommandProcessor.Apply("Done period new line next"));
    }

    [Fact]
    public void Scratch_that_at_the_start_removes_only_the_command() =>
        Assert.Equal("Hello there.", SpokenCommandProcessor.Apply("Scratch that, hello there."));

    [Fact]
    public void Scratch_that_in_the_middle_removes_the_sentence_before_it()
    {
        Assert.Equal("First sentence. Third.", SpokenCommandProcessor.Apply("First sentence. Second wrong scratch that third."));
        Assert.Equal("Привіт. Все добре.", SpokenCommandProcessor.Apply("Привіт. Це помилка, видали це. Все добре."));
        Assert.Equal("Один.", SpokenCommandProcessor.Apply("Один. Два. скасуй це"));
        Assert.Equal("Line one\nLine three", SpokenCommandProcessor.Apply("Line one\nline two scratch that line three"));
    }

    [Fact]
    public void Command_words_inside_other_words_stay()
    {
        Assert.Equal("The commander saw a periodic комар", SpokenCommandProcessor.Apply("The commander saw a periodic комар"));
        Assert.Equal("двокрапкаx and colonel", SpokenCommandProcessor.Apply("двокрапкаx and colonel"));
    }

    [Fact]
    public void A_command_word_after_a_determiner_is_an_ordinary_noun()
    {
        Assert.Equal("For the period of time we wait.", SpokenCommandProcessor.Apply("For the period of time we wait period"));
        Assert.Equal("Тут ця кома зайва.", SpokenCommandProcessor.Apply("Тут ця кома зайва крапка"));
    }

    [Fact]
    public void Scratch_that_keeps_a_decimal_number_in_the_sentence_it_removes() =>
        Assert.Equal("Use 3.15", SpokenCommandProcessor.Apply("Amount is 3.14 scratch that use 3.15"));

    [Fact]
    public void Text_without_commands_passes_through_unchanged()
    {
        const string text = "Just a normal sentence, nothing to do here.\nSecond line.";
        Assert.Equal(text, SpokenCommandProcessor.Apply(text));
        Assert.Equal(string.Empty, SpokenCommandProcessor.Apply(string.Empty));
    }
}
