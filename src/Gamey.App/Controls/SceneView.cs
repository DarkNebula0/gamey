using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Gamey.App.Controls;

/// <summary>
/// The picture behind everything: a game's cover, or a drawn landscape in its colours. It also keeps a small blurred copy of
/// itself, which <see cref="GlassPanel"/> shows where it lies; that is what makes the panels look like glass without blurring
/// anything while scrolling.
/// </summary>
public sealed class SceneView : Control
{
    public static readonly StyledProperty<Palette?> PaletteProperty = AvaloniaProperty.Register<SceneView, Palette?>(nameof(Palette));
    public static readonly StyledProperty<Bitmap?> CoverProperty = AvaloniaProperty.Register<SceneView, Bitmap?>(nameof(Cover));
    /// <summary>The picture ends here and fades into the ground colour (the game page); 0: it fills the window.</summary>
    public static readonly StyledProperty<double> FadeAtProperty = AvaloniaProperty.Register<SceneView, double>(nameof(FadeAt));
    public static readonly StyledProperty<bool> DimProperty = AvaloniaProperty.Register<SceneView, bool>(nameof(Dim));

    public Palette? Palette { get => GetValue(PaletteProperty); set => SetValue(PaletteProperty, value); }
    public Bitmap? Cover { get => GetValue(CoverProperty); set => SetValue(CoverProperty, value); }
    public double FadeAt { get => GetValue(FadeAtProperty); set => SetValue(FadeAtProperty, value); }
    public bool Dim { get => GetValue(DimProperty); set => SetValue(DimProperty, value); }

    private const int Shrink = 8;
    private Bitmap? _blurred;
    /// <summary>The blurred copy changed: glass on top draws itself again.</summary>
    public event Action? BlurChanged;

    static SceneView() => AffectsRender<SceneView>(PaletteProperty, CoverProperty, FadeAtProperty, DimProperty);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != PaletteProperty && change.Property != CoverProperty && change.Property != FadeAtProperty && change.Property != DimProperty && change.Property != BoundsProperty) return;
        _blurred = null;
        BlurChanged?.Invoke();
    }

    public override void Render(DrawingContext context) => Draw(context, Bounds.Size);

    /// <summary>The blurred copy (an eighth of the size) and how much smaller it is.</summary>
    public (Bitmap Image, int Shrink)? Blurred()
    {
        var size = new PixelSize((int)Math.Ceiling(Bounds.Width / Shrink), (int)Math.Ceiling(Bounds.Height / Shrink));
        if (size.Width < 2 || size.Height < 2) return null;
        return (_blurred ??= MakeBlurred(size), Shrink);
    }

    private Bitmap MakeBlurred(PixelSize size)
    {
        using var small = new RenderTargetBitmap(size, new Vector(96, 96));
        using (var ctx = small.CreateDrawingContext())
        using (ctx.PushTransform(Matrix.CreateScale(1.0 / Shrink, 1.0 / Shrink)))
            Draw(ctx, Bounds.Size);
        var stride = size.Width * 4;
        var px = new byte[stride * size.Height];
        var pin = GCHandle.Alloc(px, GCHandleType.Pinned);
        try
        {
            small.CopyPixels(new PixelRect(size), pin.AddrOfPinnedObject(), px.Length, stride);
            for (var pass = 0; pass < 3; pass++) { Smear(px, size.Width, size.Height, 4, stride); Smear(px, size.Height, size.Width, stride, 4); }
            for (var i = 0; i < px.Length; i += 4)   // glass makes what is behind it more colourful and a little darker
            {
                var grey = (px[i] + px[i + 1] + px[i + 2]) / 3.0;
                for (var c = 0; c < 3; c++) px[i + c] = (byte)Math.Clamp((grey + (px[i + c] - grey) * 1.7) * 0.8, 0, 255);
                px[i + 3] = 255;
            }
            return new Bitmap(small.Format ?? Avalonia.Platform.PixelFormats.Bgra8888, Avalonia.Platform.AlphaFormat.Premul, pin.AddrOfPinnedObject(), size, new Vector(96, 96), stride);
        }
        finally { pin.Free(); }
    }

    /// <summary>One box blur along lines of <paramref name="length"/> pixels, <paramref name="step"/> bytes apart.</summary>
    private static void Smear(byte[] px, int length, int lines, int step, int lineStep)
    {
        const int r = 3;
        var line = new byte[length];
        for (var l = 0; l < lines; l++)
            for (var c = 0; c < 4; c++)
            {
                var start = l * lineStep + c;
                for (var i = 0; i < length; i++) line[i] = px[start + i * step];
                for (var i = 0; i < length; i++)
                {
                    var sum = 0;
                    for (var k = -r; k <= r; k++) sum += line[Math.Clamp(i + k, 0, length - 1)];
                    px[start + i * step] = (byte)(sum / (2 * r + 1));
                }
            }
    }

    // ---------------------------------------------------------------- the picture

    private static readonly Geometry Far = Geometry.Parse("M-20 520L170 400L330 480L520 350L700 470L860 400L1040 500L1160 430L1300 480V820H-20Z");
    private static readonly Geometry Near = Geometry.Parse("M-20 610L220 520L430 600L660 490L900 600L1090 540L1300 600V820H-20Z");

    private void Draw(DrawingContext ctx, Size size)
    {
        if (Palette is not { } p || size.Width < 1 || size.Height < 1) return;
        ctx.FillRectangle(new SolidColorBrush(p.Ground), new Rect(size));
        var area = new Rect(0, 0, size.Width, FadeAt > 0 ? Math.Min(FadeAt, size.Height) : size.Height);
        var fade = FadeAt > 0
            ? new LinearGradientBrush { StartPoint = new(0, 0, RelativeUnit.Relative), EndPoint = new(0, 1, RelativeUnit.Relative), GradientStops = Cover is null ? [new(Colors.Black, .62), new(Colors.Transparent, 1)] : [new(Colors.Black, .38), new(Color.Parse("#38000000"), .66), new(Colors.Transparent, 1)] }   // a real picture is busier: it fades before the headings start
            : null;
        using (ctx.PushClip(area))
        using (fade is null ? default : ctx.PushOpacityMask(fade, area))
        {
            if (Cover is { } cover)
            {
                var k = Math.Max(area.Width / cover.Size.Width, area.Height / cover.Size.Height);
                var shown = new Size(area.Width / k, area.Height / k);
                ctx.DrawImage(cover, new Rect(new Point((cover.Size.Width - shown.Width) / 2, (cover.Size.Height - shown.Height) / 2), shown), area);
            }
            else Landscape(ctx, area, p);
            if (Dim) using (ctx.PushOpacity(.62)) ctx.FillRectangle(new SolidColorBrush(p.Ground), area);
        }
    }

    private static void Landscape(DrawingContext ctx, Rect area, Palette p)
    {
        var k = Math.Max(area.Width / 1280, area.Height / 820);
        using var move = ctx.PushTransform(Matrix.CreateScale(k, k) * Matrix.CreateTranslation((area.Width - 1280 * k) / 2, (area.Height - 820 * k) / 2));
        var sky = new LinearGradientBrush { StartPoint = new(0, 0, RelativeUnit.Relative), EndPoint = new(1, 1, RelativeUnit.Relative), GradientStops = { new(p.Main, 0), new(p.Ground, 1) } };
        var sun = new RadialGradientBrush { Center = new(.38, .32, RelativeUnit.Relative), GradientOrigin = new(.38, .32, RelativeUnit.Relative), RadiusX = new(.75, RelativeUnit.Relative), RadiusY = new(.75, RelativeUnit.Relative), GradientStops = { new(Colors.White, 0), new(p.Glow, .35), new(p.Main, 1) } };
        ctx.FillRectangle(sky, new Rect(-20, -20, 1320, 860));
        Disc(905, 340, 330, new SolidColorBrush(p.Glow, .16));
        Disc(905, 340, 240, new SolidColorBrush(p.Glow, .22));
        Disc(905, 340, 150, sun);
        using (ctx.PushOpacity(.85)) Disc(190, 300, 66, sun);
        Disc(330, 560, 26, new SolidColorBrush(p.Glow, .7));
        ctx.DrawGeometry(new SolidColorBrush(p.Main, .85), null, Far);
        ctx.DrawGeometry(new SolidColorBrush(p.Ground, .78), null, Near);

        void Disc(double x, double y, double r, IBrush b) => ctx.DrawEllipse(b, null, new Point(x, y), r, r);
    }
}
