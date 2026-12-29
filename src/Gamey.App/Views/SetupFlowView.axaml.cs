using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Gamey.App.Controls;
using Gamey.App.ViewModels;

namespace Gamey.App.Views;

public partial class SetupFlowView : UserControl
{
    private SetupFlowViewModel? _setup;
    private (SetupStep, int)? _shown;

    public SetupFlowView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_setup is not null) _setup.PropertyChanged -= OnSetup;
            _setup = DataContext as SetupFlowViewModel;
            if (_setup is not null) _setup.PropertyChanged += OnSetup;
        };
    }

    /// <summary>Another step: from its top, and it comes in softly.</summary>
    private void OnSetup(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_setup is null || _shown == (_setup.Step, _setup.FilmAt)) return;
        _shown = (_setup.Step, _setup.FilmAt);
        Scroller.Offset = default;
        if (!Motion.Reduced) _ = ComeIn.RunAsync(_setup.AtWelcome ? FilmWords : Body);
    }

    private static readonly Animation ComeIn = new()
    {
        Duration = TimeSpan.FromSeconds(.35), Easing = new CubicEaseOut(),
        Children =
        {
            new KeyFrame { Cue = new Cue(0), Setters = { new Setter(OpacityProperty, 0d), new Setter(TranslateTransform.YProperty, 14d) } },
            new KeyFrame { Cue = new Cue(1), Setters = { new Setter(OpacityProperty, 1d), new Setter(TranslateTransform.YProperty, 0d) } },
        },
    };

    private async void OnFolder(object? sender, RoutedEventArgs e)
    {
        if (await MainWindow.PickFolderAsync(this, "Choose the drive or folder for your games. Gamey makes a folder called Gamey in it.") is { } path) (DataContext as SetupFlowViewModel)?.UseFolder(path);
    }

    private async void OnToolkitFile(object? sender, RoutedEventArgs e)
    {
        if (await MainWindow.PickFileAsync(this, "Choose the file from Apple", "Apple downloads", "*.dmg") is { } file && DataContext is SetupFlowViewModel setup) await setup.UseToolkitFile(file);
    }
}
