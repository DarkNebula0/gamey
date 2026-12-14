namespace Gamey.Core.Bottles;

/// <summary>
/// The text files a recipe's <c>files:</c> key puts into a bottle (a dxvk.conf with per-program sections, a small ini), and the Windows programs
/// a feature built that ask to be installed into the prefix (<c>native: install:</c>).
/// Written before every start and when the bottle is made, only when the content differs, and never outside the bottle's own folder.
/// </summary>
public static class RecipeFiles
{
    /// <summary>The full destination of a <c>files:</c> entry, or null when it would land outside the bottle.</summary>
    public static string? Destination(string path, BottleLayout layout, string wineProgram, string? home, BottleSettings settings)
    {
        var expanded = Placeholders.Expand(path, layout, wineProgram, home, settings.Runtimes, settings.Native);
        if (string.IsNullOrWhiteSpace(expanded) || expanded.Contains('{')) return null;
        string full;
        try { full = Path.GetFullPath(expanded, layout.Root); }
        catch (Exception) { return null; }
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(layout.Root)) + Path.DirectorySeparatorChar;
        return full.StartsWith(root, StringComparison.Ordinal) && full.Length > root.Length ? full : null;
    }

    /// <summary>Writes what changed; returns the paths written. Throws when a path leaves the bottle.</summary>
    public static IReadOnlyList<string> Apply(BottleLayout layout, BottleSettings settings, string wineProgram, string? home = null)
    {
        var written = new List<string>();
        foreach (var (path, content) in settings.Files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var dest = Destination(path, layout, wineProgram, home, settings)
                ?? throw new BottleException($"The recipe's file '{path}' would be written outside this bottle (or uses an unknown {{placeholder}}); files must stay inside {layout.Root}.");
            var text = content.Replace("\r\n", "\n");
            if (File.Exists(dest) && File.ReadAllText(dest) == text) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var tmp = dest + ".gamey-new";
            File.WriteAllText(tmp, text);
            File.Move(tmp, dest, overwrite: true);
            written.Add(dest);
        }
        foreach (var n in settings.Native.Where(n => n.Output == "exe" && n.Install != ""))
        {
            var source = new NativeBuilder(home ?? "").PathFor(n);
            if (home is null || !File.Exists(source)) continue;   // not built: the start says so
            var folder = n.Install[3..].Replace('\\', '/').Trim('/');
            if (folder.Split('/').Contains("..")) throw new BottleException($"The program '{n.Name}' wants to be installed outside the bottle ({n.Install}).");
            var dest = Path.Combine(layout.Prefix, "drive_c", folder, n.File);
            if (File.Exists(dest) && new FileInfo(dest).Length == new FileInfo(source).Length && File.ReadAllBytes(dest).AsSpan().SequenceEqual(File.ReadAllBytes(source))) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var tmp = dest + ".gamey-new";
            File.Copy(source, tmp, overwrite: true);
            File.Move(tmp, dest, overwrite: true);
            written.Add(dest);
        }
        return written;
    }
}
