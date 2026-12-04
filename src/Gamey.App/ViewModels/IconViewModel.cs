using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Gamey.Core.Icons;
using Gamey.Core.Recipes;

namespace Gamey.App.ViewModels;

/// <summary>
/// A picture for a recipe, game or bottle. Always usable at once: it starts as a coloured square with initials (or the
/// symbol of its kind) and swaps in the real picture if one loads. Loading happens in the background, never on the UI thread.
/// </summary>
public sealed partial class IconViewModel : ObservableObject
{
    [ObservableProperty] public partial Bitmap? Image { get; private set; }

    public string Text { get; }
    public IBrush Background { get; }
    public bool HasImage => Image is not null;
    public bool ShowText => Image is null;

    public IconViewModel(string title, string kind)
    {
        var glyph = RecipeGroups.Glyph(kind);
        Text = glyph.Length > 0 ? glyph : RecipeGroups.Initials(title);
        Background = HslBrush(RecipeGroups.Hue(title));
    }

    partial void OnImageChanged(Bitmap? value)
    {
        OnPropertyChanged(nameof(HasImage));
        OnPropertyChanged(nameof(ShowText));
    }

    /// <summary>Fetches the picture off the UI thread and shows it when ready. Any problem leaves the fallback in place.</summary>
    public void Load(IconCache cache, string? icon, string? sha256, string recipeFile)
    {
        if (IconSource.Classify(icon).Kind == IconKind.None) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var bytes = await cache.LoadAsync(icon, sha256, recipeFile).ConfigureAwait(false);
                if (bytes is null) return;
                using var ms = new MemoryStream(bytes);
                var bitmap = new Bitmap(ms);
                Dispatcher.UIThread.Post(() => Image = bitmap);
            }
            catch (Exception) { /* not an image Avalonia can decode: keep the initials */ }
        });
    }

    private static IBrush HslBrush(int hue)
    {
        // Mid-saturation, mid-dark so white text reads on every hue.
        var (r, g, b) = Hsl(hue, 0.45, 0.38);
        return new SolidColorBrush(Color.FromRgb(r, g, b));
    }

    private static (byte, byte, byte) Hsl(double h, double s, double l)
    {
        var c = (1 - Math.Abs(2 * l - 1)) * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = l - c / 2;
        var (r, g, b) = (int)(h / 60) switch
        {
            0 => (c, x, 0.0), 1 => (x, c, 0.0), 2 => (0.0, c, x), 3 => (0.0, x, c), 4 => (x, 0.0, c), _ => (c, 0.0, x),
        };
        return ((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }
}
