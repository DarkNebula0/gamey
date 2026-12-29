using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Gamey.App.ViewModels;

namespace Gamey.App.Views;

public partial class MainWindow : Window
{
    /// <summary>The empty strip at the top the window is moved by; it has no title bar of its own.</summary>
    private const double TitleBar = 52;
    private BottlesWindow? _bottles;

    public MainWindow()
    {
        InitializeComponent();
        Classes.Set("calm", Controls.Motion.Reduced);
        PointerPressed += OnBackgroundPressed;
        KeyDown += OnKey;
        SizeChanged += (_, _) => PlaceLights();
        Activated += (_, _) => PlaceLights();
        Deactivated += (_, _) => PlaceLights();
        Closed += (_, _) => { (DataContext as ShellViewModel)?.Close(); _bottles?.Close(); };
    }

    protected override async void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        PlaceLights();
        if (DataContext is not ShellViewModel shell) return;
        shell.OpenBottles = () => OpenBottles(shell);
        await shell.StartAsync();
        await shell.Setup.LookAsync();
    }

    /// <summary>macOS lays its window buttons out after telling the app, so theirs is the next turn.</summary>
    private void PlaceLights() => Avalonia.Threading.Dispatcher.UIThread.Post(() => Controls.TrafficLights.Place(this, 35, 32), Avalonia.Threading.DispatcherPriority.Background);

    private void OnBackgroundPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Handled || e.GetPosition(this).Y > TitleBar || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        else BeginMoveDrag(e);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is ShellViewModel { Tour: { Running: true } tour }) { tour.Close(); e.Handled = true; return; }
        if (e.Key == Key.Escape && DataContext is ShellViewModel { Removing: { } dialog }) { dialog.CloseCommand.Execute(null); e.Handled = true; }
    }

    private void OpenBottles(ShellViewModel shell)
    {
        if (_bottles is null)
        {
            _bottles = new BottlesWindow { DataContext = new BottlesViewModel(shell.Work) };
            _bottles.Closed += (_, _) => _bottles = null;
            _bottles.Show();
        }
        _bottles.Activate();
    }

    /// <summary>macOS's open dialog for one file; null when it was cancelled.</summary>
    public static async Task<string?> PickFileAsync(Control from, string title, string kind, params string[] patterns)
    {
        if (TopLevel.GetTopLevel(from) is not { } top) return null;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, FileTypeFilter = [new FilePickerFileType(kind) { Patterns = patterns }, FilePickerFileTypes.All] });
        return files.Count == 1 ? files[0].TryGetLocalPath() : null;
    }

    public static async Task<string?> PickFolderAsync(Control from, string title)
    {
        if (TopLevel.GetTopLevel(from) is not { } top) return null;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return folders.Count == 1 ? folders[0].TryGetLocalPath() : null;
    }
}
