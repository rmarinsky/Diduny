using System.Globalization;
using Diduny.Win.Core.Presentation;
using Diduny.Win.Main.Controls;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Diduny.Win.Main.Pages;

/// <summary>
/// Port of: RecordingRowView (spec 05 section 3.4). Padding 16 x 11, spacing 12:
/// [play 32] [title + badges / preview line] [primary action 28] [delete 28] [meta 76].
/// The page owns the state (playing id, copied id) and the actions; the row only draws one <see cref="RecordingRowItem"/>.
/// </summary>
public sealed partial class RecordingRowView : Grid
{
    private const string GlyphPlay = "";
    private const string GlyphPause = "";
    private const string GlyphCopy = "";
    private const string GlyphCheck = "";
    private const string GlyphTranscribe = "";
    private const string GlyphDelete = "";
    private const string GlyphProcess = "";
    private const string GlyphSave = "";
    private const string GlyphDiscard = "";

    private readonly Button play = new();
    private readonly FontIcon playGlyph = Icon(GlyphPlay, 11);
    private readonly TextBlock title = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, MaxLines = 1 };
    private readonly TitleBadgeLine titleLine = new();
    private readonly TextBlock preview = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, TextWrapping = TextWrapping.NoWrap };
    private readonly ProgressBar progress = new() { Maximum = 1, Width = 240, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 3, 0, 0) };
    private readonly StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock duration = new() { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
    private readonly TextBlock day = new() { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Border divider = new() { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16, 0, 16, 0) };

    private const double ActionButtonSize = 28;
    private const double MinTextWidth = 96;

    private RecordingsPage? page;
    private RecordingRowItem? item;
    private string? partTitle; // P9 groups: "Part N" of an open group row

    public RecordingRowView()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
        ColumnSpacing = 12;
        Padding = new Thickness(16, 11, 16, 11);
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        play.Style = (Style)Application.Current.Resources["CircleIconButtonStyle"];
        play.Width = play.Height = 32;
        play.CornerRadius = new CornerRadius(16);
        play.Content = playGlyph;
        play.Click += (_, _) => page?.TogglePlayback(item!);
        Children.Add(play);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 3 };
        titleLine.Children.Add(title);
        text.Children.Add(titleLine);
        text.Children.Add(preview);
        text.Children.Add(progress);
        SetColumn(text, 1);
        Children.Add(text);

        SetColumn(actions, 2);
        Children.Add(actions);

        var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        meta.Children.Add(duration);
        meta.Children.Add(day);
        SetColumn(meta, 3);
        Children.Add(meta);

        // The divider sits in the padding: it spans the row under its content.
        divider.Margin = new Thickness(0, 0, 0, -11);
        SetColumnSpan(divider, 4);
        Children.Add(divider);

        ActualThemeChanged += (_, _) => Render();
        Loaded += (_, _) => Render();
    }

    public Guid? ItemId => item?.Id;

    /// <summary>
    /// The title needs room for at least a few words. When the list is narrow (the detail pane is open at the minimum
    /// window size), the row action buttons step aside so the title keeps one line; the same actions stay in the
    /// detail pane and on the keyboard (Ctrl+C, Delete).
    /// </summary>
    protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size availableSize)
    {
        var count = actions.Children.Count;
        var actionsWidth = count == 0 ? 0 : (count * ActionButtonSize) + ((count - 1) * actions.Spacing);
        var fixedWidth = Padding.Left + Padding.Right + 32 + 76 + (ColumnSpacing * 3) + actionsWidth;
        var visibility = availableSize.Width - fixedWidth < MinTextWidth ? Visibility.Collapsed : Visibility.Visible;
        if (actions.Visibility != visibility)
        {
            actions.Visibility = visibility;
        }

        return base.MeasureOverride(availableSize);
    }

    public void Bind(RecordingsPage owner, RecordingRowItem row, bool isLast, string? part = null)
    {
        page = owner;
        item = row;
        partTitle = part; // P9 groups: parts are indented 28 epx under their group row
        Padding = new Thickness(part is null ? 16 : 44, 11, 16, 11);
        divider.Visibility = isLast ? Visibility.Collapsed : Visibility.Visible;
        Render();
    }

    /// <summary>Draws the bound item again (playback or copy state changed).</summary>
    public void Render()
    {
        if (page is null || item is null)
        {
            return;
        }

        var s = page.Strings;
        var text = Brush("TextBrush");
        var secondary = Brush("SecondaryTextBrush");
        divider.Background = Brush("SeparatorBrush");

        // Play: disabled without playable audio (tooltip "Audio not ready yet").
        var canPlay = item.HasPlayableAudio && item.Status is not (RecordingRowStatus.Recording or RecordingRowStatus.NeedsRecovery);
        var playing = page.Player.IsPlayingRecording(item.Id);
        var playName = !canPlay ? s["Row_AudioNotReady"] : playing ? s["Row_Pause"] : s["Row_Play"];
        playGlyph.Glyph = playing ? GlyphPause : GlyphPlay;
        playGlyph.Foreground = canPlay ? Brush("AccentBrush") : secondary;
        play.IsEnabled = canPlay;
        SetButtonName(play, playName);

        // Title and badges.
        title.Text = partTitle ?? page.TitleFor(item);
        title.Foreground = text;
        while (titleLine.Children.Count > 1)
        {
            titleLine.Children.RemoveAt(1);
        }

        titleLine.Children.Add(Badge(page.TypeName(item.Kind), TypeBrushKey(item.Kind)));
        if (item.Recovered)
        {
            titleLine.Children.Add(Badge(s["Badge_Recovered"], "TypeMeetingBrush"));
        }

        if (item.Status == RecordingRowStatus.NeedsRecovery)
        {
            titleLine.Children.Add(Badge(s["Badge_NeedsProcessing"], "SystemRedBrush"));
        }

        if (item.Status == RecordingRowStatus.Recording)
        {
            titleLine.Children.Add(Badge(s["Badge_Recording"], "SystemGreenBrush"));
        }

        if (item.Status == RecordingRowStatus.Processing)
        {
            titleLine.Children.Add(new ProgressRing { Width = 14, Height = 14, IsActive = true, Foreground = Brush("AccentBrush") });
        }

        // Preview line or progress.
        preview.Text = PreviewText(s);
        preview.Foreground = RecordingRowRules.PreviewIsError(item) ? Brush("NoBrush") : secondary;
        progress.Visibility = item is { Status: RecordingRowStatus.Processing, Progress: not null } ? Visibility.Visible : Visibility.Collapsed;
        progress.Value = item.Progress ?? 0;
        progress.Foreground = Brush("AccentBrush");

        RenderActions(s);

        duration.Text = RecordingRowRules.DurationText(item.DurationSeconds);
        duration.Foreground = text;
        day.Text = page.DayText(item.CreatedAt);
        day.Foreground = secondary;

        // Spec 05 section 6.6: a row reads as one item.
        AutomationProperties.SetName(this, string.Join(", ", new[] { title.Text, page.TypeName(item.Kind), duration.Text, day.Text }));
    }

    private string PreviewText(Services.Localizer s) => item!.Status switch
    {
        RecordingRowStatus.Recording => item.StatusDetail ?? s["Preview_Recording"],
        RecordingRowStatus.NeedsRecovery => string.IsNullOrEmpty(item.StatusDetail) ? s["Preview_NeedsRecovery"] : item.StatusDetail,
        RecordingRowStatus.Processing => item.Queued ? s["Preview_Queued"] : s["Preview_Transcribing"],
        RecordingRowStatus.Failed => string.IsNullOrEmpty(item.ErrorMessage) ? s["Preview_Failed"] : item.ErrorMessage,
        _ => string.IsNullOrEmpty(item.TranscriptText) ? s["Preview_NoTranscript"] : FirstLine(item.TranscriptText),
    };

    private void RenderActions(Services.Localizer s)
    {
        actions.Children.Clear();
        if (item!.Status == RecordingRowStatus.NeedsRecovery)
        {
            actions.Children.Add(ActionButton(GlyphProcess, s["Row_ProcessRecovery"], false, () => page!.ProcessAsync(item)));
            actions.Children.Add(ActionButton(GlyphSave, s["Row_SaveAudioOnly"], false, () => page!.SaveAudioOnlyAsync(item)));
            // OPEN-QUESTION: the Mac row has Process and Save only; Discard is in the detail pane, which is P4 on Windows.
            actions.Children.Add(ActionButton(GlyphDiscard, s["Row_Discard"], true, () => page!.ConfirmDiscardAsync(item)));
        }
        else
        {
            switch (RecordingRowRules.PrimaryAction(item))
            {
                case RecordingPrimaryAction.Copy:
                    var copied = page!.IsCopied(item.Id);
                    actions.Children.Add(ActionButton(copied ? GlyphCheck : GlyphCopy, copied ? s["Row_Copied"] : s["Row_Copy"], false, () =>
                    {
                        page.Copy(item);
                        return Task.CompletedTask;
                    }));
                    break;
                case RecordingPrimaryAction.Transcribe:
                    actions.Children.Add(ActionButton(GlyphTranscribe, s["Row_Transcribe"], false, () => page!.ProcessAsync(item)));
                    break;
            }
        }

        var delete = ActionButton(GlyphDelete, s["Row_Delete"], true, () => page!.ConfirmDeleteAsync([item]));
        delete.IsEnabled = RecordingRowRules.CanDelete(item);
        actions.Children.Add(delete);
    }

    private Button ActionButton(string glyph, string name, bool destructive, Func<Task> action)
    {
        var icon = Icon(glyph, 12);
        icon.Foreground = destructive ? Brush("SystemRedBrush") : Brush("AccentBrush");
        var button = new Button { Style = (Style)Application.Current.Resources["CircleIconButtonStyle"], Content = icon };
        SetButtonName(button, name);
        button.Click += async (_, _) => await action();
        return button;
    }

    /// <summary>Badge: 11 pt medium, padding 7 x 2, capsule, the colour as text and at 12% as fill.</summary>
    private Border Badge(string text, string brushKey)
    {
        var color = ((SolidColorBrush)Brush(brushKey)).Color;
        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(7, 1, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(31, color.R, color.G, color.B)),
            Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.Medium, Foreground = new SolidColorBrush(color) },
        };
    }

    internal static string TypeBrushKey(RecordingRowKind kind) => kind switch
    {
        RecordingRowKind.Translation => "TypeTranslationBrush",
        RecordingRowKind.Meeting => "TypeMeetingBrush",
        RecordingRowKind.MeetingTranslation => "TypeMeetingTranslationBrush",
        RecordingRowKind.FileTranscription => "TypeFileBrush",
        _ => "TypeVoiceBrush",
    };

    private static string FirstLine(string text)
    {
        var trimmed = text.TrimStart();
        var end = trimmed.IndexOfAny(['\r', '\n']);
        return end < 0 ? trimmed : trimmed[..end];
    }

    private static FontIcon Icon(string glyph, double size) => new()
    {
        Glyph = glyph,
        FontSize = size,
        FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
    };

    private static void SetButtonName(Button button, string name)
    {
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetAutomationId(button, name);
        ToolTipService.SetToolTip(button, name);
    }

    private Brush Brush(string key) => ThemeBrushes.Get(this, key);

    public override string ToString() => item?.Id.ToString("D", CultureInfo.InvariantCulture) ?? string.Empty;
}
