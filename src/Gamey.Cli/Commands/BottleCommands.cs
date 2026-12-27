using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Games;

namespace Gamey.Cli.Commands;

/// <summary>Making, changing and deleting bottles.</summary>
internal static class BottleCommands
{
    public static async Task<int> Run(CliContext c)
    {
        var service = c.Service();
        switch (c.Args[1])
        {
            case "create":
            {
                var name = c.Pos(2, "bottle name");
                var recipe = c.Opt("--recipe");
                Console.WriteLine($"Creating '{name}' from recipe '{recipe}' in {service.Home}…");
                var created = await service.CreateAsync(name, recipe);
                Print(created);
                RecipeCommands.PrintFitAndTested(c, created);
                return c.Has("--verify") ? await TestCommands.Verify(c, service, created.Slug) : 0;
            }
            case "list":
            {
                var all = service.List();
                if (c.Has("--json"))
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
                var b = service.Get(c.Pos(2, "bottle name"));
                Print(b);
                Console.WriteLine();
                Console.WriteLine(File.ReadAllText(b.Layout.ConfigFile));
                if (File.Exists(b.Layout.InitLog)) Console.WriteLine("--- logs/init.log ---\n" + File.ReadAllText(b.Layout.InitLog));
                return 0;
            }
            case "init": Print(await service.InitializeAsync(c.Pos(2, "bottle name"))); return 0;
            case "verify": return await TestCommands.Verify(c, service, c.Pos(2, "bottle name"));
            case "setup":
            {
                var steps = await BottleSetup.RunAsync(service, c.Pos(2, "bottle name"), Console.WriteLine, (s, d, t) => Terminal.Download(d, t), ct: c.Cancel);
                Console.Error.WriteLine();
                foreach (var st in steps) Console.WriteLine($"✔ {st.Title}" + (st.ExitCode is { } code ? $"  (exit code {code}, log: {st.LogFile})" : ""));
                Console.WriteLine($"Installer finished. Start the program with:  gamey start {c.Pos(2, "bottle name")}");
                return steps.Any(x => x.ExitCode is > 0) ? 1 : 0;
            }
            case "recreate": Print(await service.RecreateAsync(c.Pos(2, "bottle name"))); return 0;
            case "refresh":
            {
                var refreshed = await service.RefreshAsync(c.Pos(2, "bottle name"), c.Cancel);
                PrintRefresh(refreshed);
                RecipeCommands.PrintFitAndTested(c, refreshed.Bottle);
                return 0;
            }
            case "debug" when c.Args.Length > 2 && c.Args[2] is "on" or "off":
            {
                // gamey bottle debug on <bottle> <tag>…   /   gamey bottle debug off <bottle> <tag>…
                var slug = c.Pos(3, "bottle name");
                var tags = c.Args.Skip(4).Where(a => !a.StartsWith("--")).SelectMany(a => CliContext.List(a)).ToList();
                if (tags.Count == 0) throw new BottleException("Name at least one debug tag (see: gamey debug list " + slug + ").");
                var r = c.Args[2] == "on" ? await service.SetDebugTagsAsync(slug, tags, [], c.Cancel) : await service.SetDebugTagsAsync(slug, [], tags, c.Cancel);
                PrintRefresh(r);
                Console.WriteLine(r.Bottle.Config.DebugTags.Count == 0 ? "  no debug tags on." : $"  debug tags on: {string.Join(", ", r.Bottle.Config.DebugTags)}");
                return 0;
            }
            case "feature" when c.Args.Length > 2 && c.Args[2] is "add" or "remove":
            {
                // gamey bottle feature add <bottle> <feature> [--option x]…   /   gamey bottle feature remove <bottle> <feature>
                var slug = c.Pos(3, "bottle name");
                var feature = c.Pos(4, "feature name");
                var r = c.Args[2] == "add"
                    ? await service.AddFeatureAsync(slug, feature, c.All("--option"), c.Cancel)
                    : await service.RemoveFeatureAsync(slug, feature, c.Cancel);
                Console.WriteLine(c.Args[2] == "add" ? $"Feature '{feature}' is on for '{slug}' only." : $"Feature '{feature}' is off for '{slug}'.");
                PrintRefresh(r);
                return 0;
            }
            case "delete":
            {
                var name = c.Pos(2, "bottle name");
                if (!c.Has("--yes"))
                {
                    Console.Write($"Delete bottle '{name}' and everything in it (including mods)? [y/N] ");
                    if (!string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase)) { Console.WriteLine("Cancelled."); return 1; }
                }
                service.Delete(name);
                Console.WriteLine($"Deleted '{name}'.");
                return 0;
            }
            default: Console.WriteLine(Usage.Text); return 2;
        }
    }

    public static void PrintRefresh(BottleService.RefreshResult r)
    {
        Console.WriteLine($"{r.Bottle.Config.Name} ({r.Bottle.Slug}): settings taken from the recipe; the installed programs were kept.");
        if (r.Bottle.Config.ExtraFeatures.Count > 0)
            Console.WriteLine($"  this bottle's own features: {string.Join(", ", r.Bottle.Config.ExtraFeatures.Select(f => f.Options.Count > 0 ? $"{f.Name} [{string.Join(", ", f.Options)}]" : f.Name))}");
        if (r.Changes.Count == 0) Console.WriteLine("  nothing changed.");
        foreach (var c in r.Changes) Console.WriteLine($"  • {c}");
        if (r.NeedsInit) Console.WriteLine($"  Some changes only apply once Wine is set up again:  gamey bottle init {r.Bottle.Slug}");
    }

    public static void Print(Bottle b)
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
}
