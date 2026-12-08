using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gamey.Core.Bottles;
using Gamey.Core.Games;
using Gamey.Core.Icons;
using Gamey.Core.Recipes;

namespace Gamey.App.ViewModels;

public sealed record InstallChoice(string Name, string Description);

/// <summary>One line of "can this Mac build the engine?": a tick, Gamey's own install, or a button for the person.</summary>
public sealed class PrerequisiteItem
{
    public required Gamey.Core.Engines.Prerequisite Prerequisite { get; init; }
    public string Title => Prerequisite.Title;
    public string Detail => Prerequisite.Detail;
    public string Mark => Prerequisite.Ok ? "✓" : Prerequisite.Blocks ? "!" : "↓";
    public IBrush MarkBrush => Prerequisite.Ok ? Brushes.MediumSeaGreen : Prerequisite.Blocks ? Brushes.Orange : Brushes.SteelBlue;
    public bool CanFix => !Prerequisite.Ok && Prerequisite.Fix is Gamey.Core.Engines.PrerequisiteFix.CommandLineTools or Gamey.Core.Engines.PrerequisiteFix.Rosetta;
    public string FixLabel => Prerequisite.Fix == Gamey.Core.Engines.PrerequisiteFix.Rosetta ? "Install Rosetta" : "Install";
}

public sealed class GameCard
{
    public required GameDefinition Game { get; init; }
    public required IconViewModel Icon { get; init; }
    public required string State { get; init; }
    public required IBrush StateBrush { get; init; }
    public string Title => Game.Title;
    public string Description => Game.Description ?? "";
    /// <summary>The work-in-progress warning of this game; empty when it is finished.</summary>
    public string Wip { get; init; } = "";
    public bool IsWip => Wip.Length > 0;
}

/// <summary>The front door for normal users: pick a game, press one button.</summary>
public partial class LibraryViewModel : ViewModelBase
{
    private string _recipesRoot;
    private readonly List<GameCard> _all = new();
    private readonly BottlesViewModel _bottles;

    public ObservableCollection<GameCard> Games { get; } = new();
    /// <summary>What can be started in the selected game's bottle (empty until it is installed and ready).</summary>
    public ProgramsViewModel Programs { get; }
    public ObservableCollection<InstallChoice> Installs { get; } = new();
    /// <summary>What building the selected game's engine needs (shown while its bottle waits for the engine).</summary>
    public ObservableCollection<PrerequisiteItem> Prerequisites { get; } = new();

    [ObservableProperty] public partial GameCard? Selected { get; set; }
    [ObservableProperty] public partial InstallChoice? SelectedInstall { get; set; }
    [ObservableProperty] public partial string Message { get; set; } = "";
    /// <summary>Whether the chosen setup still uses what it was tested with (its lock), in one line; empty without a lock.</summary>
    [ObservableProperty] public partial string TestedNote { get; set; } = "";
    [ObservableProperty] public partial bool ChangedSinceTested { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string Empty { get; set; } = "";
    /// <summary>Filters the games by name, description and where you can get them.</summary>
    [ObservableProperty] public partial string Search { get; set; } = "";
    /// <summary>Where the recipes come from and how fresh they are, in a line.</summary>
    [ObservableProperty] public partial string RecipeStatus { get; set; } = "";
    [ObservableProperty] public partial bool IsUpdating { get; set; }
    /// <summary>Gamey's own copy of the recipes was made: the app switches to it.</summary>
    public event Action<string>? RecipesMoved;
    [ObservableProperty] public partial bool IsBuilding { get; set; }
    [ObservableProperty] public partial double BuildFraction { get; set; }
    [ObservableProperty] public partial string BuildStep { get; set; } = "";
    [ObservableProperty] public partial string BuildLine { get; set; } = "";
    private CancellationTokenSource? _buildCancel;
    /// <summary>The game's shaders are being prepared before it starts (only shown while there is real work: the first start, a game update).</summary>
    [ObservableProperty] public partial bool IsWarming { get; set; }
    [ObservableProperty] public partial double WarmFraction { get; set; }
    [ObservableProperty] public partial string WarmStep { get; set; } = "";
    /// <summary>Reading and planning have no steps to count: the bar moves on its own, with a clock, so nobody thinks it hangs.</summary>
    [ObservableProperty] public partial bool WarmIndeterminate { get; set; }
    [ObservableProperty] public partial string WarmElapsed { get; set; } = "";
    private CancellationTokenSource? _warmCancel;
    private Avalonia.Threading.DispatcherTimer? _warmTimer;
    private DateTime _warmStart;

    public bool ShowsPrerequisites => Prerequisites.Count > 0 && !IsBuilding;

    public bool HasSelection => Selected is not null;
    public bool CanAct => Selected is not null && !IsBusy;
    public bool ChoosesInstall => Installs.Count > 1 && !IsInstalled;
    private bool IsInstalled => Selected is not null && Library.BottlesOf(Selected.Game, _bottles.Service.List()).Any();
    public string ActionLabel => IsBuilding ? "Building…" : IsBusy ? "Working…" : WaitingForRuntime ? "Get D3DMetal" : WaitingForEngine ? "Build engine" : IsReady ? (NeedsInstaller ? "Run installer" : "Play") : IsInstalled ? "Set up again" : "Install";
    private Bottle? EngineWaiter => Selected is null ? null : Library.BottlesOf(Selected.Game, _bottles.Service.List()).FirstOrDefault(b => b.Status == BottleStatus.NeedsEngine);
    private bool WaitingForEngine => EngineWaiter is not null;
    private bool WaitingForRuntime => Selected is not null && Library.BottlesOf(Selected.Game, _bottles.Service.List()).Any(b => b.Status == BottleStatus.NeedsRuntime);
    private Bottle? ReadyBottle => Selected is null ? null : Library.BottlesOf(Selected.Game, _bottles.Service.List()).FirstOrDefault(b => b.Status == BottleStatus.Ready);
    /// <summary>The bottle is set up but the game's own installer hasn't been run in it yet.</summary>
    private bool NeedsInstaller => ReadyBottle is { } b && BottleSetup.NeedsInstaller(b);
    private bool IsReady => Selected is not null && Library.StateOf(Selected.Game, _bottles.Service.List()) == "Ready";

    public LibraryViewModel(string recipesRoot, BottlesViewModel bottles)
    {
        _recipesRoot = recipesRoot;
        _bottles = bottles;
        Programs = new ProgramsViewModel(() => _bottles.Service);
        _bottles.Changed += Reload;
    }

    /// <summary>Re-reads the games and bottle states. Cheap: no network, icons load in the background.</summary>
    public void Reload()
    {
        var keep = Selected?.Game.Id;
        var message = Message;   // choosing the (re-created) card below would clear it
        var bottles = _bottles.Service.List();
        var cache = new IconCache(_bottles.Service.Home);
        _all.Clear();
        foreach (var g in GameDefinition.LoadAll(_recipesRoot))
        {
            var state = Library.StateOf(g, bottles);
            var icon = new IconViewModel(g.Title, KeyHints.Game);
            icon.Load(cache, g.Icon, g.IconSha256, g.FilePath);
            _all.Add(new GameCard { Game = g, Icon = icon, State = state, StateBrush = Brush(state), Wip = g.WipWarning(_recipesRoot) ?? "" });
        }
        Filter();
        ShowRecipeStatus();
        Selected = Games.FirstOrDefault(c => c.Game.Id == keep) ?? Games.FirstOrDefault();
        ShowInstalls();
        ShowPrerequisites();
        Message = message;
        _ = BindPrograms();
    }

    /// <summary>Shows the games that match the search (all of them when it is empty), installed ones first.</summary>
    private void Filter()
    {
        var keep = Selected;
        Games.Clear();
        foreach (var c in _all.Where(c => GameSearch.Matches(c.Game, Search)).OrderBy(c => c.State == "Not installed").ThenBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase))
            Games.Add(c);
        Empty = _all.Count == 0 ? $"No games found yet. Press “Update recipes” to get them (they are files in {System.IO.Path.Combine(_recipesRoot, "games")})."
            : Games.Count == 0 ? $"No game matches “{Search}”." : "";
        if (keep is not null && Games.Contains(keep)) Selected = keep;
    }

    partial void OnSearchChanged(string value)
    {
        Filter();
        Selected ??= Games.FirstOrDefault();
    }

    private void ShowRecipeStatus()
    {
        var where = RecipeLocation.Find();
        RecipeStatus = where.Origin switch
        {
            RecipeOrigin.Managed => "Recipes: Gamey's own copy" + (File.Exists(System.IO.Path.Combine(where.Path, "..", ".git", "FETCH_HEAD"))
                ? $", checked {Ago(File.GetLastWriteTimeUtc(System.IO.Path.Combine(where.Path, "..", ".git", "FETCH_HEAD")))}" : ""),
            RecipeOrigin.Bundled => "Recipes: the ones that came with Gamey",
            RecipeOrigin.Checkout => $"Recipes: your checkout ({where.Path})",
            RecipeOrigin.Environment => $"Recipes: your folder ({where.Path})",
            _ => $"Recipes: {where.Path}",
        };
    }

    private static string Ago(DateTime utc)
    {
        var d = DateTime.UtcNow - utc;
        return d.TotalMinutes < 2 ? "just now" : d.TotalHours < 2 ? $"{(int)d.TotalMinutes} minutes ago" : d.TotalDays < 2 ? $"{(int)d.TotalHours} hours ago" : $"{(int)d.TotalDays} days ago";
    }

    /// <summary>The recipes moved (Gamey's own copy was made): read games from there from now on.</summary>
    public void SetRecipesRoot(string root)
    {
        _recipesRoot = root;
        Reload();
    }

    /// <summary>Gets the latest recipes into Gamey's own copy (the first time it makes that copy). Your edits there are kept.</summary>
    [RelayCommand]
    public async Task UpdateRecipes()
    {
        var where = RecipeLocation.Find();
        if (!where.Updatable)
        {
            Message = $"The recipes in use are your own folder ({where.Path}); Gamey doesn't change it. Update it with git yourself.";
            return;
        }
        IsUpdating = true;
        try
        {
            var settings = new Gamey.Core.Storage.SettingsStore().Load();
            var updater = new RecipeUpdater();
            void Say(string m) => Avalonia.Threading.Dispatcher.UIThread.Post(() => Message = m);
            var result = await Task.Run(() => updater.UpdateAsync(settings.RecipeSource, settings.RecipeBranch, Say));
            var mine = await updater.LocalChangesAsync();
            Message = result.Summary + (mine.Count > 0 ? $" Your own edits were kept: {string.Join(", ", mine.Select(System.IO.Path.GetFileName))}." : "");
            if (RecipeLocation.Find().Path != _recipesRoot) RecipesMoved?.Invoke(RecipeLocation.Find().Path);
            else Reload();
        }
        catch (BottleException ex) { Message = ex.Message; }
        catch (Exception ex) { Message = $"Updating the recipes failed: {ex.Message}"; }
        finally { IsUpdating = false; ShowRecipeStatus(); }
    }

    /// <summary>The programs panel follows the selected game's first ready bottle.</summary>
    private Task BindPrograms()
    {
        var ready = Selected is null ? null : Library.BottlesOf(Selected.Game, _bottles.Service.List()).FirstOrDefault(b => b.Status == BottleStatus.Ready);
        return Programs.Bind(ready?.Slug, keepMessage: true);
    }

    partial void OnSelectedChanged(GameCard? value)
    {
        Message = "";
        ShowInstalls();
        ShowPrerequisites();
        _ = BindPrograms();
    }

    partial void OnIsBusyChanged(bool value) => Notify();
    partial void OnIsBuildingChanged(bool value) => Notify();

    /// <summary>Fills the prerequisite list when the selected game's bottle waits for its engine.</summary>
    private void ShowPrerequisites()
    {
        Prerequisites.Clear();
        if (EngineWaiter is { } waiting)
        {
            try { foreach (var p in Library.EnginePrerequisites(_bottles.Service, waiting)) Prerequisites.Add(new PrerequisiteItem { Prerequisite = p }); }
            catch (Exception ex) { Message = ex.Message; }
        }
        OnPropertyChanged(nameof(ShowsPrerequisites));
    }

    /// <summary>Runs macOS's own installer for something the build needs (Command Line Tools, Rosetta), then checks again.</summary>
    [RelayCommand]
    public async Task Fix(PrerequisiteItem item)
    {
        IsBusy = true;
        try
        {
            void Say(string m) => Avalonia.Threading.Dispatcher.UIThread.Post(() => Message = m);
            var ok = item.Prerequisite.Fix switch
            {
                Gamey.Core.Engines.PrerequisiteFix.CommandLineTools => await Task.Run(() => Gamey.Core.Engines.EngineReadiness.InstallCommandLineToolsAsync(Say)),
                Gamey.Core.Engines.PrerequisiteFix.Rosetta => await Task.Run(() => Gamey.Core.Engines.EngineReadiness.InstallRosettaAsync()),
                _ => false,
            };
            Message = ok ? $"{item.Title}: installed." : $"{item.Title} isn't installed yet. Try again, or install it yourself and press the button once more.";
        }
        catch (Exception ex) { Message = $"{item.Title}: {ex.Message}"; }
        finally
        {
            IsBusy = false;
            ShowPrerequisites();
        }
    }

    [RelayCommand]
    public void CancelBuild() => _buildCancel?.Cancel();

    private void StartWarmClock()
    {
        _warmStart = DateTime.UtcNow;
        WarmElapsed = "0:00";
        _warmTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _warmTimer.Tick += (_, _) => WarmElapsed = (DateTime.UtcNow - _warmStart).ToString(@"m\:ss");
        _warmTimer.Start();
    }

    /// <summary>Stops preparing shaders and starts the game now. What was done is kept; the next start carries on.</summary>
    [RelayCommand]
    public void SkipWarmup() => _warmCancel?.Cancel();

    /// <summary>
    /// Starts the game's own entry. Its shaders are prepared first (a second when nothing changed; minutes the first time,
    /// with a bar and a Skip button). Skipping, or a failed warm-up, never keeps the game from starting.
    /// </summary>
    private async Task<StartResult> StartWithWarmup(BottleService service, string slug)
    {
        _warmCancel = new CancellationTokenSource();
        var progress = new Gamey.Core.Engines.SyncProgress<WarmupProgress>(p => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!p.IsWork && !IsWarming) return;
            if (!IsWarming) StartWarmClock();
            IsWarming = true;
            WarmFraction = p.Fraction;
            WarmIndeterminate = p.Stage is "extract" or "plan" or "helper";
            WarmStep = p.Stage switch
            {
                "extract" => "Reading the game's shaders (once per game version, about 3 minutes)…",
                "plan" => "Working out what the game can draw…",
                "helper" => "Getting ready to compile…",
                _ => $"Compiling the game's shaders so new scenes don't stutter ({p.Detail}). You can skip this; it continues next time.",
            };
        }));
        try
        {
            return await service.StartAsync(slug, options: new RunOptions { WarmupProgress = progress }, ct: _warmCancel.Token);
        }
        catch (OperationCanceledException)
        {
            return await service.StartAsync(slug, options: new RunOptions { SkipWarmup = true });
        }
        finally
        {
            IsWarming = false;
            _warmTimer?.Stop();
            _warmTimer = null;
            _warmCancel.Dispose();
            _warmCancel = null;
        }
    }

    /// <summary>Builds the engine with a progress bar; output lines are shown at most ten times a second.</summary>
    private async Task BuildEngine(Bottle waiting)
    {
        if (Prerequisites.FirstOrDefault(p => p.Prerequisite.Blocks) is { } blocked)
        {
            Message = $"First: {blocked.Title}. {blocked.Detail}";
            return;
        }
        _buildCancel = new CancellationTokenSource();
        IsBuilding = true;
        OnPropertyChanged(nameof(ShowsPrerequisites));
        BuildFraction = 0; BuildStep = "Starting…"; BuildLine = "";
        Message = "Building the Wine engine for this game. The first build takes 20 to 40 minutes; you can stop and continue later.";
        var lastLine = DateTime.MinValue;
        var progress = new Gamey.Core.Engines.SyncProgress<EngineBuildUpdate>(u =>
        {
            var now = DateTime.UtcNow;
            if (u.Line is not null && (now - lastLine).TotalMilliseconds < 100) return;
            lastLine = now;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                BuildFraction = u.Fraction;
                BuildStep = $"Step {Math.Min(u.Done + 1, u.Total)} of {u.Total}: {u.Step}";
                if (u.Line is not null) BuildLine = u.Line.Length > 160 ? u.Line[..160] + "…" : u.Line;
            });
        });
        try
        {
            var done = await Task.Run(() => Library.BuildEngineAsync(_bottles.Service, waiting, progress, _buildCancel.Token));
            Message = DescribeResult(done);
        }
        catch (OperationCanceledException) { Message = "Stopped. What is built so far is kept: press “Build engine” to continue."; }
        finally
        {
            IsBuilding = false;
            _buildCancel.Dispose();
            _buildCancel = null;
        }
    }

    private void ShowInstalls()
    {
        Installs.Clear();
        if (Selected is not null)
            foreach (var i in Selected.Game.Installs) Installs.Add(new InstallChoice(i.Name ?? "", i.Description ?? ""));
        SelectedInstall = Installs.FirstOrDefault();
        Notify();
    }

    partial void OnSelectedInstallChanged(InstallChoice? value) => ShowTested();

    /// <summary>
    /// Shared features and patches can change for another game. The setup's lock says what it was tested with; when something it
    /// uses changed since, the player sees that before pressing Play (the game may still work, it just wasn't tried).
    /// </summary>
    private void ShowTested()
    {
        TestedNote = ""; ChangedSinceTested = false;
        if (Selected is null) return;
        var bottle = Library.BottlesOf(Selected.Game, _bottles.Service.List()).FirstOrDefault();
        var recipe = bottle?.Config.Recipe ?? Selected.Game.Installs.FirstOrDefault(i => i.Name == SelectedInstall?.Name)?.Recipe;
        if (recipe is null || !File.Exists(System.IO.Path.Combine(_recipesRoot, recipe + ".yml"))) return;
        try
        {
            var file = System.IO.Path.Combine(_recipesRoot, recipe + ".yml");
            var r = new RecipeResolver(_recipesRoot).Resolve(File.ReadAllText(file), file);
            if (r.LockTested is null) return;
            ChangedSinceTested = r.ChangedSinceTested;
            TestedNote = r.ChangedSinceTested
                ? $"Shared fixes changed since this setup was tested ({r.LockTested}): {string.Join("; ", r.UntestedChanges.Take(3))}{(r.UntestedChanges.Count > 3 ? $"; and {r.UntestedChanges.Count - 3} more" : "")}. It may work fine, it just wasn't tried yet."
                : $"Tested {r.LockTested} with the fixes it uses now.";
        }
        catch (Exception) { /* the Recipes tab shows what is wrong with the recipe */ }
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CanAct));
        OnPropertyChanged(nameof(ChoosesInstall));
        OnPropertyChanged(nameof(ActionLabel));
        OnPropertyChanged(nameof(ShowsPrerequisites));
    }

    [RelayCommand]
    public async Task Act()
    {
        if (Selected is not { } card) return;
        IsBusy = true;
        try
        {
            var service = _bottles.Service;
            var mine = Library.BottlesOf(card.Game, service.List());
            if (mine.FirstOrDefault(b => b.Status == BottleStatus.NeedsRuntime) is { } waiting)
            {
                void Say(string m) => Avalonia.Threading.Dispatcher.UIThread.Post(() => Message = m);
                var done = await Task.Run(() => Library.GetRuntimesAsync(service, _recipesRoot, waiting, Say));
                Message = DescribeResult(done);
                return;
            }
            if (mine.FirstOrDefault(b => b.Status == BottleStatus.NeedsEngine) is { } needsEngine)
            {
                await BuildEngine(needsEngine);
                return;
            }
            if (mine.FirstOrDefault(b => b.Status == BottleStatus.Ready) is { } ready)
            {
                if (BottleSetup.NeedsInstaller(ready)) { await RunInstaller(service, ready); return; }
                // Play starts the recipe's own entry (for Battle.net: the launcher, with the flags that make it render).
                var r = await StartWithWarmup(service, ready.Slug);
                Message = $"▶ Started {System.IO.Path.GetFileName(r.Program.Replace('\\', '/'))}. If nothing shows up, the program may not be installed yet: see “Programs” below. Log: {r.LogFile}"
                    + (r.Note is null ? "" : $" Shaders: {r.Note}");
                await Programs.Bind(ready.Slug, keepMessage: true);
                return;
            }
            var b = await Task.Run(() => Library.InstallAsync(service, card.Game, SelectedInstall?.Name));
            Message = DescribeResult(b);
        }
        catch (BottleException ex) { Message = ex.Message; }
        catch (Exception ex) { Message = $"Something went wrong: {ex.Message}"; }
        finally
        {
            IsBusy = false;
            _bottles.Refresh();   // raises Changed → Reload
        }
    }

    /// <summary>Downloads the recipe's installer (checking its hash) and starts it inside the bottle. Its window opens on the screen; this returns when it is closed.</summary>
    private async Task RunInstaller(BottleService service, Bottle bottle)
    {
        var last = DateTime.MinValue;
        void Say(string m) => Avalonia.Threading.Dispatcher.UIThread.Post(() => Message = m);
        Message = "Getting the installer…";
        var steps = await Task.Run(() => BottleSetup.RunAsync(service, bottle.Slug, Say, (d, done, total) =>
        {
            var now = DateTime.UtcNow;
            if ((now - last).TotalMilliseconds < 200) return;
            last = now;
            Say($"Downloading {d.As}: {done / 1_000_000} MB" + (total is { } t ? $" of {t / 1_000_000} MB" : ""));
        }));
        Message = steps.Any(s => s.ExitCode is > 0)
            ? "The installer reported a problem. Its log is in the bottle's logs folder; press “Run installer” to try again."
            : "The installer is done. Press Play to start the game's launcher.";
    }

    private static string DescribeResult(Bottle b) => b.Status switch
    {
        BottleStatus.Ready => $"'{b.Config.Name}' is ready.",
        BottleStatus.NeedsRuntime => $"'{b.Config.Name}' needs Apple's D3DMetal. Press “Get D3DMetal”: your browser opens Apple's download page (sign in with your Apple Developer account), and Gamey picks the file up from your Downloads folder.",
        BottleStatus.NeedsEngine => $"'{b.Config.Name}' was created. Its Wine engine still has to be built on this Mac: press “Build engine” (the first build takes 20 to 40 minutes).",
        BottleStatus.NeedsWine => $"'{b.Config.Name}' was created, but Wine wasn't found.",
        BottleStatus.Failed => $"Setting up '{b.Config.Name}' failed. Details are in the Bottles tab.",
        _ => $"'{b.Config.Name}': {b.Status}",
    };

    private static IBrush Brush(string state) => state switch
    {
        "Ready" => Brushes.MediumSeaGreen,
        "Not installed" => Brushes.Gray,
        "Setup failed" => Brushes.IndianRed,
        _ => Brushes.Orange,
    };
}
