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
}

/// <summary>The front door for normal users: pick a game, press one button.</summary>
public partial class LibraryViewModel : ViewModelBase
{
    private readonly string _recipesRoot;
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
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string Empty { get; set; } = "";
    [ObservableProperty] public partial bool IsBuilding { get; set; }
    [ObservableProperty] public partial double BuildFraction { get; set; }
    [ObservableProperty] public partial string BuildStep { get; set; } = "";
    [ObservableProperty] public partial string BuildLine { get; set; } = "";
    private CancellationTokenSource? _buildCancel;

    public bool ShowsPrerequisites => Prerequisites.Count > 0 && !IsBuilding;

    public bool HasSelection => Selected is not null;
    public bool CanAct => Selected is not null && !IsBusy;
    public bool ChoosesInstall => Installs.Count > 1 && !IsInstalled;
    private bool IsInstalled => Selected is not null && Library.BottlesOf(Selected.Game, _bottles.Service.List()).Any();
    public string ActionLabel => IsBuilding ? "Building…" : IsBusy ? "Working…" : WaitingForRuntime ? "Get D3DMetal" : WaitingForEngine ? "Build engine" : IsReady ? "Play" : IsInstalled ? "Set up again" : "Install";
    private Bottle? EngineWaiter => Selected is null ? null : Library.BottlesOf(Selected.Game, _bottles.Service.List()).FirstOrDefault(b => b.Status == BottleStatus.NeedsEngine);
    private bool WaitingForEngine => EngineWaiter is not null;
    private bool WaitingForRuntime => Selected is not null && Library.BottlesOf(Selected.Game, _bottles.Service.List()).Any(b => b.Status == BottleStatus.NeedsRuntime);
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
        Games.Clear();
        foreach (var g in GameDefinition.LoadAll(_recipesRoot))
        {
            var state = Library.StateOf(g, bottles);
            var icon = new IconViewModel(g.Title, KeyHints.Game);
            icon.Load(cache, g.Icon, g.IconSha256, g.FilePath);
            Games.Add(new GameCard { Game = g, Icon = icon, State = state, StateBrush = Brush(state) });
        }
        Empty = Games.Count == 0 ? $"No games found. Games are files in {System.IO.Path.Combine(_recipesRoot, "games")}." : "";
        Selected = Games.FirstOrDefault(c => c.Game.Id == keep) ?? Games.FirstOrDefault();
        ShowInstalls();
        ShowPrerequisites();
        Message = message;
        _ = BindPrograms();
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
                // Play starts the recipe's own entry (for Battle.net: the launcher, with the flags that make it render).
                var r = await service.StartAsync(ready.Slug);
                Message = $"▶ Started {System.IO.Path.GetFileName(r.Program.Replace('\\', '/'))}. If nothing shows up, the program may not be installed yet: see “Programs” below. Log: {r.LogFile}";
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
