using Gamey.Core.Bottles;
using Gamey.Core.Recipes;
using Gamey.Core.Util;

namespace Gamey.Core.Engines;

/// <summary>
/// Some runtimes (Apple's D3DMetal) only work when their files sit inside Wine's own library folder: Wine looks there first
/// and ignores the same files anywhere else. Rather than change the shared engine for every bottle, Gamey makes a copy of the
/// built engine (an instant, space-free clone on APFS) with the runtime's files merged in, and bottles that use the runtime run on that.
/// The original engine stays exactly as it was built.
/// </summary>
public static class EngineOverlay
{
    /// <summary>Runtimes the bottle uses that are imported and want to live inside the engine (recipe: <c>into: engine</c>).</summary>
    public static IReadOnlyList<(RuntimeUse Use, string Dir)> Wanted(string home, string recipesRoot, IEnumerable<RuntimeUse> used)
    {
        var store = new RuntimeStore(home);
        var list = new List<(RuntimeUse, string)>();
        foreach (var r in used)
        {
            var file = Path.Combine(recipesRoot, "runtimes", r.Name + ".yml");
            if (!File.Exists(file) || !store.IsImported(r.Name, r.Version)) continue;
            try
            {
                if (RuntimeDefinition.Load(file).Versions.TryGetValue(r.Version, out var v) && v.Into == "engine") list.Add((r, store.DirFor(r.Name, r.Version)));
            }
            catch (Exception) { /* a broken runtime file is reported elsewhere */ }
        }
        return list;
    }

    /// <summary>The Wine program to use: the built engine's own, or its copy with the bottle's runtimes merged in.</summary>
    public static async Task<string> EnsureAsync(string home, string recipesRoot, string builtWine, IEnumerable<RuntimeUse> used, CancellationToken ct = default)
    {
        var wanted = Wanted(home, recipesRoot, used);
        if (wanted.Count == 0) return builtWine;

        var baseDir = Path.GetDirectoryName(Path.GetDirectoryName(builtWine))!;   // …/engine/bin/wine → …/engine
        var tag = string.Join("+", wanted.Select(w => $"{w.Use.Name}-{w.Use.Version}").Order());
        var derived = baseDir + "+" + tag;
        var wine = Path.Combine(derived, "bin", "wine");
        // The marker says what went in, so importing the runtime again (a fixed layout, a new build) refreshes the copy.
        var stamp = string.Join("\n", wanted.Select(w => $"{w.Use.Name} {w.Use.Version} {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(w.Dir, "runtime.yml"))))[..16]}")) + "\nbase " + baseDir;
        var marker = Path.Combine(derived, ".gamey-overlay");
        if (File.Exists(wine) && File.Exists(marker) && File.ReadAllText(marker) == stamp) return wine;

        var staging = derived + ".making";
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        var clone = await Proc.RunAsync("/bin/cp", ["-c", "-R", baseDir, staging], ct: ct);
        if (!clone.Ok) clone = await Proc.RunAsync("/bin/cp", ["-R", baseDir, staging], ct: ct);
        if (!clone.Ok) throw new BottleException($"Couldn't copy the engine to add {tag}: {clone.Tail(3)}");
        foreach (var (use, dir) in wanted)
        {
            var merge = await Proc.RunAsync("/usr/bin/ditto", [Path.Combine(dir, "lib"), Path.Combine(staging, "lib")], ct: ct);
            if (!merge.Ok) { Directory.Delete(staging, true); throw new BottleException($"Couldn't add {use.Name} to the engine: {merge.Tail(3)}"); }
        }
        await File.WriteAllTextAsync(Path.Combine(staging, ".gamey-overlay"), stamp, ct);
        if (Directory.Exists(derived)) Directory.Delete(derived, true);
        Directory.Move(staging, derived);
        return wine;
    }
}
