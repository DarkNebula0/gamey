using System.Text.RegularExpressions;

namespace Gamey.Core.Bottles;

/// <summary>A game (or tool) Steam has in its library: its app id, name, whether it is fully downloaded, and its size.</summary>
public sealed record SteamApp(string AppId, string Name, bool Installed, long SizeOnDisk, string? InstallDir);

/// <summary>
/// What the one shared Steam (<see cref="SharedSteam"/>) has installed, read from its steamapps/appmanifest_*.acf files.
/// Those are Valve's KeyValues text (`"key"  "value"`); only top-level pairs are needed.
/// </summary>
public static partial class SteamApps
{
    public static IReadOnlyList<SteamApp> Installed(string home)
    {
        var dir = Path.Combine(SharedSteam.Dir(home), "steamapps");
        if (!Directory.Exists(dir)) return [];
        var list = new List<SteamApp>();
        foreach (var f in Directory.EnumerateFiles(dir, "appmanifest_*.acf"))
        {
            try { if (Parse(File.ReadAllText(f)) is { } app) list.Add(app); }
            catch (IOException) { }
        }
        return list.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>One appmanifest. StateFlags bit 4 means "fully installed" (2 = update required, 1024 = downloading…).</summary>
    public static SteamApp? Parse(string acf)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Pair().Matches(acf)) values.TryAdd(m.Groups[1].Value, m.Groups[2].Value);
        if (!values.TryGetValue("appid", out var id)) return null;
        var flags = long.TryParse(values.GetValueOrDefault("StateFlags"), out var f) ? f : 0;
        return new SteamApp(id, values.GetValueOrDefault("name") ?? id, (flags & 4) != 0,
            long.TryParse(values.GetValueOrDefault("SizeOnDisk"), out var size) ? size : 0, values.GetValueOrDefault("installdir"));
    }

    /// <summary>The Steam app id a setup starts: the value after -applaunch in its launch arguments.</summary>
    public static string? AppIdOf(IReadOnlyList<string> launchArguments)
    {
        var i = launchArguments.ToList().FindIndex(a => a.Trim() == "-applaunch");
        return i >= 0 && i + 1 < launchArguments.Count && Regex.IsMatch(launchArguments[i + 1].Trim(), @"^\d+$") ? launchArguments[i + 1].Trim() : null;
    }

    [GeneratedRegex(@"^\s*""([^""]+)""\s+""([^""]*)""\s*$", RegexOptions.Multiline)]
    private static partial Regex Pair();
}
