using Diduny.Win.Core.Batches;
using Diduny.Win.Core.Presentation.Batches;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Diduny.Win.Main.Pages.Batches;

/// <summary>
/// Port of: BatchTranscriptionStatusView (Diduny/Features/Transcription/BatchTranscriptionProgressViews.swift), spec 14
/// sections 8.2 and 7.8: spinner, status name, "NN%", Retry, a bar while active with progress, the error in red, and for
/// a YouTube item that waits for authorization, failed or has a partial result the browser recovery box. The macOS
/// "Full Disk Access" line is dropped.
/// </summary>
public sealed partial class BatchItemStatusView : StackPanel
{
    private readonly RecordingsPage page;
    private readonly BatchUiServices services;
    private readonly BatchTranscriptionItem item;
    private readonly Action<Guid> retry;
    private string? openError;

    public BatchItemStatusView(RecordingsPage page, BatchUiServices services, BatchTranscriptionItem item, Action<Guid> retry)
    {
        this.page = page;
        this.services = services;
        this.item = item;
        this.retry = retry;
        Spacing = 4;
        AutomationProperties.SetAutomationId(this, "batch.item.status");
        ActualThemeChanged += (_, _) => Render();
        Render();
    }

    private void Render()
    {
        Children.Clear();
        var s = page.Strings;
        var service = services.Service;
        var display = BatchPresentation.DisplayName(item);
        var secondary = BatchUi.Brush(this, "SecondaryTextBrush");

        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (BatchPresentation.ShowsSpinner(service.IsActive(item.Id), item.Status))
        {
            var ring = new ProgressRing { Width = 12, Height = 12, IsActive = true, Foreground = BatchUi.Brush(this, "AccentBrush") };
            AutomationProperties.SetName(ring, BatchUi.Format(s["Batch_ProcessingName"], display));
            line.Children.Add(ring);
        }

        var tone = BatchPresentation.Tone(item.Status) switch
        {
            BatchItemTone.Warning => BatchUi.Brush(this, "WarnBrush"),
            BatchItemTone.Error => BatchUi.Brush(this, "NoBrush"),
            _ => secondary,
        };
        line.Children.Add(BatchUi.Text(s[BatchPresentation.ItemStatusKey(item.Status)], 11, tone, maxLines: 1));
        if (BatchPresentation.Percent(item) is int percent)
        {
            line.Children.Add(BatchUi.Text(BatchUi.Format(s["Batch_Percent"], percent), 11, secondary));
        }

        if (BatchPresentation.ShowsRetry(item))
        {
            var button = BatchUi.Button(s["Batch_Retry"], "batch.item.retry", () => retry(item.Id));
            button.Padding = new Thickness(8, 1, 8, 2);
            button.FontSize = 11;
            line.Children.Add(button);
        }

        Children.Add(line);

        if (BatchPresentation.ShowsSpinner(service.IsActive(item.Id), item.Status) && item.ProgressFraction is double progress)
        {
            var bar = new ProgressBar { Maximum = 1, Value = progress, Foreground = BatchUi.Brush(this, "AccentBrush") };
            AutomationProperties.SetName(bar, BatchUi.Format(s["Batch_ProgressName"], display));
            AutomationProperties.SetItemStatus(bar, BatchUi.Format(s["Batch_PercentValue"], BatchPresentation.Percent(item) ?? 0));
            Children.Add(bar);
        }

        // Port of: visibleErrorMessage: the item's error, else the service error for an item of the running batch.
        var error = item.ErrorMessage ?? (service.Items.Any(i => i.Id == item.Id) ? service.BatchError : null);
        if (!string.IsNullOrEmpty(error))
        {
            Children.Add(BatchUi.Text(error, 11, BatchUi.Brush(this, "NoBrush")));
        }

        if (BatchPresentation.ShowsBrowserRecovery(item))
        {
            Children.Add(Recovery());
        }
    }

    // Port of: BatchTranscriptionStatusView.browserRecovery (spec 14 section 7.8).
    private StackPanel Recovery()
    {
        var s = page.Strings;
        var media = services.RemoteMedia;
        var box = new StackPanel { Spacing = 6, Margin = new Thickness(0, 2, 0, 0) };
        AutomationProperties.SetAutomationId(box, "batch.item.recovery");
        var sessions = media.Sessions;
        var picker = new ComboBox { FontSize = 12, MinWidth = 200, IsEnabled = !services.Service.IsProcessing };
        if (sessions.Count == 0)
        {
            box.Children.Add(BatchUi.Text(s["Batch_NoBrowserFound"], 11, BatchUi.Brush(this, "TextBrush")));
        }
        else
        {
            box.Children.Add(BatchUi.Text(s["Batch_BrowserAndProfile"], 11, BatchUi.Brush(this, "TextBrush")));
            foreach (var session in sessions)
            {
                picker.Items.Add(new ComboBoxItem { Content = session.DisplayName, Tag = session.Id });
            }

            picker.SelectedIndex = Math.Max(0, sessions.ToList().FindIndex(x => x.Id == media.SelectedSessionId));
            AutomationProperties.SetName(picker, s["Batch_BrowserAndProfile"]);
            picker.SelectionChanged += (_, _) =>
            {
                if (picker.SelectedItem is ComboBoxItem { Tag: string id })
                {
                    media.SelectedSessionId = id;
                    openError = null;
                }
            };
            box.Children.Add(picker);
        }

        string? Selected() => (picker.SelectedItem as ComboBoxItem)?.Tag as string;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var open = BatchUi.Button(s["Batch_OpenYouTube"], "batch.item.openYouTube", () =>
        {
            if (Selected() is { } id && item.RemoteSource is { } source)
            {
                openError = media.OpenYouTube(id, source.CanonicalUrl);
                Render();
            }
        });
        open.IsEnabled = sessions.Count > 0;
        actions.Children.Add(open);
        var check = BatchUi.Button(s["Batch_CheckAccess"], "batch.item.checkAccess", () =>
        {
            if (Selected() is not { } id)
            {
                return;
            }

            media.SelectedSessionId = id;
            openError = null;
            // A paused item of the running batch resumes the whole batch; any other item retries alone.
            if (item.Status == BatchItemStatus.AuthorizationPaused && services.Service.Items.Any(i => i.Id == item.Id))
            {
                services.Service.RetryAuthorization();
            }
            else
            {
                retry(item.Id);
            }
        });
        check.IsEnabled = sessions.Count > 0 && !services.Service.IsProcessing;
        actions.Children.Add(check);
        actions.Children.Add(BatchUi.IconButton(BatchUi.GlyphRefresh, s["Batch_RefreshBrowsers"], "batch.item.refreshBrowsers", () =>
        {
            media.RefreshSessions();
            Render();
        }));
        box.Children.Add(actions);
        if (openError is not null)
        {
            box.Children.Add(BatchUi.Text(openError, 11, BatchUi.Brush(this, "NoBrush")));
        }

        return box;
    }
}
