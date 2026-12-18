using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace BorsaTahmin.App.Controls;

/// <summary>
/// Uygulama rehberi sırasında tüm pencereyi karartan ve vurgulanacak kontrolün etrafında
/// yumuşak Mint çerçeveli şeffaf bir açıklık (spotlight cutout) bırakan özel çizim kontrolü.
/// </summary>
public sealed class GuideSpotlightOverlay : Control
{
    private static readonly IBrush ScrimBrush = new SolidColorBrush(Color.FromArgb(184, 7, 9, 13));
    private static readonly IPen GlowPen = new Pen(new SolidColorBrush(Color.FromArgb(72, 158, 234, 223)), 6);
    private static readonly IPen BorderPen = new Pen(new SolidColorBrush(Color.FromRgb(158, 234, 223)), 2);

    public static readonly StyledProperty<Rect> SpotlightRectProperty =
        AvaloniaProperty.Register<GuideSpotlightOverlay, Rect>(nameof(SpotlightRect));

    public static readonly StyledProperty<bool> HasSpotlightProperty =
        AvaloniaProperty.Register<GuideSpotlightOverlay, bool>(nameof(HasSpotlight));

    static GuideSpotlightOverlay()
    {
        AffectsRender<GuideSpotlightOverlay>(SpotlightRectProperty, HasSpotlightProperty);
    }

    public GuideSpotlightOverlay()
    {
        IsHitTestVisible = false;
    }

    public Rect SpotlightRect
    {
        get => GetValue(SpotlightRectProperty);
        set => SetValue(SpotlightRectProperty, value);
    }

    public bool HasSpotlight
    {
        get => GetValue(HasSpotlightProperty);
        set => SetValue(HasSpotlightProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var fullRect = new Rect(Bounds.Size);
        if (fullRect.Width <= 0 || fullRect.Height <= 0)
        {
            return;
        }

        if (!HasSpotlight || SpotlightRect.Width <= 0 || SpotlightRect.Height <= 0)
        {
            context.FillRectangle(ScrimBrush, fullRect);
            return;
        }

        var inflated = SpotlightRect.Inflate(6);
        var left = Math.Max(0, inflated.X);
        var top = Math.Max(0, inflated.Y);
        var right = Math.Min(fullRect.Width, inflated.Right);
        var bottom = Math.Min(fullRect.Height, inflated.Bottom);

        if (right <= left || bottom <= top)
        {
            context.FillRectangle(ScrimBrush, fullRect);
            return;
        }

        var hole = new Rect(left, top, right - left, bottom - top);
        var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
        group.Children.Add(new RectangleGeometry(fullRect));
        group.Children.Add(new RectangleGeometry(hole, 12, 12));

        context.DrawGeometry(ScrimBrush, null, group);

        var ringGeometry = new RectangleGeometry(hole, 12, 12);
        context.DrawGeometry(null, GlowPen, ringGeometry);
        context.DrawGeometry(null, BorderPen, ringGeometry);
    }
}
