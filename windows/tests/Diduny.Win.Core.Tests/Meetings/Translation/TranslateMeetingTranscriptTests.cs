using Diduny.Win.Core.Languages;
using Diduny.Win.Core.Meetings.Translation;
using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Tests.Meetings.Translation;

// Port of: TranslateMeetingTranscriptTests (DidunyTests/TranslateMeetingTranscriptTests.swift), plus the token filter of
// AppDelegate.filterMeetingTranslatedTokens.
public sealed class TranslateMeetingTranscriptTests
{
    private const string SpeakerFormat = "Speaker {0}";

    private readonly TranslationLanguagePair pair = new("en", "uk");

    private static RealtimeToken Original(string text, string? speaker, string language, bool final = true) =>
        new(text, final, speaker, language: language, translationStatus: "original");

    private static RealtimeToken Translated(string text, string into, string from, string? speaker = null, bool final = true) =>
        new(text, final, speaker, language: into, sourceLanguage: from, translationStatus: "translation");

    [Fact]
    public void Two_speakers_in_two_languages_get_direction_labels_originals_and_translations_in_token_order()
    {
        var transcript = new TranslateMeetingTranscript(pair);
        transcript.Process(
        [
            Original("Привіт", "1", "uk"),
            Translated("Hello", "en", "uk"),
            Original("Thanks", "2", "en"),
            Translated("Дякую", "uk", "en"),
        ]);

        var turns = transcript.Turns;
        Assert.Equal(["Speaker 1 · UK → EN", "Speaker 2 · EN → UK"], turns.Select(t => t.Label(SpeakerFormat)));
        Assert.Equal(["Привіт", "Thanks"], turns.Select(t => t.Original));
        Assert.Equal(["Hello", "Дякую"], turns.Select(t => t.Translation));
    }

    [Fact]
    public void Translated_tokens_without_a_speaker_keep_the_turns_speaker()
    {
        var transcript = new TranslateMeetingTranscript(pair);
        transcript.Process([Original("Привіт", "1", "uk"), Translated("Hello", "en", "uk")]);
        var turn = Assert.Single(transcript.Turns);
        Assert.Equal("1", turn.Speaker);
    }

    [Fact]
    public void An_original_after_translated_text_opens_a_new_turn_for_the_same_speaker()
    {
        var transcript = new TranslateMeetingTranscript(pair);
        transcript.Process([Original("Раз", "1", "uk"), Translated("One", "en", "uk"), Original("Два", "1", "uk")]);
        Assert.Equal(["Раз", "Два"], transcript.Turns.Select(t => t.Original));
    }

    [Fact]
    public void The_shown_language_falls_back_to_the_other_language_of_the_pair()
    {
        var transcript = new TranslateMeetingTranscript(pair);
        transcript.Process([Original("Hi", "1", "en")]);
        Assert.Equal("Speaker 1 · EN → UK", transcript.Turns[0].Label(SpeakerFormat));
    }

    [Fact]
    public void Provisional_tokens_are_replaced_by_the_next_batch_and_cleared_by_finals()
    {
        var transcript = new TranslateMeetingTranscript(pair);
        transcript.Process([Original("Hel", "1", "en", final: false)]);
        Assert.Equal("Hel", transcript.Turns[0].Original);
        transcript.Process([Original("Hello", "1", "en", final: false)]);
        Assert.Equal("Hello", transcript.Turns[0].Original);
        transcript.Process([Original("Hello", "1", "en")]);
        Assert.Equal(["Hello"], transcript.Turns.Select(t => t.Original));
    }

    [Fact]
    public void Copy_text_has_the_translations_with_their_labels_and_no_originals()
    {
        var transcript = new TranslateMeetingTranscript(pair);
        transcript.Process([Original("Привіт", "1", "uk"), Translated("Hello", "en", "uk")]);
        Assert.Equal("Speaker 1 · UK → EN\nHello", transcript.TranslationText(SpeakerFormat));
    }

    [Fact]
    public void The_saved_text_keeps_only_translated_tokens()
    {
        IReadOnlyList<RealtimeToken> tokens = [Original("Привіт", "1", "uk"), Translated("Hello", "en", "uk")];
        Assert.Equal(["Hello"], MeetingTranslatedTokenFilter.Filter(tokens, "en").Select(t => t.Text));

        // No status at all: every token; a status of an unknown form: the target-language tokens.
        IReadOnlyList<RealtimeToken> plain = [new("a", true, language: "uk"), new("b", true, language: "en")];
        Assert.Equal(["a", "b"], MeetingTranslatedTokenFilter.Filter(plain, "en").Select(t => t.Text));
        IReadOnlyList<RealtimeToken> odd = [new("a", true, language: "uk", translationStatus: "x"), new("b", true, language: "en", translationStatus: "y")];
        Assert.Equal(["b"], MeetingTranslatedTokenFilter.Filter(odd, "en").Select(t => t.Text));
    }
}
