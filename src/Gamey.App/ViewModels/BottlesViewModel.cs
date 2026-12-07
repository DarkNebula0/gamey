using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Games;
using Gamey.Core.Icons;
using Gamey.Core.Recipes;
using Gamey.Core.Storage;

namespace Gamey.App.ViewModels;

public sealed record BottleRow(string Slug, string Name, string Recipe, string Status, IBrush StatusBrush, string Engine, IconViewModel Icon, string Subtitle);

public partial class BottlesViewModel : ViewModelBase
{
    private string _recipesRoot;
    private readonly SettingsStore _settings = new();
    private BottleService _service;

    public ObservableCollection<BottleRow> Bottles { get; } = new();
    public ObservableCollection<RecipeFile> Recipes { get; } = new();

    [ObservableProperty] public partial BottleRow? SelectedBottle { get; set; }
    [ObservableProperty] public partial RecipeFile? SelectedRecipe { get; set; }
    [ObservableProperty] public partial string NewName { get; set; } = "";
    [ObservableProperty] public partial string Detail { get; set; } = "";
    [ObservableProperty] public partial string Message { get; set; } = "";
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial bool ConfirmingDelete { get; set; }
    /// <summary>The selected bottle's ⌘Q switches (feature command-q, options on / not-in-game). Shown when its recipe carries the feature.</summary>
    [ObservableProperty] public partial bool CommandQAvailable { get; set; }
    [ObservableProperty] public partial bool CommandQOn { get; set; }
    [ObservableProperty] public partial bool CommandQNotInGame { get; set; }
    private bool _readingSwitches;

    public BottleService Service => _service;
    /// <summary>What can be started in the selected bottle.</summary>
    public ProgramsViewModel Programs { get; }
    /// <summary>Raised after the list of bottles was re-read (created, deleted, status changed…).</summary>
    public event Action? Changed;

    public bool HasSelection => SelectedBottle is not null && !IsBusy;
    public string DeleteLabel => ConfirmingDelete ? "Really delete?" : "Delete";
    [ObservableProperty] public partial string Home { get; set; } = "";
    /// <summary>First start: nothing was ever chosen, so the window asks where to keep the games before anything else.</summary>
    [ObservableProperty] public partial bool NeedsStorageChoice { get; set; }
    /// <summary>How much room this Mac's own drive has, for the question's default answer.</summary>
    public string DefaultStorageNote { get; private set; } = "";
    /// <summary>Where recipe updates come from (a git URL; empty: Gamey's default) and the branch.</summary>
    [ObservableProperty] public partial string RecipeSource { get; set; } = "";
    [ObservableProperty] public partial string RecipeBranch { get; set; } = "";

    public BottlesViewModel(string recipesRoot)
    {
        _recipesRoot = recipesRoot;
        var home = StorageLocation.Resolve(_settings);
        _service = new BottleService(home, recipesRoot, new ProcessWineRunner());
        Programs = new ProgramsViewModel(() => _service);
        Home = home;
        NeedsStorageChoice = StorageLocation.NeedsChoice(_settings);
        DefaultStorageNote = DescribeFree(StorageLocation.DefaultHome());
        var saved = _settings.Load();
        RecipeSource = saved.RecipeSource ?? "";
        RecipeBranch = saved.RecipeBranch ?? "";
        Refresh();
        // Asking macOS about the drive can take a moment: never on the UI thread, so the window opens at once.
        _ = CheckStorageAsync(home);
    }

    /// <summary>The recipes moved (Gamey's own copy was made): bottles are read with the new folder from now on.</summary>
    public void SetRecipesRoot(string root)
    {
        _recipesRoot = root;
        _service = new BottleService(Home, root, new ProcessWineRunner());
        Refresh();
    }

    [RelayCommand]
    public void SaveRecipeSource()
    {
        var settings = _settings.Load();
        settings.RecipeSource = string.IsNullOrWhiteSpace(RecipeSource) ? null : RecipeSource.Trim();
        settings.RecipeBranch = string.IsNullOrWhiteSpace(RecipeBranch) ? null : RecipeBranch.Trim();
        _settings.Save(settings);
        Message = settings.RecipeSource is null ? "Recipe updates use Gamey's default source." : $"Recipe updates come from {settings.RecipeSource}. Press “Update recipes” in the Library.";
    }

    private static string DescribeFree(string folder) =>
        StorageLocation.FreeBytes(folder) is { } free ? $"{folder}: {free / 1_000_000_000} GB free" : folder;

    /// <summary>First start: keep everything on this Mac's own drive.</summary>
    [RelayCommand]
    public Task UseDefaultStorage() => SetHome(StorageLocation.DefaultHome());

    private async Task CheckStorageAsync(string home)
    {
        var problems = await Task.Run(() => StorageLocation.Problems(home));
        if (problems.Count > 0 && home == Home) Message = string.Join("\n", problems);
    }

    /// <summary>Checks a folder (never creating missing parent folders), remembers it and switches to it.</summary>
    public async Task SetHome(string path)
    {
        try
        {
            var home = await Task.Run(() => StorageLocation.EnsureUsable(path));
            var settings = _settings.Load();
            settings.Home = home;
            _settings.Save(settings);
            _service = new BottleService(home, _recipesRoot, new ProcessWineRunner());
            Home = home;
            SelectedBottle = null;
            Refresh();
            NeedsStorageChoice = false;
            Message = $"Gamey will keep everything in {home}";
        }
        catch (BottleException ex) { Message = ex.Message; }
    }

    public void SetRecipes(IEnumerable<RecipeFile> files)
    {
        var keep = SelectedRecipe?.Path;
        Recipes.Clear();
        foreach (var f in files.Where(f => f.IsRecipe)) Recipes.Add(f);
        SelectedRecipe = Recipes.FirstOrDefault(r => r.Path == keep) ?? Recipes.FirstOrDefault();
    }

    [RelayCommand]
    public void Refresh()
    {
        var keep = SelectedBottle?.Slug;
        Bottles.Clear();
        var games = GameDefinition.LoadAll(_recipesRoot).ToDictionary(g => g.Id, StringComparer.OrdinalIgnoreCase);
        var cache = new IconCache(_service.Home);
        foreach (var b in _service.List()) Bottles.Add(ToRow(b, games, cache));
        SelectedBottle = Bottles.FirstOrDefault(b => b.Slug == keep) ?? Bottles.FirstOrDefault();
        ShowDetail();
        _ = Programs.Bind(SelectedBottle is { Status: BottleStatus.Ready } ? SelectedBottle.Slug : null, keepMessage: true);
        Changed?.Invoke();
    }

    partial void OnSelectedBottleChanged(BottleRow? value)
    {
        ConfirmingDelete = false;
        OnPropertyChanged(nameof(HasSelection));
        ShowDetail();
        _ = Programs.Bind(value is { Status: BottleStatus.Ready } ? value.Slug : null);
    }

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(HasSelection));

    partial void OnCommandQOnChanged(bool value) { if (!_readingSwitches) _ = ApplyCommandQ(); }
    partial void OnCommandQNotInGameChanged(bool value) { if (!_readingSwitches && CommandQOn) _ = ApplyCommandQ(); }

    /// <summary>
    /// Saves the ⌘Q switches as this bottle's own command-q feature (kept in bottle.yml, survives refresh and recreate). The
    /// recipe carries the feature switched off; only options change, so no engine is built. Applies from the next start.
    /// </summary>
    private Task ApplyCommandQ() => Run(async () =>
    {
        var slug = Slug();
        var bottle = _service.Get(slug);
        if (bottle.Config.ExtraFeatures.Any(f => f.Name == "command-q")) await _service.RemoveFeatureAsync(slug, "command-q");
        if (!CommandQOn) return "⌘Q no longer quits in this bottle (⌘⌥Q still does). From the next start of a program.";
        List<string> options = CommandQNotInGame ? ["on", "not-in-game"] : ["on"];
        await _service.AddFeatureAsync(slug, "command-q", options);
        return CommandQNotInGame
            ? "⌘Q now quits the launchers in this bottle, but not the game itself. From the next start of a program."
            : "⌘Q now quits the program in front (game or launcher). From the next start of a program.";
    });

    private void ReadSwitches(Bottle? b)
    {
        _readingSwitches = true;
        try
        {
            var use = b?.Config.Settings.Features.FirstOrDefault(f => f.Name == "command-q");
            CommandQAvailable = use is not null;
            CommandQOn = use?.Options.Contains("on") == true;
            CommandQNotInGame = use?.Options.Contains("not-in-game") == true;
        }
        finally { _readingSwitches = false; }
    }
    partial void OnConfirmingDeleteChanged(bool value) => OnPropertyChanged(nameof(DeleteLabel));

    [RelayCommand]
    public Task Create() => Run(async () =>
    {
        if (SelectedRecipe is null) throw new BottleException("Pick a recipe first.");
        var home = _service.Home;
        await Task.Run(() => StorageLocation.EnsureUsable(home));
        var recipeId = Path.GetFileNameWithoutExtension(SelectedRecipe.Path);
        var name = string.IsNullOrWhiteSpace(NewName) ? SelectedRecipe.Title : NewName;
        var b = await _service.CreateAsync(name, recipeId);
        NewName = "";
        Refresh();
        SelectedBottle = Bottles.FirstOrDefault(r => r.Slug == b.Slug);
        return Describe(b);
    });

    [RelayCommand]
    public Task Initialize() => Run(async () => Describe(await _service.InitializeAsync(Slug())));

    /// <summary>Downloads the recipe's installer (checking its hash) and starts it in the bottle: its window opens on the screen.</summary>
    [RelayCommand]
    public Task RunInstaller() => Run(async () =>
    {
        var slug = Slug();
        var last = DateTime.MinValue;
        void Say(string m) => Avalonia.Threading.Dispatcher.UIThread.Post(() => Message = m);
        Message = "Getting the installer…";
        var steps = await Task.Run(() => BottleSetup.RunAsync(_service, slug, Say, (d, done, total) =>
        {
            var now = DateTime.UtcNow;
            if ((now - last).TotalMilliseconds < 200) return;
            last = now;
            Say($"Downloading {d.As}: {done / 1_000_000} MB" + (total is { } t ? $" of {t / 1_000_000} MB" : ""));
        }));
        return steps.Any(s => s.ExitCode is > 0)
            ? "The installer reported a problem. Its log is in the bottle's logs folder; press “Run installer” to try again."
            : "The installer is done. Start the program from the list below.";
    });

    [RelayCommand]
    public Task Recreate() => Run(async () => Describe(await _service.RecreateAsync(Slug())));

    [RelayCommand]
    public Task Delete()
    {
        if (!ConfirmingDelete)
        {
            ConfirmingDelete = true;
            Message = "Click Delete again to permanently remove this bottle, including its mods.";
            return Task.CompletedTask;
        }
        return Run(() =>
        {
            var slug = Slug();
            _service.Delete(slug);
            SelectedBottle = null;
            Refresh();
            return Task.FromResult($"Deleted '{slug}'.");
        });
    }

    [RelayCommand]
    public void OpenFolder()
    {
        if (SelectedBottle is null) return;
        Process.Start(new ProcessStartInfo("open") { ArgumentList = { _service.Get(SelectedBottle.Slug).Layout.Root } });
    }

    private string Slug() => SelectedBottle?.Slug ?? throw new BottleException("Select a bottle first.");

    private async Task Run(Func<Task<string>> action)
    {
        IsBusy = true;
        try
        {
            Message = await action();
            Refresh();
        }
        catch (BottleException ex) { Message = ex.Message; }
        catch (Exception ex) { Message = $"Something went wrong: {ex.Message}"; }
        finally { IsBusy = false; ConfirmingDelete = false; }
    }

    private void ShowDetail()
    {
        if (SelectedBottle is null) { ReadSwitches(null); Detail = Bottles.Count == 0 ? "No bottles yet. Pick a recipe above and press New bottle." : ""; return; }
        try
        {
            var b = _service.Get(SelectedBottle.Slug);
            ReadSwitches(b);
            var text = File.ReadAllText(b.Layout.ConfigFile);
            if (File.Exists(b.Layout.InitLog)) text += "\n# ─── logs/init.log ───\n" + File.ReadAllText(b.Layout.InitLog);
            Detail = text;
        }
        catch (BottleException ex) { Detail = ex.Message; }
    }

    private static string Describe(Bottle b) => b.Status switch
    {
        BottleStatus.Ready => $"'{b.Config.Name}' is ready.",
        BottleStatus.NeedsRuntime => $"'{b.Config.Name}' was created, but it needs Apple's D3DMetal first. Get it with:  gamey runtime get d3dmetal  (or use the Library tab) — then press Initialize.",
        BottleStatus.NeedsEngine => $"'{b.Config.Name}' was created, but its engine ({b.Config.Settings.Engine}) hasn't been built yet. Build it from the Library tab (“Build engine”), or in a terminal with  gamey engine build --bottle {b.Slug}  and then press Initialize.",
        BottleStatus.NeedsWine => $"'{b.Config.Name}' was created, but Wine wasn't found. Install Wine or set GAMEY_WINE (or 'wine: program:' in the recipe), then press Initialize.",
        BottleStatus.Failed => $"Wine setup for '{b.Config.Name}' failed – see the log below.",
        _ => $"'{b.Config.Name}': {b.Status}",
    };

    private BottleRow ToRow(Bottle b, Dictionary<string, GameDefinition> games, IconCache cache)
    {
        IBrush brush = b.Status switch
        {
            BottleStatus.Ready => Brushes.MediumSeaGreen,
            BottleStatus.NeedsWine or BottleStatus.NeedsEngine or BottleStatus.NeedsRuntime => Brushes.Orange,
            BottleStatus.Failed => Brushes.IndianRed,
            _ => Brushes.Gray,
        };
        var s = b.Config.Settings;
        var engine = s.Engine is null ? "" : $"engine {s.Engine} · build {EngineFingerprint.Short(s.EngineFingerprint ?? "????????")}";
        GameDefinition? game = b.Config.Game is { } id && games.TryGetValue(id, out var g) ? g : null;
        var icon = new IconViewModel(game?.Title ?? b.Config.Name, game is null ? KeyHints.Recipe : KeyHints.Game);
        if (game is not null) icon.Load(cache, game.Icon, game.IconSha256, game.FilePath);
        var subtitle = game is null ? $"setup: {b.Config.Recipe}" : $"{game.Title} · setup: {b.Config.Recipe}";
        return new BottleRow(b.Slug, b.Config.Name, b.Config.Recipe, b.Status, brush, engine, icon, subtitle);
    }
}
