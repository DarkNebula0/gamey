using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Testing;
using Gamey.Core.Testing.Checks;

namespace Gamey.Cli.Commands;

/// <summary>Measurements and check tests (recipes/tests).</summary>
internal static class TestCommands
{
    public static async Task<int> Run(CliContext c)
    {
        var testsDir = Path.Combine(c.Recipes, "tests");
        var files = Directory.Exists(testsDir) ? Directory.GetFiles(testsDir, "*.yml").OrderBy(f => f).ToList() : new List<string>();
        if (c.Args[1] == "list")
        {
            foreach (var f in files)
            {
                var def = TestDefinition.Load(f);
                Console.WriteLine($"{def.Id,-20} {def.Name}  –  " + (def.IsCheck ? $"check, {def.Checks.Count} checks" : string.Join(" vs ", def.Arms.Select(a => a.Name))));
                Console.WriteLine($"{"",-20} {def.Description}");
            }
            if (files.Count == 0) Console.WriteLine("No tests found in " + testsDir);
            return 0;
        }
        if (c.Args[1] != "run" || c.Args.Length < 3) throw new BottleException("Usage: gamey test run <test> --bottle <name> [--runs N]");

        var testPath = Path.Combine(testsDir, c.Args[2] + ".yml");
        if (!File.Exists(testPath)) throw new BottleException($"No test called '{c.Args[2]}'. See:  gamey test list");
        var slug = c.OptOrNull("--bottle") ?? throw new BottleException("Which bottle? Add  --bottle <name>  (see: gamey bottle list)");
        int? runs = int.TryParse(c.OptOrNull("--runs"), out var r) ? r : null;

        var def2 = TestDefinition.Load(testPath);
        var service = c.Service();
        var bottle = service.Get(slug);
        if (def2.IsCheck) return await Check(c, def2, service, slug, c.Has("--use-base-engine"));
        var runner = new TestRunner(new BottleRunExecutor(service, slug, new ProbeTools(service.Home)));
        var expected = TestRunner.ExpectedRatio(bottle.Config.Settings);

        Console.WriteLine($"{def2.Name} in '{bottle.Config.Name}' – a window will open for a few seconds each run; please don't touch the mouse.");
        var report = await runner.RunAsync(def2, slug, bottle.Config.Settings.Engine, bottle.Config.Settings.EngineFingerprint, expected,
            new TestRunOptions { Runs = runs, Progress = m => Console.Error.WriteLine("  " + m) }, c.Cancel);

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
    public static async Task<int> Verify(CliContext c, BottleService service, string slug)
    {
        var bottle = service.Get(slug);
        if (bottle.Status != BottleStatus.Ready) throw new BottleException($"'{bottle.Config.Name}' isn't ready (status: {bottle.Status}), so there is nothing to verify yet.");
        var tests = bottle.Config.Settings.Tests;
        if (tests.Count == 0) { Console.WriteLine($"None of the features in '{bottle.Config.Name}' come with a check test, so there is nothing to verify."); return 0; }
        var worst = 0;
        foreach (var id in tests)
        {
            var file = Path.Combine(c.Recipes, "tests", id + ".yml");
            if (!File.Exists(file)) { Console.Error.WriteLine($"The test '{id}' isn't in {Path.Combine(c.Recipes, "tests")}."); worst = 1; continue; }
            worst = Math.Max(worst, await Check(c, TestDefinition.Load(file), service, slug, useBaseEngine: false));
        }
        return worst;
    }

    public static async Task<int> Check(CliContext c, Gamey.Core.Testing.TestDefinition def, BottleService service, string slug, bool useBaseEngine)
    {
        var bottle = service.Get(slug);
        Console.WriteLine($"{def.Name} in '{bottle.Config.Name}'" + (useBaseEngine ? "  (developer switch: plain engine, no Metal – this is expected to fail)" : "") + " …");
        var runner = new CheckRunner(new BottleCheckHost(service, new ProbeTools(service.Home)));
        var report = await runner.RunAsync(def, slug,
            new CheckRunOptions { UseBaseEngine = useBaseEngine, Progress = m => Console.Error.WriteLine("  " + m) }, c.Cancel);

        var dir = Path.Combine(bottle.Layout.Root, "tests");
        Directory.CreateDirectory(dir);
        var stem = Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss}-{def.Id}" + (useBaseEngine ? "-plain-engine" : ""));
        File.WriteAllText(stem + ".yml", report.ToYaml());
        File.WriteAllText(stem + ".md", report.ToMarkdown());
        Console.WriteLine();
        Console.WriteLine(report.ToText());
        Console.WriteLine($"Saved: {stem}.md");
        return report.Verdict == CheckVerdict.Usable ? 0 : 1;
    }
}
