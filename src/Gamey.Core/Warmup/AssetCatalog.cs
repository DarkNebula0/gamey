using System.Text.Json;

namespace Gamey.Core.Warmup;

/// <summary>One vertex + pixel shader pair a game's shader asset can draw with.</summary>
public sealed record ShaderPair(string Vs, string Ps, string Pass, string Shader);

/// <summary>
/// The shaders found in a game's assets: what an extractor left in a folder (per stage a .dxbc file with a .dxbc.metadata.json
/// next to it). Stages are paired per shader, sub-shader, pass, program blob and keyword set. The stage of a file is read from
/// the bytecode itself, because the metadata names the same stage for both entries of a program.
/// </summary>
public sealed class AssetCatalog
{
    private readonly Dictionary<string, string> _path = new();
    private readonly Dictionary<string, string> _signature = new();
    private readonly Dictionary<(string, string), ShaderPair> _pairs = new();

    public IReadOnlyCollection<ShaderPair> Pairs => _pairs.Values;
    public int Stages { get; private set; }
    public int Variants { get; private set; }

    public string? PathOf(string hash) => _path.GetValueOrDefault(hash);
    public string? SignatureOf(string vsHash) => _signature.GetValueOrDefault(vsHash);
    public string? PassOf(string vs, string ps) => _pairs.TryGetValue((vs, ps), out var p) ? p.Pass : null;

    /// <summary>Reads everything under <paramref name="folder"/>. Can be called for several folders (one per extracted block); pairs found again are kept once.</summary>
    public void Scan(string folder, CancellationToken ct = default)
    {
        var groups = new Dictionary<string, (string? Vs, string? Ps, string Pass, string Shader)>();
        var stages = new List<(string Pass, string Group, bool Vertex, HashSet<string> Keywords, string Hash, string PassName, string Shader)>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.dxbc", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            var meta = file + ".metadata.json";
            if (!File.Exists(meta)) continue;
            var code = File.ReadAllBytes(file);
            var stage = Dxbc.StageOf(code);
            if (stage is not (DxbcStage.Vertex or DxbcStage.Fragment)) continue;
            var hash = Dxbc.HashText(code);
            Stages++;
            _path.TryAdd(hash, file);
            if (stage == DxbcStage.Vertex) _signature.TryAdd(hash, Dxbc.InputSignature(code));

            using var doc = JsonDocument.Parse(File.ReadAllBytes(meta));
            var r = doc.RootElement;
            string Text(string name) => r.TryGetProperty(name, out var v) ? v.ToString() : "";
            string Keywords(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? string.Join(',', v.EnumerateArray().Select(x => x.GetString())) : "";
            var shader = Path.GetFileName(Path.GetDirectoryName(file)) ?? "";
            var key = string.Join('|', shader, Text("SourceSubShaderIndex"), Text("SourcePassIndex"), Text("SourceProgramBlobIndex"), Text("SourceSubProgramIndex"), Keywords("SourceCompiledKeywords"), Keywords("SourceLocalKeywords"));
            groups.TryGetValue(key, out var g);
            g = (stage == DxbcStage.Vertex ? hash : g.Vs, stage == DxbcStage.Fragment ? hash : g.Ps, Text("SourcePassName"), shader.Replace(".shader.bytecode", ""));
            groups[key] = g;
            var keywords = new HashSet<string>((Keywords("SourceCompiledKeywords") + "," + Keywords("SourceLocalKeywords")).Split(',', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
            stages.Add((string.Join('|', shader, Text("SourceSubShaderIndex"), Text("SourcePassIndex")), key, stage == DxbcStage.Vertex, keywords, hash, Text("SourcePassName"), shader.Replace(".shader.bytecode", "")));
        }
        var paired = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, g) in groups)
        {
            if (g.Vs is null || g.Ps is null) continue;
            Variants++;
            paired.Add(key);
            _pairs.TryAdd((g.Vs, g.Ps), new ShaderPair(g.Vs, g.Ps, g.Pass, g.Shader));
        }
        PairByKeywords(stages.Where(s => !paired.Contains(s.Group)).ToList());
    }

    /// <summary>
    /// Stages that are separate programs (Unity 2022 player sub-programs, e.g. Petit Planet) don't share a program blob, so they
    /// are paired per pass the way Unity picks a variant for both stages: each stage strips the keywords it doesn't use, so a
    /// pixel variant goes with the vertex variant whose keywords are the largest part of its own, and a vertex variant left over
    /// with the pixel variant whose keywords are the largest part of its own. Without such a variant the closest one is taken.
    /// </summary>
    private void PairByKeywords(List<(string Pass, string Group, bool Vertex, HashSet<string> Keywords, string Hash, string PassName, string Shader)> stages)
    {
        foreach (var pass in stages.GroupBy(s => s.Pass))
        {
            var vs = pass.Where(s => s.Vertex).ToList();
            var ps = pass.Where(s => !s.Vertex).ToList();
            if (vs.Count == 0 || ps.Count == 0) continue;
            static int Score(HashSet<string> part, HashSet<string> whole) =>
                part.IsSubsetOf(whole) ? 1000 + part.Count : part.Count(whole.Contains) * 10 - part.Count(k => !whole.Contains(k));
            var usedVs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in ps)
            {
                var v = vs.OrderByDescending(v => Score(v.Keywords, p.Keywords)).ThenBy(v => v.Hash, StringComparer.Ordinal).First();
                usedVs.Add(v.Hash);
                if (_pairs.TryAdd((v.Hash, p.Hash), new ShaderPair(v.Hash, p.Hash, p.PassName, p.Shader))) Variants++;
            }
            foreach (var v in vs.Where(v => !usedVs.Contains(v.Hash)))
            {
                var p = ps.OrderByDescending(p => Score(p.Keywords, v.Keywords)).ThenBy(p => p.Hash, StringComparer.Ordinal).First();
                if (_pairs.TryAdd((v.Hash, p.Hash), new ShaderPair(v.Hash, p.Hash, v.PassName, v.Shader))) Variants++;
            }
        }
    }

    // ---- keeping a block's catalog: a small table plus the bytecode, so the extractor's large output can be deleted

    public const string CatalogFile = "catalog.tsv";

    /// <summary>Writes this catalog into <paramref name="dir"/>: catalog.tsv and dxbc/&lt;hash&gt;.dxbc for every shader a pair uses. Afterwards the bytecode is read from there.</summary>
    public void Save(string dir)
    {
        var dxbc = Path.Combine(dir, "dxbc");
        Directory.CreateDirectory(dxbc);
        var lines = new List<string>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in _pairs.Values.OrderBy(p => p.Vs, StringComparer.Ordinal).ThenBy(p => p.Ps, StringComparer.Ordinal))
        {
            lines.Add($"P\t{p.Vs}\t{p.Ps}\t{Clean(p.Pass)}\t{Clean(p.Shader)}");
            used.Add(p.Vs); used.Add(p.Ps);
        }
        foreach (var vs in _pairs.Values.Select(p => p.Vs).Distinct(StringComparer.Ordinal).OrderBy(h => h, StringComparer.Ordinal))
            lines.Add($"S\t{vs}\t{_signature.GetValueOrDefault(vs, "")}");
        foreach (var hash in used)
        {
            var target = Path.Combine(dxbc, hash + ".dxbc");
            if (!File.Exists(target) && _path.TryGetValue(hash, out var source) && File.Exists(source)) File.Copy(source, target);
            _path[hash] = target;
        }
        var tmp = Path.Combine(dir, CatalogFile + ".tmp");
        File.WriteAllLines(tmp, lines);
        File.Move(tmp, Path.Combine(dir, CatalogFile), overwrite: true);   // a block counts as stored only when this file exists
    }

    private static string Clean(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    /// <summary>Reads the catalogs of every block stored under <paramref name="root"/> (one folder per block).</summary>
    public static AssetCatalog Load(string root)
    {
        var c = new AssetCatalog();
        if (!Directory.Exists(root)) return c;
        foreach (var dir in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.Ordinal))
        {
            var file = Path.Combine(dir, CatalogFile);
            if (!File.Exists(file)) continue;
            foreach (var line in File.ReadLines(file))
            {
                var f = line.Split('\t');
                if (f[0] == "P" && f.Length >= 5) { c._pairs.TryAdd((f[1], f[2]), new ShaderPair(f[1], f[2], f[3], f[4])); c.Variants++; }
                else if (f[0] == "S" && f.Length >= 3) c._signature.TryAdd(f[1], f[2]);
            }
            foreach (var hash in c._pairs.Values.SelectMany(p => new[] { p.Vs, p.Ps }))
                if (!c._path.ContainsKey(hash)) c._path[hash] = Path.Combine(dir, "dxbc", hash + ".dxbc");
        }
        return c;
    }
}
