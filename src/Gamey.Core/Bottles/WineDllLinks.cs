using Gamey.Core.Recipes;

namespace Gamey.Core.Bottles;

/// <summary>
/// Makes the Wine DLLs a bottle's features ask for (`wine_dlls:`) available under their new names: symbolic links in
/// {mods}/wine-dlls/x86_64-windows (the DLL) and x86_64-unix (its Mac part). Wine finds them through WINEDLLPATH, which
/// the feature sets, and as real files in the prefix's system32 for programs that load them by full path. Only this
/// bottle's folders are touched; the engine and other bottles stay as they are.
/// </summary>
public static class WineDllLinks
{
    public const string Folder = "wine-dlls";

    /// <summary>The folder WINEDLLPATH must name, inside the bottle's mods folder.</summary>
    public static string Root(BottleLayout layout) => Path.Combine(layout.Mods, Folder);

    /// <summary>The .so name Wine looks for next to a DLL: nvngx.dll → nvngx.so (an .exe or .drv keeps its full name).</summary>
    public static string UnixName(string dll) =>
        dll.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? dll[..^4] + ".so" : dll + ".so";

    /// <summary>Puts the links in place (and removes ones no feature asks for any more). Cheap to repeat.</summary>
    /// <returns>What it changed, for the log.</returns>
    public static IReadOnlyList<string> Apply(BottleLayout layout, string wineProgram, BottleSettings settings, string? home = null)
    {
        var done = new List<string>();
        var root = Root(layout);
        var win = Path.Combine(root, "x86_64-windows");
        var unix = Path.Combine(root, "x86_64-unix");
        var wanted = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var d in settings.WineDlls)
        {
            var from = Placeholders.Expand(d.From, layout, wineProgram, home, settings.Runtimes, settings.Native);
            if (!File.Exists(from)) throw new BottleException($"Feature '{d.Feature}' wants {d.Name} from {from}, which doesn't exist.");
            wanted[Path.Combine(win, d.Name)] = from;
            if (d.Unix is { } u)
            {
                var uf = Placeholders.Expand(u, layout, wineProgram, home, settings.Runtimes, settings.Native);
                if (!File.Exists(uf)) throw new BottleException($"Feature '{d.Feature}' wants the Mac part of {d.Name} from {uf}, which doesn't exist.");
                wanted[Path.Combine(unix, UnixName(d.Name))] = uf;
            }
        }

        foreach (var dir in new[] { win, unix }.Where(Directory.Exists))
            foreach (var f in Directory.EnumerateFileSystemEntries(dir).Where(f => !wanted.ContainsKey(f)).ToList())
            {
                File.Delete(f);
                done.Add($"removed {Path.GetFileName(f)}");
            }

        foreach (var (link, target) in wanted)
        {
            var info = new FileInfo(link);
            if (info.LinkTarget == target) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            if (info.Exists || info.LinkTarget is not null) File.Delete(link);
            File.CreateSymbolicLink(link, target);
            done.Add($"{Path.GetFileName(link)} → {target}");
        }

        // NVIDIA's NGX/Streamline load NGXCore by its full path from the driver store (C:\windows\system32, the feature's
        // registry FullPath), so the DLLs must also be real files there. Wine itself only puts 1 KB stand-ins for names
        // it found on WINEDLLPATH – and none for a name nobody has loaded yet (_nvngx.dll) – so a fresh prefix gave
        // Streamline "error 126" and "unsupported" and the game never offered DLSS.
        var system32 = Path.Combine(layout.DriveC, "windows", "system32");
        if (Directory.Exists(system32))
            foreach (var (link, target) in wanted.Where(w => w.Key.StartsWith(win + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
            {
                var copy = Path.Combine(system32, Path.GetFileName(link));
                var dst = new FileInfo(copy);
                if (dst.LinkTarget is null && dst.Exists && dst.Length == new FileInfo(target).Length) continue;
                if (dst.Exists || dst.LinkTarget is not null) dst.Delete();
                File.Copy(target, copy);
                done.Add($"{Path.GetFileName(link)} copied into system32");
            }
        return done;
    }
}
