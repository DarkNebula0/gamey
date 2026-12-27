using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Games;
using Gamey.Core.Recipes;
using Gamey.Core.Storage;
using Gamey.Core.Util;

const string Usage = """
    Gamey – Wine bottles built from recipes

    Games
      gamey games                                     the games in your library and whether they are installed
      gamey steam [--json]                            the one shared Steam and the games it has downloaded
      gamey steam open [--bottle <b>]                 open Steam itself (store, downloads, settings) in its own 'steam' bottle (made on first use)
      gamey steam stop                                close the management Steam (a game's Steam closes it by itself)
      gamey install <game> [--via <install>]          make a bottle for a game (e.g. --via Steam); the first install is the default

    Where things live
      gamey home show                                 where Gamey keeps bottles, engines and downloads
      gamey home set <folder>                         choose it (e.g. /Volumes/MyDrive/Gamey); checks the drive first
      gamey test list                                 the measurements Gamey can run (recipes/tests)
      gamey test run <test> --bottle <name> [--runs N]   run it in a bottle and show how the arms compare (or, for a check test like "metal", the checklist with evidence)
      gamey run [--env NAME=value] [--debug tag,…] [--try feature:option,…] <bottle> <program.exe> [args]   run a Windows program in a ready bottle
      gamey start <bottle> [program.exe] [--args "…"] [--debug tag,…] [--try feature:option,…] [--no-warmup]   start a program in the background (default: the recipe's own)
                                                  --debug: debug tags for this run only;  --try: a feature option for this run only (-feature:option switches one off)
      gamey programs <bottle>                                     what can be started in a bottle (recipe entry, pinned, installed)
      gamey pin <bottle> <number|name> [--name "…"]               keep a program as a start entry;  gamey unpin <bottle> <name>
      gamey stop <bottle>                                         close everything running in a bottle (and its stray Wine processes)
      gamey stop --all                                            close every running bottle, then sweep stray Wine processes
      gamey ps [--kill] [--dry-run] [--json]                      list Wine processes by bottle; --kill closes the stray ones
      gamey warmup ensure|status|purge <bottle>                    prepare the game's shaders now, show where it stands, or start over (start does it automatically)
      gamey warmup extract <bottle> --data <VFS folder> --game <name> [--blocks a,b]   read the game's shaders into the bottle (once per game version)
      gamey warmup plan <bottle> [--assets <folder>] [--tiers learned,common] [--layouts N]   build the shader warm-up plan
      gamey warmup run <bottle> --program <game.exe> [--jobs N]   compile the plan before the game starts
      gamey gpu-capture <bottle> [--in 20] [--ms 150] [--name black]   record a GPU frame capture (.gputrace for Xcode) of the running game (needs --debug gpu-capture)
      gamey gpu-log [--last 30m] [--raw] [--bottle <name>]        what Apple's D3DMetal reported per game process: failed shaders, unsupported calls (--raw: every distinct message in full; --bottle: also what the pipeline shim logged)

    Recipes
      gamey recipe inspect <recipe> [--fits]          the engine, features, patches and settings a recipe adds up to;
                                                      --fits lists every feature and whether it fits this game (what to reuse)
      gamey recipe lock <setup> [--note "…"]          after play-testing: record what the setup was tested with (recipes/locks/)
      gamey recipe outdated <setup>                   locked / wanted / latest version of every feature
      gamey recipe bump <setup> [<feature>[@<ver>]] [--latest]   move the lock to newer versions (untested until you lock it again)
      gamey recipe impact [<feature>] [--md]          which setups an update of each feature would reach
      gamey recipe status [--md|--json]               which setups are play-tested as they are now, which changed since (and what)
      gamey recipe update                             get the latest recipes into Gamey's own copy (your edits there are kept)
      gamey recipe source [<git url>] [--branch b]    where updates come from, and which recipes are in use
      gamey recipe fetch <recipe>                     download the files its setup needs (e.g. the Battle.net installer), checked by sha256

    Engines (the Wine a recipe needs, built from source plus the patches of its features)
      gamey engine doctor <engine>                    check the tools the build needs
      gamey engine prepare <engine>                   install the missing build tools (bison, mingw…) into Gamey's own toolchains folder
      gamey engine fetch <engine>                     download the source (prints its sha256 to pin)
      gamey engine build --recipe <recipe> | --bottle <bottle> [--jobs N] [--clean] [--force] [--from <step>] [--no-ccache]
                                                      build the recipe's engine; stops and resumes where it left off
      gamey engine status --recipe <recipe>           built? how far did the last build get?
      gamey engine clean <engine>                     delete that engine's work and library folders (not the finished engine)
      gamey patch check --recipe <recipe>             does every patch of this recipe apply, in order?
      gamey patch workspace --recipe <recipe> --out <folder>
                                                      the source + one git commit per patch, for editing
      gamey patch export <patch> --workspace <folder> write your edited commit back as the patch file
      gamey patch edit <patch> [--json]               the Wine source with this patch applied (and the ones it comes after), for editing
      gamey patch save <patch>                        the edits made there become the patch again (diff and sha256 in its YAML)

    Runtimes you bring yourself
      gamey runtime get <runtime> [--version <v>]     opens the download link in your browser (e.g. Apple's D3DMetal), waits for the file, checks and imports it
      gamey runtime import <runtime> <.dmg|folder> [--version <v>]   e.g. Apple's Game Porting Toolkit for d3dmetal

    Bottles
      gamey bottle create <name> --recipe <recipe> [--verify]   make a bottle and set up Wine; --verify then runs the check tests its features come with
      gamey bottle verify <name>                      run the check tests of the bottle's features (e.g. is Metal really usable?)
      gamey bottle list | show <name> | init <name> | setup <name> | recreate <name> | delete <name> [--yes]
      gamey bottle refresh <name>                     take recipe changes into the bottle; keeps the installed programs (recreate wipes them)
      gamey bottle feature add <name> <feature> [--option x]   switch a feature on for this one bottle (other bottles of the recipe stay as they are)
      gamey bottle feature remove <name> <feature>             switch it off again
      gamey bottle debug on|off <name> <tag>…                  debug tags (logging / switches for comparing) for this bottle; any game
      gamey debug list [<bottle>]                              every debug tag; with a bottle: which are on

    Editor
      gamey lsp                                       the language server the VS Code extension talks to (stdin/stdout)
      gamey schema export                             the recipe protocol's keys, values and help texts as JSON
      --json on  games, bottle list, programs <bottle>, debug list [<bottle>], home show, recipe status   the same lists as JSON (for the VS Code side bar)

    Settings through the environment: GAMEY_HOME, GAMEY_RECIPES, GAMEY_WINE (a Wine program to use)
    """;

try { return await Run(args); }
catch (BottleException ex) { Console.Error.WriteLine(ex.Message); return 1; }
catch (DownloadException ex) { Console.Error.WriteLine(ex.Message); return 1; }
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"Gamey couldn't read or write a file: {ex.Message}"); return 1; }

static async Task<int> Run(string[] args)
{
    if (args.Length == 0 || args[0] is "-h" or "--help" or "help") { Console.WriteLine(Usage); return 0; }

    var store = new SettingsStore();
    var recipes = FindRecipes();
    string Home() => StorageLocation.EnsureUsable(StorageLocation.Resolve(store));
    string Opt(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : throw new BottleException($"Missing {name} <value>.\n\n{Usage}"); }
    string? OptOrNull(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
    string Pos(int i, string what) => args.Length > i && !args[i].StartsWith("--") ? args[i] : throw new BottleException($"Missing {what}.\n\n{Usage}");

    switch (args[0])
    {
        case "home": return Home_(args, store);
        case "lsp": return await Lsp_(store);
        case "schema" when args.Length > 1 && args[1] == "export": return SchemaExport_();
        case "recipe" when args.Length > 1 && args[1] == "inspect": return Inspect(Pos(2, "recipe name"), recipes, Home, args.Contains("--fits"));
        case "recipe" when args.Length > 1 && args[1] == "lock": return Lock_(Pos(2, "setup name"), OptOrNull("--note"), recipes);
        case "recipe" when args.Length > 1 && args[1] == "outdated": return Outdated_(Pos(2, "setup name"), recipes);
        case "recipe" when args.Length > 1 && args[1] == "bump": return Bump_(Pos(2, "setup name"), args.Skip(3).FirstOrDefault(a => !a.StartsWith("--")), args.Contains("--latest"), recipes);
        case "recipe" when args.Length > 1 && args[1] == "status": return Status_(args.Contains("--md"), args.Contains("--json"), recipes);
        case "recipe" when args.Length > 1 && args[1] == "impact": return Impact_(args.Skip(2).FirstOrDefault(a => !a.StartsWith("--")), args.Contains("--md"), recipes);
        case "recipe" when args.Length > 1 && args[1] == "update": return await RecipeUpdate_();
        case "recipe" when args.Length > 1 && args[1] == "source": return RecipeSource_(args.Length > 2 && !args[2].StartsWith("--") ? args[2] : null, OptOrNull("--branch"));
        case "recipe" when args.Length > 1 && args[1] == "fetch": return await Fetch_(Pos(2, "recipe name"), recipes, Home);
        case "engine" when args.Length > 1 && args[1] is "build" or "status": return await EngineBuild_(args[1], recipes, Home, Opt, OptOrNull, args);
        case "engine" when args.Length > 1: return await Engine_(args[1], Pos(2, "engine name"), recipes, Home);
        case "patch" when args.Length > 1: return await Patch_(args[1], args, recipes, Home, Opt, OptOrNull);
        case "runtime" when args.Length > 1 && args[1] == "get": return await RuntimeGet_(Pos(2, "runtime name"), OptOrNull("--version"), recipes, Home);
        case "runtime" when args.Length > 1 && args[1] == "import": return await Import_(Pos(2, "runtime name"), Pos(3, "disk image or folder"), OptOrNull("--version"), recipes, Home);
        case "test" when args.Length > 1: return await Test_(args, recipes, Home);
        case "games": return Games_(recipes, Home, args.Contains("--json"));
        case "steam" when args.Length > 1 && args[1] == "stop": return await SteamStop_(recipes, Home);
        case "steam" when args.Length > 1 && args[1] == "open": return await SteamOpen_(OptOrNull("--bottle"), recipes, Home);
        case "steam": return Steam_(recipes, Home, args.Contains("--json"));
        case "install": return await Install_(Pos(1, "game name"), OptOrNull("--via"), recipes, Home);
        case "run": return await RunProgram_(args, recipes, Home);
        case "start": return await Start_(Pos(1, "bottle name"), args.Length > 2 && !args[2].StartsWith("--") ? args[2] : null, OptOrNull("--args"), OptOrNull("--wine-debug"), args.Select((a, i) => a == "--env" && i + 1 < args.Length ? args[i + 1] : null).OfType<string>().ToList(), DebugTags(OptOrNull("--debug")), DebugTags(OptOrNull("--try")), args.Contains("--no-warmup"), recipes, Home);
        case "debug" when args.Length > 1 && args[1] == "list": return DebugList_(args.Length > 2 && !args[2].StartsWith("--") ? args[2] : null, recipes, Home, args.Contains("--json"));
        case "programs": return Programs_(Pos(1, "bottle name"), recipes, Home, args.Contains("--json"));
        case "pin": return Pin_(Pos(1, "bottle name"), Pos(2, "program number or name"), OptOrNull("--name"), recipes, Home);
        case "unpin": return Unpin_(Pos(1, "bottle name"), Pos(2, "pinned program name"), recipes, Home);
        case "gpu-log": return await GpuLog_(OptOrNull("--last") ?? "30m", args.Contains("--raw"), OptOrNull("--bottle"), recipes, Home);
        case "warmup" when args.Length > 1: return await WarmupCommands.Run(args, recipes, Home, ConsoleCancel.Token);
        case "ps": return await Ps_(args.Contains("--kill"), args.Contains("--dry-run"), args.Contains("--json"), recipes, Home);
        case "stop" when args.Contains("--all"): return await StopAll_(recipes, Home);
        case "stop": return await Stop_(Pos(1, "bottle name"), recipes, Home);
        case "gpu-capture": return await GpuCapture_(Pos(1, "bottle name"), int.TryParse(OptOrNull("--in"), out var secs) ? secs : 0, int.TryParse(OptOrNull("--ms"), out var ms) ? ms : 150, OptOrNull("--name"), recipes, Home);
        case "bottle" when args.Length > 1: return await Bottle_(args, recipes, Home, Opt, Pos);
        default: Console.WriteLine(Usage); return 2;
    }
}

// ------------------------------------------------------------------ games

/// <summary>`gamey steam`: the one shared Steam, and the games it has downloaded (used by every Steam bottle).</summary>
static int Steam_(string recipesRoot, Func<string> home, bool json)
{
    var h = home();
    var info = StatusJson.SharedSteamInfo(h, recipesRoot, GameDefinition.LoadAll(recipesRoot), new BottleService(h, recipesRoot, new ProcessWineRunner()).List());
    if (json) { Console.WriteLine(StatusJson.Write(info)); return 0; }
    Console.WriteLine($"Shared Steam: {info["folder"]}  ({((bool)info["installed"]! ? "installed" : "not installed yet: the first Steam bottle installs it")})");
    foreach (var a in info["apps"]!.AsArray())
    {
        var games = string.Join(", ", a!["games"]!.AsArray().Select(x => (string?)x));
        Console.WriteLine($"  {(bool)a["installed"]! switch { true => "✔", false => "…" }} {(string?)a["appid"],-9} {(string?)a["name"],-36} {(long)a["size"]! / 1_000_000_000.0,6:0.0} GB{(games.Length > 0 ? "   ← " + games : "")}");
    }
    return 0;
}

/// <summary>`gamey steam open [--bottle b]`: Steam itself, without a game (store, downloads, settings, log in). Without --bottle it opens in the management bottle 'steam', made on first use.</summary>
static async Task<int> SteamOpen_(string? bottle, string recipesRoot, Func<string> home)
{
    var h = home();
    var service = new BottleService(h, recipesRoot, new ProcessWineRunner());
    Bottle b;
    if (bottle is null)
    {
        if (!service.List().Any(x => SharedSteam.IsManagement(x.Slug)))
        {
            Console.WriteLine("Making the bottle for Steam itself ('steam')…");
            var created = await service.CreateAsync("Steam", SharedSteam.ManagementRecipe, ConsoleCancel.Token);
            if (created.Status != BottleStatus.Ready) throw new BottleException($"The Steam bottle is {created.Status}, not ready. See:  gamey bottle show {created.Slug}");
        }
        b = service.Get(SharedSteam.ManagementBottle);
    }
    else b = SharedSteam.BottleToOpen(h, service.List(), bottle)!;
    if (SharedSteam.NeedsInstall(h))
    {
        Console.WriteLine("Installing Steam (shared by all Steam games)…");
        var steps = await BottleSetup.RunAsync(service, b.Slug, Console.WriteLine, (s, d, t) => Progress(d, t), ct: ConsoleCancel.Token);
        Console.Error.WriteLine();
        if (steps.Any(x => x.ExitCode is > 0)) throw new BottleException("The Steam installer failed. Logs: " + b.Layout.Logs);
    }
    var already = SharedSteam.Holder(h) is { } holder && holder.Bottle == b.Slug;
    var r = await service.StartAsync(b.Slug, SharedSteam.SteamExe, [], new RunOptions { SkipWarmup = true }, ConsoleCancel.Token);
    Console.WriteLine(already ? $"▶ Steam is already running in {b.Slug}; brought it to the front." : $"▶ Opened Steam in {b.Slug} (process {r.Pid})");
    Console.WriteLine("  close it again with:  gamey steam stop");
    return 0;
}

/// <summary>`gamey steam stop`: closes the management bottle's Steam. A game's Steam is stopped with `gamey stop &lt;bottle&gt;`.</summary>
static async Task<int> SteamStop_(string recipesRoot, Func<string> home)
{
    var h = home();
    var service = new BottleService(h, recipesRoot, new ProcessWineRunner());
    if (!service.List().Any(x => SharedSteam.IsManagement(x.Slug))) { Console.WriteLine("There is no Steam bottle yet; nothing to close."); return 0; }
    await service.StopAsync(SharedSteam.ManagementBottle, ConsoleCancel.Token);
    Console.WriteLine("■ Closed the Steam bottle.");
    if (SharedSteam.Holder(h) is { } other) Console.WriteLine($"  Steam still runs in '{other.Bottle}' (a game); close it with:  gamey stop {other.Bottle}");
    return 0;
}

static int Games_(string recipesRoot, Func<string> home, bool json)
{
    var games = GameDefinition.LoadAll(recipesRoot);
    // The games come from the recipes; only which are installed needs the storage folder. Without it (drive not
    // connected) they are still listed, none installed.
    string? where = null;
    string? problem = null;
    try { where = home(); }
    catch (BottleException ex) { problem = ex.Message; }
    var bottles = where is null ? [] : new BottleService(where, recipesRoot, new ProcessWineRunner()).List();
    if (json)
    {
        Console.WriteLine(StatusJson.Write(StatusJson.Games(games, bottles, recipesRoot, where)));
        return 0;
    }
    if (problem is not null) Console.WriteLine($"({problem.Split('\n')[0]} Showing the games without what is installed.)\n");
    if (games.Count == 0) { Console.WriteLine($"No games found in {Path.Combine(recipesRoot, "games")}."); return 0; }
    foreach (var g in games)
    {
        Console.WriteLine($"{g.Id,-16} {g.Title,-24} {Library.StateOf(g, bottles, Library.InstallStates(g, bottles, recipesRoot, where))}");
        Console.WriteLine($"{"",-16} installs: {string.Join(", ", g.Installs.Select(i => i.Name))}");
    }
    return 0;
}

static void PrintWip(string? warning)
{
    if (warning is null) return;
    var old = Console.ForegroundColor;
    Console.ForegroundColor = ConsoleColor.Yellow;
    Console.WriteLine($"⚠ {warning}");
    Console.ForegroundColor = old;
}

static async Task<int> Install_(string game, string? via, string recipesRoot, Func<string> home)
{
    var all = GameDefinition.LoadAll(recipesRoot);
    var def = all.FirstOrDefault(g => string.Equals(g.Id, game, StringComparison.OrdinalIgnoreCase) || string.Equals(g.Title, game, StringComparison.OrdinalIgnoreCase))
        ?? throw new BottleException($"There is no game called '{game}'. Games: {(all.Count == 0 ? "none" : string.Join(", ", all.Select(g => g.Id)))}");
    var service = new BottleService(home(), recipesRoot, new ProcessWineRunner());
    PrintWip(def.WipWarning(recipesRoot, via));
    Console.WriteLine($"Installing {def.Title} ({(def.Pick(via)?.Name ?? via)}) in {service.Home}…");
    var b = await Library.InstallAsync(service, def, via);
    Console.WriteLine($"'{b.Config.Name}' is {b.Status}.");
    return b.Status == BottleStatus.Failed ? 1 : 0;
}

// ------------------------------------------------------------------ test

static async Task<int> Test_(string[] args, string recipesRoot, Func<string> home)
{
    var testsDir = Path.Combine(recipesRoot, "tests");
    var files = Directory.Exists(testsDir) ? Directory.GetFiles(testsDir, "*.yml").OrderBy(f => f).ToList() : new List<string>();
    if (args[1] == "list")
    {
        foreach (var f in files)
        {
            var def = Gamey.Core.Testing.TestDefinition.Load(f);
            Console.WriteLine($"{def.Id,-20} {def.Name}  –  " + (def.IsCheck ? $"check, {def.Checks.Count} checks" : string.Join(" vs ", def.Arms.Select(a => a.Name))));
            Console.WriteLine($"{"",-20} {def.Description}");
        }
        if (files.Count == 0) Console.WriteLine("No tests found in " + testsDir);
        return 0;
    }
    if (args[1] != "run" || args.Length < 3) throw new BottleException("Usage: gamey test run <test> --bottle <name> [--runs N]");

    string? Opt(string n) { var i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
    var testPath = Path.Combine(testsDir, args[2] + ".yml");
    if (!File.Exists(testPath)) throw new BottleException($"No test called '{args[2]}'. See:  gamey test list");
    var slug = Opt("--bottle") ?? throw new BottleException("Which bottle? Add  --bottle <name>  (see: gamey bottle list)");
    int? runs = int.TryParse(Opt("--runs"), out var r) ? r : null;

    var def2 = Gamey.Core.Testing.TestDefinition.Load(testPath);
    var service = new BottleService(home(), recipesRoot, new ProcessWineRunner());
    var bottle = service.Get(slug);
    if (def2.IsCheck) return await CheckTest_(def2, service, slug, args.Contains("--use-base-engine"));
    var runner = new Gamey.Core.Testing.TestRunner(new Gamey.Core.Testing.BottleRunExecutor(service, slug, new Gamey.Core.Testing.ProbeTools(service.Home)));
    var expected = Gamey.Core.Testing.TestRunner.ExpectedRatio(bottle.Config.Settings);

    Console.WriteLine($"{def2.Name} in '{bottle.Config.Name}' – a window will open for a few seconds each run; please don't touch the mouse.");
    var report = await runner.RunAsync(def2, slug, bottle.Config.Settings.Engine, bottle.Config.Settings.EngineFingerprint, expected,
        new Gamey.Core.Testing.TestRunOptions { Runs = runs, Progress = m => Console.Error.WriteLine("  " + m) }, ConsoleCancel.Token);

    var dir = Path.Combine(bottle.Layout.Root, "tests");
    Directory.CreateDirectory(dir);
    var stem = Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss}-{def2.Id}");
    File.WriteAllText(stem + ".yml", report.ToYaml());
    File.WriteAllText(stem + ".md", report.ToMarkdown());
    Console.WriteLine();
    Console.WriteLine(report.ToMarkdown());
    Console.WriteLine($"Saved: {stem}.md");
    return 0;
}

/// <summary>Runs every check test that the bottle's features say prove they work. Exit code 0 only if all say USABLE.</summary>
static async Task<int> Verify_(BottleService service, string recipesRoot, string slug)
{
    var bottle = service.Get(slug);
    if (bottle.Status != BottleStatus.Ready) throw new BottleException($"'{bottle.Config.Name}' isn't ready (status: {bottle.Status}), so there is nothing to verify yet.");
    var tests = bottle.Config.Settings.Tests;
    if (tests.Count == 0) { Console.WriteLine($"None of the features in '{bottle.Config.Name}' come with a check test, so there is nothing to verify."); return 0; }
    var worst = 0;
    foreach (var id in tests)
    {
        var file = Path.Combine(recipesRoot, "tests", id + ".yml");
        if (!File.Exists(file)) { Console.Error.WriteLine($"The test '{id}' isn't in {Path.Combine(recipesRoot, "tests")}."); worst = 1; continue; }
        worst = Math.Max(worst, await CheckTest_(Gamey.Core.Testing.TestDefinition.Load(file), service, slug, useBaseEngine: false));
    }
    return worst;
}

static async Task<int> CheckTest_(Gamey.Core.Testing.TestDefinition def, BottleService service, string slug, bool useBaseEngine)
{
    var bottle = service.Get(slug);
    Console.WriteLine($"{def.Name} in '{bottle.Config.Name}'" + (useBaseEngine ? "  (developer switch: plain engine, no Metal – this is expected to fail)" : "") + " …");
    var runner = new Gamey.Core.Testing.Checks.CheckRunner(new Gamey.Core.Testing.Checks.BottleCheckHost(service, new Gamey.Core.Testing.ProbeTools(service.Home)));
    var report = await runner.RunAsync(def, slug,
        new Gamey.Core.Testing.Checks.CheckRunOptions { UseBaseEngine = useBaseEngine, Progress = m => Console.Error.WriteLine("  " + m) }, ConsoleCancel.Token);

    var dir = Path.Combine(bottle.Layout.Root, "tests");
    Directory.CreateDirectory(dir);
    var stem = Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss}-{def.Id}" + (useBaseEngine ? "-plain-engine" : ""));
    File.WriteAllText(stem + ".yml", report.ToYaml());
    File.WriteAllText(stem + ".md", report.ToMarkdown());
    Console.WriteLine();
    Console.WriteLine(report.ToText());
    Console.WriteLine($"Saved: {stem}.md");
    return report.Verdict == Gamey.Core.Testing.Checks.CheckVerdict.Usable ? 0 : 1;
}

// ------------------------------------------------------------------ run

static async Task<int> RunProgram_(string[] args, string recipesRoot, Func<string> home)
{
    // gamey run <bottle> <program.exe> [arguments…]   (extra environment: --env NAME=value, before the program)
    var rest = new List<string>(args.Skip(1));
    var extra = new Dictionary<string, string>();
    var tags = new List<string>();
    var tries = new List<string>();
    while (rest.Count > 1 && rest[0] is "--env" or "--debug" or "--try")
    {
        if (rest[0] == "--debug") tags.AddRange(DebugTags(rest[1]));
        else if (rest[0] == "--try") tries.AddRange(DebugTags(rest[1]));
        else
        {
            var kv = rest[1].Split('=', 2);
            if (kv.Length != 2) throw new BottleException("--env needs NAME=value.");
            extra[kv[0]] = kv[1];
        }
        rest.RemoveRange(0, 2);
    }
    if (rest.Count < 2) throw new BottleException("Usage: gamey run [--env NAME=value] [--debug tag,…] [--try feature:option,…] <bottle> <program.exe> [arguments…]");
    var service = new BottleService(home(), recipesRoot, new ProcessWineRunner());
    var result = await service.RunAsync(rest[0], rest[1], rest.Skip(2).ToList(), new RunOptions { ExtraEnvironment = extra, DebugTags = tags, TryOptions = tries }, ConsoleCancel.Token);
    Console.Write(result.Output);
    Console.Error.WriteLine($"(exit code {result.ExitCode}, log: {result.LogFile})");
    return result.ExitCode;
}

static async Task<int> GpuCapture_(string bottle, int inSeconds, int milliseconds, string? name, string recipesRoot, Func<string> home)
{
    // gamey gpu-capture <bottle> [--in <seconds>] [--ms <duration>] [--name <name>]: the running game records a .gputrace
    var b = new BottleService(home(), recipesRoot, new ProcessWineRunner()).Get(bottle);
    if (!Gamey.Core.Diagnostics.GpuCapture.IsReady(b.Layout.Root) || Gamey.Core.Diagnostics.GpuCapture.NewestLog(b.Layout.Root) is not { } log)
        throw new BottleException($"The game in '{bottle}' isn't running with the debug tag gpu-capture. Start it with:  gamey start {bottle} --debug gpu-capture");
    for (var s = inSeconds; s > 0; s--) { Console.Write($"\r  capturing in {s,2} s … switch to the game now"); await Task.Delay(1000, ConsoleCancel.Token); }
    if (inSeconds > 0) Console.WriteLine();
    var known = Gamey.Core.Diagnostics.GpuCapture.LineCount(log);
    Gamey.Core.Diagnostics.GpuCapture.Trigger(b.Layout.Root, milliseconds, name);
    Console.WriteLine($"● capture requested ({milliseconds} ms) – the game freezes while Metal writes it (about 1–2 minutes). Don't quit the game.");
    for (var waited = 0; waited < 600; waited++)
    {
        await Task.Delay(1000, ConsoleCancel.Token);
        var st = Gamey.Core.Diagnostics.GpuCapture.Read(log, known);
        if (st.Failed is { } why) { Console.WriteLine($"✘ capture failed: {why}"); return 1; }
        if (st.Done is { } trace)
        {
            Console.WriteLine($"✔ {trace}  ({Gamey.Core.Diagnostics.GpuCapture.SizeOf(trace) / 1048576.0:F0} MB, complete)");
            Console.WriteLine($"  open it:  open -a Xcode \"{trace}\"");
            return 0;
        }
        if (waited % 10 == 9)
            Console.WriteLine(st.Started is { } path
                ? $"  … still writing ({Gamey.Core.Diagnostics.GpuCapture.SizeOf(path) / 1048576.0:F0} MB so far, {waited + 1} s)"
                : $"  … waiting for the game to start the capture ({waited + 1} s)");
    }
    Console.WriteLine($"The capture didn't finish within 10 minutes – see the capture lines in:  gamey gpu-log --bottle {bottle}");
    return 1;
}

static async Task<int> GpuLog_(string last, bool raw, string? bottle, string recipesRoot, Func<string> home)
{
    if (bottle is not null)
    {
        // what the D3DMetal pipeline shim (feature d3dmetal-pso-fix) wrote in this bottle
        var b = new BottleService(home(), recipesRoot, new ProcessWineRunner()).Get(bottle);
        var shim = Gamey.Core.Diagnostics.PsoShimLog.Read(b.Layout.Root);
        if (shim.Count == 0) Console.WriteLine($"The pipeline shim wrote nothing in '{bottle}' (is it on?  gamey bottle feature add {bottle} d3dmetal-pso-fix).");
        foreach (var s in shim)
        {
            Console.WriteLine($"── pipeline shim: {Path.GetFileName(s.File)}");
            foreach (var st in s.Status) Console.WriteLine($"   {st}");
            foreach (var (c, n) in s.Cases.OrderByDescending(x => x.Value)) Console.WriteLine($"   case {c}: {n} distinct pipelines\n      e.g. {s.Examples[c]}");
            if (s.Repaired > 0) Console.WriteLine($"   repaired (D3DMetal got a fixed copy): {s.Repaired} distinct pipelines");
            foreach (var cap in s.Caps.Where(x => !x.Contains(" feature="))) Console.WriteLine($"   {cap}");
            if (s.ComputeShaders > 0) Console.WriteLine($"   compute shaders: {s.ComputeShaders} distinct, {s.NotableCompute.Count} notable (FSR names / wave size / native16):");
            foreach (var cs in s.NotableCompute.Take(30)) Console.WriteLine($"      {cs}");
            foreach (var q in s.Queries.Where(x => !x.Contains(" submits=")).Concat(s.Queries.Where(x => x.Contains(" submits=")).TakeLast(3))) Console.WriteLine($"   {q}");
            if (s.Viewports.Count > 0) Console.WriteLine($"   render sizes over time ({s.Viewports.Count} lines, every 2 s):");
            foreach (var v in s.Viewports.TakeLast(40)) Console.WriteLine($"      {v}");
            if (s.Summary is not null) Console.WriteLine($"   {s.Summary}");
        }
        Console.WriteLine();
    }
    // D3DMetal writes nothing to Wine's log: its messages are in the macOS unified log (subsystem "D3DMetal").
    var events = await Gamey.Core.Diagnostics.D3DMetalLog.ReadAsync(last, ConsoleCancel.Token);
    if (raw)
    {
        // every distinct message in full, per process: long compiler text is not cut or grouped
        foreach (var g in events.GroupBy(e => e.Pid))
        {
            Console.WriteLine($"── process {g.Key}");
            foreach (var m in g.GroupBy(e => e.Message).OrderBy(m => m.First().Time))
                Console.WriteLine($"[{m.Count()}×, {m.First().Message.Length} chars] {m.Key}");
        }
        return 0;
    }
    var reports = Gamey.Core.Diagnostics.D3DMetalLog.Summarize(events);
    if (reports.Count == 0) { Console.WriteLine($"D3DMetal reported nothing in the last {last}."); return 0; }
    foreach (var r in reports)
    {
        var mark = r.Healthy ? "✔" : "✘";
        Console.WriteLine($"{mark} process {r.Pid}  {r.Api}  {r.First.LocalDateTime:HH:mm:ss}–{r.Last.LocalDateTime:HH:mm:ss}  failed pipelines: {r.FailedPipelines}");
        foreach (var (k, v) in r.FailedStages.OrderByDescending(x => x.Value)) Console.WriteLine($"    shader stage failed: {k}  ×{v}");
        foreach (var (k, v) in r.FailedStageDetails.OrderByDescending(x => x.Value)) Console.WriteLine($"      compiler: {k}  ×{v}");
        foreach (var (k, v) in r.Unsupported.OrderByDescending(x => x.Value)) Console.WriteLine($"    unsupported: {k}  ×{v}");
        foreach (var (k, v) in r.Other.OrderByDescending(x => x.Value).Take(8)) Console.WriteLine($"    {k}  ×{v}");
    }
    Console.WriteLine("A failed pipeline is replaced by one that draws nothing (missing or flickering parts of the picture).");
    if (reports.Any(r => r.DetailsRedacted))
        Console.WriteLine("The compiler text was hidden by macOS as <private>: enable private data for D3DMetal (docs/d3dmetal-logging.md), then run the game again.");
    return reports.All(r => r.Healthy) ? 0 : 1;
}

static List<string> DebugTags(string? csv) => csv?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() ?? [];

static async Task<int> Start_(string bottle, string? program, string? arguments, string? wineDebug, List<string> envPairs, List<string> debugTags, List<string> tryOptions, bool noWarmup, string recipesRoot, Func<string> home)
{
    // gamey start <bottle> [program.exe] [--args "…"]   – no program: the recipe's own entry (launch:)
    var service = new BottleService(home(), recipesRoot, new ProcessWineRunner());
    if (service.Get(bottle).Config.Recipe is { Length: > 0 } wipRecipe) PrintWip(WorkInProgress.ForRecipe(recipesRoot, wipRecipe));
    var list = arguments is null ? null : (IReadOnlyList<string>)arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    // a number or a name from "gamey programs <bottle>" starts that entry; a path (C:\… or Z:\…) starts exactly that
    if (program is not null && !program.Contains('\\') && !program.Contains('/') && !program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
    {
        var entry = service.FindProgram(bottle, program);
        program = entry.Path;
        list ??= entry.ArgumentList;
    }
    var extra = new Dictionary<string, string>();
    if (wineDebug is not null) extra["WINEDEBUG"] = wineDebug;   // e.g. "err+all,+loaddll"
    foreach (var pair in envPairs)                                // --env NAME=value, repeatable
    {
        var kv = pair.Split('=', 2);
        if (kv.Length != 2) throw new BottleException("--env needs NAME=value.");
        extra[kv[0]] = kv[1];
    }
    var opts = new RunOptions { ExtraEnvironment = extra, DebugTags = debugTags, TryOptions = tryOptions, SkipWarmup = noWarmup, WarmupProgress = WarmupCommands.ConsoleProgress() };
    var r = await service.StartAsync(bottle, program, list, opts, ConsoleCancel.Token);
    if (debugTags.Count > 0) Console.WriteLine($"  debug tags for this run: {string.Join(", ", debugTags)}");
    if (tryOptions.Count > 0) Console.WriteLine($"  options tried for this run: {string.Join(", ", tryOptions)}");
    if (r.Note is not null) Console.WriteLine($"  shader warm-up: {r.Note}");
    Console.WriteLine($"▶ Started {r.Program} {string.Join(' ', r.Arguments)}".TrimEnd());
    Console.WriteLine($"  process {r.Pid}, log: {r.LogFile}");
    Console.WriteLine($"  close it again with:  gamey stop {bottle}");
    return 0;
}

static int Programs_(string bottle, string recipesRoot, Func<string> home, bool json)
{
    var service = new BottleService(home(), recipesRoot, new ProcessWineRunner());
    var list = service.ProgramsOf(bottle);
    if (json) { Console.WriteLine(StatusJson.Write(StatusJson.Programs(list))); return 0; }
    if (list.Count == 0) { Console.WriteLine("Nothing found yet. Install something first, or start any .exe:  gamey start <bottle> <path-to.exe>"); return 0; }
    for (var i = 0; i < list.Count; i++)
        Console.WriteLine($"{i + 1,3}  {list[i].Name,-28} {list[i].Source,-13} {list[i].Path}{(list[i].Arguments.Length > 0 ? "  " + list[i].Arguments : "")}");
    Console.WriteLine($"\nStart one with:  gamey start {bottle} <number or name>     Pin one:  gamey pin {bottle} <number>");
    return 0;
}

static int Pin_(string bottle, string which, string? name, string recipesRoot, Func<string> home)
{
    var service = new BottleService(home(), recipesRoot, new ProcessWineRunner());
    var e = service.FindProgram(bottle, which);
    service.Pin(bottle, name ?? e.Name, e.Path, e.Arguments);
    Console.WriteLine($"📌 Pinned '{name ?? e.Name}'.");
    return 0;
}

static int Unpin_(string bottle, string name, string recipesRoot, Func<string> home)
{
    var service = new BottleService(home(), recipesRoot, new ProcessWineRunner());
    Console.WriteLine(service.Unpin(bottle, name) ? $"Unpinned '{name}'." : $"'{name}' wasn't pinned.");
    return 0;
}

static async Task<int> Stop_(string bottle, string recipesRoot, Func<string> home)
{
    var service = new BottleService(home(), recipesRoot, new ProcessWineRunner());
    await service.StopAsync(bottle, ConsoleCancel.Token);
    Console.WriteLine($"■ Closed everything running in '{bottle}'.");
    // Wine processes of this bottle that lost their wineserver are not reached by wineserver -k.
    var strays = (await WineProcesses.ScanAsync(service.List(), ConsoleCancel.Token)).Where(i => i.Stray && i.Bottle == bottle).ToList();
    if (strays.Count > 0)
    {
        var gone = await WineProcesses.KillAsync(strays.Select(i => i.Proc.Pid), ConsoleCancel.Token);
        Console.WriteLine($"  Also closed {gone.Count} stray Wine process(es) of '{bottle}'.");
    }
    return 0;
}

static async Task<int> StopAll_(string recipesRoot, Func<string> home)
{
    var service = new BottleService(home(), recipesRoot, new ProcessWineRunner());
    var running = await RunningBottles.FindAsync(service.List(), ConsoleCancel.Token);
    foreach (var slug in running.Order())
    {
        await service.StopAsync(slug, ConsoleCancel.Token);
        Console.WriteLine($"■ Closed everything running in '{slug}'.");
    }
    if (running.Count == 0) Console.WriteLine("No bottle is running.");
    return await Ps_(true, false, false, recipesRoot, home);
}

/// <summary>`gamey ps`: Wine processes by bottle, strays flagged; --kill closes the strays (--dry-run only lists them).</summary>
static async Task<int> Ps_(bool kill, bool dryRun, bool json, string recipesRoot, Func<string> home)
{
    var service = new BottleService(home(), recipesRoot, new ProcessWineRunner());
    var all = await WineProcesses.ScanAsync(service.List(), ConsoleCancel.Token);
    if (json)
    {
        var arr = new System.Text.Json.Nodes.JsonArray();
        foreach (var i in all)
            arr.Add(new System.Text.Json.Nodes.JsonObject { ["pid"] = i.Proc.Pid, ["bottle"] = i.Bottle, ["stray"] = i.Stray, ["reason"] = i.Reason, ["cpu"] = i.Proc.Cpu, ["rssKb"] = i.Proc.RssKb, ["command"] = i.Proc.Command });
        Console.WriteLine(StatusJson.Write(arr));
        if (!kill) return 0;
    }
    else if (all.Count == 0) Console.WriteLine("No Wine processes running.");
    else if (!kill || dryRun)
    {
        Console.WriteLine("    PID         AGE    CPU     MEM  BOTTLE         STATE  COMMAND");
        foreach (var i in all.OrderBy(i => i.Bottle ?? "~").ThenBy(i => i.Proc.Pid)) Console.WriteLine(WineProcesses.Describe(i) + (i.Stray ? $"   ({i.Reason})" : ""));
    }
    var strays = all.Where(i => i.Stray).ToList();
    if (!kill) { if (strays.Count > 0 && !json) Console.WriteLine($"\n{strays.Count} stray process(es). Close them with:  gamey ps --kill"); return 0; }
    if (dryRun) { Console.WriteLine($"\nWould close {strays.Count} stray process(es)."); return 0; }
    if (strays.Count == 0) { if (!json) Console.WriteLine("No stray Wine processes."); return 0; }
    var gone = await WineProcesses.KillAsync(strays.Select(i => i.Proc.Pid), ConsoleCancel.Token);
    Console.WriteLine($"■ Closed {gone.Count} of {strays.Count} stray Wine process(es).");
    return gone.Count == strays.Count ? 0 : 1;
}

// ------------------------------------------------------------------ home

static int Home_(string[] args, SettingsStore store)
{
    if (args.Length > 1 && args[1] == "set")
    {
        if (args.Length < 3) throw new BottleException("Give the folder, e.g.  gamey home set /Volumes/MyDrive/Gamey");
        var path = StorageLocation.EnsureUsable(Path.GetFullPath(args[2]));
        store.Save(new GameySettings { Home = path });
        Console.WriteLine($"Gamey will keep everything in {path}");
        return 0;
    }
    var home = StorageLocation.Resolve(store);
    if (args.Contains("--json"))
    {
        Console.WriteLine(StatusJson.Write(new System.Text.Json.Nodes.JsonObject
        {
            ["home"] = home, ["bottles"] = Path.Combine(home, "bottles"), ["problems"] = new System.Text.Json.Nodes.JsonArray(StorageLocation.Problems(home).Select(p => (System.Text.Json.Nodes.JsonNode?)p).ToArray()),
        }));
        return 0;
    }
    Console.WriteLine(home);
    var env = Environment.GetEnvironmentVariable("GAMEY_HOME");
    if (!string.IsNullOrEmpty(env)) Console.WriteLine("  (from GAMEY_HOME)");
    var problems = StorageLocation.Problems(home);
    foreach (var p in problems) Console.WriteLine("  ✖ " + p);
    if (problems.Count == 0) Console.WriteLine("  ✔ the drive is suitable");
    return problems.Count == 0 ? 0 : 1;
}

// ------------------------------------------------------------------ recipe inspect

static int Inspect(string name, string recipesRoot, Func<string> home, bool fits)
{
    var file = Path.Combine(recipesRoot, name + ".yml");
    if (!File.Exists(file)) throw new BottleException($"There is no recipe called '{name}' in {recipesRoot}.");
    var resolver = new RecipeResolver(recipesRoot);
    var r = resolver.Resolve(File.ReadAllText(file), file);
    if (fits) return Fits(name, r, resolver);

    Console.WriteLine($"Recipe: {name}");
    PrintWip(WorkInProgress.Read(file));
    if (r.Engine is not null)
    {
        var fp = r.EngineFingerprint;
        Console.WriteLine($"Engine: {r.Engine}" + (fp is null ? "  (can't be worked out – see problems below)" : $"  build {EngineFingerprint.Short(fp)}"));
        if (fp is not null)
        {
            var built = new EngineStore(StorageLocation.Resolve(new SettingsStore())).IsBuilt(r.Engine, fp);
            Console.WriteLine($"        {(built ? "built" : "not built yet")}");
        }
    }
    if (r.Features.Count > 0)
        Console.WriteLine("Features: " + string.Join(", ", r.Features.Select(f => f.Options.Count == 0 ? f.Name : $"{f.Name} [{string.Join(", ", f.Options)}]")));
    if (r.LockTested is not null)
        Console.WriteLine(r.ChangedSinceTested ? $"Tested: {r.LockTested}, but {r.UntestedChanges.Count} shared thing(s) changed since (see below)" : $"Tested: {r.LockTested}, nothing shared changed since");
    if (r.Patches.Count > 0)
    {
        Console.WriteLine("Patches, in the order they are applied:");
        foreach (var (p, i) in r.Patches.Select((p, i) => (p, i + 1)))
            Console.WriteLine($"  {i}. {p.Name}  — {p.RequestedBy}{(p.AddedAsDependency ? " (added because another patch comes after it)" : "")}");
    }
    foreach (var rt in r.Runtimes) Console.WriteLine($"Runtime: {rt.Name} {rt.Version}" + (rt.Options.Count > 0 ? $" [{string.Join(", ", rt.Options)}]" : ""));

    Console.WriteLine("Settings (value  ← where it comes from):");
    foreach (var e in r.Effective.Where(e => !e.Path.StartsWith("engine") && !e.Path.StartsWith("runtimes.")))
        foreach (var v in e.Values)
            Console.WriteLine($"  {e.Path,-46} {v.Display,-40} ← {Path.GetFileName(v.File)}:{v.Line}");

    foreach (var d in r.Diagnostics)
        Console.WriteLine($"{(d.Severity == Severity.Error ? "✖" : "⚠")} {Path.GetFileName(d.File)}:{d.Line}  {d.Message}" + (d.Hint is null ? "" : $"\n      {d.Hint}"));
    return r.HasErrors ? 1 : 0;
}

static int Fits(string name, ResolveResult r, RecipeResolver resolver)
{
    var game = string.Join(", ", new[] { r.GameProgram, string.Join("/", r.GameEngine), string.Join("/", r.GraphicsApi), r.Get("wine.sync") }.Where(x => !string.IsNullOrEmpty(x)));
    Console.WriteLine($"Features for {name}" + (game.Length > 0 ? $"  ({game})" : "") + ":");
    Console.WriteLine("  ● used here   ○ fits, not used   ✕ for something else (a warning if used)\n");
    foreach (var f in resolver.FeatureFits(r).OrderBy(f => f.Mismatch is null ? 0 : 1).ThenBy(f => f.Used ? 0 : 1).ThenBy(f => f.Name, StringComparer.Ordinal))
    {
        var mark = f.Mismatch is not null ? "✕" : f.Used ? "●" : "○";
        Console.WriteLine($"  {mark} {f.Name,-24} v{f.Version?.ToString() ?? "?",-3} {f.Scope ?? "(no scope)"}");
        if (f.Mismatch is not null) Console.WriteLine($"      {f.Mismatch}");
        foreach (var o in f.Options)
            Console.WriteLine($"      {(o.Mismatch is not null ? "✕" : o.Used ? "●" : "○")} option {o.Name,-16} {o.Scope}" + (o.Mismatch is null ? "" : $"  – {o.Mismatch}"));
    }
    return 0;
}

/// <summary>After a bottle is made or refreshed: features that may be for another game, and shared fixes changed since its setup was tested.</summary>
static void PrintFitAndTested(string recipesRoot, Bottle bottle)
{
    var file = Path.Combine(recipesRoot, bottle.Config.Recipe + ".yml");
    if (!File.Exists(file)) return;
    var r = new RecipeResolver(recipesRoot).Resolve(File.ReadAllText(file), file, bottle.Config.ExtraFeatures, []);
    foreach (var d in r.Diagnostics.Where(d => d.Severity == Severity.Warning && (d.Message.Contains("may not fit this game") || d.Message.StartsWith(RecipeResolver.LockWarningStart))))
        Console.WriteLine($"⚠ {d.Message}" + (d.Hint is null ? "" : $"\n      {d.Hint}"));
}

static int Lock_(string name, string? note, string recipesRoot)
{
    var file = Path.Combine(recipesRoot, name + ".yml");
    if (!File.Exists(file)) throw new BottleException($"There is no setup called '{name}' in {recipesRoot}.");
    var r = new RecipeResolver(recipesRoot).Resolve(File.ReadAllText(file), file);
    if (r.HasErrors) throw new BottleException($"'{name}' has problems, so it can't be locked – run  gamey recipe inspect {name}");
    var lockPath = RecipeLock.PathFor(recipesRoot, name);
    if (note is null && File.Exists(lockPath) && RecipeLock.Read(File.ReadAllText(lockPath), out _) is { } old) note = old.Note;
    var snapshot = RecipeLock.Take(r);
    Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
    File.WriteAllText(lockPath, RecipeLock.Write(name, snapshot, DateTime.Now.ToString("yyyy-MM-dd"), note));
    Console.WriteLine(r.ChangedSinceTested
        ? $"Locked {name}: it is now recorded as tested with\n  " + string.Join("\n  ", r.UntestedChanges)
        : $"Locked {name} ({snapshot.Features.Count} features, {snapshot.Patches.Count} patches) → {Path.GetRelativePath(recipesRoot, lockPath)}");
    return 0;
}

static int Outdated_(string setup, string recipesRoot)
{
    var rows = RecipeVersions.Outdated(recipesRoot, setup);
    Console.WriteLine($"{"feature",-28} {"locked",-8} {"wanted",-8} {"latest",-8}");
    foreach (var r in rows)
    {
        var note = r.ContentChanged ? "  changed without a new version" : r.Behind ? "  newer within range" : r.BlockedByRange ? "  newer outside the recipe's range" : "";
        Console.WriteLine($"{r.Name,-28} {r.Locked?.ToString() ?? "-",-8} {r.Wanted?.ToString() ?? "-",-8} {r.Latest?.ToString() ?? "-",-8}{note}");
    }
    var behind = rows.Count(r => r.Behind);
    Console.WriteLine(behind > 0 ? $"\n{behind} can move. Try it:  gamey recipe bump {setup}   then play-test and  gamey recipe lock {setup}" : "\nNothing newer within the recipe's ranges.");
    return 0;
}

static int Bump_(string setup, string? target, bool latest, string recipesRoot)
{
    string? feature = target; FixVersion? version = null;
    if (target is not null && target.Contains('@'))
    {
        var parts = target.Split('@', 2);
        feature = parts[0];
        if (!FixVersion.TryParse(parts[1], out var v)) throw new BottleException($"'{parts[1]}' isn't a version like 1.2.");
        version = v;
    }
    IReadOnlyList<string> moves;
    try { moves = RecipeVersions.Bump(recipesRoot, setup, feature, version, latest); }
    catch (InvalidOperationException ex) { throw new BottleException(ex.Message); }
    if (moves.Count == 0) { Console.WriteLine($"Nothing to bump in {setup}" + (latest ? "." : " within the recipe's ranges (try --latest, or name a version: <feature>@<version>)."));  return 0; }
    foreach (var m in moves) Console.WriteLine("  " + m);
    Console.WriteLine($"{setup}'s lock now names these versions, marked untested. Refresh your bottle to try them (gamey bottle refresh <bottle>), then:  gamey recipe lock {setup} --note \"what you tested\"\nThen commit and open a pull request.");
    return 0;
}

static int Status_(bool markdown, bool json, string recipesRoot)
{
    var all = RecipeVersions.Status(recipesRoot);
    if (json) { Console.WriteLine(StatusJson.Write(StatusJson.RecipeStatus(all))); return 0; }
    static string Words(SetupStatus s) => s.State switch
    {
        PlaytestState.Tested => "play-tested",
        PlaytestState.ChangedSinceTested => "changed since tested",
        PlaytestState.BumpedUntested => "bumped, not played yet",
        PlaytestState.NotLocked => "not locked",
        _ => "broken",
    } + (s.IsWip ? " (wip)" : "");
    static string When(SetupStatus s) => s.Tested is null || s.Tested == RecipeVersions.BumpedTested ? "-" : s.Tested;
    if (markdown)
    {
        Console.WriteLine("| Setup | Game | State | Tested | Note |\n|---|---|---|---|---|");
        foreach (var s in all) Console.WriteLine($"| {s.Setup} | {s.Game} | {Words(s)} | {When(s)} | {(s.Note ?? "").Replace("|", "\\|")} |");
        foreach (var s in all.Where(s => s.Changes.Count > 0 || s.Problems.Count > 0))
        {
            Console.WriteLine($"\n### {s.Setup}: {Words(s)}");
            foreach (var p in s.Problems) Console.WriteLine($"- {p}");
            foreach (var c in s.Changes) Console.WriteLine($"- [ ] {c}");
        }
        return 0;
    }
    Console.WriteLine($"{"setup",-24} {"game",-28} {"state",-30} tested");
    foreach (var s in all)
    {
        Console.WriteLine($"{s.Setup,-24} {s.Game,-28} {Words(s),-30} {When(s)}");
        foreach (var p in s.Problems) Console.WriteLine($"    ! {p}");
        foreach (var c in s.Changes) Console.WriteLine($"    - {c}");
    }
    int Count(PlaytestState st) => all.Count(s => s.State == st && !s.IsWip);
    Console.WriteLine($"\n{Count(PlaytestState.Tested)} play-tested, {Count(PlaytestState.ChangedSinceTested)} changed since tested, {Count(PlaytestState.BumpedUntested)} bumped, "
        + $"{Count(PlaytestState.NotLocked)} not locked, {Count(PlaytestState.Broken)} broken; {all.Count(s => s.IsWip)} work in progress.");
    if (all.Any(s => !s.IsWip && s.State is PlaytestState.ChangedSinceTested or PlaytestState.BumpedUntested))
        Console.WriteLine("After play-testing one:  gamey recipe lock <setup> --note \"what you tested\"");
    return 0;
}

static int Impact_(string? only, bool markdown, string recipesRoot)
{
    var items = RecipeVersions.Impact(recipesRoot, only);
    if (items.Count == 0) { Console.WriteLine("An update would change nothing" + (only is null ? "." : $" for {only}.")); return 0; }
    foreach (var i in items)
    {
        var what = i.ContentChangedWithoutBump ? $"{i.Name}: changed without a new version (still {i.To}), so the version should go up"
            : $"{i.Name} {i.From} → {i.To} ({(i.Major ? "major" : "minor")})";
        if (markdown) { Console.WriteLine($"### {what}"); foreach (var s in i.Setups) Console.WriteLine($"- [ ] {s}"); Console.WriteLine(); }
        else Console.WriteLine($"{what}\n    would reach: {string.Join(", ", i.Setups)}");
    }
    if (!markdown) Console.WriteLine("\nFor each: gamey recipe bump <setup> <feature>, play-test, gamey recipe lock <setup>");
    return 0;
}

static async Task<int> Fetch_(string name, string recipesRoot, Func<string> home)
{
    var file = Path.Combine(recipesRoot, name + ".yml");
    if (!File.Exists(file)) throw new BottleException($"There is no recipe called '{name}'.");
    var r = new RecipeResolver(recipesRoot).Resolve(File.ReadAllText(file), file);
    if (r.HasErrors) throw new BottleException($"Recipe '{name}' has problems – run  gamey recipe inspect {name}");
    if (r.Downloads.Count == 0) { Console.WriteLine("This recipe has nothing to download."); return 0; }
    var got = await SetupDownloads.FetchAsync(home(), r.Downloads, (s, d, t) => Progress(d, t));
    Console.Error.WriteLine();
    foreach (var (step, path) in got)
        Console.WriteLine($"✔ {step.As}  ({new FileInfo(path).Length:N0} bytes)  sha256 {(string.IsNullOrWhiteSpace(step.Sha256) ? Hashing.Sha256File(path) + "  (not pinned)" : "matches the recipe")}\n    {path}");
    return 0;
}

// ------------------------------------------------------------------ engines & patches

static EngineDefinition LoadEngine(string name, string recipesRoot)
{
    var file = Path.Combine(recipesRoot, "engines", name + ".yml");
    if (!File.Exists(file)) throw new BottleException($"There is no engine called '{name}'.");
    return EngineDefinition.Load(file);
}

static void Progress(long done, long? total)
{
    if (Console.IsErrorRedirected || total is not { } t || t <= 0) return;      // no progress meter in logs or pipes
    var percent = done * 100 / t;
    if (percent == Meter.Last) return;
    Meter.Last = percent;
    Console.Error.Write($"\r  downloading… {percent,3}%  ({done / 1_000_000} of {t / 1_000_000} MB)");
}

static async Task<int> Engine_(string verb, string name, string recipesRoot, Func<string> home)
{
    var engine = LoadEngine(name, recipesRoot);
    switch (verb)
    {
        case "doctor":
        {
            var checks = new EngineDoctor(home()).Check(engine);
            foreach (var c in checks)
            {
                Console.WriteLine($"{(c.Ok ? "✔" : "✖")} {c.Need,-18} {c.Detail}");
                if (!c.Ok && c.Hint is not null) Console.WriteLine($"    fix: {c.Hint}");
            }
            Console.WriteLine(checks.All(c => c.Ok) ? "Everything needed to build is there." : "Install what's missing, then run this again.");
            return checks.All(c => c.Ok) ? 0 : 1;
        }
        case "fetch":
        {
            var (path, sha) = await new PatchTools(home()).FetchBaseAsync(engine, Progress);
            Console.Error.WriteLine();
            Console.WriteLine($"{path}\nsha256: {sha}");
            if (string.IsNullOrWhiteSpace(engine.Base?.Sha256)) Console.WriteLine("Pin it: add  sha256: " + sha + "  under 'base:' in the engine file.");
            else Console.WriteLine("✔ matches the pinned sha256");
            return 0;
        }
        case "prepare":
        {
            var builder = new EngineBuilder(home());
            var installed = await builder.PrepareToolsAsync(engine, new BuildOptions(), new ConsoleProgress(), ConsoleCancel.Token);
            Console.Error.WriteLine();
            Console.WriteLine(installed.Count == 0 ? "All tools Gamey manages are already installed." : $"Installed: {string.Join(", ", installed)}");
            return await Engine_("doctor", name, recipesRoot, home);
        }
        case "clean":
        {
            var h = home();
            foreach (var d in new[] { Path.Combine(h, "work", engine.Id), Path.Combine(h, "deps", engine.Id) })
                if (Directory.Exists(d)) { Directory.Delete(d, true); Console.WriteLine($"Removed {d}"); }
            return 0;
        }
        default: Console.WriteLine(Usage); return 2;
    }
}

static async Task<int> EngineBuild_(string verb, string recipesRoot, Func<string> home, Func<string, string> opt, Func<string, string?> optOrNull, string[] args)
{
    // --bottle: the engine exactly as that bottle needs it (its recipe plus the features it switched on for itself)
    string recipe;
    ResolveResult r;
    if (optOrNull("--bottle") is { } slug)
    {
        r = new BottleService(home(), recipesRoot, new ProcessWineRunner()).ResolveFor(slug);
        recipe = slug;
        if (r.HasErrors) throw new BottleException($"Bottle '{slug}' has recipe problems – run  gamey bottle refresh {slug}");
    }
    else
    {
        recipe = opt("--recipe");
        var file = Path.Combine(recipesRoot, recipe + ".yml");
        if (!File.Exists(file)) throw new BottleException($"There is no recipe called '{recipe}'.");
        r = new RecipeResolver(recipesRoot).Resolve(File.ReadAllText(file), file);
        if (r.HasErrors)
            throw new BottleException($"Recipe '{recipe}' has problems – run  gamey recipe inspect {recipe}");
    }
    if (r.EngineDefinition is null) throw new BottleException($"Recipe '{recipe}' doesn't use an engine.");

    var builder = new EngineBuilder(home());
    if (verb == "status")
    {
        var st = builder.Status(r);
        Console.WriteLine($"Engine {r.EngineId}: {(st.Built ? "built" : "not built")}");
        Console.WriteLine($"  folder: {st.EngineDir}");
        if (!st.Built && st.HasWorkDir) Console.WriteLine($"  a build has started: {st.CompletedUnits} step(s) done; last log: {st.LastLog}");
        if (!st.Built) Console.WriteLine($"  build it with:  gamey engine build {(optOrNull("--bottle") is null ? "--recipe" : "--bottle")} {recipe}");
        return st.Built ? 0 : 1;
    }

    var options = new BuildOptions
    {
        Clean = args.Contains("--clean"), Force = args.Contains("--force"), FromStep = optOrNull("--from"),
        Jobs = int.TryParse(optOrNull("--jobs"), out var j) && j > 0 ? j : Environment.ProcessorCount,
        CompilerCache = !args.Contains("--no-ccache"),
    };
    Console.WriteLine($"Building engine {r.EngineId} for recipe '{recipe}' ({r.Patches.Count} patch(es), {r.EngineDefinition.Dependencies.Count} dependencies, {options.Jobs} jobs)");
    var cache = builder.CompilerCache(options);
    Console.WriteLine(cache is not null ? $"  compiler cache: ccache in {cache.Dir} (up to {cache.MaxSize}; unchanged files aren't compiled again)"
        : options.CompilerCache ? "  compiler cache: off – install ccache (brew install ccache) so unchanged files aren't compiled again" : "  compiler cache: off (--no-ccache)");
    try
    {
        var result = await builder.BuildAsync(r, options, new ConsoleProgress(), ConsoleCancel.Token);
        Console.Error.WriteLine();
        if (result.AlreadyBuilt) { Console.WriteLine($"Already built: {result.EngineDir}\n(use --force to build it again)"); return 0; }
        Console.WriteLine($"✔ Built in {result.Elapsed:hh\\:mm\\:ss}: {result.EngineDir}");
        Console.WriteLine($"  {result.Ran.Count} step(s) run, {result.Skipped.Count} reused from an earlier build.");
        if (cache is not null && Proc.Run(cache.Program, ["--dir", cache.Dir, "--show-stats"]) is { Ok: true } stats)
            foreach (var line in stats.Stdout.Split('\n').Where(l => l.TrimStart().StartsWith("Hits:") || l.TrimStart().StartsWith("Cache size")).Take(2))
                Console.WriteLine($"  compiler cache {line.Trim()}");
        Console.WriteLine($"  Use it:  gamey bottle recreate <bottle>   (bottles of this recipe now find it)");
        return 0;
    }
    catch (EngineBuildException ex)
    {
        Console.Error.WriteLine();
        Console.Error.WriteLine(ex.Message);
        Console.Error.WriteLine("\nFix the cause (often a line in the engine file) and run the same command again: finished steps are kept.");
        return 1;
    }
    catch (OperationCanceledException)
    {
        Console.Error.WriteLine("\nStopped. Run the same command again to continue where it left off.");
        return 130;
    }
}

static (EngineDefinition Engine, IReadOnlyList<ResolvedPatch> Series, string Recipe) FromRecipe(string recipe, string recipesRoot)
{
    var file = Path.Combine(recipesRoot, recipe + ".yml");
    if (!File.Exists(file)) throw new BottleException($"There is no recipe called '{recipe}'.");
    var r = new RecipeResolver(recipesRoot).Resolve(File.ReadAllText(file), file);
    if (r.HasErrors)
        throw new BottleException($"Recipe '{recipe}' has problems:\n" + string.Join("\n", r.Diagnostics.Where(d => d.Severity == Severity.Error).Select(d => $"  • {Path.GetFileName(d.File)}:{d.Line}  {d.Message}")));
    if (r.EngineDefinition is null) throw new BottleException($"Recipe '{recipe}' doesn't use an engine, so it has no patches.");
    return (r.EngineDefinition, r.Patches, recipe);
}

static async Task<int> Patch_(string verb, string[] args, string recipesRoot, Func<string> home, Func<string, string> opt, Func<string, string?> optOrNull)
{
    switch (verb)
    {
        case "check":
        {
            var (engine, series, recipe) = FromRecipe(opt("--recipe"), recipesRoot);
            var tools = new PatchTools(home());
            Console.WriteLine($"Engine {engine.Id}: base {engine.Base!.Id}, {series.Count} patch(es) for recipe '{recipe}'");
            var (archive, sha) = await tools.FetchBaseAsync(engine, Progress);
            Console.Error.WriteLine();
            if (string.IsNullOrWhiteSpace(engine.Base.Sha256)) Console.WriteLine($"  (source not pinned yet – its sha256 is {sha})");
            var results = await tools.CheckAsync(engine, series, archive);
            foreach (var r in results)
            {
                Console.WriteLine($"{(r.Status == PatchStatus.Ok ? "✔" : r.Status == PatchStatus.Failed ? "✖" : "–")} {r.Patch,-28} {r.RequestedBy}");
                if (r.Status != PatchStatus.Ok && r.Error is not null) Console.WriteLine("    " + r.Error.Replace("\n", "\n    "));
            }
            var ok = results.All(r => r.Status == PatchStatus.Ok);
            Console.WriteLine(ok ? "All patches apply cleanly, in order." : "Some patches don't apply – the engine can't be built with this recipe yet.");
            return ok ? 0 : 1;
        }
        case "workspace":
        {
            var (engine, series, _) = FromRecipe(opt("--recipe"), recipesRoot);
            var tools = new PatchTools(home());
            var (archive, _) = await tools.FetchBaseAsync(engine, Progress);
            Console.Error.WriteLine();
            var dir = Path.GetFullPath(opt("--out"));
            await tools.CreateWorkspaceAsync(engine, series, archive, dir);
            Console.WriteLine($"Workspace ready: {dir}\nOne git commit per patch (message '[patch: name]'). Edit, then amend that commit, then:\n  gamey patch export <patch> --workspace {dir}");
            return 0;
        }
        case "edit":
        {
            // gamey patch edit <patch> [--json]: a git workspace with the base source, the patches it comes after, and this patch as the last commit
            var name = args.Length > 2 && !args[2].StartsWith("--") ? args[2] : throw new BottleException("Which patch? e.g.  gamey patch edit wine-mouselook");
            var file = Path.Combine(recipesRoot, "patches", name + ".yml");
            if (!File.Exists(file)) throw new BottleException($"There is no patch called '{name}'.");
            var def = PatchDefinition.Load(file);
            var engine = Directory.EnumerateFiles(Path.Combine(recipesRoot, "engines"), "*.yml").Select(EngineDefinition.Load)
                .FirstOrDefault(e => e.Base?.Id == def.Base) ?? throw new BottleException($"No engine in recipes/engines builds from '{def.Base}', the base this patch is for.");
            var (series, problems) = PatchSeries.Order([new PatchRequest(name, "gamey patch edit")], Path.Combine(recipesRoot, "patches"));
            if (problems.Count > 0) throw new BottleException(string.Join("\n", problems.Select(x => x.Message)));
            var ws = await new PatchTools(home()).EditWorkspaceAsync(engine, series, m => Console.Error.WriteLine(m));
            if (args.Contains("--json"))
            {
                Console.WriteLine(StatusJson.Write(new System.Text.Json.Nodes.JsonObject
                {
                    ["workspace"] = ws.Dir, ["patch"] = ws.Patch, ["reused"] = ws.Reused, ["yaml"] = file,
                    ["files"] = new System.Text.Json.Nodes.JsonArray(ws.Files.Select(f => (System.Text.Json.Nodes.JsonNode?)f).ToArray()),
                }));
                return 0;
            }
            Console.WriteLine($"Workspace: {ws.Dir}{(ws.Reused ? "  (reused)" : "")}");
            foreach (var f in ws.Files) Console.WriteLine("  " + f);
            Console.WriteLine($"Edit those files, then:  gamey patch save {name}");
            return 0;
        }
        case "save":
        {
            // gamey patch save <patch>: the edits in its edit workspace become the patch again (diff and sha256 in its YAML)
            var name = args.Length > 2 && !args[2].StartsWith("--") ? args[2] : throw new BottleException("Which patch? e.g.  gamey patch save wine-mouselook");
            var file = Path.Combine(recipesRoot, "patches", name + ".yml");
            if (!File.Exists(file)) throw new BottleException($"There is no patch called '{name}'.");
            var tools = new PatchTools(home());
            var dir = Path.Combine(tools.WorkDir, "patch-edit", name);
            if (!Directory.Exists(dir)) throw new BottleException($"There is no edit workspace for '{name}'. Open one with:  gamey patch edit {name}");
            if (!await tools.AmendAsync(dir, name)) { Console.WriteLine($"Nothing changed in the source, so {name} stays as it is."); return 0; }
            var written = await tools.ExportAsync(dir, PatchDefinition.Load(file));
            // the workspace now matches the new patch: remember that, so the next edit reuses it
            var def = PatchDefinition.Load(file);
            var marker = Path.Combine(dir, ".git", "gamey-patch-edit");
            if (File.Exists(marker))
            {
                var lines = File.ReadAllLines(marker);
                File.WriteAllLines(marker, lines.Select(l => l.StartsWith(name + " ") ? $"{name} {def.Source?.Sha256}" : l));
            }
            Console.WriteLine($"Saved {Path.GetFileName(written)}: new sha256 {def.Source?.Sha256}");
            return 0;
        }
        case "export":
        {
            var name = args.Length > 2 && !args[2].StartsWith("--") ? args[2] : throw new BottleException("Which patch? e.g.  gamey patch export wine-mouselook --workspace <folder>");
            var file = Path.Combine(recipesRoot, "patches", name + ".yml");
            if (!File.Exists(file)) throw new BottleException($"There is no patch called '{name}'.");
            var written = await new PatchTools(home()).ExportAsync(Path.GetFullPath(opt("--workspace")), PatchDefinition.Load(file));
            Console.WriteLine(written == file
                ? $"Updated {Path.GetFileName(file)} (the diff inside it and its sha256). Run  gamey patch check --recipe <recipe>  to verify the whole series."
                : $"Wrote {written}\nUpdated {Path.GetFileName(file)} (file source and new sha256). Run  gamey patch check --recipe <recipe>  to verify the whole series.");
            return 0;
        }
        default: Console.WriteLine(Usage); return 2;
    }
}

static async Task<int> RuntimeGet_(string runtime, string? version, string recipesRoot, Func<string> home)
{
    version ??= SingleVersion(runtime, recipesRoot);
    var fetcher = new RuntimeFetcher(home(), recipesRoot);
    var last = "";
    var outcome = await fetcher.GetAsync(runtime, version, msg => { if (msg != last) { Console.WriteLine(msg); last = msg; } }, ConsoleCancel.Token);
    if (outcome.AlreadyImported) Console.WriteLine($"✔ {runtime} {version} is already imported.");
    else Console.WriteLine($"✔ {outcome.Import!.Files.Count} file(s) imported into {outcome.Import.Dir}");
    return 0;
}

static string SingleVersion(string runtime, string recipesRoot)
{
    var file = Path.Combine(recipesRoot, "runtimes", runtime + ".yml");
    if (!File.Exists(file)) throw new BottleException($"There is no runtime called '{runtime}'.");
    var versions = RuntimeDefinition.Load(file).Versions.Keys.ToList();
    return versions.Count == 1 ? versions[0] : throw new BottleException($"Which version? Use --version with one of: {string.Join(", ", versions)}");
}

static async Task<int> Import_(string runtime, string source, string? version, string recipesRoot, Func<string> home)
{
    version ??= SingleVersion(runtime, recipesRoot);
    Console.WriteLine($"Importing {runtime} {version} from {Path.GetFileName(source)}…");
    var result = await new RuntimeImporter(home(), recipesRoot).ImportAsync(runtime, version, source);
    Console.WriteLine($"✔ {result.Files.Count} file(s) copied into {result.Dir}");
    return 0;
}

// ------------------------------------------------------------------ bottles

static async Task<int> Bottle_(string[] args, string recipesRoot, Func<string> home, Func<string, string> opt, Func<int, string, string> pos)
{
    var service = new BottleService(home(), recipesRoot, new ProcessWineRunner());
    switch (args[1])
    {
        case "create":
        {
            var name = pos(2, "bottle name");
            var recipe = opt("--recipe");
            Console.WriteLine($"Creating '{name}' from recipe '{recipe}' in {service.Home}…");
            var created = await service.CreateAsync(name, recipe);
            Print(created);
            PrintFitAndTested(recipesRoot, created);
            return args.Contains("--verify") ? await Verify_(service, recipesRoot, created.Slug) : 0;
        }
        case "list":
        {
            var all = service.List();
            if (args.Contains("--json"))
            {
                var running = await RunningBottles.FindAsync(all);
                Console.WriteLine(StatusJson.Write(StatusJson.Bottles(all, running, service.Home)));
                return 0;
            }
            if (all.Count == 0) Console.WriteLine("No bottles yet. Make one with:  gamey bottle create <name> --recipe <recipe>");
            var on = await RunningBottles.FindAsync(all);
            foreach (var b in all) Console.WriteLine($"{b.Slug,-24} {(on.Contains(b.Slug) ? "running" : b.Status),-12} recipe: {b.Config.Recipe}");
            return 0;
        }
        case "show":
        {
            var b = service.Get(pos(2, "bottle name"));
            Print(b);
            Console.WriteLine();
            Console.WriteLine(File.ReadAllText(b.Layout.ConfigFile));
            if (File.Exists(b.Layout.InitLog)) Console.WriteLine("--- logs/init.log ---\n" + File.ReadAllText(b.Layout.InitLog));
            return 0;
        }
        case "init": Print(await service.InitializeAsync(pos(2, "bottle name"))); return 0;
        case "verify": return await Verify_(service, recipesRoot, pos(2, "bottle name"));
        case "setup":
        {
            var steps = await BottleSetup.RunAsync(service, pos(2, "bottle name"), Console.WriteLine, (s, d, t) => Progress(d, t), ct: ConsoleCancel.Token);
            Console.Error.WriteLine();
            foreach (var st in steps) Console.WriteLine($"✔ {st.Title}" + (st.ExitCode is { } c ? $"  (exit code {c}, log: {st.LogFile})" : ""));
            Console.WriteLine($"Installer finished. Start the program with:  gamey start {pos(2, "bottle name")}");
            return steps.Any(x => x.ExitCode is > 0) ? 1 : 0;
        }
        case "recreate": Print(await service.RecreateAsync(pos(2, "bottle name"))); return 0;
        case "refresh":
        {
            var refreshed = await service.RefreshAsync(pos(2, "bottle name"), ConsoleCancel.Token);
            PrintRefresh(refreshed);
            PrintFitAndTested(recipesRoot, refreshed.Bottle);
            return 0;
        }
        case "debug" when args.Length > 2 && args[2] is "on" or "off":
        {
            // gamey bottle debug on <bottle> <tag>…   /   gamey bottle debug off <bottle> <tag>…
            var slug = pos(3, "bottle name");
            var tags = args.Skip(4).Where(a => !a.StartsWith("--")).SelectMany(a => DebugTags(a)).ToList();
            if (tags.Count == 0) throw new BottleException("Name at least one debug tag (see: gamey debug list " + slug + ").");
            var r = args[2] == "on" ? await service.SetDebugTagsAsync(slug, tags, [], ConsoleCancel.Token) : await service.SetDebugTagsAsync(slug, [], tags, ConsoleCancel.Token);
            PrintRefresh(r);
            Console.WriteLine(r.Bottle.Config.DebugTags.Count == 0 ? "  no debug tags on." : $"  debug tags on: {string.Join(", ", r.Bottle.Config.DebugTags)}");
            return 0;
        }
        case "feature" when args.Length > 2 && args[2] is "add" or "remove":
        {
            // gamey bottle feature add <bottle> <feature> [--option x]…   /   gamey bottle feature remove <bottle> <feature>
            var slug = pos(3, "bottle name");
            var feature = pos(4, "feature name");
            var r = args[2] == "add"
                ? await service.AddFeatureAsync(slug, feature, args.Select((a, i) => a == "--option" && i + 1 < args.Length ? args[i + 1] : null).OfType<string>().ToList(), ConsoleCancel.Token)
                : await service.RemoveFeatureAsync(slug, feature, ConsoleCancel.Token);
            Console.WriteLine(args[2] == "add" ? $"Feature '{feature}' is on for '{slug}' only." : $"Feature '{feature}' is off for '{slug}'.");
            PrintRefresh(r);
            return 0;
        }
        case "delete":
        {
            var name = pos(2, "bottle name");
            if (!args.Contains("--yes"))
            {
                Console.Write($"Delete bottle '{name}' and everything in it (including mods)? [y/N] ");
                if (!string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase)) { Console.WriteLine("Cancelled."); return 1; }
            }
            service.Delete(name);
            Console.WriteLine($"Deleted '{name}'.");
            return 0;
        }
        default: Console.WriteLine(Usage); return 2;
    }
}

static int DebugList_(string? bottle, string recipesRoot, Func<string> home, bool json)
{
    // gamey debug list [<bottle>]: every debug tag; for a bottle, which are on and which features they would bring in
    var catalog = new Gamey.Core.Recipes.RecipeResolver(recipesRoot).DebugCatalog();
    Bottle? b = bottle is null ? null : new BottleService(home(), recipesRoot, new ProcessWineRunner()).Get(bottle);
    if (json) { Console.WriteLine(StatusJson.Write(StatusJson.DebugTags(catalog, b))); return 0; }
    var on = b?.Config.Settings.DebugTags ?? [];
    var used = b?.Config.Settings.Features.Select(f => f.Name).ToHashSet() ?? [];
    foreach (var g in catalog.GroupBy(t => t.Feature))
    {
        Console.WriteLine(b is null || used.Contains(g.Key) ? g.Key : $"{g.Key}   (not used by {b.Slug}: switching a tag on brings it in)");
        foreach (var t in g) Console.WriteLine($"  {(on.Contains(t.FullName) ? "●" : " ")} {t.Tag,-18} {t.Kind,-5} {t.Description}");
    }
    Console.WriteLine();
    Console.WriteLine(b is null
        ? "For one run:  gamey start <bottle> --debug <tag>[,<tag>]     For a bottle:  gamey bottle debug on <bottle> <tag>…"
        : $"For one run:  gamey start {b.Slug} --debug <tag>[,<tag>]     Keep it on:  gamey bottle debug on {b.Slug} <tag>…   (● = on)");
    return 0;
}

static void PrintRefresh(BottleService.RefreshResult r)
{
    Console.WriteLine($"{r.Bottle.Config.Name} ({r.Bottle.Slug}): settings taken from the recipe; the installed programs were kept.");
    if (r.Bottle.Config.ExtraFeatures.Count > 0)
        Console.WriteLine($"  this bottle's own features: {string.Join(", ", r.Bottle.Config.ExtraFeatures.Select(f => f.Options.Count > 0 ? $"{f.Name} [{string.Join(", ", f.Options)}]" : f.Name))}");
    if (r.Changes.Count == 0) Console.WriteLine("  nothing changed.");
    foreach (var c in r.Changes) Console.WriteLine($"  • {c}");
    if (r.NeedsInit) Console.WriteLine($"  Some changes only apply once Wine is set up again:  gamey bottle init {r.Bottle.Slug}");
}

static void Print(Bottle b)
{
    Console.WriteLine($"{b.Config.Name} ({b.Slug}): {b.Status}");
    Console.WriteLine($"  folder: {b.Layout.Root}");
    var s = b.Config.Settings;
    if (s.Engine is not null) Console.WriteLine($"  engine: {s.Engine} build {EngineFingerprint.Short(s.EngineFingerprint ?? "????????")}");
    switch (b.Status)
    {
        case BottleStatus.NeedsEngine:
            Console.WriteLine("  The engine this recipe needs hasn't been built yet. Check the tools with:");
            Console.WriteLine($"    gamey engine doctor {s.Engine}");
            Console.WriteLine("  (To try the bottle with a Wine you already have, set GAMEY_WINE=/path/to/wine and run  gamey bottle init " + b.Slug + ")");
            break;
        case BottleStatus.NeedsWine:
            Console.WriteLine("  Wine wasn't found. Install it, or set GAMEY_WINE (or 'wine: program:' in the recipe), then run:");
            Console.WriteLine($"    gamey bottle init {b.Slug}");
            break;
        case BottleStatus.Failed:
            Console.WriteLine($"  Wine setup failed – see {b.Layout.InitLog}");
            break;
    }
}

static string FindRecipes() => Gamey.Core.Recipes.RecipeLocation.Find().Path;

// ------------------------------------------------------------------ recipe updates

static async Task<int> RecipeUpdate_()
{
    var where = Gamey.Core.Recipes.RecipeLocation.Find();
    if (!where.Updatable && where.Origin != Gamey.Core.Recipes.RecipeOrigin.Bundled)
    {
        Console.WriteLine($"The recipes in use are your own folder ({where.Path}, {where.Origin}); Gamey doesn't update it. Use git there.");
        return 0;
    }
    var settings = new Gamey.Core.Storage.SettingsStore().Load();
    var u = new Gamey.Core.Recipes.RecipeUpdater();
    var r = await u.UpdateAsync(settings.RecipeSource, settings.RecipeBranch, Console.WriteLine, ConsoleCancel.Token);
    Console.WriteLine(r.Summary);
    var mine = await u.LocalChangesAsync(ConsoleCancel.Token);
    if (mine.Count > 0) Console.WriteLine($"Your own edits (kept): {string.Join(", ", mine)}");
    Console.WriteLine($"Recipes: {u.RecipesDir}");
    return 0;
}

static int RecipeSource_(string? url, string? branch)
{
    var store = new Gamey.Core.Storage.SettingsStore();
    var s = store.Load();
    if (url is not null) { s.RecipeSource = url; if (branch is not null) s.RecipeBranch = branch; store.Save(s); }
    Console.WriteLine($"Recipe source: {(string.IsNullOrEmpty(s.RecipeSource) ? (Gamey.Core.Recipes.RecipeUpdater.DefaultSource is { Length: > 0 } d ? d + " (default)" : "not set") : s.RecipeSource)}, branch {s.RecipeBranch ?? Gamey.Core.Recipes.RecipeUpdater.DefaultBranch}");
    var where = Gamey.Core.Recipes.RecipeLocation.Find();
    Console.WriteLine($"Recipes in use: {where.Path} ({where.Origin})");
    return 0;
}

/// <summary>`gamey lsp`: the language server for the VS Code extension. Stdout carries the protocol only, so everything else goes to stderr.</summary>
static async Task<int> Lsp_(SettingsStore store)
{
    var stdout = Console.OpenStandardOutput();
    Console.SetOut(Console.Error);
    string? FindMingw()
    {
        try { return new Gamey.Core.Testing.ProbeTools(StorageLocation.Resolve(store)).FindMingw(); }
        catch (Exception) { return null; }
    }
    return await new Gamey.Core.Language.LspServer(Console.OpenStandardInput(), stdout, FindMingw).RunAsync();
}

/// <summary>`gamey schema export`: KeyHints as JSON (protocol, kinds, allowed keys by place, renamed keys, value lists, help).</summary>
static int SchemaExport_()
{
    var schema = new System.Text.Json.Nodes.JsonObject
    {
        ["protocol"] = KeyHints.CurrentProtocol,
        ["kinds"] = new System.Text.Json.Nodes.JsonArray(KeyHints.Kinds.Select(k => (System.Text.Json.Nodes.JsonNode?)k).ToArray()),
        ["places"] = new System.Text.Json.Nodes.JsonObject(KeyHints.Allowed.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv =>
            KeyValuePair.Create(kv.Key, (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonArray(kv.Value.Select(v => (System.Text.Json.Nodes.JsonNode?)v).ToArray())))),
        ["renamed"] = new System.Text.Json.Nodes.JsonArray(KeyHints.Renamed.Select(kv => (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject
            { ["place"] = kv.Key.Place, ["old"] = kv.Key.Old, ["new"] = kv.Value }).ToArray()),
        ["values"] = new System.Text.Json.Nodes.JsonObject
        {
            ["wine.sync"] = new System.Text.Json.Nodes.JsonArray(KeyHints.SyncModes.Select(v => (System.Text.Json.Nodes.JsonNode?)v).ToArray()),
            ["wine.architecture"] = new System.Text.Json.Nodes.JsonArray(KeyHints.Architectures.Select(v => (System.Text.Json.Nodes.JsonNode?)v).ToArray()),
            ["wine.windows_version"] = new System.Text.Json.Nodes.JsonArray(KeyHints.WindowsVersions.Keys.Select(v => (System.Text.Json.Nodes.JsonNode?)v).ToArray()),
            ["dll_overrides.*"] = new System.Text.Json.Nodes.JsonArray(KeyHints.DllOverrideValues.Select(v => (System.Text.Json.Nodes.JsonNode?)v).ToArray()),
        },
        ["help"] = new System.Text.Json.Nodes.JsonObject(KeyHints.AllHelp.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => KeyValuePair.Create(kv.Key, (System.Text.Json.Nodes.JsonNode?)kv.Value))),
    };
    Console.WriteLine(schema.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    return 0;
}

static class Meter { public static long Last = -1; }

/// <summary>One line per step; on a terminal the latest output line is shown live next to it.</summary>
sealed class ConsoleProgress : IProgress<BuildProgress>
{
    private DateTime _lastLine = DateTime.MinValue;
    private readonly DateTime _start = DateTime.UtcNow;
    private readonly Dictionary<string, DateTime> _unitStart = new();

    private static void ClearLine() { if (!Console.IsErrorRedirected) Console.Error.Write("\r\u001b[2K"); }

    public void Report(BuildProgress p)
    {
        switch (p.Event)
        {
            case "start": _unitStart[p.Unit] = DateTime.UtcNow; ClearLine(); Console.WriteLine($"▶ {p.Unit}"); break;
            case "done": ClearLine(); Console.WriteLine($"✔ {p.Unit}  ({(DateTime.UtcNow - _unitStart.GetValueOrDefault(p.Unit, DateTime.UtcNow)).TotalSeconds:0}s)"); break;
            case "skip": Console.WriteLine($"↷ {p.Unit}  (already done)"); break;
            case "line":
                if (Console.IsErrorRedirected || p.Line is null || (DateTime.UtcNow - _lastLine).TotalMilliseconds < 150) return;
                _lastLine = DateTime.UtcNow;
                var width = Math.Max(20, Console.WindowWidth - 4);
                var text = p.Line.Length > width ? p.Line[..width] : p.Line;
                Console.Error.Write($"\r\u001b[2K  {text}");
                break;
        }
    }
}

/// <summary>Ctrl+C asks the build to stop cleanly (it can be resumed).</summary>
static class ConsoleCancel
{
    private static readonly CancellationTokenSource Source = new();
    static ConsoleCancel() => Console.CancelKeyPress += (_, e) => { e.Cancel = true; Source.Cancel(); };
    public static CancellationToken Token => Source.Token;
}
