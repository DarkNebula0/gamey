using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gamey.App.Controls;
using Gamey.App.Services;
using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Games;
using Gamey.Core.Recipes;
using Gamey.Core.Storage;

namespace Gamey.App.ViewModels;

public enum SetupStep { Welcome, Storage, Apple, Engine, Steam, Done }

/// <summary>A step of the setup and how much time it takes.</summary>
public sealed record RailStep(string Number, string Name, string Time, bool Done, bool Now) { public string Mark => Done ? "✓" : Number; public bool Later => !Done && !Now; }
/// <summary>One picture of the introduction with its words.</summary>
public sealed record FilmPage(StoryScene Scene, string Title, string Text);
public sealed record Dot(bool On, string Name, ICommand Go);
public sealed record DriveChoice(string Name, string Text, string Path, bool External, bool On, ICommand Pick) { public string Mark => On ? "✓" : ""; }
public sealed record WishRow(GameItem Item, bool On, ICommand Pick) { public string Title => Item.Title; public string Store => "From " + Item.Stores; public string Mark => On ? "✓" : ""; }
public sealed record FirstGame(GameItem Item, ICommand Go) { public string Title => Item.Title; public string Store => "From " + Item.Stores; }

/// <summary>One of the three things that have to come from Apple.</summary>
public sealed record ApplePart(string Name, string Plain, string Text, string Short, string Label, bool Ok, string Waiting, bool Next, string Hint, ICommand Go)
{
    public bool ShowsHint => Next && Hint.Length > 0;
    public bool Waits => !Ok && Waiting.Length > 0;
    public bool ToDo => !Ok && Waiting.Length == 0;
    /// <summary>Apple's page is the one place where somebody can get lost, so it is explained before and during.</summary>
    public bool ShowsHelp => (Waits || Next) && Name == SetupFlowViewModel.ToolkitName && !Ok && Waiting != SetupFlowViewModel.Looking;
}

/// <summary>
/// The guided first start: where games go, Apple's parts, the engine, Steam. Every page looks at what this Mac really has, so
/// going through it again changes nothing that is already there.
/// </summary>
public sealed partial class SetupFlowViewModel(ShellViewModel shell) : ViewModelBase
{
    public const string ToolkitName = "Game Porting Toolkit", Looking = "Looking…";
    /// <summary>The recipe whose engine and Apple files are set up first: Steam's own, which the Steam games share.</summary>
    private const string FirstRecipe = SharedSteam.ManagementRecipe;
    private const string EngineJob = "engine";

    public ShellViewModel Shell => shell;
    public SetupStep Step { get; private set; } = SetupStep.Welcome;
    /// <summary>Opened from the settings only to choose another storage folder.</summary>
    private bool _onlyStorage;
    /// <summary>The introduction is only watched again, from the help page.</summary>
    private bool _replay;
    private string? _picked;

    // ----- what this Mac has (read in the background)
    private bool? _tools, _rosetta, _toolkit, _engine;
    private string _toolkitVersion = "", _toolsWait = "", _rosettaWait = "", _toolkitWait = "";
    private CancellationTokenSource? _toolkitCancel;
    /// <summary>The name of the file the recipes ask for: Apple's page is a list, and only this one fits.</summary>
    private string _toolkitFile = "";
    public string ToolkitHelp => $"{(_toolkitFile.Length > 0 ? $"In the list, download the file {_toolkitFile}." : "Download the Game Porting Toolkit.")} Leave it in your Downloads folder; you don’t have to open it.";
    private string _note = "";
    private string _steamDoing = "";
    private bool _steamOpened;

    /// <summary>Apple's three parts are there. Until they were looked at it says yes, so nobody is sent here without reason.</summary>
    public bool PartsReady => _tools != false && _rosetta != false && _toolkit != false;
    private bool PartsSeen => _tools is not null && _rosetta is not null && _toolkit is not null;

    // ---------------------------------------------------------------- opening it

    /// <summary>From the start: with the introduction on a new Mac, else with the overview of the four steps.</summary>
    public void Begin() { FilmAt = shell.Work.NeedsStorageChoice ? 0 : Film.Count - 1; Open(SetupStep.Welcome); }
    /// <summary>The introduction on its own.</summary>
    public void PlayFilm() { FilmAt = 0; Open(SetupStep.Welcome, replay: true); }
    /// <summary>Goes on where something is still missing.</summary>
    public void Resume() => Open(Missing);
    public void ChangeStorage() { _picked = null; Open(SetupStep.Storage, onlyStorage: true); }
    public void OpenParts() => Open(SetupStep.Apple);
    /// <summary>Steam needs the engine: while that is missing, its step comes first.</summary>
    public void OpenSteam() => Open(_engine == false ? SetupStep.Engine : SetupStep.Steam);

    private void Open(SetupStep step, bool onlyStorage = false, bool replay = false) { (_onlyStorage, _replay) = (onlyStorage, replay); Go(step); }

    /// <summary>The first step that isn't done on this Mac.</summary>
    private SetupStep Missing => shell.Work.NeedsStorageChoice || shell.NoRecipes ? SetupStep.Storage : !PartsReady ? SetupStep.Apple : _engine != true ? SetupStep.Engine
        : !shell.Steam.IsReady && !shell.Work.Memory.NoSteam ? SetupStep.Steam : SetupStep.Done;

    // ---------------------------------------------------------------- the small card in the side bar

    /// <summary>Once a game is ready, or the setup was finished, nobody is reminded of it any more.</summary>
    private bool Finished => shell.Work.Memory.SetUp || shell.All.Any(g => g.Stage == Stage.Ready);
    private bool Known => shell.Work.NeedsStorageChoice || PartsSeen && _engine is not null;
    public bool ShowsCard => shell is { InApp: true, Loaded: true, DriveOff: false } && (EngineWork is not null || Known && !Finished);
    public string CardTitle => Missing == SetupStep.Done ? "Your Mac is ready" : "Getting your Mac ready";
    public string CardText => EngineWork is { } job ? "Building the game engine" + (job.Percent.Length > 0 ? $", {job.Percent}" : "…") : Missing switch
    {
        SetupStep.Storage => "Next: pick a place for your games", SetupStep.Apple => "Next: free parts from Apple", SetupStep.Engine => "Next: build the game engine", SetupStep.Steam => "Next: sign in to Steam",
        _ => "Next: pick your first game",
    };
    public IReadOnlyList<RailStep> CardSteps => RailAt(Missing);

    [RelayCommand]
    private void OpenCard() => Resume();

    private void Go(SetupStep step)
    {
        Step = step;
        _note = "";
        shell.Problem = "";
        shell.InSetup = true;
        if (step == SetupStep.Storage) ReadDrives();
        if (step is SetupStep.Apple or SetupStep.Engine) _ = LookAsync();
        if (step == SetupStep.Engine) _ = StartEngineAsync();
        if (step == SetupStep.Steam) _ = shell.TickAsync();
        if (step == SetupStep.Done) { shell.Work.Memory.SetUp = true; shell.Work.Memory.Save(); }
        shell.ShowAll();
    }

    private void Leave()
    {
        shell.InSetup = false;
        if (_onlyStorage) { shell.Open(Page.Settings); return; }
        if (_replay) { shell.Open(Page.Help); return; }
        shell.OpenLibrary();
        shell.Tour.First();
    }

    /// <summary>Looks which of Apple's parts and which engine are there. Never installs or opens anything.</summary>
    public async Task LookAsync()
    {
        var (root, home) = (shell.Work.RecipesRoot, shell.Work.Home);
        try
        {
            var seen = await Task.Run(() =>
            {
                if (!Directory.Exists(root)) return (Tools: EngineReadiness.SdkInstalled(), Rosetta: EngineReadiness.RosettaInstalled(), Toolkit: (bool?)null, Engine: (bool?)null, Version: "", File: "");   // what is needed stands in the recipes
                var recipe = new RecipeResolver(root).ResolveSetup(FirstRecipe);
                var runtimes = recipe?.Runtimes ?? [];
                var away = shell.Work.IsDriveMissing();
                return (Tools: EngineReadiness.SdkInstalled(), Rosetta: EngineReadiness.RosettaInstalled(),
                    Toolkit: away ? (bool?)null : new RuntimeFetcher(home, root).Missing(runtimes).Count == 0,
                    Engine: away || recipe?.EngineDefinition is null ? (bool?)null : new EngineBuilder(home).Status(recipe).Built,
                    Version: runtimes.FirstOrDefault(r => r.Name == "d3dmetal")?.Version ?? "",
                    File: new RuntimeFetcher(home, root).FileName(runtimes.FirstOrDefault(r => r.Name == "d3dmetal")) ?? "");
            });
            (_tools, _rosetta, _toolkit, _engine, _toolkitVersion, _toolkitFile) = (seen.Tools, seen.Rosetta, seen.Toolkit, seen.Engine, seen.Version, seen.File);
        }
        catch (Exception ex) { shell.Problem = $"Gamey couldn't look at what this Mac has: {ex.Message}"; }
        shell.ShowAll();
    }

    // ---------------------------------------------------------------- the frame around every page

    public bool AtWelcome => Step == SetupStep.Welcome;
    public bool AtStorage => Step == SetupStep.Storage;
    public bool AtApple => Step == SetupStep.Apple;
    public bool AtEngine => Step == SetupStep.Engine;
    public bool AtSteam => Step == SetupStep.Steam;
    public bool AtDone => Step == SetupStep.Done;

    public bool AtStep => !AtWelcome;
    public bool ShowsRail => !AtWelcome && !_onlyStorage;
    public IReadOnlyList<RailStep> Rail => RailAt(Step);
    private IReadOnlyList<RailStep> RailAt(SetupStep now) => new[]
        {
            (SetupStep.Storage, "A place for your games", "1 minute"), (SetupStep.Apple, "Free parts from Apple", "10 to 20 minutes"),
            (SetupStep.Engine, "The game engine", "20 to 40 minutes, by itself"), (SetupStep.Steam, "Steam", "A few minutes"),
        }.Select((r, i) => new RailStep($"{i + 1}", r.Item2, r.Item3, r.Item1 != now && IsDone(r.Item1), r.Item1 == now)).ToList();
    /// <summary>What the tick says: it is there on this Mac, not only that somebody was on its page.</summary>
    private bool IsDone(SetupStep step) => step switch
    {
        SetupStep.Storage => !shell.Work.NeedsStorageChoice && !shell.NoRecipes, SetupStep.Apple => PartsSeen && PartsReady, SetupStep.Engine => EngineReady, SetupStep.Steam => shell.Steam.IsReady, _ => false,
    };

    // ----- the introduction
    private static readonly IReadOnlyList<FilmPage> Film =
    [
        new(StoryScene.Welcome, "Play Windows games on your Mac", "Bring the games you own. Gamey makes them run right here, and takes care of the complicated part for you."),
        new(StoryScene.Boxes, "Every game gets a box of its own", "It’s a small Windows just for that game. If one ever breaks, you set it up fresh with a button, and all the others keep working."),
        new(StoryScene.Button, "One button, all the way", "Install, download, play: the big button always shows what comes next, and Gamey does the work in between."),
        new(StoryScene.Path, "First, let’s get your Mac ready", "Four steps, and you only do them once. The longest one runs by itself while you do something else."),
    ];
    public int FilmAt { get; private set; }
    private bool LastFilm => FilmAt == Film.Count - 1;
    public FilmPage FilmPage => Film[FilmAt];
    public IReadOnlyList<Dot> FilmDots => Film.Select((p, i) => new Dot(i == FilmAt, $"Picture {i + 1} of {Film.Count}: {p.Title}", new RelayCommand(() => ShowFilm(i)))).ToList();
    public bool FilmShowsSteps => LastFilm;
    /// <summary>The way out for somebody who only wants to have a look.</summary>
    public bool CanLookAround => AtWelcome && LastFilm && !_replay;
    private void ShowFilm(int page) { FilmAt = Math.Clamp(page, 0, Film.Count - 1); shell.ShowAll(); }

    [RelayCommand]
    private void LookAround() => Leave();

    // ----- the picture next to the steps
    public StoryScene Scene => Step switch { SetupStep.Apple => StoryScene.Parts, SetupStep.Engine => StoryScene.Engine, SetupStep.Steam => StoryScene.Steam, SetupStep.Done => StoryScene.Party, _ => StoryScene.Storage };
    public double SceneAmount => Step switch
    {
        SetupStep.Apple => (_tools == true ? 1 : 0) + (_rosetta == true ? 2 : 0) + (_toolkit == true ? 4 : 0),
        SetupStep.Engine => EngineFraction,
        SetupStep.Steam => shell.Steam.IsReady ? 1 : 0,
        _ => _picked is { } p && Workspace.DriveOf(p) is not null ? 1 : 0,
    };

    private bool EngineReady => _engine == true;
    private Job? EngineWork => shell.Queue.Find(EngineJob);
    private bool SteamInstalled => shell.Loaded && !shell.DriveOff && !SharedSteam.NeedsInstall(shell.Work.Home);

    public string Title => Step switch
    {
        SetupStep.Storage => "Where should your games go?",
        SetupStep.Apple => PartsSeen && PartsReady ? "All three parts are here" : "Three free parts from Apple",
        SetupStep.Engine => EngineReady ? "Your game engine is ready" : EngineWork is null ? "The game engine" : "Gamey is building your game engine",
        SetupStep.Steam => shell.Steam.IsReady ? "You’re signed in to Steam" : _steamOpened ? "Now sign in to Steam" : "Set up Steam once",
        SetupStep.Done => "You’re ready to play",
        _ => FilmPage.Title,
    };
    public string Text => Step switch
    {
        SetupStep.Storage => _onlyStorage ? "Gamey shows the games in the folder you choose here. Games in the old folder stay there and are back when you choose it again."
            : "Games need a lot of room. Arknights: Endfield alone takes about 130 GB, and Gamey itself needs more than 10 GB.",
        SetupStep.Apple => PartsSeen && PartsReady ? "That was the fiddly part. From here on, Gamey does most of the work." : "Only Apple may hand these out, so your Mac gets them from there. Go from top to bottom; the highlighted button is always the next one.",
        SetupStep.Engine => EngineReady ? "It lets Windows games run on your Mac, and you never have to think about it again." : "It lets Windows games run on your Mac. The first time takes 20 to 40 minutes, and you don’t have to wait here: look around, use your Mac, or quit and go on later.",
        SetupStep.Steam => "Every Steam game uses this one Steam, so you sign in once and download each game once.",
        SetupStep.Done => "Pick your first game. Gamey prepares it, then you download it in its own store with your account.",
        _ => FilmPage.Text,
    };
    public string BackLabel => Step switch { SetupStep.Welcome => FilmAt > 0 ? "Back" : _replay ? "Close" : "Skip", SetupStep.Steam when !shell.Steam.IsReady => "I don’t use Steam", _ => "Back" };
    public string NextLabel => Step switch
    {
        SetupStep.Welcome => !LastFilm ? "Next" : _replay ? "Done" : "Let’s start",
        SetupStep.Storage when _onlyStorage => "Use this",
        SetupStep.Engine when !EngineReady => EngineWork is null ? "Build it" : "Look around meanwhile",
        SetupStep.Steam => shell.Steam.IsReady ? "Continue" : _steamDoing.Length > 0 ? "One moment…" : _steamOpened ? "Open Steam again" : SteamInstalled ? "Open Steam" : "Install Steam",
        SetupStep.Done => "See all games",
        _ => "Continue",
    };
    public bool CanNext => Step switch
    {
        SetupStep.Storage => _drives.Count > 0 && !_saving,
        SetupStep.Apple => PartsSeen && PartsReady,
        SetupStep.Engine => EngineReady || EngineWork is not null || _engine is not null,
        SetupStep.Steam => _steamDoing.Length == 0 && !shell.DriveOff,
        _ => true,
    };
    public string Note => _note.Length > 0 ? _note : Step switch
    {
        SetupStep.Steam => _steamDoing.Length > 0 ? _steamDoing : !shell.Steam.IsReady && _steamOpened ? "Steam is open in its own window. Gamey notices when you’re signed in." : "",
        _ => "",
    };

    [RelayCommand]
    private void Back()
    {
        switch (Step)
        {
            case SetupStep.Welcome: if (FilmAt > 0) ShowFilm(FilmAt - 1); else if (_replay) Leave(); else ShowFilm(Film.Count - 1); break;
            case SetupStep.Storage: if (_onlyStorage) Leave(); else Go(SetupStep.Welcome); break;
            case SetupStep.Apple: Go(SetupStep.Storage); break;
            case SetupStep.Engine: Go(SetupStep.Apple); break;
            case SetupStep.Steam when shell.Steam.IsReady: Go(SetupStep.Engine); break;
            case SetupStep.Steam: shell.Work.Memory.NoSteam = true; Go(SetupStep.Done); break;
            default: Go(SetupStep.Engine); break;
        }
    }

    [RelayCommand]
    private async Task Next()
    {
        switch (Step)
        {
            case SetupStep.Welcome: if (!LastFilm) ShowFilm(FilmAt + 1); else if (_replay) Leave(); else Go(SetupStep.Storage); break;
            case SetupStep.Storage: await SaveStorageAsync(); break;
            case SetupStep.Apple: Go(SetupStep.Engine); break;
            case SetupStep.Engine: if (EngineReady) Go(WantsSteam ? SetupStep.Steam : SetupStep.Done); else if (EngineWork is not null) Leave(); else await StartEngineAsync(); break;
            case SetupStep.Steam: if (shell.Steam.IsReady) Go(SetupStep.Done); else await SetUpSteamAsync(); break;
            default: Leave(); break;
        }
    }

    /// <summary>Called whenever something changed anywhere.</summary>
    public void Update()
    {
        if (shell.Steam.IsReady) _steamOpened = false;
        BuildLists();
        OnPropertyChanged(string.Empty);
    }

    // ---------------------------------------------------------------- 1 storage

    private List<(string Name, string Path, long? Free, bool External)> _drives = [];
    private bool _saving;
    public IReadOnlyList<DriveChoice> Drives { get; private set; } = [];

    private async void ReadDrives()
    {
        var home = shell.Work.Home;
        _drives = await Task.Run(() =>
        {
            var list = new List<(string, string, long?, bool)> { ("This Mac", StorageLocation.DefaultHome(), StorageLocation.FreeBytes(StorageLocation.DefaultHome()), false) };
            foreach (var drive in StorageLocation.ExternalDrives())
            {
                var name = Path.GetFileName(drive);
                var folder = Workspace.DriveOf(home) == name ? home : Path.Combine(drive, "Gamey");
                if (StorageLocation.Problems(folder).Count == 0) list.Add(($"External drive “{name}”", folder, StorageLocation.FreeBytes(drive), true));
            }
            return list;
        });
        if (!shell.Work.NeedsStorageChoice && _drives.All(d => d.Path != home)) AddFolder(home, shell.Work.DriveName is not null && shell.DriveOff ? null : StorageLocation.FreeBytes(home));
        _picked ??= shell.Work.NeedsStorageChoice ? Suggest([.. _drives.Select(d => (d.Path, d.Free))]) : home;
        shell.ShowAll();
    }

    /// <summary>This Mac while a big game fits well; else the place with the most room.</summary>
    public static string Suggest(IReadOnlyList<(string Path, long? Free)> places) =>
        places[0].Free >= 200_000_000_000 ? places[0].Path : places.MaxBy(p => p.Free ?? 0).Path;

    private void AddFolder(string path, long? free) =>
        _drives.Add((Workspace.DriveOf(path) is { } d ? $"External drive “{d}”" : Path.GetFileName(path.TrimEnd('/')), path, free, Workspace.DriveOf(path) is not null));

    /// <summary>A folder chosen in the dialog. On a first start it gets a "Gamey" folder inside, so a whole drive isn't filled with bottles.</summary>
    public void UseFolder(string path)
    {
        if (!Directory.Exists(Path.Combine(path, "bottles")) && Path.GetFileName(path.TrimEnd('/')) != "Gamey") path = Path.Combine(path, "Gamey");
        if (_drives.All(d => d.Path != path)) AddFolder(path, StorageLocation.FreeBytes(path));
        _picked = path;
        shell.ShowAll();
    }

    private async Task SaveStorageAsync()
    {
        if (_picked is not { } path) return;
        (_saving, _note) = (true, "Checking the folder…");
        shell.ShowAll();
        var ok = path == shell.Work.Home && !shell.Work.NeedsStorageChoice || await shell.TryAsync(() => shell.Work.SetHomeAsync(path));
        (_saving, _note) = (false, "");
        if (!ok) { shell.ShowAll(); return; }
        if (_onlyStorage) { Leave(); return; }
        if (!await HasRecipesAsync()) return;
        Go(SetupStep.Apple);
    }

    /// <summary>What comes next is written in the recipes. On a new Mac they may still be on their way, or there is no internet.</summary>
    private async Task<bool> HasRecipesAsync()
    {
        if (!shell.NoRecipes) return true;
        (_saving, _note) = (true, "Getting the list of games…");
        shell.ShowAll();
        var there = await shell.Updates.GetFirstAsync();
        (_saving, _note) = (false, "");
        shell.Problem = there ? "" : shell.Updates.FirstText;
        shell.ShowAll();
        return there;
    }

    // ---------------------------------------------------------------- 2 Apple's parts

    public IReadOnlyList<ApplePart> Parts { get; private set; } = [];

    private async Task InstallTools()
    {
        _toolsWait = "Press Install in the macOS window";
        shell.ShowAll();
        await shell.TryAsync(async () => { if (!await Task.Run(() => EngineReadiness.InstallCommandLineToolsAsync())) throw new BottleException("The Command Line Tools aren’t installed yet. Try again."); });
        _toolsWait = "";
        await LookAsync();
        await shell.Updates.GetHistoryAsync();   // git came with them
    }

    private async Task InstallRosetta()
    {
        _rosettaWait = "Installing…";
        shell.ShowAll();
        await shell.TryAsync(async () => { if (!await Task.Run(() => EngineReadiness.InstallRosettaAsync())) throw new BottleException("Rosetta isn’t installed yet. Try again and enter your Mac password when macOS asks."); });
        _rosettaWait = "";
        await LookAsync();
    }

    /// <summary>Opens Apple's page and waits for the file in the Downloads folder; Gamey never sees the Apple account.</summary>
    private Task GetToolkit() => WithToolkit("Waiting for the download", async ct =>
    {
        var (root, home) = (shell.Work.RecipesRoot, shell.Work.Home);
        var fetcher = new RuntimeFetcher(home, root);
        foreach (var r in fetcher.Missing(new RecipeResolver(root).ResolveSetup(FirstRecipe)?.Runtimes ?? []))
            await fetcher.GetAsync(r.Name, r.Version, null, ct);
    });

    /// <summary>The file the user picked instead of waiting for it.</summary>
    public Task UseToolkitFile(string path)
    {
        _toolkitCancel?.Cancel();
        return WithToolkit("Reading the file…", ct => new RuntimeImporter(shell.Work.Home, shell.Work.RecipesRoot).ImportAsync("d3dmetal", _toolkitVersion, path, ct));
    }

    private async Task WithToolkit(string waiting, Func<CancellationToken, Task> work)
    {
        var cancel = _toolkitCancel = new CancellationTokenSource();
        _toolkitWait = waiting;
        shell.ShowAll();
        await shell.TryAsync(() => Task.Run(() => work(cancel.Token), cancel.Token));
        if (_toolkitCancel != cancel) return;   // replaced by a file the user chose
        (_toolkitCancel, _toolkitWait) = (null, "");
        await LookAsync();
    }

    [RelayCommand]
    private async Task OpenPageAgain()
    {
        _toolkitCancel?.Cancel();
        await GetToolkit();
    }

    // ---------------------------------------------------------------- 3 the engine

    public double EngineFraction => EngineReady ? 1 : EngineWork?.Fraction ?? 0;
    public bool EngineUncounted => !EngineReady && EngineWork is { Uncounted: true };
    public string EnginePercent => EngineReady ? "100%" : EngineWork?.Percent ?? "";
    public string EngineStep => EngineReady ? "" : Format.Step(EngineWork?.Step ?? "", shell.Work.Memory.Details);
    public bool ShowsEngineBar => EngineReady || EngineWork is not null;
    [ObservableProperty] public partial string Find { get; set; } = "";
    partial void OnFindChanged(string value) => Update();
    public string FindHint => $"Search {Format.Games(shell.All.Count)}";
    public IReadOnlyList<WishRow> Wishes { get; private set; } = [];
    private List<string> Wished => shell.Work.Memory.Wishes;
    private bool WantsSteam => Wished.Count == 0 || shell.All.Where(g => Wished.Contains(g.Id)).Any(g => g.Setups.Any(s => s.Steam));

    private async Task StartEngineAsync()
    {
        if (EngineWork is not null) return;
        await LookAsync();
        if (_engine != false || EngineWork is not null) return;
        var (root, home) = (shell.Work.RecipesRoot, shell.Work.Home);
        ResolveResult? recipe = null;
        var ok = await shell.TryAsync(() => Task.Run(() =>
        {
            recipe = new RecipeResolver(root).ResolveSetup(FirstRecipe) ?? throw new BottleException("The recipes are incomplete: there is no recipe for Steam.");
            if (new EngineReadiness(home).Check(recipe.EngineDefinition!).FirstOrDefault(p => p.Blocks) is { } missing) throw new BottleException($"{missing.Title}: {missing.Detail}");
        }));
        if (!ok) return;
        var job = shell.Queue.Add(new Job(EngineJob, "The game engine", (j, ct) => { j.Report("Getting ready"); return Library.BuildEngineAsync(home, recipe!, ShellViewModel.EngineProgress(j), ct); }));
        job.PropertyChanged += (_, _) => { if (AtEngine || shell.InApp) OnPropertyChanged(string.Empty); };
        shell.Queue.Ended += Ended;
        async void Ended(Job j, Exception? e, bool stopped)
        {
            if (j != job) return;
            shell.Queue.Ended -= Ended;
            await LookAsync();
            if (e is null && !stopped && shell.InApp) shell.Say("The game engine is ready. The card at the left has the next step.");
        }
    }

    [RelayCommand]
    private void StopEngine() => shell.Queue.Stop(EngineJob);
    public bool CanStopEngine => EngineWork is not null;

    // ---------------------------------------------------------------- 4 Steam

    public IReadOnlyList<StepRow> SteamSteps { get; private set; } = [];

    private async Task SetUpSteamAsync()
    {
        await LookAsync();
        if (_engine == false) { Go(SetupStep.Engine); return; }   // builds it, with its progress
        _steamDoing = "Getting Steam ready…";
        shell.ShowAll();
        var ok = await shell.TryAsync(() => shell.Steam.OpenAsync([], t => Avalonia.Threading.Dispatcher.UIThread.Post(() => { _steamDoing = t; Update(); })));
        (_steamDoing, _steamOpened) = ("", ok);
        await shell.RefreshAsync();
    }

    // ---------------------------------------------------------------- 5 the first game

    public IReadOnlyList<FirstGame> FirstGames { get; private set; } = [];

    private void BuildLists()
    {
        var most = _drives.Count > 1 ? _drives.MaxBy(d => d.Free ?? 0).Path : null;
        Drives = _drives.Select(d => new DriveChoice(d.Name, (d.Free is { } n ? Format.Size(n) + (d.Path == most ? " free, the most room." : " free.") : "Not connected right now.") + (d.External ? " Keep it plugged in while you play." : ""), d.Path, d.External, d.Path == _picked,
            new RelayCommand(() => { _picked = d.Path; shell.ShowAll(); }))).ToList();

        var parts = new List<(string Name, string Plain, string Text, string Short, string Label, bool Ok, string Wait, string Hint, Func<Task> Go)>
        {
            ("Command Line Tools", "Tools to build the engine", "Apple calls them Command Line Tools. About 1 GB.", "Builds the game engine", "Install", _tools == true, _toolsWait, "A small macOS window opens. Press Install there, agree, and let it finish.", InstallTools),
            ("Rosetta", "Help for programs made for Intel", "Apple calls it Rosetta. It takes about a minute.", "Runs programs made for Intel", "Install", _rosetta == true, _rosettaWait, "macOS asks for the password you unlock your Mac with.", InstallRosetta),
            (ToolkitName, "Graphics for Windows games", "Apple calls it the Game Porting Toolkit.", $"D3DMetal {_toolkitVersion}".Trim(), "Open Apple’s page", _toolkit == true, _toolkitWait, "", GetToolkit),
        };
        var next = parts.FindIndex(p => !p.Ok && p.Wait.Length == 0);
        Parts = parts.Select((p, i) => new ApplePart(p.Name, p.Plain, p.Text, p.Short, p.Label, p.Ok, PartsSeen || p.Ok || p.Wait.Length > 0 ? p.Wait : Looking, i == next, p.Hint, new AsyncRelayCommand(p.Go))).ToList();

        var find = Find.Trim();
        Wishes = shell.All.Where(g => GameSearch.Matches(g.Game, find)).OrderByDescending(g => find.Length == 0 && Wished.Contains(g.Id)).Take(6).Select(g => new WishRow(g, Wished.Contains(g.Id), new RelayCommand(() =>
        {
            if (!Wished.Remove(g.Id)) Wished.Add(g.Id);
            shell.Work.Memory.Save();
            shell.ShowAll();
        }))).ToList();

        var ready = shell.Steam.IsReady;
        var installed = ready || SteamInstalled;
        SteamSteps =
        [
            new("1", "Gamey installs Steam", installed ? "Straight from Valve." : "Straight from Valve. Its installer opens in a window: click through it.", installed ? StepState.Done : StepState.Now),
            new("2", "You sign in", "In Steam’s own window, with your normal Steam account. New to Steam? You can make an account there too.", ready ? StepState.Done : installed ? StepState.Now : StepState.Next),
            new("3", "Every game knows you", "Gamey uses this sign-in for all your Steam games.", ready ? StepState.Done : StepState.Next),
        ];

        var first = shell.All.Where(g => Wished.Contains(g.Id) && !g.InLibrary).ToList();
        if (first.Count == 0) first = shell.All.Where(g => !g.InLibrary).OrderBy(g => g.Wip.Length > 0).Take(3).ToList();
        FirstGames = first.Select(g => new FirstGame(g, new RelayCommand(() => shell.Install(g, 0)))).ToList();
    }
}
