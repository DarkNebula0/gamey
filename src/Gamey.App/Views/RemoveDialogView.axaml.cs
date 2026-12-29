using Avalonia.Controls;

namespace Gamey.App.Views;

public partial class RemoveDialogView : UserControl
{
    public RemoveDialogView()
    {
        InitializeComponent();
        Loaded += (_, _) => Keep.Focus();   // Return keeps the game
    }
}
