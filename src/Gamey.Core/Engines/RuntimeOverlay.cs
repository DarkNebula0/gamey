using Gamey.Core.Bottles;
using Gamey.Core.Recipes;
using Gamey.Core.Util;

namespace Gamey.Core.Engines;

/// <summary>
/// Puts an imported runtime's Windows DLLs where Windows programs find them: 64-bit (x86_64, ARM64) ones into the bottle's
/// drive_c/windows/system32, 32-bit (i386) ones into syswow64, where 32-bit programs look in a 64-bit (WoW64) prefix.
/// Only for runtimes that don't need to be inside Wine itself (see <see cref="EngineOverlay"/> for those, like D3DMetal).
/// </summary>
public static class RuntimeOverlay
{
    public const string WindowsDllDir = "lib/wine/x86_64-windows";

    /// <summary>A runtime's DLL folders and the bottle folder each one goes into.</summary>
    public static readonly IReadOnlyList<(string RuntimeDir, string WindowsDir)> DllDirs =
    [
        (WindowsDllDir, "system32"),
        ("lib/wine/aarch64-windows", "system32"),
        ("lib/wine/i386-windows", "syswow64"),
    ];

    /// <summary>The DLL names the chosen options ask for (all DLLs of the runtime when none of the options names any).</summary>
    public static IReadOnlyList<string> WantedDlls(RuntimeVersion version, IEnumerable<string> chosenOptions, string runtimeDir)
    {
        var named = chosenOptions
            .Where(version.Options.ContainsKey)
            .SelectMany(o => version.Options[o].Dlls)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (named.Count > 0) return named;
        return DllDirs.Select(d => Path.Combine(runtimeDir, d.RuntimeDir)).Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.dll")).Select(f => Path.GetFileName(f))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order().ToList();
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
            foreach (var (runtimeDir, windowsDir) in DllDirs)
            {
                var from = Path.Combine(dir, runtimeDir, dll);
                var target = Path.Combine(layout.DriveC, "windows", windowsDir);
                var to = Path.Combine(target, dll);
                if (!File.Exists(from) || !Directory.Exists(target)) continue;
                if (File.Exists(to) && new FileInfo(to).Length == new FileInfo(from).Length && File.ReadAllBytes(to).AsSpan().SequenceEqual(File.ReadAllBytes(from))) continue;
                var cp = await Proc.RunAsync("/bin/cp", ["-c", from, to], ct: ct);
                if (!cp.Ok) cp = await Proc.RunAsync("/bin/cp", [from, to], ct: ct);
                if (!cp.Ok) throw new BottleException($"Couldn't put {dll} into the bottle: {cp.Tail(2)}");
                done.Add($"{r.Name}: {windowsDir}/{dll}");
            }
        }
        return done;
    }
}
