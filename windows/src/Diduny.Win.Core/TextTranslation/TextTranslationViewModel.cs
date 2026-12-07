using System.ComponentModel;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Session;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.Time;

namespace Diduny.Win.Core.TextTranslation;

/// <summary>Translates <c>text</c> from a code or "auto" into a code (<see cref="TranslationClient.TranslateAsync"/>).</summary>
public delegate Task<string> TextTranslator(string text, string sourceLanguage, string targetLanguage, CancellationToken cancellationToken);

/// <summary>One row of a language picker: the code and the name in the app language.</summary>
public sealed record LanguageOption(string Code, string Name)
{
    public override string ToString() => Name;
}

/// <summary>Resource keys of the Translate window texts (EN and UK in the .resw files).</summary>
public static class TextTranslationTextKeys
{
    public const string Auto = "TranslateWindow_Auto";
    public const string Unknown = "TranslateWindow_Unknown";
    public const string LimitReached = "TranslateWindow_LimitReached";

    /// <summary>"Translation failed: {0}". {0} = the error body of the server.</summary>
    public const string Failed = "TranslateWindow_Failed";
    public const string FailedGeneric = "TranslateWindow_FailedGeneric";
    public const string EmptyResult = "TranslateWindow_EmptyResult";
    public const string CouldNotConnect = "TranslateWindow_CouldNotConnect";
    public const string TimedOut = "TranslateWindow_TimedOut";
    public const string SignInRequired = "Dictation_SignInRequired";
    public const string InvalidResponse = "Dictation_InvalidResponse";
}

// Port of: TextTranslationViewModel (Diduny/Features/TextTranslation/TextTranslationView.swift). Spec 02 sections 1.D, 2.4.
/// <summary>
/// The state of the Translate window (Ctrl+Alt+T): texts, languages, "translating", error, "copied". The view only binds.
/// Create and use it on the UI thread: the awaits resume there. Never logs text, translations or server messages.
/// </summary>
public sealed class TextTranslationViewModel : INotifyPropertyChanged
{
    public const string AutoCode = "auto";

    /// <summary>"Copied to clipboard" shows this long.</summary>
    public static readonly TimeSpan CopiedConfirmationDuration = TimeSpan.FromSeconds(2);

    private readonly SettingsStore settings;
    private readonly TextTranslator translator;
    private readonly Action<string> copyToClipboard;
    private readonly IDelayScheduler scheduler;
    private readonly Func<string, string> text;
    private readonly Func<string, string> languageName;
    private CancellationTokenSource? translation;
    private IScheduledWork? copiedReset;
    private string sourceText = string.Empty;
    private string translatedText = string.Empty;
    private LanguageOption sourceLanguage;
    private LanguageOption targetLanguage;
    private string? detectedLanguageCode;
    private string detectedLanguageName = string.Empty;
    private bool isTranslating;
    private string? errorMessage;
    private bool showCopiedConfirmation;

    /// <param name="text">A resource key of <see cref="TextTranslationTextKeys"/> → the text in the app language.</param>
    /// <param name="languageName">A language code → its name in the app language.</param>
    public TextTranslationViewModel(
        SettingsStore settings,
        TextTranslator translator,
        Action<string> copyToClipboard,
        IDelayScheduler scheduler,
        Func<string, string> text,
        Func<string, string> languageName)
    {
        this.settings = settings;
        this.translator = translator;
        this.copyToClipboard = copyToClipboard;
        this.scheduler = scheduler;
        this.text = text;
        this.languageName = languageName;

        // Your languages first, then the other cloud languages in the Mac order.
        var yours = settings.YourLanguages.Where(c => SupportedLanguage.NormalizedCode(c) == c);
        var ordered = yours.Concat(SupportedLanguage.CloudLanguageCodes).Distinct().Select(c => new LanguageOption(c, languageName(c))).ToList();
        TargetLanguages = ordered;
        SourceLanguages = [new LanguageOption(AutoCode, text(TextTranslationTextKeys.Auto)), .. ordered];
        sourceLanguage = Option(SourceLanguages, settings.TextTranslationSourceLanguage);
        targetLanguage = Option(TargetLanguages, settings.TextTranslationTargetLanguage);
        UpdateDetectedLanguage();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<LanguageOption> SourceLanguages { get; }

    public IReadOnlyList<LanguageOption> TargetLanguages { get; }

    public string SourceText
    {
        get => sourceText;
        set
        {
            if (Set(ref sourceText, value ?? string.Empty))
            {
                UpdateDetectedLanguage();
                Notify(nameof(CanTranslate));
            }
        }
    }

    public string TranslatedText
    {
        get => translatedText;
        set
        {
            if (Set(ref translatedText, value ?? string.Empty))
            {
                Notify(nameof(CanSwap));
                Notify(nameof(CanCopy));
            }
        }
    }

    /// <summary>The source picker; a change is saved (<c>textTranslationSourceLanguage</c>).</summary>
    public LanguageOption SourceLanguage
    {
        get => sourceLanguage;
        set
        {
            if (value is not null && Set(ref sourceLanguage, value))
            {
                settings.TextTranslationSourceLanguage = value.Code;
                Notify(nameof(ShowsDetectedLanguage));
                Notify(nameof(CanSwap));
            }
        }
    }

    /// <summary>The target picker; a change is saved (<c>textTranslationTargetLanguage</c>).</summary>
    public LanguageOption TargetLanguage
    {
        get => targetLanguage;
        set
        {
            if (value is not null && Set(ref targetLanguage, value))
            {
                settings.TextTranslationTargetLanguage = value.Code;
            }
        }
    }

    public string SourceLanguageCode => sourceLanguage.Code;

    public string TargetLanguageCode => targetLanguage.Code;

    /// <summary>The detected cloud language of the source text; null when unknown.</summary>
    public string? DetectedLanguageCode
    {
        get => detectedLanguageCode;
        private set => Set(ref detectedLanguageCode, value);
    }

    /// <summary>The detected language name, or "Unknown".</summary>
    public string DetectedLanguageName
    {
        get => detectedLanguageName;
        private set => Set(ref detectedLanguageName, value);
    }

    /// <summary>The detected language shows only while the source is Auto.</summary>
    public bool ShowsDetectedLanguage => sourceLanguage.Code == AutoCode && detectedLanguageName.Length > 0;

    public bool IsTranslating
    {
        get => isTranslating;
        private set
        {
            if (Set(ref isTranslating, value))
            {
                Notify(nameof(CanTranslate));
            }
        }
    }

    public string? ErrorMessage
    {
        get => errorMessage;
        private set
        {
            if (Set(ref errorMessage, value))
            {
                Notify(nameof(HasError));
            }
        }
    }

    public bool HasError => errorMessage is not null;

    public bool ShowCopiedConfirmation
    {
        get => showCopiedConfirmation;
        private set => Set(ref showCopiedConfirmation, value);
    }

    /// <summary>The Translate button and Ctrl+Enter.</summary>
    public bool CanTranslate => !isTranslating && !string.IsNullOrWhiteSpace(sourceText);

    public bool CanCopy => !string.IsNullOrWhiteSpace(translatedText);

    /// <summary>On only with a translation and a known source language.</summary>
    public bool CanSwap => EffectiveSourceLanguageCode is not null && !string.IsNullOrWhiteSpace(translatedText);

    private string? EffectiveSourceLanguageCode =>
        sourceLanguage.Code == AutoCode ? detectedLanguageCode : SupportedLanguage.NormalizedCode(sourceLanguage.Code);

    // Port of: TextTranslationWindowController.showWindow (the update of an open window).
    /// <summary>A new selection (Ctrl+Alt+T): replaces the source text and translates at once.</summary>
    public void ShowSelection(string selectedText)
    {
        SourceText = selectedText;
        TranslatedText = string.Empty;
        ErrorMessage = null;
        HideCopiedConfirmation();
        Translate();
    }

    public void Translate() => _ = TranslateAsync();

    public async Task TranslateAsync()
    {
        if (string.IsNullOrWhiteSpace(sourceText))
        {
            return;
        }

        IsTranslating = true;
        ErrorMessage = null;
        TranslatedText = string.Empty;
        HideCopiedConfirmation();

        translation?.Cancel();
        translation?.Dispose();
        var current = new CancellationTokenSource();
        translation = current;
        try
        {
            var result = await translator(sourceText, sourceLanguage.Code, targetLanguage.Code, current.Token);
            if (current.IsCancellationRequested)
            {
                return;
            }

            TranslatedText = result;
            IsTranslating = false;
            CopyTranslation();
        }
        catch (OperationCanceledException) when (current.IsCancellationRequested)
        {
            if (translation == current)
            {
                IsTranslating = false;
            }
        }
        catch (Exception ex)
        {
            if (current.IsCancellationRequested)
            {
                return;
            }

            Log.App.Warning($"translate window failed {Log.Error(ex)}");
            ErrorMessage = MessageFor(ex);
            IsTranslating = false;
        }
    }

    /// <summary>Copies the translation (a normal copy) and shows "Copied to clipboard" for 2 s.</summary>
    public void CopyTranslation()
    {
        if (string.IsNullOrWhiteSpace(translatedText))
        {
            return;
        }

        copyToClipboard(translatedText);
        ShowCopiedConfirmation = true;
        copiedReset?.Cancel();
        copiedReset = scheduler.Schedule(CopiedConfirmationDuration.TotalSeconds, () => ShowCopiedConfirmation = false);
    }

    /// <summary>Swaps the texts and the languages; the source becomes the old target, the target the old source.</summary>
    public void SwapLanguagesAndText()
    {
        if (EffectiveSourceLanguageCode is not { } sourceCode)
        {
            return;
        }

        var previousSource = sourceText;
        var previousTarget = targetLanguage.Code;
        SourceText = translatedText;
        TranslatedText = previousSource;
        SourceLanguage = Option(SourceLanguages, previousTarget);
        TargetLanguage = Option(TargetLanguages, sourceCode);
    }

    /// <summary>Stops a running translation (the window hides).</summary>
    public void Cancel()
    {
        translation?.Cancel();
        IsTranslating = false;
    }

    private void UpdateDetectedLanguage()
    {
        DetectedLanguageCode = ScriptLanguageDetector.Detect(sourceText);
        DetectedLanguageName = detectedLanguageCode is { } code ? languageName(code) : text(TextTranslationTextKeys.Unknown);
        Notify(nameof(ShowsDetectedLanguage));
        Notify(nameof(CanSwap));
    }

    private void HideCopiedConfirmation()
    {
        copiedReset?.Cancel();
        copiedReset = null;
        ShowCopiedConfirmation = false;
    }

    /// <summary>The Mac shows the error description; Windows shows a fixed, localized text, except the server body for
    /// "Translation failed: %@" as on the Mac.</summary>
    private string MessageFor(Exception error) => error switch
    {
        TranslationException { Error: TranslationError.QuotaExceeded } => text(TextTranslationTextKeys.LimitReached),
        TranslationException { Error: TranslationError.EmptyResult } => text(TextTranslationTextKeys.EmptyResult),
        TranslationException { ServerMessage: { } message } => string.Format(CultureInfo.CurrentCulture, text(TextTranslationTextKeys.Failed), message),
        TranslationException => text(TextTranslationTextKeys.InvalidResponse),
        AuthException => text(TextTranslationTextKeys.SignInRequired),
        TimeoutException => text(TextTranslationTextKeys.TimedOut),
        HttpRequestException or SocketException or IOException => text(TextTranslationTextKeys.CouldNotConnect),
        _ => text(TextTranslationTextKeys.FailedGeneric),
    };

    private static LanguageOption Option(IReadOnlyList<LanguageOption> options, string code) =>
        options.FirstOrDefault(o => o.Code == code) ?? options[0];

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Notify(name!);
        return true;
    }

    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
