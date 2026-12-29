using Gamey.Cli.Help;
using Gamey.Core.Bottles;
using Gamey.Core.Recipes;
using Gamey.Core.Storage;

namespace Gamey.Cli;

/// <summary>What every command gets: the arguments, where the recipes and the storage folder are, and how to make a service.</summary>
internal sealed class CliContext(string[] args, CancellationToken cancel = default)
{
    private string? _recipes;

    public string[] Args { get; } = args;
    public CancellationToken Cancel { get; } = cancel;
    public SettingsStore Settings { get; init; } = new();
    public string Recipes { get => _recipes ??= RecipeLocation.Find() is { Missing: false } r ? r.Path : throw new BottleException("The recipes aren't on this Mac yet. Get them with:  gamey recipe update"); init => _recipes = value; }

    /// <summary>Makes the bottle service from the storage folder and the recipes folder. Tests put a fake Wine in here.</summary>
    public Func<string, string, BottleService> MakeService { get; init; } = (home, recipes) => new BottleService(home, recipes, new ProcessWineRunner());

    /// <summary>Lists the Mac's Wine processes, and ends some. Replaceable so that a test never touches a real one.</summary>
    public Func<BottleService, Task<List<WineProcInfo>>> Scan { get; init; } = s => WineProcesses.ScanAsync(s.List(), s.Home, cancel);
    public Func<IEnumerable<int>, Task<IReadOnlyList<int>>> Kill { get; init; } = pids => WineProcesses.KillAsync(pids, cancel);

    /// <summary>The storage folder, checked: a drive that isn't connected is a clear error.</summary>
    public string Home() => StorageLocation.EnsureUsable(StorageLocation.Resolve(Settings));
    public BottleService Service() => MakeService(Home(), Recipes);

    public bool Has(string flag) => Args.Contains(flag);

    /// <summary>The value after <paramref name="name"/>, or null when the option isn't there.</summary>
    public string? OptOrNull(string name) { var i = Array.IndexOf(Args, name); return i >= 0 && i + 1 < Args.Length ? Args[i + 1] : null; }
    public string Opt(string name) => OptOrNull(name) ?? throw new BottleException($"Missing {name}.\n\n{HelpText.Reminder(Args)}");

    /// <summary>Every value of an option that may be given more than once.</summary>
    public List<string> All(string name) => Args.Select((a, i) => a == name && i + 1 < Args.Length ? Args[i + 1] : null).OfType<string>().ToList();

    /// <summary>The argument at a fixed place, or null when it is missing or an option.</summary>
    public string? PosOrNull(int i) => Args.Length > i && !Args[i].StartsWith("--") ? Args[i] : null;
    public string Pos(int i, string what) => PosOrNull(i) ?? throw new BottleException($"Missing {what}.{(what == "bottle name" ? YourBottles() : "")}\n\n{HelpText.Reminder(Args)}");

    /// <summary>The bottles there are, for a message about a missing name; nothing when they can't be listed.</summary>
    private string YourBottles()
    {
        try
        {
            var names = Service().List().Select(b => b.Slug).ToList();
            return names.Count == 0 ? " There are no bottles yet; make one with  gamey install <game>." : $" Your bottles: {string.Join(", ", names)}";
        }
        catch (Exception ex) when (ex is BottleException or IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>The first argument from a place on that isn't an option.</summary>
    public string? FirstFrom(int i) => Args.Skip(i).FirstOrDefault(a => !a.StartsWith("--"));

    /// <summary>"a, b" → a and b (debug tags, tried options).</summary>
    public static List<string> List(string? csv) => csv?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() ?? [];

    /// <summary>"NAME=value" pairs, as --env takes them.</summary>
    public static void AddEnvironment(Dictionary<string, string> environment, string pair)
    {
        var kv = pair.Split('=', 2);
        if (kv.Length != 2) throw new BottleException("--env needs NAME=value.");
        environment[kv[0]] = kv[1];
    }
}
