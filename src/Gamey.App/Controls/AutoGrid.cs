using Avalonia;
using Avalonia.Controls;

namespace Gamey.App.Controls;

/// <summary>
/// Equal columns, as many as fit with at least <see cref="MinColumn"/> each; what doesn't fit goes into the next row. With
/// <see cref="Stretch"/> a few items share the whole width, without it the columns keep the size they have when full.
/// </summary>
public sealed class AutoGrid : Panel
{
    public static readonly StyledProperty<double> MinColumnProperty = AvaloniaProperty.Register<AutoGrid, double>(nameof(MinColumn), 280);
    public static readonly StyledProperty<double> GapProperty = AvaloniaProperty.Register<AutoGrid, double>(nameof(Gap), 8);
    public static readonly StyledProperty<bool> StretchProperty = AvaloniaProperty.Register<AutoGrid, bool>(nameof(Stretch), true);

    public double MinColumn { get => GetValue(MinColumnProperty); set => SetValue(MinColumnProperty, value); }
    public double Gap { get => GetValue(GapProperty); set => SetValue(GapProperty, value); }
    public bool Stretch { get => GetValue(StretchProperty); set => SetValue(StretchProperty, value); }

    static AutoGrid() => AffectsMeasure<AutoGrid>(MinColumnProperty, GapProperty, StretchProperty);

    private List<Control> Shown => Children.Where(c => c.IsVisible).ToList();

    private (int Columns, double Width) Columns(double width, int count)
    {
        if (double.IsInfinity(width)) width = Math.Max(1, count) * (MinColumn + Gap) - Gap;
        var fit = Math.Max(1, (int)((width + Gap) / (MinColumn + Gap)));
        if (Stretch) fit = Math.Min(fit, Math.Max(1, count));
        return (fit, Math.Max(0, (width - Gap * (fit - 1)) / fit));
    }

    protected override Size MeasureOverride(Size available)
    {
        var shown = Shown;
        var (n, w) = Columns(available.Width, shown.Count);
        foreach (var c in shown) c.Measure(new Size(w, double.PositiveInfinity));
        var height = shown.Chunk(n).Sum(row => row.Max(c => c.DesiredSize.Height) + Gap);
        return new Size(n * (w + Gap) - Gap, Math.Max(0, height - Gap));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var shown = Shown;
        var (n, w) = Columns(final.Width, shown.Count);
        double y = 0;
        foreach (var row in shown.Chunk(n))
        {
            var h = row.Max(c => c.DesiredSize.Height);
            for (var i = 0; i < row.Length; i++) row[i].Arrange(new Rect(i * (w + Gap), y, w, h));
            y += h + Gap;
        }
        return final;
    }
}
