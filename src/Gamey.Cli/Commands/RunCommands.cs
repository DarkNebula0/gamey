using Gamey.Cli.Help;
using Gamey.Core.Bottles;
using Gamey.Core.Games;
using Gamey.Core.Recipes;

namespace Gamey.Cli.Commands;

/// <summary>Starting programs in a bottle, and the entries to start.</summary>
internal static class RunCommands
{
    public static async Task<int> Run(CliContext c)
    {
        // gamey run <bottle> <program.exe> [arguments…]   (extra environment: --env NAME=value, before the program)
        var rest = new List<string>(c.Args.Skip(1));
        var extra = new Dictionary<string, string>();
        var tags = new List<string>();
        var tries = new List<string>();
        while (rest.Count > 1 && rest[0] is "--env" or "--debug" or "--try")
        {
            if (rest[0] == "--debug") tags.AddRange(CliContext.List(rest[1]));
            else if (rest[0] == "--try") tries.AddRange(CliContext.List(rest[1]));
            else CliContext.AddEnvironment(extra, rest[1]);
            rest.RemoveRange(0, 2);
        }
        if (rest.Count < 2) throw new BottleException($"Missing {(rest.Count == 0 ? "bottle name and " : "")}program.\n\n{HelpText.Reminder(c.Args)}");
        var service = c.Service();
        var result = await service.RunAsync(rest[0], rest[1], rest.Skip(2).ToList(), new RunOptions { ExtraEnvironment = extra, DebugTags = tags, TryOptions = tries }, c.Cancel);
        Console.Write(result.Output);
        Console.Error.WriteLine($"(exit code {result.ExitCode}, log: {result.LogFile})");
        return result.ExitCode;
    }

    public static async Task<int> Start(CliContext c, string bottle, string? program)
    {
        // gamey start <bottle> [program.exe] [--args "…"]   – no program: the recipe's own entry (launch:)
        var (arguments, wineDebug) = (c.OptOrNull("--args"), c.OptOrNull("--wine-debug"));
        var debugTags = CliContext.List(c.OptOrNull("--debug"));
        var tryOptions = CliContext.List(c.OptOrNull("--try"));
        var service = c.Service();
        if (service.Get(bottle).Config.Recipe is { Length: > 0 } wipRecipe) Terminal.Wip(WorkInProgress.ForRecipe(c.Recipes, wipRecipe));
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
        foreach (var pair in c.All("--env")) CliContext.AddEnvironment(extra, pair);   // --env NAME=value, repeatable
        var opts = new RunOptions { ExtraEnvironment = extra, DebugTags = debugTags, TryOptions = tryOptions, SkipWarmup = c.Has("--no-warmup"), WarmupProgress = WarmupCommands.ConsoleProgress() };
        var r = await service.StartAsync(bottle, program, list, opts, c.Cancel);
        if (debugTags.Count > 0) Console.WriteLine($"  debug tags for this run: {string.Join(", ", debugTags)}");
        if (tryOptions.Count > 0) Console.WriteLine($"  options tried for this run: {string.Join(", ", tryOptions)}");
        if (r.Note is not null) Console.WriteLine($"  shader warm-up: {r.Note}");
        if (r.ControllerNote is not null) Console.WriteLine($"  {r.ControllerNote}");
        Console.WriteLine($"▶ Started {r.Program} {string.Join(' ', r.Arguments)}".TrimEnd());
        Console.WriteLine($"  process {r.Pid}, log: {r.LogFile}");
        Console.WriteLine($"  close it again with:  gamey stop {bottle}");
        return 0;
    }

    public static int Programs(CliContext c, string bottle, bool json)
    {
        var service = c.Service();
        var list = service.ProgramsOf(bottle);
        if (json) { Console.WriteLine(StatusJson.Write(StatusJson.Programs(list))); return 0; }
        if (list.Count == 0) { Console.WriteLine("Nothing found yet. Install something first, or start any .exe:  gamey start <bottle> <path-to.exe>"); return 0; }
        for (var i = 0; i < list.Count; i++)
            Console.WriteLine($"{i + 1,3}  {list[i].Name,-28} {list[i].Source,-13} {list[i].Path}{(list[i].Arguments.Length > 0 ? "  " + list[i].Arguments : "")}");
        Console.WriteLine($"\nStart one with:  gamey start {bottle} <number or name>     Pin one:  gamey pin {bottle} <number>");
        return 0;
    }

    public static int Pin(CliContext c, string bottle, string which, string? name)
    {
        var service = c.Service();
        var e = service.FindProgram(bottle, which);
        service.Pin(bottle, name ?? e.Name, e.Path, e.Arguments);
        Console.WriteLine($"📌 Pinned '{name ?? e.Name}'.");
        return 0;
    }

    public static int Unpin(CliContext c, string bottle, string name)
    {
        var service = c.Service();
        Console.WriteLine(service.Unpin(bottle, name) ? $"Unpinned '{name}'." : $"'{name}' wasn't pinned.");
        return 0;
    }
}
