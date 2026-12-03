using System.Numerics;
using Diduny.Win.Native.Overlay;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI.ViewManagement;

namespace Diduny.Win.EdgePanel;

/// <summary>
/// Motion tokens of spec 06 section 5 on the Composition layer, so a busy UI thread does not freeze them. Reduce
/// motion (Settings > Accessibility > Animation effects, or <c>--ui-testing-reduce-motion</c>) turns slides, cascades,
/// the logo entrance and springs into short opacity fades (spec 04 section 8.1).
/// </summary>
internal sealed class PanelMotion
{
    public const float SlideOffset = 16;
    public const float RiseOffset = 4;

    private readonly Compositor compositor;
    private readonly CompositionEasingFunction easeOut;
    private readonly CompositionEasingFunction linear;
    private readonly bool forceReduced;
    private readonly UISettings uiSettings = new();

    public PanelMotion(UIElement anyElement, bool forceReduced)
    {
        compositor = ElementCompositionPreview.GetElementVisual(anyElement).Compositor;
        easeOut = compositor.CreateCubicBezierEasingFunction(new Vector2(0.23f, 1f), new Vector2(0.32f, 1f));
        linear = compositor.CreateLinearEasingFunction();
        this.forceReduced = forceReduced;
    }

    /// <summary>Read each time: the setting can change while the app runs (spec 06 section 5.6).</summary>
    public bool Reduced => forceReduced || !uiSettings.AnimationsEnabled;

    /// <summary>M1 contentSwap: the new content moves 16 epx from the docked edge to 0 and fades in, 220 ms easeOut.
    /// Reduced: a 120 ms linear fade.</summary>
    public void SlideIn(UIElement element, DockEdge edge)
    {
        var visual = Prepare(element);
        if (Reduced)
        {
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            Fade(visual, 0, 1, 120, linear);
            return;
        }

        var from = edge switch
        {
            DockEdge.Right => new Vector3(SlideOffset, 0, 0),
            DockEdge.Left => new Vector3(-SlideOffset, 0, 0),
            DockEdge.Top => new Vector3(0, -SlideOffset, 0),
            _ => new Vector3(0, SlideOffset, 0),
        };
        Translate(visual, from, Vector3.Zero, 220);
        Fade(visual, 0, 1, 220, easeOut);
    }

    /// <summary>Live content first show: blocks rise 4 and fade in, 220 ms easeOut, 40 ms apart. Reduced: 120 ms fade.</summary>
    public void Reveal(params UIElement[] blocks)
    {
        for (var i = 0; i < blocks.Length; i++)
        {
            var visual = Prepare(blocks[i]);
            if (Reduced)
            {
                visual.Properties.InsertVector3("Translation", Vector3.Zero);
                Fade(visual, 0, 1, 120, linear);
                continue;
            }

            var delay = TimeSpan.FromMilliseconds(40 * i);
            Translate(visual, new Vector3(0, RiseOffset, 0), Vector3.Zero, 220, delay);
            Fade(visual, 0, 1, 220, easeOut, delay);
        }
    }

    /// <summary>Plain opacity fade (surface in 150 ms, out 150 ms, M17 label 160 ms). Calls <paramref name="done"/> at the end.</summary>
    public void FadeTo(UIElement element, float to, int ms, Action? done = null)
    {
        var visual = Prepare(element);
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        Fade(visual, visual.Opacity, to, Reduced ? Math.Min(ms, 120) : ms, Reduced ? linear : easeOut);
        batch.End();
        if (done is not null)
        {
            batch.Completed += (_, _) => done();
        }
    }

    /// <summary>Sets opacity and translation at once, without animation.</summary>
    public static void Reset(UIElement element)
    {
        var visual = Prepare(element);
        visual.StopAnimation("Opacity");
        visual.StopAnimation("Translation");
        visual.Opacity = 1;
        visual.Properties.InsertVector3("Translation", Vector3.Zero);
    }

    /// <summary>M15 levelMeter: a bar's height follows the level, 100 ms easeOut (reduced: instant).</summary>
    public void ScaleBar(UIElement bar, float scaleY, float fullHeight)
    {
        var visual = ElementCompositionPreview.GetElementVisual(bar);
        visual.CenterPoint = new Vector3(1.5f, fullHeight / 2, 0);
        if (Reduced)
        {
            visual.StopAnimation("Scale.Y");
            visual.Scale = new Vector3(1, scaleY, 1);
            return;
        }

        var animation = compositor.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(1, scaleY, easeOut);
        animation.Duration = TimeSpan.FromMilliseconds(100);
        visual.StartAnimation("Scale.Y", animation);
    }

    /// <summary>M16 progress: bar width per update, 200 ms linear (same with reduce motion).</summary>
    public void ProgressTo(UIElement fill, float scaleX)
    {
        var visual = ElementCompositionPreview.GetElementVisual(fill);
        visual.CenterPoint = Vector3.Zero;
        var animation = compositor.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(1, scaleX, linear);
        animation.Duration = TimeSpan.FromMilliseconds(200);
        visual.StartAnimation("Scale.X", animation);
    }

    /// <summary>M11 press: scale 0.97 in 120 ms while pressed (skipped with reduce motion).</summary>
    public void AttachPress(UIElement element, float scale = 0.97f)
    {
        element.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => Press(element, scale)), true);
        element.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => Press(element, 1)), true);
        element.AddHandler(UIElement.PointerCaptureLostEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => Press(element, 1)), true);
        element.PointerExited += (_, _) => Press(element, 1);
    }

    /// <summary>Logo badge appear (spring 280 ms, damping 0.5) and the M8 pulse; reduced: 150 ms opacity only.</summary>
    public void LogoAppear(FrameworkElement badge, bool pulse)
    {
        var visual = Prepare(badge);
        visual.CenterPoint = new Vector3((float)badge.Width / 2, (float)badge.Height / 2, 0);
        if (Reduced)
        {
            visual.Scale = Vector3.One;
            Fade(visual, 0, 1, 150, linear);
            return;
        }

        Fade(visual, 0, 1, 150, easeOut);
        var spring = compositor.CreateSpringVector3Animation();
        spring.InitialValue = new Vector3(0.4f, 0.4f, 1);
        spring.FinalValue = Vector3.One;
        spring.Period = TimeSpan.FromMilliseconds(280);
        spring.DampingRatio = 0.5f;
        if (!pulse)
        {
            visual.StartAnimation("Scale", spring);
            return;
        }

        // M8 after the appear: 1 -> 1.15 (200 ms) -> 1 (200 ms), easeOut on each.
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        visual.StartAnimation("Scale", spring);
        batch.End();
        batch.Completed += (_, _) =>
        {
            var m8 = compositor.CreateVector3KeyFrameAnimation();
            m8.InsertKeyFrame(0.5f, new Vector3(1.15f, 1.15f, 1), easeOut);
            m8.InsertKeyFrame(1f, Vector3.One, easeOut);
            m8.Duration = TimeSpan.FromMilliseconds(400);
            visual.StartAnimation("Scale", m8);
        };
    }

    /// <summary>
    /// Logo entrance (spec 04 section 6.1): a clip grows from a 28 epx circle over the header icon tile (12, 12) to the
    /// full rounded rectangle in 240 ms easeOut while the logo disc on top fades out in 140 ms. Reduced: a 120 ms fade.
    /// A rounded-rectangle geometry whose radius shrinks from 14 to the window corner draws the same circle-to-rectangle
    /// morph as the Mac path animation.
    /// </summary>
    public void LogoEntrance(UIElement surface, UIElement logo, Vector2 size, float cornerRadius)
    {
        var visual = Prepare(surface);
        if (Reduced)
        {
            visual.Clip = null;
            Fade(visual, 0, 1, 120, linear);
            logo.Visibility = Visibility.Collapsed;
            return;
        }

        visual.Opacity = 1;
        var geometry = compositor.CreateRoundedRectangleGeometry();
        geometry.Offset = new Vector2(12, 12);
        geometry.Size = new Vector2(28, 28);
        geometry.CornerRadius = new Vector2(14, 14);
        visual.Clip = compositor.CreateGeometricClip(geometry);

        var duration = TimeSpan.FromMilliseconds(240);
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        geometry.StartAnimation("Offset", Vector2Animation(Vector2.Zero, duration));
        geometry.StartAnimation("Size", Vector2Animation(size, duration));
        geometry.StartAnimation("CornerRadius", Vector2Animation(new Vector2(cornerRadius, cornerRadius), duration));
        batch.End();
        batch.Completed += (_, _) => visual.Clip = null;

        logo.Visibility = Visibility.Visible;
        var logoVisual = Prepare(logo);
        logoVisual.Opacity = 1;
        var logoBatch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        Fade(logoVisual, 1, 0, 140, easeOut);
        logoBatch.End();
        logoBatch.Completed += (_, _) => logo.Visibility = Visibility.Collapsed;
    }

    /// <summary>Ends a running entrance at once (a resize or hide during the entrance, spec 04 section 6.1).</summary>
    public static void EndEntrance(UIElement surface, UIElement logo)
    {
        ElementCompositionPreview.GetElementVisual(surface).Clip = null;
        logo.Visibility = Visibility.Collapsed;
    }

    private Vector2KeyFrameAnimation Vector2Animation(Vector2 to, TimeSpan duration)
    {
        var animation = compositor.CreateVector2KeyFrameAnimation();
        animation.InsertKeyFrame(1, to, easeOut);
        animation.Duration = duration;
        return animation;
    }

    private void Press(UIElement element, float scale)
    {
        if (Reduced)
        {
            return;
        }

        var visual = ElementCompositionPreview.GetElementVisual(element);
        var size = element.ActualSize;
        visual.CenterPoint = new Vector3(size.X / 2, size.Y / 2, 0);
        var animation = compositor.CreateVector3KeyFrameAnimation();
        animation.InsertKeyFrame(1, new Vector3(scale, scale, 1), easeOut);
        animation.Duration = TimeSpan.FromMilliseconds(120);
        visual.StartAnimation("Scale", animation);
    }

    private static Visual Prepare(UIElement element)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        return ElementCompositionPreview.GetElementVisual(element);
    }

    private void Translate(Visual visual, Vector3 from, Vector3 to, int ms, TimeSpan delay = default)
    {
        var animation = compositor.CreateVector3KeyFrameAnimation();
        animation.InsertKeyFrame(0, from);
        animation.InsertKeyFrame(1, to, easeOut);
        animation.Duration = TimeSpan.FromMilliseconds(ms);
        animation.DelayTime = delay;
        animation.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        visual.StartAnimation("Translation", animation);
    }

    private void Fade(Visual visual, float from, float to, int ms, CompositionEasingFunction easing, TimeSpan delay = default)
    {
        var animation = compositor.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(0, from);
        animation.InsertKeyFrame(1, to, easing);
        animation.Duration = TimeSpan.FromMilliseconds(ms);
        animation.DelayTime = delay;
        animation.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        visual.StartAnimation("Opacity", animation);
    }
}
