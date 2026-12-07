using Diduny.Win.Core.Library;
using Diduny.Win.Core.Logging;
using Diduny.Win.Main.Pages.Batches;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// P9 S3, copy-captions (spec 14 section 9). Port of: RecordingDetailView.youtubeSourceSection and captionsSection
/// (Diduny/Features/RecordingsLibrary/RecordingDetailView.swift): the source box (title in 2 lines, the canonical URL as
/// a link with a middle ellipsis, the channel) and one box per caption artifact with Export… and Copy Captions.
/// </summary>
public sealed partial class RecordingDetailView
{
    private const double CaptionTextMaxHeight = 190;

    private void AddYouTubeSource()
    {
        if (item?.Source?.RemoteSource is not { } source)
        {
            return;
        }

        var box = new StackPanel { Spacing = 4 };
        box.Children.Add(new TextBlock
        {
            Text = source.Title,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Brush("TextBrush"),
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (Uri.TryCreate(source.CanonicalUrl, UriKind.Absolute, out var url))
        {
            var link = new HyperlinkButton
            {
                Content = new TextBlock { Text = MiddleEllipsis(source.CanonicalUrl, 48), FontSize = 12 },
                NavigateUri = url,
                Padding = new Thickness(0),
                MinHeight = 0,
                Foreground = Brush("AccentTextBrush"),
            };
            AutomationProperties.SetName(link, source.CanonicalUrl);
            AutomationProperties.SetAutomationId(link, "recordings.detail.youtubeLink");
            ToolTipService.SetToolTip(link, source.CanonicalUrl);
            box.Children.Add(link);
        }

        if (!string.IsNullOrEmpty(source.ChannelName))
        {
            box.Children.Add(Text(source.ChannelName, 12, Brush("SecondaryTextBrush")));
        }

        var boxed = Detail.DetailUi.Box(this, box);
        AutomationProperties.SetAutomationId(boxed, "recordings.detail.youtubeSource");
        content.Children.Add(boxed);
    }

    private void AddSourceCaptions()
    {
        if (item?.Source?.SourceCaptionArtifacts is not { Count: > 0 } artifacts)
        {
            return;
        }

        foreach (var artifact in artifacts)
        {
            content.Children.Add(CaptionBox(artifact));
        }
    }

    private Border CaptionBox(TranscriptArtifact artifact)
    {
        var heading = S[artifact.Provenance == TranscriptArtifact.ArtifactProvenance.YoutubeAuthored ? "Batch_CaptionsAuthored" : "Batch_CaptionsAutomatic"];
        var panel = new StackPanel { Spacing = 8 };
        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(Text(heading, 13, Brush("TextBrush"), semibold: true));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        buttons.Children.Add(BatchUi.Button(S["Batch_ExportCaptions"], "recordings.detail.captions.export", () => _ = ExportCaptionAsync(artifact)));
        buttons.Children.Add(BatchUi.Button(S["Batch_CopyCaptions"], "recordings.detail.captions.copy", () =>
        {
            if (page.Services.Clipboard.SetText(artifact.Text))
            {
                Log.Ui.Info($"captions copied chars={artifact.Text.Length}");
            }
        }));
        Grid.SetColumn(buttons, 1);
        top.Children.Add(buttons);
        panel.Children.Add(top);
        var text = new TextBlock { Text = artifact.Text, FontSize = 13, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = Brush("TextBrush") };
        panel.Children.Add(new ScrollViewer { Content = text, MaxHeight = CaptionTextMaxHeight, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var boxed = Detail.DetailUi.Box(this, panel);
        AutomationProperties.SetName(boxed, heading);
        AutomationProperties.SetAutomationId(boxed, "recordings.detail.captions");
        return boxed;
    }

    /// <summary>Export…: a .txt in UTF-8, the row title as the suggested name ([unverified] Mac file type, spec 14 section 9).</summary>
    private async Task ExportCaptionAsync(TranscriptArtifact artifact)
    {
        if (item is null)
        {
            return;
        }

        await Detail.DetailUi.SaveTextAsync(page, page.TitleFor(item), artifact.Text);
    }

    /// <summary>"https://www.you…atch?v=abc": the start and the end stay.</summary>
    private static string MiddleEllipsis(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }

        var head = (max - 1) / 2;
        var tail = max - 1 - head;
        return string.Concat(text.AsSpan(0, head), "…", text.AsSpan(text.Length - tail));
    }
}
