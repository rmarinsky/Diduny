using Diduny.Win.Core.Net;
using Diduny.Win.Core.Session;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Tests.TestSupport;
using Diduny.Win.Core.TextTranslation;

namespace Diduny.Win.Core.Tests.TextTranslation;

// Port of: test_textTranslationSwap_swapsLanguagesAndEditableText (DidunyTests/SettingsStorageProviderTests.swift), plus the
// window rules of spec 02 sections 1.D and 2.4.
public sealed class TextTranslationViewModelTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "diduny-texttranslation-" + Guid.NewGuid().ToString("N"));
    private readonly ManualScheduler scheduler = new();
    private readonly List<string> copied = [];
    private readonly List<(string Text, string Source, string Target)> requests = [];
    private Func<CancellationToken, Task<string>> answer = _ => Task.FromResult("bonjour");

    public TextTranslationViewModelTests() => Settings = SettingsStore.Load(Path.Combine(dir, "settings.json"));

    private SettingsStore Settings { get; }

    public void Dispose()
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private TextTranslationViewModel Make(string source = "hello")
    {
        var model = new TextTranslationViewModel(
            Settings,
            (text, sl, tl, ct) =>
            {
                requests.Add((text, sl, tl));
                return answer(ct);
            },
            copied.Add,
            scheduler,
            key => "[" + key + "]",
            code => "name:" + code);
        model.SourceText = source;
        return model;
    }

    [Fact]
    public void Swap_swaps_languages_and_editable_text()
    {
        Settings.TranslationTargetLanguages = ["en", "fr"];
        Settings.TextTranslationSourceLanguage = "en";
        Settings.TextTranslationTargetLanguage = "fr";
        var model = Make();
        model.TranslatedText = "bonjour";

        model.SwapLanguagesAndText();

        Assert.Equal("bonjour", model.SourceText);
        Assert.Equal("hello", model.TranslatedText);
        Assert.Equal("fr", model.SourceLanguageCode);
        Assert.Equal("en", model.TargetLanguageCode);
        Assert.Equal("fr", Settings.TextTranslationSourceLanguage);
        Assert.Equal("en", Settings.TextTranslationTargetLanguage);
    }

    [Fact]
    public void Swap_with_auto_uses_the_detected_language()
    {
        Settings.TextTranslationTargetLanguage = "uk";
        var model = Make("Good morning");
        Assert.True(model.ShowsDetectedLanguage);
        Assert.Equal("name:en", model.DetectedLanguageName);
        Assert.False(model.CanSwap);

        model.TranslatedText = "Доброго ранку";
        Assert.True(model.CanSwap);
        model.SwapLanguagesAndText();

        Assert.Equal("uk", model.SourceLanguageCode);
        Assert.Equal("en", model.TargetLanguageCode);
    }

    [Fact]
    public void Swap_is_off_while_the_auto_source_is_unknown()
    {
        var model = Make("12345");
        model.TranslatedText = "12345";
        Assert.Equal("[TranslateWindow_Unknown]", model.DetectedLanguageName);
        Assert.False(model.CanSwap);
        model.SwapLanguagesAndText();
        Assert.Equal("12345", model.SourceText);
        Assert.Equal(TextTranslationViewModel.AutoCode, model.SourceLanguageCode);
    }

    [Fact]
    public async Task Translate_sends_the_languages_and_copies_the_result_for_two_seconds()
    {
        Settings.TextTranslationTargetLanguage = "fr";
        var model = Make();

        await model.TranslateAsync();

        Assert.Equal([("hello", "auto", "fr")], requests);
        Assert.Equal("bonjour", model.TranslatedText);
        Assert.False(model.IsTranslating);
        Assert.Equal(["bonjour"], copied);
        Assert.True(model.ShowCopiedConfirmation);
        scheduler.Advance(1.9);
        Assert.True(model.ShowCopiedConfirmation);
        scheduler.Advance(0.1);
        Assert.False(model.ShowCopiedConfirmation);
    }

    [Fact]
    public async Task Blank_source_does_not_translate()
    {
        var model = Make("   ");
        Assert.False(model.CanTranslate);
        await model.TranslateAsync();
        Assert.Empty(requests);
    }

    [Fact]
    public async Task Translating_disables_the_button_until_the_answer()
    {
        var pending = new TaskCompletionSource<string>();
        answer = _ => pending.Task;
        var model = Make();

        var run = model.TranslateAsync();
        Assert.True(model.IsTranslating);
        Assert.False(model.CanTranslate);
        pending.SetResult("bonjour");
        await run;
        Assert.True(model.CanTranslate);
    }

    [Theory]
    [MemberData(nameof(Errors))]
    public async Task Errors_show_their_text(Exception error, string expected)
    {
        answer = _ => Task.FromException<string>(error);
        var model = Make();

        await model.TranslateAsync();

        Assert.Equal(expected, model.ErrorMessage);
        Assert.True(model.HasError);
        Assert.False(model.IsTranslating);
        Assert.Empty(copied);
    }

    public static TheoryData<Exception, string> Errors() => new()
    {
        { new TranslationException(TranslationError.QuotaExceeded, 402), "[TranslateWindow_LimitReached]" },
        { new TranslationException(TranslationError.RequestFailed, 500, "boom"), "[TranslateWindow_Failed]" },
        { new TranslationException(TranslationError.RequestFailed, 200), "[Dictation_InvalidResponse]" },
        { new TranslationException(TranslationError.EmptyResult, 200), "[TranslateWindow_EmptyResult]" },
        { new TimeoutException(), "[TranslateWindow_TimedOut]" },
        { new HttpRequestException(), "[TranslateWindow_CouldNotConnect]" },
        { new AuthException(AuthError.NotAuthenticated), "[Dictation_SignInRequired]" },
        { new InvalidOperationException(), "[TranslateWindow_FailedGeneric]" },
    };

    [Fact]
    public async Task A_new_translation_clears_the_error()
    {
        answer = _ => Task.FromException<string>(new TimeoutException());
        var model = Make();
        await model.TranslateAsync();
        Assert.True(model.HasError);

        answer = _ => Task.FromResult("ok");
        await model.TranslateAsync();
        Assert.Null(model.ErrorMessage);
        Assert.Equal("ok", model.TranslatedText);
    }

    [Fact]
    public async Task A_new_selection_replaces_the_source_and_drops_the_old_answer()
    {
        var first = new TaskCompletionSource<string>();
        answer = _ => first.Task;
        var model = Make("one");
        var run = model.TranslateAsync();

        answer = _ => Task.FromResult("deux");
        model.ShowSelection("two");
        first.SetResult("un");
        await run;

        Assert.Equal("two", model.SourceText);
        Assert.Equal("deux", model.TranslatedText);
        Assert.Equal(["deux"], copied);
        Assert.Equal(["one", "two"], requests.Select(r => r.Text));
    }

    [Fact]
    public void Picked_languages_are_saved()
    {
        var model = Make();
        model.SourceLanguage = model.SourceLanguages.First(o => o.Code == "pl");
        model.TargetLanguage = model.TargetLanguages.First(o => o.Code == "de");

        Assert.Equal("pl", Settings.TextTranslationSourceLanguage);
        Assert.Equal("de", Settings.TextTranslationTargetLanguage);
        Assert.False(model.ShowsDetectedLanguage);

        var reopened = Make();
        Assert.Equal("pl", reopened.SourceLanguageCode);
        Assert.Equal("de", reopened.TargetLanguageCode);
    }

    [Fact]
    public void Pickers_list_auto_then_your_languages_first()
    {
        Settings.YourLanguages = ["uk", "pl"];
        var model = Make();

        Assert.Equal(["auto", "uk", "pl"], model.SourceLanguages.Take(3).Select(o => o.Code));
        Assert.Equal("[TranslateWindow_Auto]", model.SourceLanguages[0].Name);
        Assert.Equal(["uk", "pl"], model.TargetLanguages.Take(2).Select(o => o.Code));
        Assert.Equal(SupportedLanguage.CloudLanguageCodes.Count, model.TargetLanguages.Count);
        Assert.Equal("name:uk", model.TargetLanguages[0].Name);
    }

    [Fact]
    public void Defaults_are_auto_and_the_voice_translation_target()
    {
        var model = Make();
        Assert.Equal("auto", model.SourceLanguageCode);
        Assert.Equal(Settings.VoiceTranslationTargetLanguage, model.TargetLanguageCode);
    }
}
