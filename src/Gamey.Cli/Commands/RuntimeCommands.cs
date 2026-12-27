using Gamey.Core.Bottles;
using Gamey.Core.Engines;

namespace Gamey.Cli.Commands;

/// <summary>Runtimes people bring themselves (Apple's D3DMetal).</summary>
internal static class RuntimeCommands
{
    public static async Task<int> Get(CliContext c, string runtime, string? version)
    {
        version ??= SingleVersion(c, runtime);
        var fetcher = new RuntimeFetcher(c.Home(), c.Recipes);
        var last = "";
        var outcome = await fetcher.GetAsync(runtime, version, msg => { if (msg != last) { Console.WriteLine(msg); last = msg; } }, c.Cancel);
        if (outcome.AlreadyImported) Console.WriteLine($"✔ {runtime} {version} is already imported.");
        else Console.WriteLine($"✔ {outcome.Import!.Files.Count} file(s) imported into {outcome.Import.Dir}");
        return 0;
    }

    public static string SingleVersion(CliContext c, string runtime)
    {
        var file = Path.Combine(c.Recipes, "runtimes", runtime + ".yml");
        if (!File.Exists(file)) throw new BottleException($"There is no runtime called '{runtime}'.");
        var versions = RuntimeDefinition.Load(file).Versions.Keys.ToList();
        return versions.Count == 1 ? versions[0] : throw new BottleException($"Which version? Use --version with one of: {string.Join(", ", versions)}");
    }

    public static async Task<int> Import(CliContext c, string runtime, string source, string? version)
    {
        version ??= SingleVersion(c, runtime);
        Console.WriteLine($"Importing {runtime} {version} from {Path.GetFileName(source)}…");
        var result = await new RuntimeImporter(c.Home(), c.Recipes).ImportAsync(runtime, version, source);
        Console.WriteLine($"✔ {result.Files.Count} file(s) copied into {result.Dir}");
        return 0;
    }
}
