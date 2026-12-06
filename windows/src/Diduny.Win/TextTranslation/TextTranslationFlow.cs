using System.Globalization;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Net;
using Diduny.Win.Core.Session;
using Diduny.Win.Core.Settings;
using Diduny.Win.Core.TextTranslation;
using Diduny.Win.EdgePanel;
using Diduny.Win.Hints;
using Diduny.Win.Native.Clipboard;
using Diduny.Win.Services;
using Microsoft.UI.Dispatching;

namespace Diduny.Win.TextTranslation;

// Port of: AppDelegate+Hotkeys.registerTranslateSelectedTextHotkey (Diduny/App/AppDelegate+Hotkeys.swift). Spec 02
// section 1.D flow.
/// <summary>
/// Ctrl+Alt+T: holds the clipboard round trip, copies the selection, then opens the Translate window (or updates the open
/// one) and translates at once. No selection → hint "Select text to translate" (2 s, Windows change). An elevated target
/// → nothing shown, logged. Use on the UI thread. Never logs the text.
/// </summary>
internal sealed class TextTranslationFlow : IDisposable
{
    private static readonly TimeSpan HintDuration = TimeSpan.FromSeconds(2);

    private readonly Localizer strings;
    private readonly HintWindow hint;
    private readonly HttpClient http;
    private readonly TextTranslationViewModel viewModel;
    private TextTranslationWindow? window;
    private bool running;

    public TextTranslationFlow(DispatcherQueue dispatcher, SettingsStore settings, Localizer strings, AuthService auth, Action? quotaReached = null)
    {
        this.strings = strings;
        hint = new HintWindow(dispatcher);
        http = ProxyTransport.CreateHttpClient(AppInfo.Identity);
        var client = new TranslationClient(auth, new ProxyTransport(http, () => settings.ProxyBaseUrl(AppInfo.Channel)));
        client.UsageLimitReached += (_, _) => quotaReached?.Invoke();
        var culture = CultureInfo.GetCultureInfo(strings.Language);
        viewModel = new TextTranslationViewModel(
            settings,
            (text, source, target, ct) => client.TranslateAsync(text, source, target, TranslationClient.WindowTimeout, ct),
            text => ClipboardWriter.SetText(text, excludeFromHistory: false),
            new DispatcherDelayScheduler(dispatcher),
            key => strings[key],
            code => LanguageName(code, culture));
    }

    public void Run() => _ = RunAsync();

    private async Task RunAsync()
    {
        if (running)
        {
            return;
        }

        running = true;
        try
        {
            // OPEN-QUESTION: the Mac pauses clipboard-history capture here; Windows has no clipboard history page yet (P7).
            SelectionCapture capture;
            using (await ClipboardRoundTrip.AcquireAsync())
            {
                capture = await SelectionClipboard.CaptureSelectedTextAsync(SelectionClipboard.CaptureTimeout);
            }

            var text = capture.Text?.Trim();
            if (capture.Status == SelectionCaptureStatus.TargetElevated)
            {
                Log.App.Info($"translate window: target is elevated, nothing shown");
                return;
            }

            if (capture.Status != SelectionCaptureStatus.Captured || string.IsNullOrEmpty(text))
            {
                Log.App.Info($"translate window: no selection status={capture.Status}");
                hint.Show(strings["SelectionHint_SelectText"], HintStyle.Info, HintDuration);
                return;
            }

            Log.App.Info($"translate window: open chars={text.Length}");
            window ??= new TextTranslationWindow(viewModel, strings);
            viewModel.ShowSelection(text);
            window.ShowAndActivate();
        }
        catch (Exception ex)
        {
            Log.App.Warning($"translate window failed {Log.Error(ex)}");
        }
        finally
        {
            running = false;
        }
    }

    /// <summary>The ICU name of a language in the app language: "English" / «англійська», as the Mac Locale gives.</summary>
    private static string LanguageName(string code, CultureInfo appCulture)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = appCulture;
            return new CultureInfo(code).DisplayName;
        }
        catch (CultureNotFoundException)
        {
            return code.ToUpperInvariant();
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    public void Dispose()
    {
        viewModel.Cancel();
        window?.Close();
        window = null;
        hint.Dispose();
        http.Dispose();
    }
}
