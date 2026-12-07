using System.Numerics;
using Diduny.Win.EdgePanel;
using Diduny.Win.Main.Controls;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI.ViewManagement;

namespace Diduny.Win.Onboarding;

/// <summary>
/// Port of: OnboardingPanelReveal and OnboardingProductionPanelPreview (Diduny/Features/Onboarding/OnboardingWindow.swift).
/// A 250 epx area on the Capture panel screen: an accent capsule (8 x 72, the edge tab) at the trailing edge and a cursor
/// that moves to it (800 ms easeInOut); 900 ms after the start the real panel home (its 364 epx layout scaled into the
/// Mac 286 x 250 frame) fades in and scales 0.96 to 1 from the
/// top-right corner (spring, period 350 ms, damping 0.86; opacity easeOut, spec 06 section 5.3). Reduce motion: the
/// panel shows at once. Any action in the preview raises <see cref="ActionInvoked"/>; the preview itself does nothing.
/// </summary>
internal sealed partial class OnboardingPanelReveal : Grid
{
    public const double AreaHeight = 250;
    public const double PreviewWidth = 286;
    private const int CursorMoveMs = 800;
    private const int ExpandDelayMs = 900;
    private const int ExpandMs = 350;

    // Mac offsets of the cursor from the trailing top corner: (-150, 110) to (-6, 20).
    private static readonly Vector3 CursorFrom = new(-150, 110, 0);
    private static readonly Vector3 CursorTo = new(-6, 20, 0);

    private readonly Border previewHost;
    private readonly EdgePanelView? preview;
    private readonly Rectangle capsule;
    private readonly Microsoft.UI.Xaml.Shapes.Path cursor;
    private readonly DispatcherQueueTimer expandTimer;
    private readonly UISettings uiSettings = new();
    private readonly bool forceReduced;
    private Compositor? compositor;
    private bool expanded;

    public OnboardingPanelReveal(EdgePanelView? preview, string edgeControlName)
    {
        this.preview = preview;
        Height = AreaHeight;
        forceReduced = Environment.GetCommandLineArgs().Contains("--ui-testing-reduce-motion");

        previewHost = new Border
        {
            Width = PreviewWidth,
            Height = AreaHeight,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            // The real home at its own 364 epx width, scaled down to fit the Mac preview frame (286 x 250), so no label is
            // cut or wraps as it would if the panel had to reflow into 286.
            Child = new Viewbox
            {
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Child = preview,
            },
        };
        if (preview is not null)
        {
            Wire(preview);
        }

        capsule = new Rectangle
        {
            Width = 8,
            Height = 72,
            RadiusX = 4,
            RadiusY = 4,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
        };
        AutomationProperties.SetName(capsule, edgeControlName);

        // The system arrow pointer (Mac SF "cursorarrow", 23 pt): text colour with a window-colour outline.
        cursor = new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(
                typeof(Geometry), "M0,0 L0,19 L4.6,14.8 L7.8,22 L11,20.6 L7.9,13.6 L14,13.6 Z"),
            StrokeThickness = 1.2,
            StrokeLineJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
        AutomationProperties.SetAccessibilityView(cursor, AccessibilityView.Raw);

        Children.Add(previewHost);
        Children.Add(capsule);
        Children.Add(cursor);
        ActualThemeChanged += (_, _) => Paint();
        Paint();

        expandTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        expandTimer.Interval = TimeSpan.FromMilliseconds(ExpandDelayMs);
        expandTimer.IsRepeating = false;
        expandTimer.Tick += (_, _) => Expand(animated: true);
        Unloaded += (_, _) => expandTimer.Stop();
    }

    /// <summary>A tile or a header link of the preview was clicked (Mac onAction: the guide moves on).</summary>
    public event Action? ActionInvoked;

    /// <summary>Reduce motion: Settings > Accessibility > Animation effects off, or --ui-testing-reduce-motion.</summary>
    private bool Reduced => forceReduced || !uiSettings.AnimationsEnabled;

    /// <summary>Starts again from the collapsed look, each time the Capture panel screen shows (Mac <c>.task</c>).</summary>
    public void Play()
    {
        expandTimer.Stop();
        compositor ??= ElementCompositionPreview.GetElementVisual(this).Compositor;
        expanded = false;
        SetInteractive(false);
        capsule.Visibility = Visibility.Visible;

        var host = Prepare(previewHost);
        host.StopAnimation("Opacity");
        host.StopAnimation("Scale");
        host.Opacity = 0;
        host.Scale = new Vector3(0.96f, 0.96f, 1);
        var cursorVisual = Prepare(cursor);
        cursorVisual.StopAnimation("Opacity");
        cursorVisual.StopAnimation("Translation");
        cursorVisual.Opacity = 1;
        Prepare(capsule).Opacity = 1;

        if (Reduced)
        {
            cursorVisual.Properties.InsertVector3("Translation", CursorTo);
            Expand(animated: false);
            return;
        }

        cursorVisual.Properties.InsertVector3("Translation", CursorFrom);
        var move = compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(0, CursorFrom);
        move.InsertKeyFrame(1, CursorTo, EaseInOut());
        move.Duration = TimeSpan.FromMilliseconds(CursorMoveMs);
        cursorVisual.StartAnimation("Translation", move);
        expandTimer.Start();
    }

    /// <summary>The screen was left: stop the pending expand.</summary>
    public void Stop() => expandTimer.Stop();

    private void Expand(bool animated)
    {
        expandTimer.Stop();
        if (expanded)
        {
            return;
        }

        expanded = true;
        SetInteractive(true);
        var host = Prepare(previewHost);
        // The scale grows from the top-right corner (Mac anchor .topTrailing).
        host.CenterPoint = new Vector3((float)PreviewWidth, 0, 0);
        var cursorVisual = Prepare(cursor);
        var capsuleVisual = Prepare(capsule);
        if (!animated || compositor is null)
        {
            host.Opacity = 1;
            host.Scale = Vector3.One;
            cursorVisual.Opacity = 0;
            capsule.Visibility = Visibility.Collapsed;
            return;
        }

        var easeOut = EaseOut();
        host.StartAnimation("Opacity", Scalar(0, 1, ExpandMs, easeOut));
        cursorVisual.StartAnimation("Opacity", Scalar(1, 0, ExpandMs, easeOut));
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        capsuleVisual.StartAnimation("Opacity", Scalar(1, 0, ExpandMs, easeOut));
        batch.End();
        batch.Completed += (_, _) =>
        {
            if (expanded)
            {
                capsule.Visibility = Visibility.Collapsed;
            }
        };

        var spring = compositor.CreateSpringVector3Animation();
        spring.InitialValue = new Vector3(0.96f, 0.96f, 1);
        spring.FinalValue = Vector3.One;
        spring.Period = TimeSpan.FromMilliseconds(ExpandMs);
        spring.DampingRatio = 0.86f;
        host.StartAnimation("Scale", spring);
    }

    /// <summary>Mac <c>.allowsHitTesting(expanded)</c> and <c>.accessibilityHidden(!expanded)</c>.</summary>
    private void SetInteractive(bool value)
    {
        previewHost.IsHitTestVisible = value;
        AutomationProperties.SetAccessibilityView(previewHost, value ? AccessibilityView.Content : AccessibilityView.Raw);
        if (preview is not null)
        {
            preview.IsTabStop = false;
            foreach (var button in Actions(preview).Append(preview.TranslateIntoField).Append(preview.HomeClose))
            {
                button.IsTabStop = value;
            }
        }
    }

    /// <summary>Token brushes for this element's theme. The panel window paints the panel fill (or acrylic); the
    /// preview has no window, so it paints the fill itself.</summary>
    private void Paint()
    {
        capsule.Fill = ThemeBrushes.Get(this, "AccentBrush");
        cursor.Fill = ThemeBrushes.Get(this, "TextBrush");
        cursor.Stroke = ThemeBrushes.Get(this, "WindowBrush");
        if (preview is not null)
        {
            preview.Surface.Background = ThemeBrushes.Get(this, "PanelBrush");
        }
    }

    // Mac: the tiles, the engine row, Recordings, Settings and Sign in call onAction; the target picker and Collapse do
    // nothing. Windows adds the Batch link (an action of the same home).
    private void Wire(EdgePanelView view)
    {
        foreach (var button in Actions(view))
        {
            button.Click += (_, _) => ActionInvoked?.Invoke();
        }
    }

    private static IEnumerable<Button> Actions(EdgePanelView view) =>
    [
        view.TranscribeTile, view.TranslateTile, view.RecordMeetingTile, view.TranslateMeetingTile,
        view.RecordingsLink, view.SettingsLink, view.BatchLink,
    ];

    private static Visual Prepare(UIElement element)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        return ElementCompositionPreview.GetElementVisual(element);
    }

    // Spec 06 section 5.1: easeInOut (0.77, 0, 0.175, 1) and easeOut (0.23, 1, 0.32, 1).
    private CubicBezierEasingFunction EaseInOut() => compositor!.CreateCubicBezierEasingFunction(new Vector2(0.77f, 0f), new Vector2(0.175f, 1f));

    private CubicBezierEasingFunction EaseOut() => compositor!.CreateCubicBezierEasingFunction(new Vector2(0.23f, 1f), new Vector2(0.32f, 1f));

    private ScalarKeyFrameAnimation Scalar(float from, float to, int ms, CompositionEasingFunction easing)
    {
        var animation = compositor!.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(0, from);
        animation.InsertKeyFrame(1, to, easing);
        animation.Duration = TimeSpan.FromMilliseconds(ms);
        return animation;
    }
}
