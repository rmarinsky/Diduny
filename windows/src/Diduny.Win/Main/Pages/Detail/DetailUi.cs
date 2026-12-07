using System.Globalization;
using Diduny.Win.Core.Logging;
using Diduny.Win.Main.Controls;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Diduny.Win.Main.Pages.Detail;

/// <summary>P7 D: small pieces the trim editor, result and chooser share (the detail's type scale and styles).</summary>
internal static class DetailUi
{
    public static Brush Brush(FrameworkElement owner, string key) => ThemeBrushes.Get(owner, key);

    public static TextBlock Text(string text, double size, Brush foreground, bool semibold = false) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = foreground,
        TextWrapping = TextWrapping.Wrap,
        FontWeight = semibold ? FontWeights.SemiBold : FontWeights.Normal,
    };

    public static Button Chip(string text, string id, Action action) => Styled("ChipButtonStyle", text, id, action);

    public static Button Accent(string text, string id, Action action) => Styled("BrandAccentButtonStyle", text, id, action);

    public static Button Styled(string style, string text, string id, Action action)
    {
        var button = new Button { Style = (Style)Application.Current.Resources[style], Content = text };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>The tinted box of the Mac <c>DS.Palette.box</c> (radius 6, padding 10/8).</summary>
    public static Border Box(FrameworkElement owner, UIElement child, string background = "BoxBrush") => new()
    {
        Background = Brush(owner, background),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(10, 8, 10, 8),
        Child = child,
    };

    public static string Format(string format, params object[] values) => string.Format(CultureInfo.CurrentCulture, format, values);

    /// <summary>
    /// Save… and "Save transcript as TXT…": the text on screen, UTF-8, <c>&lt;display title&gt;.txt</c>. A failure shows
    /// "Could not save the text file: %@" with the error code only (privacy, spec 12 section 9.4).
    /// </summary>
    public static async Task SaveTextAsync(RecordingsPage page, string title, string text)
    {
        if (page.XamlRoot is null || text.Length == 0)
        {
            return;
        }

        var invalid = Path.GetInvalidFileNameChars();
        var name = new string([.. title.Select(c => invalid.Contains(c) ? '-' : c)]);
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(page.XamlRoot.ContentIslandEnvironment.AppWindowId)
        {
            SuggestedFileName = name,
        };
        picker.FileTypeChoices.Add("TXT", [".txt"]);
        try
        {
            if (await picker.PickSaveFileAsync() is { } result)
            {
                await File.WriteAllTextAsync(result.Path, text);
                Log.Ui.Info($"transcript saved chars={text.Length}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Log.Ui.Warning($"transcript save failed {Log.Error(ex)}");
            await MessageAsync(page, Format(page.Strings["Transcribe_SaveFailed"], "0x" + ex.HResult.ToString("X8", CultureInfo.InvariantCulture)), page.Strings["Dialog_OK"]);
        }
    }

    /// <summary>A message with OK.</summary>
    public static async Task MessageAsync(FrameworkElement owner, string message, string ok)
    {
        if (owner.XamlRoot is null)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = owner.XamlRoot,
            RequestedTheme = owner.ActualTheme,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = ok,
            DefaultButton = ContentDialogButton.Close,
        };
        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // Another dialog is open.
            Log.Ui.Warning($"message dialog not shown {Log.Error(ex)}");
        }
    }
}
