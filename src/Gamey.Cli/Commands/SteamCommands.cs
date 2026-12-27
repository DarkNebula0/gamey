using Gamey.Core.Bottles;
using Gamey.Core.Games;

namespace Gamey.Cli.Commands;

/// <summary>The one shared Steam.</summary>
internal static class SteamCommands
{
    /// <summary>`gamey steam`: the one shared Steam, and the games it has downloaded (used by every Steam bottle).</summary>
    public static int Show(CliContext c, bool json)
    {
        var h = c.Home();
        var info = StatusJson.SharedSteamInfo(h, c.Recipes, GameDefinition.LoadAll(c.Recipes), c.Service().List());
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
    public static async Task<int> Open(CliContext c, string? bottle)
    {
        var h = c.Home();
        var service = c.Service();
        Bottle b;
        if (bottle is null)
        {
            if (!service.List().Any(x => SharedSteam.IsManagement(x.Slug)))
            {
                Console.WriteLine("Making the bottle for Steam itself ('steam')…");
                var created = await service.CreateAsync("Steam", SharedSteam.ManagementRecipe, c.Cancel);
                if (created.Status != BottleStatus.Ready) throw new BottleException($"The Steam bottle is {created.Status}, not ready. See:  gamey bottle show {created.Slug}");
            }
            b = service.Get(SharedSteam.ManagementBottle);
        }
        else b = SharedSteam.BottleToOpen(h, service.List(), bottle)!;
        if (SharedSteam.NeedsInstall(h))
        {
            Console.WriteLine("Installing Steam (shared by all Steam games)…");
            var steps = await BottleSetup.RunAsync(service, b.Slug, Console.WriteLine, (s, d, t) => Terminal.Download(d, t), ct: c.Cancel);
            Console.Error.WriteLine();
            if (steps.Any(x => x.ExitCode is > 0)) throw new BottleException("The Steam installer failed. Logs: " + b.Layout.Logs);
        }
        var already = SharedSteam.Holder(h) is { } holder && holder.Bottle == b.Slug;
        var r = await service.StartAsync(b.Slug, SharedSteam.SteamExe, [], new RunOptions { SkipWarmup = true }, c.Cancel);
        Console.WriteLine(already ? $"▶ Steam is already running in {b.Slug}; brought it to the front." : $"▶ Opened Steam in {b.Slug} (process {r.Pid})");
        Console.WriteLine("  close it again with:  gamey steam stop");
        return 0;
    }

    /// <summary>`gamey steam stop`: closes the management bottle's Steam. A game's Steam is stopped with `gamey stop &lt;bottle&gt;`.</summary>
    public static async Task<int> Stop(CliContext c)
    {
        var h = c.Home();
        var service = c.Service();
        if (!service.List().Any(x => SharedSteam.IsManagement(x.Slug))) { Console.WriteLine("There is no Steam bottle yet; nothing to close."); return 0; }
        await service.StopAsync(SharedSteam.ManagementBottle, c.Cancel);
        Console.WriteLine("■ Closed the Steam bottle.");
        if (SharedSteam.Holder(h) is { } other) Console.WriteLine($"  Steam still runs in '{other.Bottle}' (a game); close it with:  gamey stop {other.Bottle}");
        return 0;
    }
}
