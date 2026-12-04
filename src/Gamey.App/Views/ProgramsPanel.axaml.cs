using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Gamey.App.ViewModels;

namespace Gamey.App.Views;

public partial class ProgramsPanel : UserControl
{
    public ProgramsPanel() => InitializeComponent();

    private async void OnRunExe(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ProgramsViewModel vm || TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a Windows program to run in this bottle",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Windows programs") { Patterns = ["*.exe"] }, FilePickerFileTypes.All],
        });
        if (files.Count == 1 && files[0].TryGetLocalPath() is { } path)
            await vm.RunFile(path, PinNew.IsChecked == true);
    }
}
