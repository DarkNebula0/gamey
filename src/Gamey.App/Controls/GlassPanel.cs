using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace Gamey.App.Controls;

/// <summary>A panel of glass: the blurred background shows through, with a bright rim. See <see cref="SceneView"/>.</summary>
public sealed class GlassPanel : Decorator
{
    public static readonly StyledProperty<double> RadiusProperty = AvaloniaProperty.Register<GlassPanel, double>(nameof(Radius), 24);
    public double Radius { get => GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }

    private SceneView? _scene;

    static GlassPanel() => AffectsRender<GlassPanel>(RadiusProperty);

    public GlassPanel() => EffectiveViewportChanged += (_, _) => InvalidateVisual();   // scrolled: another part of the picture is behind it now

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _scene = (TopLevel.GetTopLevel(this) as Visual)?.GetVisualDescendants().OfType<SceneView>().FirstOrDefault();
        if (_scene is not null) _scene.BlurChanged += InvalidateVisual;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_scene is not null) _scene.BlurChanged -= InvalidateVisual;
        _scene = null;
        base.OnDetachedFromVisualTree(e);
    }

    private static readonly IBrush Tint = Brush.Parse("#8c161320"), Solid = Brush.Parse("#2a2636");
    private static readonly IBrush Sheen = new LinearGradientBrush
    {
        StartPoint = new(0, 0, RelativeUnit.Relative), EndPoint = new(.45, 1, RelativeUnit.Relative),
        GradientStops = { new(Color.Parse("#33ffffff"), 0), new(Color.Parse("#0affffff"), .38), new(Color.Parse("#1affffff"), 1) },
    };
    private static readonly IPen Rim = new Pen(new LinearGradientBrush
    {
        StartPoint = new(0, 0, RelativeUnit.Relative), EndPoint = new(0, 1, RelativeUnit.Relative),
        GradientStops = { new(Color.Parse("#99ffffff"), 0), new(Color.Parse("#3dffffff"), .2), new(Color.Parse("#33ffffff"), .85), new(Color.Parse("#59ffffff"), 1) },
    }, .5);
    /// <summary>Light caught inside the edges, strongest at the top and left.</summary>
    private static readonly BoxShadows Glow = BoxShadows.Parse("inset 0 1.5 1 0 #80ffffff, inset 0 -1 1 0 #33ffffff, inset 12 0 26 -14 #80ffffff");
    private static readonly BoxShadows Shadow = BoxShadows.Parse("0 18 50 0 #5c000000");

    public override void Render(DrawingContext context)
    {
        var rect = new Rect(Bounds.Size);
        var shape = new RoundedRect(rect, Radius);
        context.DrawRectangle(Solid, null, shape, Shadow);
        if (_scene?.Blurred() is var (image, shrink) && this.TranslatePoint(default, _scene) is { } at)
        {
            using (context.PushClip(shape))
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                context.DrawImage(image, new Rect(image.Size), new Rect(-at.X, -at.Y, image.Size.Width * shrink, image.Size.Height * shrink));
            context.DrawRectangle(Tint, null, shape);
        }
        context.DrawRectangle(Sheen, null, shape, Glow);
        context.DrawRectangle(null, Rim, new RoundedRect(rect.Deflate(.25), Radius - .25));
    }
}
