using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gamey.Core.Icons;
using Gamey.Core.Recipes;
using Gamey.Core.Storage;

namespace Gamey.App.ViewModels;

public sealed record RecipeFile(string Name, string Path, string Kind, string Title, string Description)
{
    /// <summary>A setup recipe: something a bottle can be made from directly.</summary>
    public bool IsRecipe => Kind == KeyHints.Recipe;
    public bool IsGame => Kind == KeyHints.Game;
    public string? IconValue { get; init; }
    public string? IconSha256 { get; init; }
    public IconViewModel Icon { get; init; } = new("?", "");
    /// <summary>Set on the first file of each section: the list shows a heading above it.</summary>
    public string? Heading { get; init; }
    public string? HeadingNote { get; init; }
    public bool ShowHeading => Heading is not null;
}

public sealed record DiagnosticRow(string Icon, IBrush Brush, string Message, string? Hint, string Location, int Line, string? File);

public sealed record EffectiveRow(string Path, string Value, string Source, bool Appended, string? Help);

public sealed class TreeRow
{
    public required string Text { get; init; }
    public IBrush Brush { get; init; } = Brushes.Gray;
    public List<TreeRow> Children { get; } = new();
}

public partial class MainViewModel : ViewModelBase
{
    private readonly RecipeResolver _resolver;
    private bool _loading;

    public string RecipesRoot { get; }
    public BottlesViewModel Bottles { get; }
    public LibraryViewModel Library { get; }
    public ObservableCollection<RecipeFile> Files { get; } = new();
    public ObservableCollection<DiagnosticRow> Diagnostics { get; } = new();
    public ObservableCollection<EffectiveRow> Effective { get; } = new();
    public ObservableCollection<TreeRow> Tree { get; } = new();

    [ObservableProperty] public partial RecipeFile? SelectedFile { get; set; }
    [ObservableProperty] public partial string Text { get; set; } = "";
    [ObservableProperty] public partial bool Dirty { get; set; }
    [ObservableProperty] public partial string Status { get; set; } = "";

    public MainViewModel() : this(FindRecipesRoot()) { }

    public MainViewModel(string recipesRoot)
    {
        RecipesRoot = recipesRoot;
        _resolver = new RecipeResolver(recipesRoot);
        Bottles = new BottlesViewModel(recipesRoot);
        Library = new LibraryViewModel(recipesRoot, Bottles);
        Reload();
    }

    private static string FindRecipesRoot()
    {
        var env = Environment.GetEnvironmentVariable("GAMEY_RECIPES");
        if (!string.IsNullOrEmpty(env)) return env;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var candidate = System.IO.Path.Combine(d.FullName, "recipes");
            if (Directory.Exists(candidate)) return candidate;
        }
        return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Gamey", "recipes");
    }

    [RelayCommand]
    public void Reload()
    {
        var keep = SelectedFile?.Path;
        Files.Clear();
        if (Directory.Exists(RecipesRoot))
        {
            // Games first, then setups, then the building blocks they are made of – each section under its own heading.
            var cache = new IconCache(Bottles.Home);
            foreach (var kind in RecipeGroups.Order)
            {
                var dir = System.IO.Path.Combine(RecipesRoot, RecipeGroups.Folder(kind));
                if (!Directory.Exists(dir)) continue;
                var first = true;
                foreach (var path in Directory.EnumerateFiles(dir, "*.yml").Order())
                {
                    var file = Describe(path, kind);
                    var icon = new IconViewModel(file.Title, kind);
                    icon.Load(cache, file.IconValue, file.IconSha256, path);
                    file = file with
                    {
                        Icon = icon,
                        Heading = first ? RecipeGroups.Title(kind) : null,
                        HeadingNote = first ? RecipeGroups.Explain(kind) : null,
                    };
                    first = false;
                    Files.Add(file);
                }
            }
        }
        Bottles.SetRecipes(Files);
        Library.Reload();
        SelectedFile = Files.FirstOrDefault(f => f.Path == keep) ?? Files.FirstOrDefault();
    }

    /// <summary>Reads just the name and description lines so the list stays friendly even if the file has errors.</summary>
    private static RecipeFile Describe(string path, string kind)
    {
        string? title = null, desc = null, icon = null, sha = null;
        foreach (var line in File.ReadLines(path).Take(60))
        {
            if (title is null && line.StartsWith("name:")) title = line[5..].Trim().Trim('"');
            else if (desc is null && line.StartsWith("description:")) desc = line[12..].Trim().Trim('"');
            else if (icon is null && line.StartsWith("icon:")) icon = Unquote(line[5..]);
            else if (sha is null && line.StartsWith("icon_sha256:")) sha = Unquote(line[12..]);
        }
        var file = System.IO.Path.GetFileName(path);
        return new RecipeFile(file, path, kind, string.IsNullOrWhiteSpace(title) ? file : title, desc ?? "") { IconValue = icon, IconSha256 = sha };
    }

    private static string? Unquote(string value)
    {
        var v = value.Trim();
        var hash = v.IndexOf(" #", StringComparison.Ordinal);
        if (hash >= 0 && !v.StartsWith('"')) v = v[..hash].Trim();
        return v.Trim('"', '\'');
    }

    [ObservableProperty] public partial string NewName { get; set; } = "";

    [RelayCommand]
    public void NewRecipe()
    {
        var title = string.IsNullOrWhiteSpace(NewName) ? "My new recipe" : NewName.Trim();
        var slug = RecipeTemplates.FileNameFor(title);
        var path = System.IO.Path.Combine(RecipesRoot, slug + ".yml");
        for (var i = 2; File.Exists(path); i++) path = System.IO.Path.Combine(RecipesRoot, $"{slug}-{i}.yml");
        Directory.CreateDirectory(RecipesRoot);
        File.WriteAllText(path, RecipeTemplates.NewRecipe(title));
        NewName = "";
        SelectedFile = null;
        Reload();
        SelectedFile = Files.FirstOrDefault(f => f.Path == path);
        Status = $"Created {System.IO.Path.GetFileName(path)}";
    }

    partial void OnSelectedFileChanged(RecipeFile? value)
    {
        _loading = true;
        Text = value is null ? "" : File.ReadAllText(value.Path);
        Dirty = false;
        _loading = false;
        Analyze();
    }

    partial void OnTextChanged(string value)
    {
        if (_loading) return;
        Dirty = true;
        Analyze();
    }

    [RelayCommand]
    public void Save()
    {
        if (SelectedFile is null) return;
        File.WriteAllText(SelectedFile.Path, Text);
        Dirty = false;
        Status = $"Saved {SelectedFile.Name}";
    }

    private void Analyze()
    {
        Diagnostics.Clear(); Effective.Clear(); Tree.Clear();
        if (SelectedFile is null) return;

        var r = _resolver.Resolve(Text, SelectedFile.Path);

        foreach (var d in r.Diagnostics)
        {
            var (icon, brush) = d.Severity switch
            {
                Severity.Error => ("✖", Brushes.IndianRed),
                Severity.Warning => ("⚠", Brushes.Orange),
                _ => ("ℹ", Brushes.SteelBlue),
            };
            var loc = d.File is null ? "" : $"{System.IO.Path.GetFileName(d.File)}:{d.Line}";
            Diagnostics.Add(new DiagnosticRow(icon, brush, d.Message, d.Hint, loc, d.Line, d.File));
        }

        foreach (var e in r.Effective)
        {
            var value = e.Values.Count == 1 ? e.Values[0].Display : string.Join("\n", e.Values.Select(v => "• " + v.Display));
            var src = e.Values.Count == 1
                ? Src(e.Values[0])
                : string.Join("\n", e.Values.Select(Src));
            Effective.Add(new EffectiveRow(e.Path, value, src, e.Appended, KeyHints.HelpFor(e.Path)));
        }

        Tree.Add(ToRow(r.Tree));
        Status = r.HasErrors ? $"{r.Diagnostics.Count(d => d.Severity == Severity.Error)} error(s)"
            : r.Diagnostics.Count > 0 ? $"{r.Diagnostics.Count} warning(s)" : "OK";
    }

    private static string Src(SourcedValue v) => $"{System.IO.Path.GetFileName(v.File)}:{v.Line}";

    private static TreeRow ToRow(IncludeNode n)
    {
        var brush = n.Problem switch { Severity.Error => Brushes.IndianRed, Severity.Warning => Brushes.Orange, _ => Brushes.Gray };
        var row = new TreeRow { Text = n.Note is null ? n.Label : $"{n.Label}  —  {n.Note}", Brush = brush };
        foreach (var c in n.Children) row.Children.Add(ToRow(c));
        return row;
    }
}
