using System.Text.Json;
using Diduny.Win.Core.Realtime;

namespace Diduny.Win.Core.Tests.Realtime;

// RealtimeResponse has no Swift tests (its decoder is private on the Mac). New Windows tests of spec 07 section 8.3:
// snake and camel keys, the text/token/word and speaker aliases, and the lenient scalar decoding.
public sealed class RealtimeResponseTests
{
    private static RealtimeResponse Decode(string json)
    {
        using var document = JsonDocument.Parse(json);
        return RealtimeResponse.Decode(document.RootElement);
    }

    [Fact]
    public void Snake_case_token()
    {
        var token = Assert.Single(Decode("""
            {"tokens":[{"text":" hi","is_final":true,"speaker":"1","start_ms":120,"end_ms":480,"language":"uk",
                        "source_language":"en","translation_status":"translation"}]}
            """).Tokens!);

        Assert.Equal(new RealtimeResponse.Token(" hi", true, "1", 120, 480, "uk", "en", "translation"), token);
    }

    [Fact]
    public void Camel_case_token_and_aliases()
    {
        var token = Assert.Single(Decode("""
            {"words":[{"word":"x","isFinal":"yes","speaker_index":2,"startMs":"10.6","endMs":20.5,
                       "sourceLanguage":" en ","translationStatus":"original"}]}
            """).Tokens!);

        Assert.Equal(new RealtimeResponse.Token("x", true, "2", 11, 21, null, "en", "original"), token);
    }

    [Fact]
    public void Missing_fields_have_defaults()
    {
        var token = Assert.Single(Decode("""{"tokens":[{"token":5}]}""").Tokens!);

        Assert.Equal("5", token.Text);
        Assert.False(token.IsFinal);
        Assert.Null(token.StartMs);
        Assert.Null(token.Speaker);
    }

    [Fact]
    public void Blank_speaker_falls_through_to_the_next_key()
    {
        var token = Assert.Single(Decode("""{"tokens":[{"text":"a","speaker":"  ","speaker_id":"S3"}]}""").Tokens!);

        Assert.Equal("S3", token.Speaker);
    }

    [Fact]
    public void Finished_and_error_keys()
    {
        Assert.True(Decode("""{"is_finished":1}""").Finished);
        Assert.True(Decode("""{"finished":true}""").Finished);
        Assert.Null(Decode("""{}""").Finished);

        var error = Decode("""{"errorCode":503,"error_message":"busy"}""");
        Assert.Equal("503", error.ErrorCode);
        Assert.Equal("busy", error.ErrorMessage);
        Assert.Equal("gone", Decode("""{"message":"gone"}""").ErrorMessage);
    }

    [Fact]
    public void Non_object_is_rejected() =>
        Assert.Throws<JsonException>(() => Decode("[1]"));
}
