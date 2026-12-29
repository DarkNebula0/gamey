using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Gamey.App.Controls;

/// <summary>Gives a control a name the tour can find it by.</summary>
public sealed class Spot
{
    public static readonly AttachedProperty<string?> IdProperty = AvaloniaProperty.RegisterAttached<Spot, Control, string?>("Id");
    public static string? GetId(Control c) => c.GetValue(IdProperty);
    public static void SetId(Control c, string? value) => c.SetValue(IdProperty, value);
}

/// <summary>Darkens everything but one place, and glides there when the place changes.</summary>
public sealed class Spotlight : MotionView
{
    public static readonly StyledProperty<Rect> PlaceProperty = AvaloniaProperty.Register<Spotlight, Rect>(nameof(Place));
    public static readonly StyledProperty<double> RadiusProperty = AvaloniaProperty.Register<Spotlight, double>(nameof(Radius), 18);
    public Rect Place { get => GetValue(PlaceProperty); set => SetValue(PlaceProperty, value); }
    public double Radius { get => GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }

    private static readonly IBrush Dark = Brush.Parse("#b8080610");
    private Rect _now;
    protected override double Still => 0;
    static Spotlight() => AffectsRender<Spotlight>(PlaceProperty, RadiusProperty);

    protected override void OnStep(double s)
    {
        var k = 1 - Math.Exp(-s * 11);
        _now = _now.Width <= 0 ? Place.Inflate(60) : new Rect(Motion.Mix(_now.TopLeft, Place.TopLeft, k), Motion.Mix(_now.BottomRight, Place.BottomRight, k));
    }

    public override void Render(DrawingContext g)
    {
        var all = new Rect(Bounds.Size);
        var at = Moves && _now.Width > 0 ? _now : Place;
        if (at.Width <= 0) { g.FillRectangle(Dark, all); return; }
        var r = Math.Min(Radius, Math.Min(at.Width, at.Height) / 2);
        g.DrawGeometry(Dark, null, new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(all), new RectangleGeometry(at) { RadiusX = r, RadiusY = r }));
        g.DrawRectangle(null, new Pen(Ink.Accent, 2.5), new RoundedRect(at, r));
        var wave = Time % 1.8 / 1.8;
        if (Moves) g.DrawRectangle(null, new Pen(new SolidColorBrush(Color.Parse("#c3bcff"), .7 * (1 - wave)), 2), new RoundedRect(at.Inflate(14 * Motion.Out(wave)), r + 14 * Motion.Out(wave)));
    }
}
