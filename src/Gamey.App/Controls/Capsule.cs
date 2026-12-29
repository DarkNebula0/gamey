using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Gamey.App.Controls;

/// <summary>
/// The shape behind buttons: fill, inner light, shadow and a thin rim. Its corners are never rounder than half its height, so
/// with a big radius it is a pill of any size. (A Border leaves its shadows out when its rim is a gradient.)
/// </summary>
public sealed class Capsule : Control
{
    public static readonly StyledProperty<CornerRadius> RoundProperty = AvaloniaProperty.Register<Capsule, CornerRadius>(nameof(Round));
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<Capsule, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<IBrush?> RimProperty = AvaloniaProperty.Register<Capsule, IBrush?>(nameof(Rim));
    public static readonly StyledProperty<Thickness> RimWidthProperty = AvaloniaProperty.Register<Capsule, Thickness>(nameof(RimWidth));
    public static readonly StyledProperty<BoxShadows> LightProperty = AvaloniaProperty.Register<Capsule, BoxShadows>(nameof(Light));

    public CornerRadius Round { get => GetValue(RoundProperty); set => SetValue(RoundProperty, value); }
    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public IBrush? Rim { get => GetValue(RimProperty); set => SetValue(RimProperty, value); }
    public Thickness RimWidth { get => GetValue(RimWidthProperty); set => SetValue(RimWidthProperty, value); }
    public BoxShadows Light { get => GetValue(LightProperty); set => SetValue(LightProperty, value); }

    static Capsule() => AffectsRender<Capsule>(RoundProperty, FillProperty, RimProperty, RimWidthProperty, LightProperty);

    public override void Render(DrawingContext context)
    {
        var area = new Rect(Bounds.Size);
        var radius = Math.Min(Round.TopLeft, Math.Min(area.Width, area.Height) / 2);
        if (Fill is not null) context.DrawRectangle(Fill, null, new RoundedRect(area, radius), Light);
        if (Rim is null || RimWidth.Left <= 0) return;
        var half = RimWidth.Left / 2;
        context.DrawRectangle(null, new Pen(Rim, RimWidth.Left), new RoundedRect(area.Deflate(half), Math.Max(0, radius - half)));
    }
}
