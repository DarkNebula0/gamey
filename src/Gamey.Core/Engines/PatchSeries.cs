using System.Security.Cryptography;
using System.Text;
using Gamey.Core.Recipes;

namespace Gamey.Core.Engines;

public sealed record PatchRequest(string Name, string RequestedBy);

public sealed record ResolvedPatch(PatchDefinition Def, string RequestedBy, bool AddedAsDependency)
{
    public string Name => Def.Id;
}

public sealed record SeriesProblem(string Message, string? Hint, string PatchName);

/// <summary>Puts the requested patches into a safe order: what a patch says to apply after comes first.</summary>
public static class PatchSeries
{
    public static (List<ResolvedPatch> Ordered, List<SeriesProblem> Problems) Order(IEnumerable<PatchRequest> requests, string patchesDir)
    {
        var problems = new List<SeriesProblem>();
        var ordered = new List<ResolvedPatch>();
        var done = new HashSet<string>();
        var visiting = new List<string>();
        var defs = new Dictionary<string, PatchDefinition?>();

        PatchDefinition? Get(string name, string requestedBy)
        {
            if (defs.TryGetValue(name, out var cached)) return cached;
            var file = Path.Combine(patchesDir, name + ".yml");
            PatchDefinition? def = null;
            if (!File.Exists(file))
            {
                var known = Directory.Exists(patchesDir)
                    ? Directory.EnumerateFiles(patchesDir, "*.yml").Select(Path.GetFileNameWithoutExtension).Order().ToArray() : [];
                problems.Add(new SeriesProblem($"There is no patch called '{name}'.",
                    (KeyHints.Suggest(name, known!) is { } s ? $"Did you mean '{s}'? " : "") + $"Available patches: {(known.Length == 0 ? "none" : string.Join(", ", known))}", name));
            }
            else
            {
                try
                {
                    def = PatchDefinition.Load(file);
                    foreach (var pr in def.Validate().Where(x => x.IsError))
                        problems.Add(new SeriesProblem($"Patch '{name}': {pr.Message}", pr.Hint, name));
                    if (problems.Any(x => x.PatchName == name && x.Message.StartsWith($"Patch '{name}':"))) def = null;
                }
                catch (Exception ex)
                {
                    problems.Add(new SeriesProblem($"The patch file for '{name}' can't be read: {ex.Message}", null, name));
                }
            }
            defs[name] = def;
            return def;
        }

        void Visit(string name, string requestedBy, bool dependency)
        {
            if (done.Contains(name)) return;
            if (visiting.Contains(name))
            {
                problems.Add(new SeriesProblem($"Patches wait for each other in a loop: {string.Join(" → ", visiting.SkipWhile(v => v != name).Append(name))}",
                    "Remove one of the 'after' lines so the chain ends.", name));
                return;
            }
            var def = Get(name, requestedBy);
            if (def is null) { done.Add(name); return; }
            visiting.Add(name);
            foreach (var dep in def.After) Visit(dep, $"patch '{name}'", true);
            visiting.Remove(name);
            if (done.Add(name)) ordered.Add(new ResolvedPatch(def, requestedBy, dependency));
        }

        foreach (var r in requests) Visit(r.Name, r.RequestedBy, false);
        return (ordered, problems);
    }
}

public static class EngineFingerprint
{
    /// <summary>
    /// A hash of everything that decides what the built Wine looks like: the base source, the build recipe and
    /// every patch (content hash, strip level) in order. Same recipe ⇒ same engine, which bottles can share.
    /// </summary>
    public static string Compute(EngineDefinition engine, IEnumerable<PatchDefinition> orderedPatches)
    {
        var sb = new StringBuilder();
        sb.Append("gamey-engine-fingerprint:1\n");
        sb.Append($"base.id={engine.Base?.Id}\nbase.url={engine.Base?.Url}\nbase.sha256={engine.Base?.Sha256}\nbase.subtree={engine.Base?.Subtree}\n");
        sb.Append($"arch={engine.Architecture}\n");
        foreach (var n in engine.Needs.OrderBy(x => x, StringComparer.Ordinal)) sb.Append($"needs={n}\n");
        foreach (var d in engine.Dependencies)
        {
            sb.Append($"dep={d.Name}\t{d.Role}\t{d.Url}\t{d.Sha256}\t{d.Subtree}\t{d.FromBase}\n");
            foreach (var st in d.Steps) AppendStep(sb, "dep-step", st);
        }
        foreach (var b in engine.Build) AppendStep(sb, "build", b);
        foreach (var e in engine.Environment.OrderBy(e => e.Key, StringComparer.Ordinal)) sb.Append($"env={e.Key}={e.Value}\n");
        foreach (var p in orderedPatches) sb.Append($"patch={p.Id}:{p.Source?.Sha256}:{p.Source?.Strip}\n");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    private static void AppendStep(StringBuilder sb, string kind, BuildStep b)
    {
        sb.Append($"{kind}={b.Name}\t{b.Run}\t{b.Script}\t{b.Arch}\t{b.Cwd}\t{string.Join('\u001f', b.Arguments)}\t");
        sb.Append(string.Join('\u001f', b.Environment.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => $"{e.Key}={e.Value}")));
        sb.Append('\n');
    }

    public static string Short(string fingerprint) => fingerprint[..8];
}

/// <summary>Where built engines live: one folder per engine and fingerprint, shared by every bottle that uses it.</summary>
public sealed class EngineStore
{
    public string Root { get; }
    public EngineStore(string home) => Root = Path.Combine(home, "engines");

    public string DirFor(string engineId, string fingerprint) => Path.Combine(Root, $"{engineId}-{EngineFingerprint.Short(fingerprint)}");
    public string WineFor(string engineId, string fingerprint) => Path.Combine(DirFor(engineId, fingerprint), "bin", "wine");
    public bool IsBuilt(string engineId, string fingerprint) => File.Exists(WineFor(engineId, fingerprint));
}
