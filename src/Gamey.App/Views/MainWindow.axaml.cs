using System.Xml;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using Gamey.App.ViewModels;

namespace Gamey.App.Views;

public partial class MainWindow : Window
{
    private bool _syncing;

    public MainWindow()
    {
        InitializeComponent();
        Editor.SyntaxHighlighting = LoadYamlHighlighting();
        DataContextChanged += (_, _) => Hook();
        Editor.TextChanged += (_, _) =>
        {
            if (_syncing || DataContext is not MainViewModel vm) return;
            _syncing = true; vm.Text = Editor.Text; _syncing = false;
        };
        DiagList.SelectionChanged += (_, _) =>
        {
            if (DiagList.SelectedItem is DiagnosticRow { Line: > 0 } d
                && DataContext is MainViewModel vm
                && (d.File is null || d.File == vm.SelectedFile?.Path)
                && d.Line <= Editor.Document.LineCount)
            {
                Editor.TextArea.Caret.Line = d.Line;
                Editor.TextArea.Caret.Column = 1;
                Editor.ScrollToLine(d.Line);
                Editor.Focus();
            }
        };
    }

    private async void OnChangeStorage(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var folders = await StorageProvider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions
        {
            Title = "Choose the folder where Gamey keeps bottles, engines and downloads",
            AllowMultiple = false,
        });
        if (folders.Count == 1 && folders[0].TryGetLocalPath() is { } path) await vm.Bottles.SetHome(path);
    }

    /// <summary>First start: the chosen folder gets a "Gamey" folder of its own inside, so a whole drive or the Desktop isn't filled with bottles and engines.</summary>
    private async void OnChooseFirstStorage(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var folders = await StorageProvider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions
        {
            Title = "Choose the drive or folder for your games (Gamey makes a folder called Gamey in it)",
            AllowMultiple = false,
        });
        if (folders.Count != 1 || folders[0].TryGetLocalPath() is not { } path) return;
        var home = string.Equals(System.IO.Path.GetFileName(path.TrimEnd('/')), "Gamey", StringComparison.Ordinal) ? path : System.IO.Path.Combine(path, "Gamey");
        await vm.Bottles.SetHome(home);
    }

    private void Hook()
    {
        if (DataContext is not MainViewModel vm) return;
        Editor.Text = vm.Text;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Text) && !_syncing && Editor.Text != vm.Text)
            {
                _syncing = true; Editor.Text = vm.Text; _syncing = false;
            }
        };
    }

    private const string Xshd = """
        <SyntaxDefinition name="Recipe" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
          <Color name="Comment" foreground="#6A9955" />
          <Color name="Key" foreground="#4FC1FF" fontWeight="bold" />
          <Color name="String" foreground="#CE9178" />
          <Color name="Dash" foreground="#C586C0" />
          <RuleSet>
            <Span color="Comment" begin="#" />
            <Span color="String" begin="&quot;" end="&quot;" />
            <Rule color="Key">^\s*(-\s+)?[A-Za-z_][\w\.]*(?=:)</Rule>
            <Rule color="Dash">^\s*-(?=\s)</Rule>
          </RuleSet>
        </SyntaxDefinition>
        """;

    private static IHighlightingDefinition LoadYamlHighlighting()
    {
        using var reader = XmlReader.Create(new StringReader(Xshd));
        return HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }
}
