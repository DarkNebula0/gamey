using System.Windows.Input;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gamey.App.Controls;
using Gamey.Core.Bottles;
using Gamey.Core.Recipes;

namespace Gamey.App.ViewModels;

public sealed record SteamGame(IconViewModel Icon, string Name, string Text, string Size, string Label, bool Known, bool Enabled, ICommand Open, ICommand Go, ICommand Remove);

/// <summary>The one Steam all games share: open or close it, and see what it has downloaded.</summary>
public sealed partial class SteamPageViewModel(ShellViewModel shell) : ViewModelBase
{
    public ShellViewModel Shell => shell;
    private const int Few = 9;
    /// <summary>Steam's own package of Windows files, not a game.</summary>
    private const string Redistributables = "228980";
    private bool _all;
    [ObservableProperty] public partial string Doing { get; private set; } = "";

    /// <summary>Steam is installed and somebody has signed in. Read with everything else.</summary>
    public bool IsReady { get; set; }
    public bool IsOpen => shell.Running.Contains(SharedSteam.ManagementBottle);
    /// <summary>The game whose bottle runs Steam right now.</summary>
    private (GameItem Game, SetupState Setup)? User => shell.All.SelectMany(g => g.Setups.Where(s => s.Steam && shell.IsRunning(s)).Select(s => ((GameItem, SetupState)?)(g, s))).FirstOrDefault();

    public string State => shell.DriveOff ? "Drive not connected" : Doing.Length > 0 ? Doing : !IsReady ? "Not set up yet" : User is { } u ? $"{u.Game.Title} is using it right now" : IsOpen ? "Signed in, open" : "Signed in";
    public IBrush Tone => IsReady && !shell.DriveOff && Doing.Length == 0 ? Ink.Good : Ink.Wait;
    public string Action => !IsReady ? "Set up Steam" : User is not null ? "Stop the game" : IsOpen ? "Close Steam" : "Open Steam";
    public bool CanAct => !shell.DriveOff && Doing.Length == 0 && shell.Loaded;
    public bool ShowsGames => IsReady && !shell.DriveOff;
    public IReadOnlyList<SteamGame> Games { get; private set; } = [];
    public string Total { get; private set; } = "";
    public string More { get; private set; } = "";
    public bool HasMore => More.Length > 0;
    public bool None => Games.Count == 0;

    private IReadOnlyList<SteamApp> _apps = [];
    private object? _appsOf;

    public void Update()
    {
        if (!ReferenceEquals(_appsOf, shell.All)) { _appsOf = shell.All; _apps = shell.DriveOff ? [] : SteamApps.Installed(shell.Work.Home).Where(a => a.Installed && a.AppId != Redistributables).OrderByDescending(a => a.SizeOnDisk).ToList(); }
        Games = (_all ? _apps : _apps.Take(Few)).Select(a =>
        {
            var hit = shell.All.SelectMany(g => g.Setups.Select((s, n) => (Game: g, Setup: s, Index: n))).FirstOrDefault(x => x.Setup.SteamAppId == a.AppId);
            if (hit.Game is not { } g)
                return new SteamGame(new IconViewModel(a.Name, KeyHints.Game), a.Name, "Gamey has no recipe for it yet", Format.Size(a.SizeOnDisk), "", false, false, new RelayCommand(() => { }), new RelayCommand(() => { }), new RelayCommand(() => { }));
            var running = shell.IsRunning(hit.Setup);
            var ready = hit.Setup.Stage == Stage.Ready;
            return new SteamGame(g.Icon, g.Title, "", Format.Size(a.SizeOnDisk), running ? "Stop" : ready ? "Play" : "Set up", true, shell.JobOf(hit.Setup) is null,
                new RelayCommand(() => shell.OpenGame(g, hit.Index)),
                new AsyncRelayCommand(async () =>
                {
                    if (!running && !ready) { shell.Install(g, hit.Index); return; }
                    shell.OpenGame(g, hit.Index);   // its page shows how the start goes
                    await (running ? shell.Game.StopAsync(g, hit.Setup) : shell.Game.PlayAsync(g, hit.Setup));
                }),
                new RelayCommand(() => shell.AskRemove([g])));
        }).ToList();
        Total = _apps.Count == 0 ? "" : $"{Format.Games(_apps.Count)}, {Format.Size(_apps.Sum(a => a.SizeOnDisk))}";
        More = _apps.Count <= Few ? "" : _all ? "Show fewer" : $"Show all {Format.Games(_apps.Count)}";
        OnPropertyChanged(string.Empty);
    }

    [RelayCommand]
    private void FlipMore() { _all = !_all; Update(); }

    [RelayCommand]
    private async Task Act()
    {
        if (!IsReady) { shell.Setup.OpenSteam(); return; }
        var user = User;
        Doing = user is not null || IsOpen ? "Closing…" : "Opening…";
        shell.ShowAll();
        await shell.TryAsync(async () =>
        {
            if (user?.Setup.Slug is { } game) await Task.Run(() => shell.Work.Service.StopAsync(game));
            else if (IsOpen) await Task.Run(() => shell.Work.Service.StopAsync(SharedSteam.ManagementBottle));
            else await OpenAsync([]);
        });
        Doing = "";
        await shell.RefreshAsync();
    }

    /// <summary>Opens Steam in its own bottle, which is made on first use; installs Steam there first when it is missing.</summary>
    public async Task OpenAsync(IReadOnlyList<string> arguments, Action<string>? say = null)
    {
        var service = shell.Work.Service;
        await Task.Run(async () =>
        {
            if (SharedSteam.Holder(service.Home) is { } h && !SharedSteam.IsManagement(h.Bottle)) throw new BottleException("Steam is in use by a game that is still running. Quit the game first.");
            var bottle = await SharedSteam.EnsureManagementAsync(service, null, say);
            if (SharedSteam.NeedsInstall(service.Home))
            {
                var steps = await BottleSetup.RunAsync(service, bottle.Slug, null, GamePageViewModel.Throttle(t => say?.Invoke(t)));
                if (steps.FirstOrDefault(s => s.ExitCode is > 0) is { } bad) throw new BottleException($"Steam’s installer reported a problem. Try again. Details: {bad.LogFile}");
                if (SharedSteam.NeedsInstall(service.Home)) throw new BottleException("Steam isn’t installed yet: its installer was closed early. Try again and click through it.");
            }
            await service.StartAsync(bottle.Slug, SharedSteam.SteamExe, arguments, new RunOptions { SkipWarmup = true });
        });
    }
}
