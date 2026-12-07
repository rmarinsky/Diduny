using Diduny.Win.Core.InplaceTranslation;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Session;
using Diduny.Win.Core.Settings;
using Diduny.Win.Hints;
using Diduny.Win.Native.Selection;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.Services;

/// <summary>
/// Translate in place (spec 02 section 1.B), composed: <see cref="InplaceTranslationService"/> with the Windows
/// clipboard and UI Automation (<see cref="InplaceTranslationPlatform"/>), the proxy translation client and the hint
/// badge. No business logic. Create it on the UI thread.
/// </summary>
public sealed class InplaceTranslationComposition : IDisposable
{
    private readonly SettingsStore settings;
    private readonly HttpClient http;
    private readonly HintWindow hint;
    private readonly InplaceTranslationService service;

    public InplaceTranslationComposition(
        DispatcherQueue dispatcher,
        SettingsStore settings,
        Localizer strings,
        AuthService auth,
        Action<string> showToast,
        Action? upgradeRequired,
        Action? quotaReached = null,
        Action<string>? delivered = null)
    {
        this.settings = settings;
        var channel = AppInfo.Channel;
        http = ProxyTransport.CreateHttpClient(AppInfo.Identity);
        var transport = new ProxyTransport(http, () => settings.ProxyBaseUrl(channel)) { UpgradeRequired = upgradeRequired };
        hint = new HintWindow(dispatcher);
        var client = new TranslationClient(auth, transport);
        client.UsageLimitReached += (_, _) => quotaReached?.Invoke();
        service = new InplaceTranslationService(
            new InplaceTranslationPlatform(),
            new Translator(client),
            new Feedback(hint, strings, showToast),
            () => settings.TranslationPair ?? settings.DefaultTranslationLanguagePair,
            delivered);
    }

    /// <summary>The Left Ctrl + Left Alt double tap. Ignored while off in settings or while a run goes on.</summary>
    public void Run()
    {
        if (!settings.InplaceTranslationEnabled)
        {
            Log.App.Info($"[InplaceTranslation] off in settings, ignored");
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await service.RunAsync();
            }
            catch (Exception ex)
            {
                Log.App.Error($"[InplaceTranslation] run crashed {Log.Error(ex)}");
                hint.Hide();
            }
        });
    }

    public void Dispose()
    {
        hint.Dispose();
        http.Dispose();
    }

    private sealed class Translator(TranslationClient client) : IInplaceTranslator
    {
        public Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage, TimeSpan timeout, CancellationToken cancellationToken) =>
            client.TranslateAsync(text, sourceLanguage, targetLanguage, timeout, cancellationToken);
    }

    private sealed class Feedback(HintWindow hint, Localizer strings, Action<string> showToast) : IInplaceTranslationFeedback
    {
        public void ShowWorking(ScreenPoint? anchor) => hint.Show(strings["SelectionHint_Translating"], HintStyle.Working, null, Point(anchor));

        public void ShowSuccess(ScreenPoint? anchor, TimeSpan hold) =>
            hint.Show(strings["SelectionHint_Translated"], HintStyle.Success, hold, Point(anchor));

        public void ShowToast(InplaceTranslationToast toast, ScreenPoint? anchor, TimeSpan visible)
        {
            var (key, style) = toast switch
            {
                InplaceTranslationToast.NothingSelected => ("SelectionHint_SelectText", HintStyle.Info),
                InplaceTranslationToast.QuotaFailure => ("SelectionHint_TranslationQuota", HintStyle.Failure),
                _ => ("SelectionHint_TranslationFailed", HintStyle.Failure),
            };
            hint.Show(strings[key], style, visible, Point(anchor));
        }

        public void ShowPasteElevated() => showToast(strings["Toast_PasteElevated"]);

        public void Hide() => hint.Hide();

        private static (int X, int Y)? Point(ScreenPoint? anchor) => anchor is { } p ? (p.X, p.Y) : null;
    }
}
