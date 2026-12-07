using Diduny.Win.Core.Library;
using Diduny.Win.Core.Library.Trim;
using Diduny.Win.Core.Library.Versions;
using Diduny.Win.Core.Logging;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Main.Pages.Detail;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Diduny.Win.Main.Pages;

// P7 D (spec 12 section 9): the detail's trim entry and editor, the result with versions, the transcribe chooser and the
// "Save changes?" guard. RecordingDetailView.Build calls in here at the lines marked "// P7 D".
public sealed partial class RecordingDetailView
{
    private bool leaving;

    /// <summary>The row menu's "Transcribe" / "Transcribe Again…": the chooser opens with the detail of <paramref name="id"/>.</summary>
    public static void RequestChooser(Guid id) => pendingChooser = id;

    private IRecordingTools? Tools => page.Services.RecordingTools;

    private Recording? CurrentRecording => item is null ? null : Tools?.Find(item.Id);

    // MARK: - Trim

    private void AddTrimButton(Grid player)
    {
        player.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        trim.Style = (Style)Application.Current.Resources["ChipButtonStyle"];
        AutomationProperties.SetAutomationId(trim, "recordings.detail.trim");
        trim.Click += (_, _) => OpenTrim();
        SetColumn(trim, 3);
        player.Children.Add(trim);
    }

    /// <summary>"Trim…" next to the player only when the recording is trimmable and playable.</summary>
    private void RenderTrim(bool canPlay)
    {
        trim.Content = S["Trim_Button"];
        var recording = CurrentRecording;
        trim.Visibility = Tools is not null && recording is not null && recording.CanTrimAudio() && canPlay && trimEditor is null
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (trimEditor is not null && (recording is null || !recording.CanTrimAudio()))
        {
            // The recording went processing or away: the editor closes without saving.
            CloseTrim();
        }

        trimHost.Visibility = trimEditor is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OpenTrim()
    {
        if (Tools is not { } tools || CurrentRecording is not { } recording || !recording.CanTrimAudio())
        {
            return;
        }

        trimEditor = new TrimEditorView(page, tools, recording, _ => CloseTrim());
        trimHost.Child = trimEditor;
        navigation.CanLeave = AskLeaveAsync;
        Render();
    }

    /// <summary>The edited recording was deleted: its editor goes without a question. True when it went.</summary>
    private bool DropTrimOfMissingRecording()
    {
        if (CurrentRecording is not null)
        {
            return false;
        }

        trimEditor = null;
        trimHost.Child = null;
        navigation.CanLeave = null;
        return true;
    }

    private void CloseTrim()
    {
        trimEditor = null;
        trimHost.Child = null;
        navigation.CanLeave = null;
        trimHost.Visibility = Visibility.Collapsed;
        Render();
    }

    /// <summary>Port of: RecordingTrimEditorView unsaved-changes alert: Save / Discard / Keep editing.</summary>
    private async Task<bool> AskLeaveAsync()
    {
        if (trimEditor is not { } editor)
        {
            return true;
        }

        if (!editor.IsDirty)
        {
            editor.Cancel();
            return true;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = S["Trim_SaveChangesTitle"],
            Content = new TextBlock { Text = S["Trim_SaveChangesBody"], TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = S["Trim_Save"],
            SecondaryButtonText = S["Trim_Discard"],
            CloseButtonText = S["Trim_KeepEditing"],
            DefaultButton = ContentDialogButton.Primary,
        };
        switch (await dialog.ShowAsync())
        {
            case ContentDialogResult.Primary:
                return await editor.SaveAsync();
            case ContentDialogResult.Secondary:
                editor.Cancel();
                return true;
            default:
                return false;
        }
    }

    private async Task<bool> RequestLeaveAsync()
    {
        if (leaving)
        {
            return false;
        }

        leaving = true;
        try
        {
            return await navigation.RequestLeaveAsync();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Log.Ui.Warning($"trim leave dialog failed {Log.Error(ex)}");
            return false;
        }
        finally
        {
            leaving = false;
        }
    }

    private async Task CloseGuardedAsync()
    {
        if (await RequestLeaveAsync())
        {
            page.CloseDetail();
        }
    }

    private async Task SwitchGuardedAsync(Guid shownId, RecordingRowItem next)
    {
        if (leaving)
        {
            return;
        }

        if (await RequestLeaveAsync())
        {
            Show(next);
        }
        else
        {
            // Keep editing: the list selects the recording that is open again.
            page.OpenDetail(shownId);
        }
    }

    // MARK: - Result and chooser

    /// <summary>The result with versions, or the chooser. False: the v1 blocks draw it (no tools, other states).</summary>
    private bool RenderVersionsAndChooser()
    {
        if (Tools is not { } tools || item is null || CurrentRecording is not { } recording)
        {
            return false;
        }

        chooser ??= new TranscribeChooserView(page, tools, Render, run => _ = RunAsync(run));
        result ??= new ResultView(page, tools, Render, () =>
        {
            chooserOpen = true;
            Render();
        });
        switch (RecordingDetailRules.Body(item))
        {
            case RecordingDetailBody.Failed:
                var error = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                error.Children.Add(new FontIcon { Glyph = GlyphWarning, FontSize = 13, FontFamily = IconFont, Foreground = Brush("NoBrush"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) });
                error.Children.Add(Text(string.IsNullOrEmpty(item.ErrorMessage) ? S["Preview_Failed"] : item.ErrorMessage, 13, Brush("NoBrush")));
                content.Children.Add(error);
                content.Children.Add(chooser.Build(recording, S["Detail_TryAgain"], isAgain: false, onCancel: null));
                return true;
            case RecordingDetailBody.NoTranscript:
                content.Children.Add(chooser.Build(recording, S["Detail_MakeTranscript"], isAgain: false, onCancel: null));
                return true;
            case RecordingDetailBody.Transcript when chooserOpen:
                content.Children.Add(chooser.Build(recording, S["Detail_TranscribeAgain"], isAgain: true, onCancel: () =>
                {
                    chooserOpen = false;
                    Render();
                }));
                return true;
            case RecordingDetailBody.Transcript:
                content.Children.Add(result.Build(recording, item));
                return true;
            default:
                return false;
        }
    }

    /// <summary>Run: leaving the trim editor asks first; the queue makes a new version (CompleteTranscription).</summary>
    private async Task RunAsync(TranscribeChoice.Run run)
    {
        if (item is not { } row || Tools is not { } tools || !await RequestLeaveAsync())
        {
            return;
        }

        tools.Transcribe(row.Id, run);
        chooserOpen = false;
        Render();
    }

    /// <summary>More → "Save transcript as TXT…": the version on screen.</summary>
    private async Task SaveShownAsync()
    {
        if (item is null)
        {
            return;
        }

        var text = CurrentRecording is { } recording && result?.Shown(recording) is { } shown ? shown.DisplayText : item.TranscriptText;
        if (!string.IsNullOrEmpty(text))
        {
            await DetailUi.SaveTextAsync(page, page.TitleFor(item), text);
        }
    }
}
