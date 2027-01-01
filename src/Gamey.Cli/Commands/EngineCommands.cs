using System.Globalization;
using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Recipes;
using Gamey.Core.Util;

namespace Gamey.Cli.Commands;

/// <summary>Engines: tools, source, building.</summary>
internal static class EngineCommands
{
    public static EngineDefinition Load(CliContext c, string name)
    {
        var file = Path.Combine(c.Recipes, "engines", name + ".yml");
        if (!File.Exists(file)) throw new BottleException($"There is no engine called '{name}'.");
        return EngineDefinition.Load(file);
    }

    public static async Task<int> Run(CliContext c, string verb, string name)
    {
        var engine = Load(c, name);
        switch (verb)
        {
            case "doctor":
            {
                var checks = new EngineDoctor(c.Home()).Check(engine);
                foreach (var check in checks)
                {
                    Console.WriteLine($"{(check.Ok ? "✔" : "✖")} {check.Need,-18} {check.Detail}");
                    if (!check.Ok && check.Hint is not null) Console.WriteLine($"    fix: {check.Hint}");
                }
                Console.WriteLine(checks.All(c => c.Ok) ? "Everything needed to build is there." : "Install what's missing, then run this again.");
                return checks.All(c => c.Ok) ? 0 : 1;
            }
            case "fetch":
            {
                var (path, sha) = await new PatchTools(c.Home()).FetchBaseAsync(engine, Terminal.Download);
                Console.Error.WriteLine();
                Console.WriteLine($"{path}\nsha256: {sha}");
                if (string.IsNullOrWhiteSpace(engine.Base?.Sha256)) Console.WriteLine("Pin it: add  sha256: " + sha + "  under 'base:' in the engine file.");
                else Console.WriteLine("✔ matches the pinned sha256");
                return 0;
            }
            case "prepare":
            {
                var builder = new EngineBuilder(c.Home());
                var installed = await builder.PrepareToolsAsync(engine, new BuildOptions(), new ConsoleProgress(), c.Cancel);
                Console.Error.WriteLine();
                Console.WriteLine(installed.Count == 0 ? "All tools Gamey manages are already installed." : $"Installed: {string.Join(", ", installed)}");
                return await Run(c, "doctor", name);
            }
            case "clean":
            {
                var h = BuildFolder.For(c.Home());
                foreach (var d in new[] { Path.Combine(h, "work", engine.Id), Path.Combine(h, "deps", engine.Id) })
                    if (Directory.Exists(d)) { Directory.Delete(d, true); Console.WriteLine($"Removed {d}"); }
                return 0;
            }
            default: return Cli.Incomplete(c);
        }
    }

    public static int Prune(CliContext c)
    {
        var pruner = new EnginePruner(c.Service());
        var root = new EngineStore(c.Home()).Root;
        var unused = pruner.FindUnused();
        if (unused.Count == 0)
        {
            Console.WriteLine($"No unused engines in {root}.");
            return 0;
        }
        Console.WriteLine($"Unused engines in {root}:");
        foreach (var e in unused)
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {Path.GetFileName(e.Dir),-44} {e.Bytes / 1e9,5:0.0} GB"));
        if (!BottleCommands.Confirmed(c, $"Delete {Folders(unused.Count)}? Building one again takes 20 minutes or more.")) return 1;
        Console.WriteLine($"Deleted {Folders(pruner.Delete(unused).Count)}.");
        return 0;

        static string Folders(int n) => n == 1 ? "1 folder" : $"{n} folders";
    }

    public static async Task<int> Build(CliContext c, string verb)
    {
        // --bottle: the engine exactly as that bottle needs it (its recipe plus the features it switched on for itself)
        string recipe;
        ResolveResult r;
        if (c.OptOrNull("--bottle") is { } slug)
        {
            r = c.Service().ResolveFor(slug);
            recipe = slug;
            if (r.HasErrors) throw new BottleException($"Bottle '{slug}' has recipe problems – run  gamey bottle refresh {slug}");
        }
        else
        {
            recipe = c.Opt("--recipe");
            r = new RecipeResolver(c.Recipes).ResolveSetup(recipe) ?? throw new BottleException($"There is no recipe called '{recipe}'.");
            if (r.HasErrors)
                throw new BottleException($"Recipe '{recipe}' has problems – run  gamey recipe inspect {recipe}");
        }
        if (r.EngineDefinition is null) throw new BottleException($"Recipe '{recipe}' doesn't use an engine.");

        var builder = new EngineBuilder(c.Home());
        if (verb == "status")
        {
            var st = builder.Status(r);
            Console.WriteLine($"Engine {r.EngineId}: {(st.Built ? "built" : "not built")}");
            Console.WriteLine($"  folder: {st.EngineDir}");
            if (!st.Built && st.HasWorkDir) Console.WriteLine($"  a build has started: {st.CompletedUnits} step(s) done; last log: {st.LastLog}");
            if (!st.Built) Console.WriteLine($"  build it with:  gamey engine build {(c.OptOrNull("--bottle") is null ? "--recipe" : "--bottle")} {recipe}");
            return st.Built ? 0 : 1;
        }

        var options = new BuildOptions
        {
            Clean = c.Has("--clean"), Force = c.Has("--force"), FromStep = c.OptOrNull("--from"),
            Jobs = int.TryParse(c.OptOrNull("--jobs"), out var j) && j > 0 ? j : Environment.ProcessorCount,
            CompilerCache = !c.Has("--no-ccache"),
        };
        Console.WriteLine($"Building engine {r.EngineId} for recipe '{recipe}' ({r.Patches.Count} patch(es), {r.EngineDefinition.Dependencies.Count} dependencies, {options.Jobs} jobs)");
        var cache = builder.CompilerCache(options);
        Console.WriteLine(cache is not null ? $"  compiler cache: ccache in {cache.Dir} (up to {cache.MaxSize}; unchanged files aren't compiled again)"
            : options.CompilerCache ? "  compiler cache: off – install ccache (brew install ccache) so unchanged files aren't compiled again" : "  compiler cache: off (--no-ccache)");
        try
        {
            var result = await builder.BuildAsync(r, options, new ConsoleProgress(), c.Cancel);
            Console.Error.WriteLine();
            if (result.AlreadyBuilt) { Console.WriteLine($"Already built: {result.EngineDir}\n(use --force to build it again)"); return 0; }
            Console.WriteLine($"✔ Built in {result.Elapsed:hh\\:mm\\:ss}: {result.EngineDir}");
            Console.WriteLine($"  {result.Ran.Count} step(s) run, {result.Skipped.Count} reused from an earlier build.");
            if (cache is not null && Proc.Run(cache.Program, ["--dir", cache.Dir, "--show-stats"]) is { Ok: true } stats)
                foreach (var line in stats.Stdout.Split('\n').Where(l => l.TrimStart().StartsWith("Hits:") || l.TrimStart().StartsWith("Cache size")).Take(2))
                    Console.WriteLine($"  compiler cache {line.Trim()}");
            Console.WriteLine($"  Next, set Wine up in the bottle:  gamey bottle init {c.OptOrNull("--bottle") ?? "<bottle>"}");
            Console.WriteLine($"  (a bottle made from an older recipe first:  gamey bottle refresh {c.OptOrNull("--bottle") ?? "<bottle>"})");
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
}
