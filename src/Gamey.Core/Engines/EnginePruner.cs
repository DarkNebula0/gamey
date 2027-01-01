using System.Text.RegularExpressions;
using Gamey.Core.Bottles;

namespace Gamey.Core.Engines;

/// <summary>A built engine folder no bottle uses, and what its files add up to.</summary>
public sealed record UnusedEngine(string Dir, long Bytes);

/// <summary>Finds and deletes built engines no bottle uses. In doubt it deletes nothing.</summary>
public sealed partial class EnginePruner(BottleService service)
{
    /// <summary>&lt;engine&gt;-&lt;fingerprint&gt;, then +&lt;runtime&gt; for a copy with runtimes merged in.</summary>
    [GeneratedRegex(@"^(?<engine>.+-[0-9a-f]{8})(\+.+)?$")]
    private static partial Regex EngineFolder();

    public IReadOnlyList<UnusedEngine> FindUnused()
    {
        RefuseWhileBuilding();
        var used = UsedByBottles();
        var root = new EngineStore(service.Home).Root;
        if (!Directory.Exists(root)) return [];
        return Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal)
            .Where(dir => new DirectoryInfo(dir).LinkTarget is null && !dir.EndsWith(".building", StringComparison.Ordinal))
            .Where(dir => EngineFolder().Match(Path.GetFileName(dir)) is { Success: true } m && !used.Contains(m.Groups["engine"].Value))
            .Select(dir => new UnusedEngine(dir, Size(dir)))
            .ToList();
    }

    /// <summary>Deletes those of the listed folders that are still unused now, and returns them.</summary>
    public IReadOnlyList<UnusedEngine> Delete(IReadOnlyList<UnusedEngine> listed)
    {
        var still = FindUnused().Select(e => e.Dir).ToHashSet(StringComparer.Ordinal);
        var deleted = listed.Where(e => still.Contains(e.Dir)).ToList();
        foreach (var engine in deleted) Directory.Delete(engine.Dir, true);
        return deleted;
    }

    // Not BottleService.List(): it skips bottles it can't read, and their engines would look unused.
    private HashSet<string> UsedByBottles()
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        if (!Directory.Exists(service.BottlesDir)) return used;
        foreach (var dir in Directory.EnumerateDirectories(service.BottlesDir))
        {
            if (!File.Exists(Path.Combine(dir, "bottle.yml"))) continue;
            var name = Path.GetFileName(dir);
            Bottle bottle;
            try { bottle = service.Get(name); }
            catch (Exception ex) { throw new BottleException($"Bottle '{name}' can't be read, so nothing is deleted: {ex.Message}"); }

            var settings = bottle.Config.Settings;
            if (settings.Engine is { } engine && settings.EngineFingerprint is { Length: >= 8 } fingerprint)
                used.Add($"{engine}-{EngineFingerprint.Short(fingerprint)}");
            foreach (var wine in new[] { bottle.Lock?.WineProgram, settings.Wine.Program })
                // <engine folder>/bin/wine; by name, so a path into an older storage folder counts too
                if (Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(wine))) is { Length: > 0 } folder)
                    used.Add(folder.Split('+')[0]);
        }
        return used;
    }

    private void RefuseWhileBuilding()
    {
        var work = Path.Combine(BuildFolder.For(service.Home), "work");
        if (!Directory.Exists(work)) return;
        foreach (var lockFile in Directory.EnumerateDirectories(work).Select(d => Path.Combine(d, ".lock")).Where(File.Exists))
        {
            try { using var free = new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { throw new BottleException("An engine is being built. Try again when it has finished."); }
        }
    }

    private static long Size(string dir) => new DirectoryInfo(dir)
        .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
        .Sum(f => f.Length);
}
