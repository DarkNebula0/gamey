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

    /// <summary>
    /// Deletes a game's download from the shared Steam: its folder under steamapps/common and its manifest, which is what
    /// Steam's own uninstall removes. Refuses while any Steam runs (it would write the manifest back) and never follows a name
    /// out of steamapps/common. True when there was something to delete.
    /// </summary>
    public static bool DeleteDownload(string home, string appId)
    {
        if (!Regex.IsMatch(appId, @"^\d+$")) throw new BottleException($"'{appId}' is not a Steam app id.");
        if (SharedSteam.Holder(home) is { } h) throw new BottleException($"Steam is still open (in '{h.Bottle}'). Close it first, then delete the download.");
        var apps = Path.Combine(SharedSteam.Dir(home), "steamapps");
        var manifest = Path.Combine(apps, $"appmanifest_{appId}.acf");
        if (!File.Exists(manifest)) return false;
        var folder = Parse(File.ReadAllText(manifest))?.InstallDir;
        if (!string.IsNullOrWhiteSpace(folder))
        {
            if (folder is "." or ".." || folder.IndexOfAny(['/', '\\', ':']) >= 0) throw new BottleException($"Steam's file for app {appId} names an unexpected folder ('{folder}'), so nothing was deleted.");
            var dir = new DirectoryInfo(Path.Combine(apps, "common", folder));
            if (dir.LinkTarget is not null) dir.Delete();   // only the link, never what it points to
            else if (dir.Exists) dir.Delete(true);
        }
        File.Delete(manifest);
        return true;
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
