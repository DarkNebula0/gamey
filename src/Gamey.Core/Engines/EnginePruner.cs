using System.Text.RegularExpressions;
using Gamey.Core.Bottles;
using Gamey.Core.Util;

namespace Gamey.Core.Engines;

/// <summary>A built engine folder no bottle uses, and what its files add up to.</summary>
public sealed record UnusedEngine(string Dir, long Bytes);

/// <summary>Finds and deletes built engines no bottle uses. In doubt it deletes nothing.</summary>
/// <param name="openFiles">The programs and libraries running processes have loaded; default: asks lsof.</param>
/// <param name="gameyWine">A Wine that wins over every built engine; default: GAMEY_WINE.</param>
public sealed partial class EnginePruner(BottleService service, Func<IEnumerable<string>>? openFiles = null, string? gameyWine = null)
{
    /// <summary>A folder is renamed to this before it is deleted: a half deleted engine must not count as built.</summary>
    private const string Deleting = ".deleting";

    /// <summary>&lt;engine&gt;-&lt;fingerprint&gt;, then +&lt;runtime&gt; for a copy with runtimes merged in.</summary>
    [GeneratedRegex(@"^(?<engine>.+-[0-9a-f]{8})(\+.+)?$")]
    private static partial Regex EngineFolder();

    [GeneratedRegex(@"/engines/(?<folder>[^/]+)/")]
    private static partial Regex InAnEngine();

    public IReadOnlyList<UnusedEngine> FindUnused()
    {
        var locks = HoldBuildLocks();
        try { return Unused().Select(dir => new UnusedEngine(dir, Size(dir))).ToList(); }
        finally { locks.ForEach(l => l.Dispose()); }
    }

    /// <summary>Deletes those of the listed folders that are still unused now, and returns them.</summary>
    public IReadOnlyList<UnusedEngine> Delete(IReadOnlyList<UnusedEngine> listed)
    {
        var locks = HoldBuildLocks();   // until the end: no build may start meanwhile
        try
        {
            var still = Unused().ToHashSet(StringComparer.Ordinal);
            var deleted = listed.Where(e => still.Contains(e.Dir)).ToList();
            // First all out of the way, which takes no time, then delete.
            var moved = deleted.Select(e =>
            {
                if (e.Dir.EndsWith(Deleting, StringComparison.Ordinal)) return e.Dir;
                var to = e.Dir + Deleting;
                if (Directory.Exists(to)) Directory.Delete(to, true);
                Directory.Move(e.Dir, to);
                return to;
            }).ToList();
            foreach (var dir in moved) Directory.Delete(dir, true);
            return deleted;
        }
        finally { locks.ForEach(l => l.Dispose()); }
    }

    private List<string> Unused()
    {
        var used = UsedByBottles();
        var root = new EngineStore(service.Home).Root;
        if (!Directory.Exists(root)) return [];
        used.UnionWith(Running());
        Use(used, gameyWine ?? Environment.GetEnvironmentVariable("GAMEY_WINE"));
        return Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal)
            .Where(dir => new DirectoryInfo(dir).LinkTarget is null && !dir.EndsWith(".building", StringComparison.Ordinal))
            .Where(dir =>
            {
                var name = Path.GetFileName(dir);
                var leftover = name.EndsWith(Deleting, StringComparison.Ordinal);
                return EngineFolder().Match(leftover ? name[..^Deleting.Length] : name) is { Success: true } m
                       && (leftover || !used.Contains(m.Groups["engine"].Value));
            })
            .ToList();
    }

    /// <summary>The engine of &lt;engine folder&gt;/bin/wine; by name, so a path into an older storage folder counts too.</summary>
    private static void Use(HashSet<string> used, string? wine)
    {
        if (Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(wine))) is { Length: > 0 } folder)
            used.Add(folder.Split('+')[0]);
    }

    // A game keeps loading from its engine, also after its bottle has moved on to another one.
    private IEnumerable<string> Running() => (openFiles ?? LoadedFiles)()
        .Select(f => InAnEngine().Match(f)).Where(m => m.Success)
        .Select(m => m.Groups["folder"].Value.Split('+')[0]);

    private static IEnumerable<string> LoadedFiles()
    {
        var lines = Proc.Run("/usr/sbin/lsof", ["-w", "-Fn", "-d", "txt"]).Stdout.Split('\n');
        var files = lines.Where(l => l.StartsWith('n')).Select(l => l[1..]).ToList();
        // This process alone has files loaded, so an empty answer means lsof didn't work.
        return files.Count > 0 ? files : throw new BottleException("Can't check which engines are running, so nothing is deleted.");
    }

    // Not BottleService.List(): it skips bottles it can't read, and their engines would look unused.
    private HashSet<string> UsedByBottles()
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var bottles = service.BottlesDir;
        if (!Directory.Exists(bottles))
        {
            if (new FileInfo(bottles).LinkTarget is null && !File.Exists(bottles)) return used;
            throw new BottleException($"{bottles} can't be opened, so nothing is deleted.");
        }
        foreach (var dir in Directory.EnumerateFileSystemEntries(bottles))
        {
            var name = Path.GetFileName(dir);
            try
            {
                if (new FileInfo(dir).LinkTarget is null && File.Exists(dir)) continue;   // .DS_Store
                var files = Directory.GetFileSystemEntries(dir).Select(Path.GetFileName).ToHashSet();
                if (!files.Contains("bottle.yml") && !files.Contains("bottle.lock.yml")) continue;
                var bottle = service.Get(name);
                var settings = bottle.Config.Settings;
                if (files.Contains("bottle.lock.yml") && bottle.Lock is null) throw new BottleException("its lock file is empty");
                if (settings.Engine is { } engine && settings.EngineFingerprint is { Length: >= 8 } fingerprint)
                    used.Add($"{engine}-{EngineFingerprint.Short(fingerprint)}");
                Use(used, bottle.Lock?.WineProgram);
                Use(used, settings.Wine.Program);
            }
            catch (Exception ex) { throw new BottleException($"Bottle '{name}' can't be read, so nothing is deleted: {ex.Message}"); }
        }
        return used;
    }

    /// <summary>Takes every engine's build lock, so that none is being built and none starts.</summary>
    private List<FileStream> HoldBuildLocks()
    {
        var held = new List<FileStream>();
        var work = Path.Combine(BuildFolder.For(service.Home), "work");
        if (!Directory.Exists(work)) return held;
        foreach (var lockFile in Directory.EnumerateDirectories(work).Select(d => Path.Combine(d, ".lock")).Where(File.Exists))
        {
            try { held.Add(new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None)); }
            catch (IOException)
            {
                held.ForEach(l => l.Dispose());
                throw new BottleException("An engine is being built. Try again when it has finished.");
            }
        }
        return held;
    }

    private static long Size(string dir) => new DirectoryInfo(dir)
        .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
        .Sum(f => f.Length);
}
