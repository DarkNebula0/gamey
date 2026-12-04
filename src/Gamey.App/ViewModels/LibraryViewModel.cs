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

    [ObservableProperty] public partial GameCard? Selected { get; set; }
    [ObservableProperty] public partial InstallChoice? SelectedInstall { get; set; }
    [ObservableProperty] public partial string Message { get; set; } = "";
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string Empty { get; set; } = "";

    public bool HasSelection => Selected is not null;
    public bool CanAct => Selected is not null && !IsBusy;
    public bool ChoosesInstall => Installs.Count > 1 && !IsInstalled;
    private bool IsInstalled => Selected is not null && Library.BottlesOf(Selected.Game, _bottles.Service.List()).Any();
    public string ActionLabel => IsBusy ? "Working…" : WaitingForRuntime ? "Get D3DMetal" : IsReady ? "Play" : IsInstalled ? "Set up again" : "Install";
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
        _ = BindPrograms();
    }

    partial void OnIsBusyChanged(bool value) => Notify();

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
        BottleStatus.NeedsEngine => $"'{b.Config.Name}' was created, but its Wine engine still has to be built (this takes a while). In a terminal:  gamey engine build --recipe {b.Config.Recipe}",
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
