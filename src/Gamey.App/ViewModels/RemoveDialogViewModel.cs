using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gamey.Core.Bottles;

namespace Gamey.App.ViewModels;

/// <summary>A bottle in the remove question; only shown to choose from when the game has several.</summary>
public sealed partial class RemoveBottle(GameItem game, SetupState setup, Bottle bottle, bool on) : ObservableObject
{
    public GameItem Game { get; } = game;
    public SetupState Setup { get; } = setup;
    public Bottle Bottle { get; } = bottle;
    public string Name { get; } = $"{bottle.Slug} ({setup.Store})";
    [ObservableProperty] public partial bool On { get; set; } = on;
}

/// <summary>"Remove this game?": says exactly what is lost before anything is deleted.</summary>
public sealed partial class RemoveDialogViewModel : ViewModelBase
{
    private readonly ShellViewModel _shell;
    private readonly IReadOnlyList<GameItem> _games;

    public IReadOnlyList<IconViewModel> Icons => _games.Take(6).Select(g => g.Icon).ToList();
    public string More => _games.Count > 6 ? $"+{_games.Count - 6}" : "";
    public string Title => _games.Count == 1 ? $"Remove {_games[0].Title}?" : $"Remove {Format.Games(_games.Count)}?";
    /// <summary>Every bottle of the games. With one bottle per game all go; a game with several starts with only the one in use ticked.</summary>
    public IReadOnlyList<RemoveBottle> Bottles { get; }
    public bool Chooses { get; }
    private List<RemoveBottle> Going => Bottles.Where(b => b.On).ToList();

    public string Text
    {
        get
        {
            if (Going.Count > 0 && Going.All(b => b.Setup.Mac))
                return $"This deletes only Gamey’s settings for {(Going.Count == 1 ? "it" : "them")}. The {(Going.Count == 1 ? "app and its saved games stay" : "apps and their saved games stay")} on this Mac; to delete {(Going.Count == 1 ? "it" : "them")} too, use the Applications folder.";
            var one = Going.Count == 1;
            var what = Chooses ? "Pick the bottles to delete, with everything in them." : one ? "This deletes its bottle and everything in it." : "This deletes their bottles and everything in them.";
            return $"{what} Saved games that aren’t in the cloud are lost. You can install {(_games.Count == 1 ? "it" : "them")} again any time.";
        }
    }

    /// <summary>Steam downloads no remaining bottle uses.</summary>
    private List<SteamApp> Downloads => Bottles.GroupBy(b => b.Setup.SteamApp?.AppId).Where(g => g.Key is not null && g.All(b => b.On)).Select(g => g.First().Setup.SteamApp!).ToList();
    public bool HasDownloads => Downloads.Count > 0;
    public string DownloadText => $"Also delete the {(Downloads.Count == 1 ? "download" : $"{Downloads.Count} downloads")} in Steam, {Format.Size(Downloads.Sum(d => d.SizeOnDisk))}";
    [ObservableProperty] public partial bool Purge { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanRemove), nameof(Yes))] public partial bool Busy { get; private set; }
    public bool CanRemove => !Busy && Going.Count > 0;
    public string Yes => Busy ? "Removing…" : "Remove";
    public string Keep => _games.Count == 1 ? "Keep it" : "Keep them";

    public RemoveDialogViewModel(ShellViewModel shell, IReadOnlyList<GameItem> games)
    {
        _shell = shell;
        _games = games;
        Bottles = games.SelectMany(g => g.Setups.SelectMany(s => s.Bottles.Select(b => new RemoveBottle(g, s, b, g.Bottles.Count() == 1 || b.Slug == g.Main?.Slug)))).ToList();
        Chooses = games.Any(g => g.Bottles.Count() > 1);
        foreach (var b in Bottles) b.PropertyChanged += (_, _) => OnPropertyChanged(string.Empty);
    }

    [RelayCommand]
    private void Close() { if (!Busy) _shell.Removing = null; }

    [RelayCommand]
    private async Task Remove()
    {
        if (!CanRemove) return;
        Busy = true;
        var (going, downloads) = (Going, Purge ? Downloads : []);
        var service = _shell.Work.Service;
        var removed = new List<string>();
        long freed = 0;
        var ok = await _shell.TryAsync(() => Task.Run(async () =>
        {
            foreach (var b in going)
            {
                if (_shell.Running.Contains(b.Bottle.Slug)) await service.StopAsync(b.Bottle.Slug);
                service.Delete(b.Bottle.Slug);
                removed.Add(b.Game.Title);
                if (!b.Setup.Steam) freed += _shell.Work.Memory.Sizes.GetValueOrDefault(b.Bottle.Slug);
            }
            if (downloads.Count > 0 && SharedSteam.ManagementHolds(service.Home)) await service.StopAsync(SharedSteam.ManagementBottle);   // Steam would write its list back
            foreach (var d in downloads) if (SteamApps.DeleteDownload(service.Home, d.AppId)) freed += d.SizeOnDisk;
        }));
        foreach (var b in going) _shell.Work.Memory.Forget(b.Bottle.Slug);
        _shell.Removing = null;
        _shell.Games.Selecting = false;
        await _shell.RefreshAsync();
        var gone = _games.Where(g => !_shell.All.Any(x => x.Id == g.Id && _shell.IsInLibrary(x))).ToList();
        foreach (var g in gone) _shell.Work.Memory.Recent.Remove(g.Id);
        _shell.Work.Memory.Save();
        if (gone.Count > 0 && _shell.Page == Page.Library) _shell.Open(Page.Games);
        if (ok) _shell.Say((gone.Count == 0 ? $"{Format.And(going.Select(b => b.Bottle.Slug).ToList())} deleted." : gone.Count == 1 ? $"{gone[0].Title} is removed." : $"{Format.Games(gone.Count)} are removed.") + (freed > 0 ? $" {Format.Size(freed)} is free again." : ""));
    }
}
