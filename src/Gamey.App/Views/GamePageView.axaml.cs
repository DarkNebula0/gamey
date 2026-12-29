using Avalonia.Controls;
using Avalonia.Interactivity;
using Gamey.App.ViewModels;

namespace Gamey.App.Views;

public partial class GamePageView : UserControl
{
    public GamePageView() => InitializeComponent();

    private GamePageViewModel? Page => DataContext as GamePageViewModel;

    private async void Pick(string kind, string title)
    {
        if (await MainWindow.PickFileAsync(this, title, "Pictures", "*.png", "*.jpg", "*.jpeg", "*.webp", "*.ico") is { } file) Page?.SetPicture(kind, file);
    }

    private void OnPickIcon(object? sender, RoutedEventArgs e) => Pick("icon", "Choose an icon for this game");
    private void OnPickCover(object? sender, RoutedEventArgs e) => Pick("cover", "Choose a cover for this game");
    private void OnClearIcon(object? sender, RoutedEventArgs e) => Page?.SetPicture("icon", null);
    private void OnClearCover(object? sender, RoutedEventArgs e) => Page?.SetPicture("cover", null);

    private async void OnRunFile(object? sender, RoutedEventArgs e)
    {
        if (await MainWindow.PickFileAsync(this, "Choose a Windows program to open in this bottle", "Windows programs", "*.exe") is { } file && Page is { } page) await page.RunFile(file);
    }
}
