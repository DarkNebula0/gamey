using Avalonia.Controls;
using Gamey.App.ViewModels;

namespace Gamey.App.Views;

/// <summary>All bottles with their details. Opened from the settings.</summary>
public partial class BottlesWindow : Window
{
    public BottlesWindow()
    {
        InitializeComponent();
        Closed += (_, _) => (DataContext as BottlesViewModel)?.Close();
    }
}
