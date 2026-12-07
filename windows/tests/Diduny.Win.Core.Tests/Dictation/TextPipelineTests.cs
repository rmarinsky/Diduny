using Diduny.Win.Core.Dictation;

namespace Diduny.Win.Core.Tests.Dictation;

// Port of: TranscriptCleanupServiceTests.chatMessageFormatting (DidunyTests/TranscriptCleanupServiceTests.swift),
// ForceSubmitPolicyTests (DidunyTests/ForceSubmitPolicyTests.swift).
// Skipped: ForceSubmitPolicyTests.submitKey (Command-Return is Mac only; Windows sends Enter) and the armed-flag
// tests of ForceSubmitService (service, not policy).
public sealed class TextPipelineTests
{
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
