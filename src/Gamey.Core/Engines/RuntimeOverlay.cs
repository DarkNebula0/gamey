using Gamey.Core.Bottles;
using Gamey.Core.Recipes;
using Gamey.Core.Util;

namespace Gamey.Core.Engines;

/// <summary>
/// Puts an imported runtime's Windows DLLs where Windows programs find them: the bottle's drive_c/windows/system32.
/// Only for runtimes that don't need to be inside Wine itself (see <see cref="EngineOverlay"/> for those, like D3DMetal).
/// </summary>
public static class RuntimeOverlay
{
    public const string WindowsDllDir = "lib/wine/x86_64-windows";

    /// <summary>The DLL names the chosen options ask for (all DLLs of the runtime when none of the options names any).</summary>
    public static IReadOnlyList<string> WantedDlls(RuntimeVersion version, IEnumerable<string> chosenOptions, string runtimeDir)
    {
        var named = chosenOptions
            .Where(version.Options.ContainsKey)
            .SelectMany(o => version.Options[o].Dlls)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (named.Count > 0) return named;
        var dir = Path.Combine(runtimeDir, WindowsDllDir);
        return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.dll").Select(f => Path.GetFileName(f)).Order().ToList() : [];
    }

    /// <summary>Copies what is missing or different. Cheap to repeat: nothing is touched when the files already match.</summary>
    public static async Task<IReadOnlyList<string>> ApplyAsync(string home, string recipesRoot, BottleLayout layout, IEnumerable<RuntimeUse> used, CancellationToken ct = default)
    {
        var done = new List<string>();
        var store = new RuntimeStore(home);
        var system32 = Path.Combine(layout.DriveC, "windows", "system32");
        if (!Directory.Exists(system32)) return done;
        foreach (var r in used)
        {
            var def = Path.Combine(recipesRoot, "runtimes", r.Name + ".yml");
            if (!File.Exists(def) || !store.IsImported(r.Name, r.Version)) continue;
            RuntimeDefinition rd;
            try { rd = RuntimeDefinition.Load(def); } catch (Exception) { continue; }
            if (!rd.Versions.TryGetValue(r.Version, out var ver) || ver.Into == "engine") continue;   // engine runtimes live in the engine copy instead
            var dir = store.DirFor(r.Name, r.Version);
            foreach (var dll in WantedDlls(ver, r.Options, dir))
            {
                var from = Path.Combine(dir, WindowsDllDir, dll);
                var to = Path.Combine(system32, dll);
                if (!File.Exists(from)) continue;
                if (File.Exists(to) && new FileInfo(to).Length == new FileInfo(from).Length && File.ReadAllBytes(to).AsSpan().SequenceEqual(File.ReadAllBytes(from))) continue;
                var cp = await Proc.RunAsync("/bin/cp", ["-c", from, to], ct: ct);
                if (!cp.Ok) cp = await Proc.RunAsync("/bin/cp", [from, to], ct: ct);
                if (!cp.Ok) throw new BottleException($"Couldn't put {dll} into the bottle: {cp.Tail(2)}");
                done.Add($"{r.Name}: {dll}");
            }
        }
        return done;
    }
}
