using Gamey.Core.Programs;

namespace Gamey.Core.Bottles;

/// <summary>One thing the user can start in a bottle.</summary>
public sealed record ProgramEntry(string Name, string Path, string Arguments, string Source, bool Pinned, IReadOnlyList<string>? ExplicitArguments = null)
{
    /// <summary>The recipe's own arguments are already separate items (one of them may contain a space); others are split from the text.</summary>
    public IReadOnlyList<string> ArgumentList => ExplicitArguments ?? ArgumentSplitter.Split(Arguments);
}

public sealed partial class BottleService
{
    /// <summary>
    /// Everything startable in the bottle, in this order: the recipe's own entry, the programs the user pinned,
    /// then what is installed (Start menu, Program Files). Nothing appears twice.
    /// </summary>
    public IReadOnlyList<ProgramEntry> ProgramsOf(string slug, bool scan = true)
    {
        var bottle = Get(slug);
        var list = new List<ProgramEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool Add(ProgramEntry e) { if (!seen.Add(e.Path + "|" + e.Arguments)) return false; list.Add(e); return true; }

        var launch = bottle.Config.Settings.Launch;
        if (!string.IsNullOrWhiteSpace(launch.Program))
            Add(new ProgramEntry(bottle.Config.Settings.Launch.Program!.Split('\\').Last().Replace(".exe", "", StringComparison.OrdinalIgnoreCase) is { Length: > 0 } n ? n : "Start", launch.Program!, launch.Arguments ?? "", "Recipe", false, launch.ArgumentList));
        foreach (var p in bottle.Config.Programs) Add(new ProgramEntry(p.Name, p.Path, p.Arguments ?? "", "Pinned", true));
        if (scan && Directory.Exists(bottle.Layout.Prefix))
            foreach (var f in ProgramScanner.Scan(bottle.Layout.Prefix))
            {
                // a shortcut to the recipe's own program is the same entry, not a second one
                if (string.Equals(f.WindowsPath, launch.Program, StringComparison.OrdinalIgnoreCase)) continue;
                var name = list.Any(e => string.Equals(e.Name, f.Name, StringComparison.OrdinalIgnoreCase)) ? $"{f.Name} ({f.WindowsPath.Split('\\').Last()})" : f.Name;   // two different programs, one name: say which is which
                Add(new ProgramEntry(name, f.WindowsPath, f.Arguments, f.Source, false));
            }
        return list;
    }

    /// <summary>Pins a program as a start entry (replaces a pin with the same name).</summary>
    public void Pin(string slug, string name, string path, string? arguments = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new BottleException("A pinned program needs a name.");
        if (string.IsNullOrWhiteSpace(path)) throw new BottleException("A pinned program needs a path.");
        var bottle = Get(slug);
        bottle.Config.Programs.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        bottle.Config.Programs.Add(new PinnedProgram { Name = name.Trim(), Path = path.Trim(), Arguments = string.IsNullOrWhiteSpace(arguments) ? null : arguments.Trim() });
        BottleYaml.Write(bottle.Layout.ConfigFile, bottle.Config, Header);
    }

    public bool Unpin(string slug, string name)
    {
        var bottle = Get(slug);
        var removed = bottle.Config.Programs.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed) BottleYaml.Write(bottle.Layout.ConfigFile, bottle.Config, Header);
        return removed;
    }

    /// <summary>A program on the Mac (a file picked in a dialog) as Wine wants it: a Windows path on Z:.</summary>
    public static string WindowsPathOf(string macPath) => "Z:" + macPath.Replace('/', '\\');

    /// <summary>Starts one of the entries from <see cref="ProgramsOf"/>.</summary>
    public Task<StartResult> StartEntryAsync(string slug, ProgramEntry entry, CancellationToken ct = default) =>
        StartAsync(slug, entry.Path, entry.ArgumentList, null, ct);

    /// <summary>Finds an entry by its number in the list (1-based) or by its name (any letter case).</summary>
    public ProgramEntry FindProgram(string slug, string numberOrName)
    {
        var list = ProgramsOf(slug);
        if (int.TryParse(numberOrName, out var n) && n >= 1 && n <= list.Count) return list[n - 1];
        return list.FirstOrDefault(e => string.Equals(e.Name, numberOrName, StringComparison.OrdinalIgnoreCase))
            ?? throw new BottleException($"'{numberOrName}' isn't in this bottle's program list. See:  gamey programs {slug}");
    }
}
