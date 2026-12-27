using Gamey.Core.Bottles;
using Gamey.Core.Games;
using Gamey.Core.Storage;
using System.Text.Json.Nodes;

namespace Gamey.Cli.Commands;

/// <summary>Where Gamey keeps bottles, engines and downloads.</summary>
internal static class HomeCommands
{
    public static int Run(CliContext c)
    {
        if (c.Args.Length > 1 && c.Args[1] == "set")
        {
            if (c.Args.Length < 3) throw new BottleException("Give the folder, e.g.  gamey home set /Volumes/MyDrive/Gamey");
            var path = StorageLocation.EnsureUsable(Path.GetFullPath(c.Args[2]));
            var settings = c.Settings.Load();   // keep what else is saved there (recipe source, signing identity)
            settings.Home = path;
            c.Settings.Save(settings);
            Console.WriteLine($"Gamey will keep everything in {path}");
            return 0;
        }
        var home = StorageLocation.Resolve(c.Settings);
        if (c.Has("--json"))
        {
            Console.WriteLine(StatusJson.Write(new JsonObject
            {
                ["home"] = home, ["bottles"] = Path.Combine(home, "bottles"), ["problems"] = new JsonArray(StorageLocation.Problems(home).Select(p => (JsonNode?)p).ToArray()),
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
}
