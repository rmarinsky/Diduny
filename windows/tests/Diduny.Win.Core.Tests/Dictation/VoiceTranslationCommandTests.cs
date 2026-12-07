using Diduny.Win.Core.Dictation.Output;
using Diduny.Win.Core.Net;

namespace Diduny.Win.Core.Tests.Dictation;

// Port of: VoiceTranslationCommandTests (DidunyTests/VoiceTranslationCommandTests.swift)
public sealed class VoiceTranslationCommandTests
{
    private static readonly HashSet<string> AllLanguages = [.. SupportedLanguage.CloudLanguageCodes];

    private static VoiceTranslationCommand? Detect(
        string text,
        VoiceTranslationCommandPosition position = VoiceTranslationCommandPosition.StartAndEnd,
        IReadOnlySet<string>? languages = null) =>
        VoiceTranslationCommand.Detect(text, position, languages ?? AllLanguages);

    [Fact]
    public void Trailing_English_command()
    {
        var command = Detect("Привіт, Марто. Зустріч у вівторок. Translate into Spanish.");
        Assert.NotNull(command);
        Assert.Equal("es", command.TargetLanguage);
        Assert.Equal("Translate into Spanish", command.CommandText);
        Assert.Equal("Привіт, Марто. Зустріч у вівторок.", command.RemainingText);
        Assert.Equal(VoiceTranslationCommandPlace.Trailing, command.Position);
    }

    [Fact]
    public void Trailing_command_without_punctuation_before_it()
    {
        var command = Detect("Демо в четвер, translate it into English please");
        Assert.NotNull(command);
        Assert.Equal("en", command.TargetLanguage);
        Assert.Equal("Демо в четвер", command.RemainingText);
    }

    [Fact]
    public void Return_it_to_the_Ukrainian_language()
    {
        var command = Detect("See you on Monday. Return it to the Ukrainian language.");
        Assert.NotNull(command);
        Assert.Equal("uk", command.TargetLanguage);
        Assert.Equal("See you on Monday.", command.RemainingText);
    }

    [Fact]
    public void Ukrainian_commands()
    {
        Assert.Equal("es", Detect("Зустріч завтра. Переклади на іспанську.")?.TargetLanguage);
        Assert.Equal("es", Detect("Зустріч завтра. Переклади іспанською мовою")?.TargetLanguage);
        Assert.Equal("uk", Detect("See you tomorrow. Українською.")?.TargetLanguage);
        Assert.Equal("uk", Detect("See you tomorrow, назад українською")?.TargetLanguage);
    }

    [Fact]
    public void Leading_command()
    {
        var command = Detect("In English. 1886 рік, Нью-Йорк.");
        Assert.NotNull(command);
        Assert.Equal("en", command.TargetLanguage);
        Assert.Equal("In English", command.CommandText);
        Assert.Equal("1886 рік, Нью-Йорк.", command.RemainingText);
        Assert.Equal(VoiceTranslationCommandPlace.Leading, command.Position);
    }

    [Fact]
    public void Leading_command_ignored_when_listening_at_end_only() =>
        Assert.Null(Detect("In English. 1886 рік, Нью-Йорк.", VoiceTranslationCommandPosition.EndOnly));

    [Fact]
    public void End_wins_and_both_commands_are_removed()
    {
        var command = Detect("In English. Зустріч завтра. Translate into German.");
        Assert.NotNull(command);
        Assert.Equal("de", command.TargetLanguage);
        Assert.Equal("Зустріч завтра.", command.RemainingText);
    }

    [Fact]
    public void Command_in_the_middle_is_content()
    {
        Assert.Null(Detect("Ми домовились, що translate into Spanish зробимо завтра."));
        Assert.Null(Detect("Він сказав in English і пішов далі"));
    }

    [Fact]
    public void Words_after_the_command_make_it_content() =>
        Assert.Null(Detect("Зустріч завтра. Translate into Spanish. Ні, лишаємо так"));

    [Fact]
    public void Bare_language_name_is_not_a_command()
    {
        Assert.Null(Detect("We are learning Spanish"));
        Assert.Null(Detect("I talked to Spanish"));
    }

    [Fact]
    public void Language_outside_allowed_set_is_not_a_command()
    {
        HashSet<string> enUk = ["en", "uk"];
        Assert.Null(Detect("Зустріч завтра. Translate into Spanish.", languages: enUk));
        Assert.Equal("en", Detect("Зустріч завтра. In English.", languages: enUk)?.TargetLanguage);
    }

    [Fact]
    public void Native_language_name() =>
        Assert.Equal("es", Detect("Nos vemos mañana. Translate into español")?.TargetLanguage);

    // MARK: - WP-53 "Anywhere"

    [Fact]
    public void T5LA06_anywhere_finds_the_command_in_the_middle_and_cuts_it()
    {
        var command = Detect("Hello team, translate into Polish, see you on Friday.", VoiceTranslationCommandPosition.Anywhere);
        Assert.NotNull(command);
        Assert.Equal("pl", command.TargetLanguage);
        Assert.Equal("translate into Polish", command.CommandText);
        Assert.Equal("Hello team, see you on Friday.", command.RemainingText);
        Assert.Equal(VoiceTranslationCommandPlace.Middle, command.Position);

        var ukrainian = Detect("Привіт, переклади на польську, побачимось у п'ятницю", VoiceTranslationCommandPosition.Anywhere);
        Assert.NotNull(ukrainian);
        Assert.Equal("pl", ukrainian.TargetLanguage);
        Assert.Equal("Привіт, побачимось у п'ятницю", ukrainian.RemainingText);
    }

    [Fact]
    public void T5LA06_anywhere_still_cuts_the_head_command()
    {
        var command = Detect("please translate into Polish this text", VoiceTranslationCommandPosition.Anywhere);
        Assert.NotNull(command);
        Assert.Equal("pl", command.TargetLanguage);
        Assert.Equal("this text", command.RemainingText);
    }

    /// <summary>05 §2.3 risk: "to translate into X" in a sentence stays content.</summary>
    [Fact]
    public void T5LA06_anywhere_ignores_an_infinitive_in_a_sentence() =>
        Assert.Null(Detect("we need to translate into Polish by Friday", VoiceTranslationCommandPosition.Anywhere));

    [Fact]
    public void T5LA06_anywhere_needs_a_verb_in_the_middle()
    {
        Assert.Null(Detect("Він сказав in English і пішов далі", VoiceTranslationCommandPosition.Anywhere));
        Assert.Null(Detect("We talked about Polish грамматику today", VoiceTranslationCommandPosition.Anywhere));
    }

    [Fact]
    public void T5LA07_end_wins_over_the_middle()
    {
        var command = Detect("Hi, translate into Polish, bye. Translate into German.", VoiceTranslationCommandPosition.Anywhere);
        Assert.NotNull(command);
        Assert.Equal("de", command.TargetLanguage);
        Assert.Equal(VoiceTranslationCommandPlace.Trailing, command.Position);
    }

    [Fact]
    public void T5LA07_existing_positions_ignore_the_middle()
    {
        const string text = "Hello team, translate into Polish, see you on Friday.";
        Assert.Null(Detect(text, VoiceTranslationCommandPosition.StartAndEnd));
        Assert.Null(Detect(text, VoiceTranslationCommandPosition.EndOnly));
    }
}
