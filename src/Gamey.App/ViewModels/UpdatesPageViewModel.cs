using System.Windows.Input;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gamey.App.Controls;
using Gamey.Core.Bottles;
using Gamey.Core.Recipes;

namespace Gamey.App.ViewModels;

public sealed record NewerGame(GameItem Item, string Text, ICommand Go);

/// <summary>
/// Updates of the recipes. Gamey itself has no place to get new versions from yet, so its row only says which one this is.
/// </summary>
public sealed partial class UpdatesPageViewModel(ShellViewModel shell) : ViewModelBase
{
    private enum Step { Current, Checking, Found, Updating, Failed, OwnFolder }

    public ShellViewModel Shell => shell;
    private RecipeRoot Find() => shell.Work.FindRecipes();
    private Step _step = Step.Current;
    private string _error = "";
    private RecipeNews? _news;
    private string _commit = "";
    private DateTime? Checked => shell.Work.Memory.RecipesChecked;

    /// <summary>Counts up when the recipes changed, so lists made from them are read again.</summary>
    public int Generation { get; private set; }

    public static string AppVersion => typeof(UpdatesPageViewModel).Assembly.GetName().Version?.ToString(3) ?? "?";

    public (string, IBrush) Note => _step switch
    {
        Step.Found => ("New", Ink.New), Step.Updating => ("…", Ink.Wait), Step.Failed => ("Stopped", Ink.Wait),
        _ => (NewerGames.Count > 0 ? NewerGames.Count.ToString() : "", Ink.Quiet),
    };

    public string State => _step switch
    {
        Step.Checking => "Looking for updates…", Step.Found => "New recipes are here", Step.Updating => "Updating…", Step.Failed => "The update stopped",
        Step.OwnFolder => "You use your own recipes",
        _ => Checked is null ? "Not checked yet" : "The recipes are up to date",
    };
    public IBrush Tone => _step switch { Step.Current when Checked is not null => Ink.Good, Step.Found => Ink.New, Step.Updating or Step.Failed => Ink.Wait, _ => Ink.Quiet };
    public string Text => _step switch
    {
        Step.Checking => "This takes a moment.",
        Step.Found => (_news!.From.Length == 0 ? "Gamey gets its own copy, which it can keep up to date. " : "") + "Your games and saves stay as they are.",
        Step.Updating => "You can keep playing meanwhile.",
        Step.Failed => _error + (NoRecipes ? "" : " Everything keeps working as before."),
        Step.OwnFolder => $"They are in {shell.Work.RecipesRoot}. Gamey never changes that folder; update it yourself with git.",
        _ => Checked is { } t ? $"Checked {Format.Ago(t)}." : "",
    };
    public string Action => _step switch { Step.Checking => "Checking…", Step.Found => "Update now", Step.Updating => "Updating…", Step.Failed => "Try again", Step.OwnFolder => "", _ => "Check now" };
    public bool HasAction => Action.Length > 0;
    public bool CanAct => _step is not (Step.Checking or Step.Updating);
    public bool IsMain => _step is Step.Found or Step.Failed;
    public bool ShowsBar => _step == Step.Updating;

    public string RecipesText => "They tell Gamey how to set up each game." + (_step == Step.Found && NewFor().Count > 0 ? $" New for {Format.And(NewFor())}." : "")
        + (_step != Step.OwnFolder && shell.Work.Settings.Load().RecipeSource is { Length: > 0 } s && !RecipeUpdater.IsOwn(s) ? $" From {ShortSource(s)}." : "");
    public string RecipesVersion => _step == Step.Found ? (_news!.From.Length > 0 ? _news.From + " → " : "") + _news.To : _commit;
    public string RecipesState => _step switch { Step.Found => "New", Step.Updating => "Getting them…", Step.Failed => "Not finished", Step.OwnFolder => "Your own", Step.Current when Checked is not null => "Up to date", _ => "" };
    public string GameyText => "The app itself. It can’t update itself yet, so a new version is a new download.";
    public string GameyVersion => AppVersion;

    public bool CanUpdate => _step != Step.OwnFolder;
    public bool Auto
    {
        get => shell.Work.Settings.Load().AutoUpdate != false;
        set
        {
            var s = shell.Work.Settings.Load();
            if ((s.AutoUpdate != false) == value) return;
            s.AutoUpdate = value;
            shell.Work.Settings.Save(s);
            if (value && _step == Step.Found) _ = UpdateRecipes();
        }
    }

    public IReadOnlyList<NewerGame> NewerGames { get; private set; } = [];
    public bool HasNewer => NewerGames.Count > 0;
    public string NewerTitle => NewerGames.Count == 1 ? "1 game has a newer recipe" : $"{NewerGames.Count} games have a newer recipe";

    /// <summary>The games whose own files the update touches (a shared fix can reach others too; they show up after the update).</summary>
    private List<string> NewFor()
    {
        var names = _news!.Files.Select(f => Path.GetFileNameWithoutExtension(f)).ToHashSet();
        return shell.All.Where(g => names.Contains(g.Id) || g.Setups.Any(s => names.Contains(s.Recipe))).Select(g => g.Title).Take(4).ToList();
    }

    public void Update()
    {
        NewerGames = shell.DriveOff ? [] : shell.All.Where(g => g.Main is { NewerRecipe: true, Stage: Stage.Ready }).Select(g => new NewerGame(g,
            g.Main!.Bottle!.Config.RecipeCommit is { } c ? $"Now on the tested version {c}" : "Set up before the recipe changed",
            new RelayCommand(() => shell.OpenGame(g, versions: true)))).ToList();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>At the start: says where the recipes come from, and updates them when the user wants that to happen by itself.</summary>
    public async Task StartAsync()
    {
        Settle();
        await ReadCommitAsync();
        shell.ShowAll();
        await GetHistoryAsync();
        if (!Auto || _step != Step.Current) return;
        await Check(quiet: true);
        if (_step == Step.Found) await UpdateRecipes(quiet: true);
    }

    // ---------------------------------------------------------------- the first copy: Gamey comes without recipes

    /// <summary>There are no recipes on this Mac yet.</summary>
    public bool NoRecipes => Find().Missing;
    public string FirstTitle => _step == Step.Failed ? "The list of games isn’t here yet" : "Getting the list of games…";
    public string FirstText => _step == Step.Failed ? _error : "Gamey downloads what it knows about each game. This takes a moment.";
    public bool FirstFailed => _step == Step.Failed;

    /// <summary>Fetches the recipes when this Mac has none. True when they are there afterwards.</summary>
    public async Task<bool> GetFirstAsync()
    {
        if (NoRecipes) await (_first ??= Get());
        return !NoRecipes;

        async Task Get() { try { await UpdateRecipes(first: true); } finally { _first = null; } }
    }
    private Task? _first;

    [RelayCommand] private Task TryFirstAgain() => GetFirstAsync();

    /// <summary>A copy made before this Mac had git becomes a clone, which knows the tested versions. Without internet that waits.</summary>
    public async Task GetHistoryAsync()
    {
        if (_step != Step.Current || !Find().Updatable || !await Task.Run(() => shell.Work.MakeUpdater().WantsClone)) return;
        await UpdateRecipes(quiet: true);
    }

    private async Task ReadCommitAsync()
    {
        var root = shell.Work.RecipesRoot;
        var head = await Task.Run(() => new RecipeHistory().HeadAsync(root));
        _commit = head is { } h ? h.Commit + (h.Edited ? " + edits" : "") : _step != Step.OwnFolder && shell.Work.MakeUpdater().CopyCommit is { } c ? c : "";
    }

    private void Settle()
    {
        if (_step is Step.Failed && NoRecipes) return;
        _step = Find().Updatable ? Step.Current : Step.OwnFolder;
    }

    public bool OwnFolder => _step == Step.OwnFolder;

    /// <summary>
    /// Takes the recipes from another repository (null: Gamey's own). It is only saved once they are here, so a wrong
    /// address changes nothing. Returns what went wrong, or null.
    /// </summary>
    public async Task<string?> UseSourceAsync(string? source, string? branch)
    {
        if (!CanAct) return "Gamey is getting recipes right now. Try again in a moment.";
        var (before, error) = (_step, _error);
        _step = Step.Updating;
        shell.ShowAll();
        try
        {
            var result = await TakeAsync(source, branch, save: true);
            shell.Say($"Gamey now uses {(source is null ? "its own recipes" : "the recipes from " + ShortSource(source))}." + (result.KeptAside is { } old ? $" The old ones with your edits are in {old}." : ""));
            return null;
        }
        catch (Exception ex)
        {
            (_step, _error) = (before, error);
            shell.ShowAll();
            return ex is BottleException ? ex.Message : $"Something went wrong: {ex.Message}";
        }
    }

    /// <summary>An address the way people say it: "github.com/me/gamey".</summary>
    public static string ShortSource(string? source) => RecipeUpdater.Normalize(source) is var s && s.StartsWith("https://", StringComparison.Ordinal) ? s[8..] : s;

    /// <summary>Gets the recipes and shows them everywhere.</summary>
    private async Task<RecipeUpdate> TakeAsync(string? source, string? branch, bool save = false)
    {
        var result = await Task.Run(() => shell.Work.MakeUpdater().UpdateAsync(source, branch));
        if (save)
        {
            var s = shell.Work.Settings.Load();
            (s.RecipeSource, s.RecipeBranch) = (source, branch);
            shell.Work.Settings.Save(s);
        }
        _news = null;
        Generation++;
        _step = Step.Current;
        shell.Work.SetRecipesRoot(Find().Path);
        await ReadCommitAsync();
        await shell.RefreshAsync();
        shell.Work.Memory.RecipesChecked = DateTime.UtcNow;
        shell.Work.Memory.Save();
        await shell.Setup.LookAsync();   // these recipes may need other parts or another engine
        return result;
    }

    [RelayCommand]
    private Task Act()
    {
        switch (_step)
        {
            case Step.Found: return UpdateRecipes();
            default: return Check();
        }
    }

    /// <param name="quiet">Nobody asked for it: without internet everything stays as it was.</param>
    private async Task Check(bool quiet = false)
    {
        _step = Step.Checking;
        shell.ShowAll();
        try
        {
            var s = shell.Work.Settings.Load();
            _news = await Task.Run(() => shell.Work.MakeUpdater().CheckAsync(s.RecipeSource, s.RecipeBranch));
            shell.Work.Memory.RecipesChecked = DateTime.UtcNow;
            shell.Work.Memory.Save();
            _step = _news is null ? Step.Current : Step.Found;
        }
        catch (Exception) when (quiet) { _step = Step.Current; }
        catch (Exception ex) { (_step, _error) = (Step.Failed, ex.Message); }
        shell.ShowAll();
    }

    /// <param name="first">There were no recipes before.</param>
    /// <param name="quiet">Nobody asked for it, so nobody is told when it doesn't work.</param>
    private async Task UpdateRecipes(bool first = false, bool quiet = false)
    {
        _step = Step.Updating;
        shell.ShowAll();
        try
        {
            var s = shell.Work.Settings.Load();
            var result = await TakeAsync(s.RecipeSource, s.RecipeBranch);
            var own = await Task.Run(() => shell.Work.MakeUpdater().LocalChangesAsync());
            if (!first && !quiet || result.KeptAside is not null) shell.Say(result.Summary + (own.Count > 0 ? " Your own edits were kept." : ""));
        }
        catch (Exception) when (quiet) { _step = Step.Current; shell.ShowAll(); }
        catch (Exception ex) { (_step, _error) = (Step.Failed, ex is BottleException ? ex.Message : $"Something went wrong: {ex.Message}"); shell.ShowAll(); }
    }
}
