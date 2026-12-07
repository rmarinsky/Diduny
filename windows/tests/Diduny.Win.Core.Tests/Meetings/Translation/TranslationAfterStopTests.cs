using Diduny.Win.Core.Engines;
using Diduny.Win.Core.Meetings;
using Diduny.Win.Core.Meetings.Translation;
using Diduny.Win.Core.Settings;

namespace Diduny.Win.Core.Tests.Meetings.Translation;

/// <summary>Records which fake engine ran and what the Diduny text step was asked (Mac FakeQueueEngines).</summary>
internal sealed class FakeTranslationEngines
{
    public List<string> Calls { get; } = [];

    public List<string> Translations { get; } = [];

    public List<string> CloudTargets { get; } = [];

    public bool TranslationFails { get; set; }

    public MeetingTranslationRunner Runner => new()
    {
        CloudOneWay = (target, _) =>
        {
            Calls.Add("cloud");
            CloudTargets.Add(target);
            return Task.FromResult("cloud text");
        },
        Whisper = _ => Record("whisper", "whisper text"),
        WhisperTranslateToEnglish = _ => Record("whisper-translate", "english"),
        OnDevice = (id, _) => Record(id, id + " text"),
        ElevenLabs = _ => Record("elevenlabs", "elevenlabs text"),
        TranslateText = (text, target, _) =>
        {
            Translations.Add(target);
            return TranslationFails ? Task.FromException<string>(new HttpRequestException("down")) : Task.FromResult($"[{target}] {text}");
        },
    };

    private Task<string> Record(string call, string text)
    {
        Calls.Add(call);
        return Task.FromResult(text);
    }
}

// Port of: TranslationAfterStopTests (DidunyTests/TranslationAfterStopTests.swift). Apple Speech is not on Windows.
public sealed class TranslationAfterStopTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Whisper_into_a_non_English_target_transcribes_then_Diduny_translates_once()
    {
        var fakes = new FakeTranslationEngines();
        var text = await fakes.Runner.TranslateAsync(MeetingEngineIds.Whisper, "uk", "ggml-large-v3", Token);
        Assert.Equal(["whisper"], fakes.Calls);
        Assert.Equal(["uk"], fakes.Translations);
        Assert.Equal("[uk] whisper text", text);
    }

    [Theory]
    [InlineData("ggml-large-v3-turbo")]
    [InlineData("ggml-large-v3-turbo-q5_0")]
    [InlineData("ggml-base.en")]
    public async Task Turbo_into_English_goes_to_the_Diduny_step_not_Whispers_translate(string model)
    {
        var fakes = new FakeTranslationEngines();
        _ = await fakes.Runner.TranslateAsync(MeetingEngineIds.Whisper, "en", model, Token);
        Assert.Equal(["whisper"], fakes.Calls);
        Assert.Equal(["en"], fakes.Translations);
    }

    [Fact]
    public async Task A_model_that_translates_gives_Whispers_own_English_and_no_text_step()
    {
        var fakes = new FakeTranslationEngines();
        var text = await fakes.Runner.TranslateAsync(MeetingEngineIds.Whisper, "en", "ggml-large-v3", Token);
        Assert.Equal(["whisper-translate"], fakes.Calls);
        Assert.Empty(fakes.Translations);
        Assert.Equal("english", text);
    }

    [Theory]
    [InlineData(MeetingEngineIds.ElevenLabs)]
    [InlineData(MeetingEngineIds.Parakeet)]
    public async Task ElevenLabs_and_Parakeet_transcribe_then_Diduny_translates_into_the_target(string engine)
    {
        var fakes = new FakeTranslationEngines();
        var text = await fakes.Runner.TranslateAsync(engine, "de", null, Token);
        Assert.Single(fakes.Calls);
        Assert.Equal(["de"], fakes.Translations);
        Assert.StartsWith("[de] ", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_text_step_throws_instead_of_saving_untranslated_text_as_translated()
    {
        var fakes = new FakeTranslationEngines { TranslationFails = true };
        await Assert.ThrowsAsync<MeetingTranslationStepException>(() => fakes.Runner.TranslateAsync(MeetingEngineIds.ElevenLabs, "uk", null, Token));
    }

    [Fact]
    public async Task Diduny_Cloud_translates_the_audio_one_way_into_the_target()
    {
        var fakes = new FakeTranslationEngines();
        _ = await fakes.Runner.TranslateAsync(MeetingEngineIds.DidunyCloud, "uk", null, Token);
        Assert.Equal(["cloud"], fakes.Calls);
        Assert.Empty(fakes.Translations);
        Assert.Equal(["uk"], fakes.CloudTargets);
    }

    [Fact]
    public async Task Translating_never_writes_the_stored_target()
    {
        var root = Path.Combine(Path.GetTempPath(), "diduny-translate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var settings = SettingsStore.Load(Path.Combine(root, "settings.json"));
            var before = settings.DictationTranslationTargetLanguage;
            var fakes = new FakeTranslationEngines();
            _ = await fakes.Runner.TranslateAsync(MeetingEngineIds.Whisper, "de", "ggml-large-v3-turbo", Token);
            _ = await fakes.Runner.TranslateAsync(MeetingEngineIds.Whisper, "en", "ggml-large-v3", Token);
            Assert.Equal(before, settings.DictationTranslationTargetLanguage);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(MeetingEngineIds.ElevenLabs)]
    [InlineData(MeetingEngineIds.Whisper)]
    [InlineData(MeetingEngineIds.Parakeet)]
    public void A_Translate_meeting_on_another_engine_records_only_and_translates_after_Stop(string engine)
    {
        var start = MeetingTranslationRouting.AfterStop(new RunTimeRoute(engine, null, null));
        Assert.Equal(engine, start.Engine);
        Assert.Equal(MeetingSegment.RecordOnly, start.Segment);
        Assert.False(start.IsCloudProvider);
        Assert.False(start.LocalPreview);
        Assert.Equal(engine == MeetingEngineIds.Parakeet ? engine : null, start.AfterStopEngineId);
    }

    [Fact]
    public void Signed_out_Whisper_alone_cannot_reach_a_non_English_target()
    {
        Assert.Equal(RunTimeRouting.LocalTranslation.SignInNeeded, RunTimeRouting.LocalTranslationFor("ggml-large-v3", "uk", signedIn: false));
        Assert.Equal(RunTimeRouting.LocalTranslation.DidunyStep, RunTimeRouting.LocalTranslationFor("ggml-large-v3-turbo", "en", signedIn: true));
        Assert.Equal(RunTimeRouting.LocalTranslation.Whisper, RunTimeRouting.LocalTranslationFor("ggml-large-v3", "en", signedIn: false));
    }
}
