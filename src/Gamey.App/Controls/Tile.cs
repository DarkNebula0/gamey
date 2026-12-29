using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Gamey.App.ViewModels;

namespace Gamey.App.Controls;

/// <summary>A game's square picture: its icon when there is one, otherwise its initials on its colour. Corners and text follow the size.</summary>
public sealed class Tile : Border
{
    public static readonly StyledProperty<IconViewModel?> IconProperty = AvaloniaProperty.Register<Tile, IconViewModel?>(nameof(Icon));
    public IconViewModel? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }

    private readonly TextBlock _text = new() { FontWeight = FontWeight.Bold, LineHeight = double.NaN, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Image _image = new() { Stretch = Stretch.UniformToFill };

    public Tile()
    {
        ClipToBounds = true;
        _image.PropertyChanged += (_, e) => { if (e.Property == Image.SourceProperty) Paint(); };
        Child = new Panel { Children = { _text, _image } };
        RenderOptions.SetBitmapInterpolationMode(_image, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
    }

    /// <summary>A real icon stands on its own, many are round; only the initials need a coloured square.</summary>
    private void Paint()
    {
        var picture = _image.Source is not null;
        _text.IsVisible = !picture;
        Background = picture ? null : Icon?.Background;
        BoxShadow = picture ? default : BoxShadows.Parse("inset 0 1 0 0 #59ffffff");
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IconProperty)
        {
            _text.Text = Icon?.Text;
            _image.Bind(Image.SourceProperty, new Binding(nameof(IconViewModel.Image)) { Source = Icon });
            Paint();
        }
        else if (change.Property == WidthProperty && Width > 0)
        {
            CornerRadius = new CornerRadius(Width * .26);
            _text.FontSize = Width * .34;
        }
    }
}
