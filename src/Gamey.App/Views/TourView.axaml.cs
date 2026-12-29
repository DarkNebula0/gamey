using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Gamey.App.Controls;
using Gamey.App.ViewModels;

namespace Gamey.App.Views;

/// <summary>Puts the light on what the tour speaks about, and the words next to it.</summary>
public partial class TourView : UserControl
{
    private TourViewModel? _tour;
    private TourStop? _shown;
    private bool _passing;

    public TourView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_tour is not null) _tour.PropertyChanged -= OnTour;
            _tour = DataContext as TourViewModel;
            if (_tour is not null) _tour.PropertyChanged += OnTour;
        };
        LayoutUpdated += (_, _) => Place();   // the window got another size, a list got longer
    }

    private void OnTour(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_tour?.Stop is null) { _shown = null; Bubble.Transitions = null; }
        else InvalidateArrange();
    }

    private void Place()
    {
        if (_tour?.Stop is not { } stop || _passing || !IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not Visual window) return;
        var target = window.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => Spot.GetId(c) == stop.Target && c.IsEffectivelyVisible && c.Bounds is { Width: > 0, Height: > 0 });
        if (target?.TranslatePoint(default, this) is not { } at)
        {
            _passing = true;
            Dispatcher.UIThread.Post(() => { _passing = false; if (_tour?.Stop == stop) _tour.Pass(); });
            return;
        }
        if (_shown != stop)
        {
            var first = _shown is null;
            _shown = stop;
            if (!first && !Motion.Reduced) Bubble.Transitions ??= [new DoubleTransition { Property = Canvas.LeftProperty, Duration = TimeSpan.FromSeconds(.32), Easing = new CubicEaseOut() }, new DoubleTransition { Property = Canvas.TopProperty, Duration = TimeSpan.FromSeconds(.32), Easing = new CubicEaseOut() }];
            target.BringIntoView();
            Next.Focus();
        }
        var all = new Rect(Bounds.Size);
        var place = new Rect(at, target.Bounds.Size).Inflate(7).Intersect(all.Deflate(6));
        if (Light.Place != place) Light.Place = place;
        Light.Radius = target is Button ? 99 : 18;

        var size = Bubble.Bounds.Size;
        if (size.Width < 1) return;
        const double gap = 18, edge = 14;
        double Middle(double from, double length, double mine, double whole) => Math.Clamp(from + length / 2 - mine / 2, edge, Math.Max(edge, whole - mine - edge));
        var (x, y) = place.Right + gap + size.Width + edge <= all.Width ? (place.Right + gap, Middle(place.Y, place.Height, size.Height, all.Height))
            : place.Bottom + gap + size.Height + edge <= all.Height ? (Middle(place.X, place.Width, size.Width, all.Width), place.Bottom + gap)
            : place.Y - gap - size.Height >= edge ? (Middle(place.X, place.Width, size.Width, all.Width), place.Y - gap - size.Height)
            : place.X - gap - size.Width >= edge ? (place.X - gap - size.Width, Middle(place.Y, place.Height, size.Height, all.Height))
            : (Middle(place.X, place.Width, size.Width, all.Width), all.Height - size.Height - edge);   // it fills the window: on top of it
        if (Math.Abs(_at.X - x) < .5 && Math.Abs(_at.Y - y) < .5) return;
        _at = new Point(x, y);
        Canvas.SetLeft(Bubble, x);
        Canvas.SetTop(Bubble, y);
    }

    private Point _at = new(-1, -1);
}
