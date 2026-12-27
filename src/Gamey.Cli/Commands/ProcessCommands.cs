using Gamey.Core.Bottles;
using Gamey.Core.Games;
using Gamey.Core.Util;
using System.Text.Json.Nodes;

namespace Gamey.Cli.Commands;

/// <summary>What runs, and closing it.</summary>
internal static class ProcessCommands
{
    public static async Task<int> Stop(CliContext c, string bottle)
    {
        var service = c.Service();
        var leftovers = await service.StopAsync(bottle, c.Cancel);
        Console.WriteLine($"■ Closed everything running in '{bottle}'.");
        if (leftovers > 0) Console.WriteLine($"  Also closed {leftovers} stray Wine process(es) of '{bottle}'.");
        return 0;
    }

    public static async Task<int> StopAll(CliContext c)
    {
        var service = c.Service();
        var running = await RunningBottles.FindAsync(service.List(), c.Cancel);
        foreach (var slug in running.Order())
        {
            await service.StopAsync(slug, c.Cancel);
            Console.WriteLine($"■ Closed everything running in '{slug}'.");
        }
        if (running.Count == 0) Console.WriteLine("No bottle is running.");
        return await List(c, true, false, false);
    }

    /// <summary>`gamey ps`: Wine processes by bottle, strays flagged; --kill closes the strays (--dry-run only lists them).</summary>
    public static async Task<int> List(CliContext c, bool kill, bool dryRun, bool json)
    {
        var service = c.Service();
        var all = await WineProcesses.ScanAsync(service.List(), service.Home, c.Cancel);
        if (json)
        {
            var arr = new JsonArray();
            foreach (var i in all)
                arr.Add(new JsonObject { ["pid"] = i.Proc.Pid, ["bottle"] = i.Bottle, ["stray"] = i.Stray, ["reason"] = i.Reason, ["cpu"] = i.Proc.Cpu, ["rssKb"] = i.Proc.RssKb, ["command"] = i.Proc.Command });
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
        // With --json only the list goes to stdout; what was done goes next to it.
        var say = json ? Console.Error : Console.Out;
        if (dryRun) { say.WriteLine($"\nWould close {strays.Count} stray process(es)."); return 0; }
        if (strays.Count == 0) { if (!json) Console.WriteLine("No stray Wine processes."); return 0; }
        var gone = await WineProcesses.KillAsync(strays.Select(i => i.Proc.Pid), c.Cancel);
        say.WriteLine($"■ Closed {gone.Count} of {strays.Count} stray Wine process(es).");
        return gone.Count == strays.Count ? 0 : 1;
    }
}
